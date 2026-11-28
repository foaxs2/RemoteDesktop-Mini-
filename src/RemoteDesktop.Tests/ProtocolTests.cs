using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Tests;

public class ProtocolTests
{
    [Fact]
    public void MessageType_HasExact43CodesAndRejectsUnknown()
    {
        var values = Enum.GetValues<MessageType>();
        Assert.Equal(43, values.Length);

        foreach (MessageType type in values)
        {
            Assert.Equal(type, MessageTypeExtensions.FromCode((int)type));
        }

        var ex = Assert.Throws<ProtocolException>(() => MessageTypeExtensions.FromCode(999));
        Assert.Equal(ProtocolErrorCode.UnknownMessageType, ex.ErrorCode);
    }

    [Fact]
    public async Task WriteAndRead_PingHello_RoundTripsCorrectly()
    {
        using var stream = new MemoryStream();
        var original = ProtocolMessage.FromText(MessageType.Ping, "hello");

        await MessageIO.WriteAsync(stream, original);
        stream.Position = 0;

        var received = await MessageIO.ReadAsync(stream, isAuthenticated: true);

        Assert.NotNull(received);
        Assert.Equal(MessageType.Ping, received.Type);
        Assert.Equal("hello", received.GetText());
    }

    [Fact]
    public async Task WriteAndRead_VietnameseWithPipe_PreservesUnicodeAndSafeSplit()
    {
        using var stream = new MemoryStream();
        const string text = "Xin chào|bạn";

        // Gói CHAT giữ nguyên toàn bộ payload có dấu '|'
        await MessageIO.WriteAsync(stream, ProtocolMessage.FromText(MessageType.Chat, text));
        // Gói KILL_RESULT có thông báo lỗi chứa dấu '|' cần Split('|', 2)
        await MessageIO.WriteAsync(stream, ProtocolMessage.FromText(MessageType.KillResult, $"ERR|{text}"));
        stream.Position = 0;

        var chat = await MessageIO.ReadAsync(stream, isAuthenticated: true);
        Assert.NotNull(chat);
        Assert.Equal(MessageType.Chat, chat.Type);
        Assert.Equal(text, chat.GetText());

        var killResult = await MessageIO.ReadAsync(stream, isAuthenticated: true);
        Assert.NotNull(killResult);
        Assert.Equal(MessageType.KillResult, killResult.Type);
        string[] parts = killResult.SplitText(2);
        Assert.Equal(2, parts.Length);
        Assert.Equal("ERR", parts[0]);
        Assert.Equal(text, parts[1]);
    }

    [Fact]
    public async Task WriteAndRead_OneMegabyteBinaryPayload_MatchesByteForByte()
    {
        byte[] data = new byte[1024 * 1024];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 31 + 7);
        }

        using var stream = new MemoryStream();
        await MessageIO.WriteAsync(stream, new ProtocolMessage(MessageType.Frame, data));
        stream.Position = 0;

        var received = await MessageIO.ReadAsync(stream, isAuthenticated: true);

        Assert.NotNull(received);
        Assert.Equal(MessageType.Frame, received.Type);
        Assert.Equal(data, received.Payload);
    }

    [Fact]
    public async Task TcpLocalhost_1000SequentialMessages_AllReceivedInOrder()
    {
        const int messageCount = 1000;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var server = await acceptTask;

        using var clientIo = new MessageIO(client.GetStream());
        using var serverIo = new MessageIO(server.GetStream());

        Task sendTask = Task.Run(async () =>
        {
            for (int i = 0; i < messageCount; i++)
            {
                await clientIo.WriteAsync(ProtocolMessage.FromText(MessageType.Ping, $"msg-{i}"));
            }
            client.Client.Shutdown(SocketShutdown.Send);
        });

        int receivedCount = 0;
        while (true)
        {
            var msg = await serverIo.ReadAsync(isAuthenticated: true);
            if (msg is null)
            {
                break;
            }

            Assert.Equal(MessageType.Ping, msg.Type);
            Assert.Equal($"msg-{receivedCount}", msg.GetText());
            receivedCount++;
        }

        await sendTask;
        Assert.Equal(messageCount, receivedCount);
    }

    [Fact]
    public async Task ReadAsync_AntiOom2GbLength_ThrowsProtocolExceptionWithoutAllocating()
    {
        using var stream = CreateRawHeaderStream(int.MaxValue, (int)MessageType.Frame);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: true));

        Assert.Equal(ProtocolErrorCode.PayloadTooLarge, ex.ErrorCode);
    }

    [Fact]
    public async Task ReadAsync_UnknownMessageType999_ThrowsProtocolException()
    {
        using var stream = CreateRawHeaderStream(16, 999);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: true));

        Assert.Equal(ProtocolErrorCode.UnknownMessageType, ex.ErrorCode);
    }

    [Fact]
    public async Task ReadAsync_NegativeLength_ThrowsProtocolException()
    {
        using var stream = CreateRawHeaderStream(-1, (int)MessageType.Ping);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: true));

        Assert.Equal(ProtocolErrorCode.NegativePayloadLength, ex.ErrorCode);
    }

    [Fact]
    public async Task ReadAsync_2KbPayloadBeforeAuth_ThrowsProtocolException()
    {
        using var stream = CreateRawHeaderStream(2048, (int)MessageType.Chat);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: false));

        Assert.Equal(ProtocolErrorCode.PayloadTooLarge, ex.ErrorCode);
    }

    [Theory]
    [InlineData(MessageType.Chat, ProtocolLimits.Limit16KB + 1)]
    [InlineData(MessageType.FileChunk, ProtocolLimits.Limit8KB + 1)]
    [InlineData(MessageType.Clipboard, ProtocolLimits.Limit1MB + 1)]
    [InlineData(MessageType.TypeText, ProtocolLimits.Limit64KB + 1)]
    [InlineData(MessageType.FileOffer, ProtocolLimits.Limit4KB + 1)]
    [InlineData(MessageType.Ping, ProtocolLimits.Limit1KB + 1)]
    public async Task ReadAsync_ExceedsPerMessageTypeLimit_ThrowsProtocolException(MessageType type, int oversizedLength)
    {
        using var stream = CreateRawHeaderStream(oversizedLength, (int)type);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: true));

        Assert.Equal(ProtocolErrorCode.PayloadTooLarge, ex.ErrorCode);
    }

    [Fact]
    public async Task ReadAsync_TruncatedPayload_ThrowsUnexpectedEndOfStream()
    {
        byte[] raw = new byte[ProtocolLimits.HeaderSize + 4];
        BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(0, 4), 10);
        BinaryPrimitives.WriteInt32BigEndian(raw.AsSpan(4, 4), (int)MessageType.Ping);

        using var stream = new MemoryStream(raw);

        var ex = await Assert.ThrowsAsync<ProtocolException>(
            () => MessageIO.ReadAsync(stream, isAuthenticated: true));

        Assert.Equal(ProtocolErrorCode.UnexpectedEndOfStream, ex.ErrorCode);
    }

    [Fact]
    public async Task ConcurrentWrites_ViaMessageIO_DoNotInterleaveBytes()
    {
        const int workerCount = 8;
        const int messagesPerWorker = 50;
        const int totalMessages = workerCount * messagesPerWorker;

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var server = await acceptTask;

        using var clientIo = new MessageIO(client.GetStream());
        using var serverIo = new MessageIO(server.GetStream());

        var received = new HashSet<string>();
        Task readTask = Task.Run(async () =>
        {
            for (int i = 0; i < totalMessages; i++)
            {
                var msg = await serverIo.ReadAsync(isAuthenticated: true);
                Assert.NotNull(msg);
                Assert.Equal(MessageType.Chat, msg.Type);
                string text = msg.GetText();
                // Mỗi payload phải nguyên vẹn theo đúng định dạng "W<id>-<seq>-<padding>"
                Assert.StartsWith("W", text);
                Assert.True(received.Add(text), $"Trùng hoặc hỏng gói: {text}");
            }
        });

        string padding = new('A', 256);
        Task[] writers = Enumerable.Range(0, workerCount)
            .Select(workerId => Task.Run(async () =>
            {
                for (int seq = 0; seq < messagesPerWorker; seq++)
                {
                    var payload = $"W{workerId}-{seq}-{padding}";
                    await clientIo.WriteAsync(ProtocolMessage.FromText(MessageType.Chat, payload));
                }
            }))
            .ToArray();

        await Task.WhenAll(writers);
        await readTask;

        Assert.Equal(totalMessages, received.Count);
    }

    private static MemoryStream CreateRawHeaderStream(int payloadLength, int typeCode)
    {
        byte[] header = new byte[ProtocolLimits.HeaderSize];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), payloadLength);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), typeCode);
        return new MemoryStream(header);
    }
}
