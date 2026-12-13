using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Controller.Files;

public sealed class FileTransferClient
{
    public const int DefaultPort = 5002;
    public const int ChunkSize = ProtocolLimits.Limit8KB;
    public const long MaxFileSizeBytes = 500L * 1024 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly ITransportFactory _transportFactory;
    private readonly int _port;

    public FileTransferClient(ITransportFactory transportFactory, int port = DefaultPort)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        _port = port;
    }

    public async Task<FileTransferResult> SendFileAsync(
        string host,
        string sessionToken,
        string filePath,
        IProgress<FileTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        var fileInfo = new FileInfo(fullPath);
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("Không tìm thấy tệp cần gửi.", fullPath);
        }

        long length = fileInfo.Length;
        if (length > MaxFileSizeBytes)
        {
            throw new InvalidDataException("Dung lượng tệp vượt giới hạn 500 MB.");
        }

        string fileName = Path.GetFileName(fullPath);
        var input = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: ChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (input.ConfigureAwait(false))
        {
            byte[] hashBytes = await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
            string hash = Convert.ToHexString(hashBytes);
            input.Position = 0;

            Stream stream;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(ConnectTimeout);
                try
                {
                    stream = await _transportFactory
                        .ConnectAsync(host, _port, noDelay: true, timeout.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Không mở được kênh truyền tệp {host}:{_port} trong 5 giây.", ex);
                }
                catch (Exception ex) when (ex is SocketException or IOException)
                {
                    throw new InvalidOperationException(
                        $"Không mở được kênh truyền tệp {host}:{_port}. Kiểm tra tường lửa cổng 5002.", ex);
                }
            }

            await using (stream.ConfigureAwait(false))
            using (var messageIO = new MessageIO(stream, leaveOpen: true))
            {
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.ChannelAuth, sessionToken), cancellationToken)
                    .ConfigureAwait(false);
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(
                        MessageType.FileOffer,
                        $"{fileName}|{length.ToString(CultureInfo.InvariantCulture)}|{hash}"),
                    cancellationToken).ConfigureAwait(false);

                ProtocolMessage? reply = await messageIO
                    .ReadAsync(isAuthenticated: true, cancellationToken)
                    .ConfigureAwait(false);
                if (reply?.Type == MessageType.FileReject)
                {
                    throw new FileTransferRejectedException(reply.GetText());
                }

                if (reply?.Type != MessageType.FileAccept)
                {
                    throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Host không chấp nhận gói FILE_OFFER.");
                }

                progress?.Report(new FileTransferProgress(0, length));
                byte[] buffer = new byte[ChunkSize];
                long sent = 0;
                while (sent < length)
                {
                    int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - sent)),
                        cancellationToken).ConfigureAwait(false);
                    if (count == 0)
                    {
                        throw new EndOfStreamException("Tệp nguồn đã thay đổi hoặc bị rút ngắn trong khi gửi.");
                    }

                    await messageIO.WriteAsync(
                        new ProtocolMessage(MessageType.FileChunk, buffer.AsMemory(0, count).ToArray()), cancellationToken)
                        .ConfigureAwait(false);
                    sent += count;
                    progress?.Report(new FileTransferProgress(sent, length));
                }

                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileDone, "OK"), cancellationToken)
                    .ConfigureAwait(false);
                ProtocolMessage? verified = await messageIO
                    .ReadAsync(isAuthenticated: true, cancellationToken)
                    .ConfigureAwait(false);
                if (verified?.Type != MessageType.FileVerified)
                {
                    throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Host không gửi FILE_VERIFIED.");
                }

                string[] result = verified.GetText().Split('|', 2);
                if (result.Length != 2 || result[0] != "OK" ||
                    !string.Equals(result[1], hash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(result.Length == 2 ? result[1] : "Host không xác minh được tệp.");
                }

                progress?.Report(new FileTransferProgress(length, length));
                return new FileTransferResult(fileName, length, hash);
            }
        }
    }
}

public sealed class FileTransferRejectedException : InvalidOperationException
{
    public FileTransferRejectedException(string reason)
        : base(string.IsNullOrWhiteSpace(reason) ? "Host đã từ chối nhận tệp." : reason)
    {
    }
}
