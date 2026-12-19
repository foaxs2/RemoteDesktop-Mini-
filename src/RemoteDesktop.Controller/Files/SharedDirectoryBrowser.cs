using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Controller.Files;

public sealed class SharedDirectoryBrowser
{
    public const int DefaultPort = FileTransferClient.DefaultPort;
    public const int ChunkSize = ProtocolLimits.Limit8KB;
    public const long MaxFileSizeBytes = FileTransferClient.MaxFileSizeBytes;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly ITransportFactory _transportFactory;
    private readonly int _port;

    public SharedDirectoryBrowser(ITransportFactory transportFactory, int port = DefaultPort)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        _port = port;
    }

    public async Task<IReadOnlyList<SharedDirectoryEntry>> ListDirectoryAsync(
        string host,
        string sessionToken,
        string relativePath = "",
        CancellationToken cancellationToken = default)
    {
        ValidateConnectionArguments(host, sessionToken);
        ArgumentNullException.ThrowIfNull(relativePath);

        await using Stream stream = await ConnectAsync(host, cancellationToken).ConfigureAwait(false);
        using var messageIO = new MessageIO(stream, leaveOpen: true);
        await AuthenticateAsync(messageIO, sessionToken, cancellationToken).ConfigureAwait(false);
        await messageIO.WriteAsync(
            ProtocolMessage.FromText(MessageType.ListDir, relativePath),
            cancellationToken).ConfigureAwait(false);

        ProtocolMessage? response = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
        if (response?.Type == MessageType.FileReject)
        {
            throw new FileTransferRejectedException(response.GetText());
        }

        if (response?.Type != MessageType.ListDirResult)
        {
            throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Host không trả LIST_DIR_RESULT.");
        }

        return ParseDirectoryListing(response.GetText());
    }

    public async Task<FileTransferResult> DownloadFileAsync(
        string host,
        string sessionToken,
        string relativePath,
        string destinationPath,
        IProgress<FileTransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateConnectionArguments(host, sessionToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string fullDestinationPath = Path.GetFullPath(destinationPath);
        string destinationDirectory = Path.GetDirectoryName(fullDestinationPath)
            ?? throw new ArgumentException("Không xác định được thư mục lưu tệp.", nameof(destinationPath));
        if (!Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException("Thư mục lưu tệp đã chọn không tồn tại.");
        }

        string temporaryPath = Path.Combine(
            destinationDirectory,
            $".rdm-download-{Guid.NewGuid():N}.part");
        bool committed = false;
        try
        {
            await using Stream stream = await ConnectAsync(host, cancellationToken).ConfigureAwait(false);
            using var messageIO = new MessageIO(stream, leaveOpen: true);
            try
            {
                await AuthenticateAsync(messageIO, sessionToken, cancellationToken).ConfigureAwait(false);
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileGet, relativePath),
                    cancellationToken).ConfigureAwait(false);

                ProtocolMessage? offerMessage = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
                if (offerMessage?.Type == MessageType.FileReject)
                {
                    throw new FileTransferRejectedException(offerMessage.GetText());
                }

                if (offerMessage?.Type != MessageType.FileOffer ||
                    !TryParseOffer(offerMessage.GetText(), out string fileName, out long length, out string expectedHash))
                {
                    throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Host không gửi FILE_OFFER hợp lệ.");
                }

                if (!string.Equals(Path.GetFileName(fullDestinationPath), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Tên tệp đích không khớp với tên tệp trong thư mục chia sẻ.");
                }

                await using var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: ChunkSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileAccept, "OK"),
                    cancellationToken).ConfigureAwait(false);

                progress?.Report(new FileTransferProgress(0, length));
                long received = 0;
                while (true)
                {
                    ProtocolMessage? message = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
                    if (message is null)
                    {
                        throw new EndOfStreamException("Host đã ngắt kết nối trước khi hoàn tất tải tệp.");
                    }

                    if (message.Type == MessageType.FileDone)
                    {
                        if (received != length)
                        {
                            throw new InvalidDataException("Kích thước tệp tải được không khớp FILE_OFFER.");
                        }

                        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                        output.Position = 0;
                        string actualHash = Convert.ToHexString(
                            await SHA256.HashDataAsync(output, cancellationToken).ConfigureAwait(false));
                        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            await messageIO.WriteAsync(
                                ProtocolMessage.FromText(MessageType.FileVerified, "ERR|SHA-256 không khớp."),
                                cancellationToken).ConfigureAwait(false);
                            throw new InvalidDataException("SHA-256 của tệp tải về không khớp.");
                        }

                        await messageIO.WriteAsync(
                            ProtocolMessage.FromText(MessageType.FileVerified, $"OK|{actualHash}"),
                            cancellationToken).ConfigureAwait(false);
                        ProtocolMessage? verified = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
                        if (verified?.Type != MessageType.FileVerified ||
                            !string.Equals(verified.GetText(), $"OK|{expectedHash}", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                verified?.GetText() is { } reason && reason.StartsWith("ERR|", StringComparison.Ordinal)
                                    ? reason[4..]
                                    : "Host không xác nhận tệp đã tải.");
                        }

                        await output.DisposeAsync().ConfigureAwait(false);
                        File.Move(temporaryPath, fullDestinationPath, overwrite: true);
                        committed = true;
                        progress?.Report(new FileTransferProgress(length, length));
                        return new FileTransferResult(fileName, length, actualHash);
                    }

                    if (message.Type == MessageType.FileCancel)
                    {
                        throw new IOException("Host đã hủy tải tệp.");
                    }

                    if (message.Type != MessageType.FileChunk ||
                        message.Payload.Length is 0 or > ChunkSize ||
                        message.Payload.LongLength > length - received)
                    {
                        throw new InvalidDataException("Khối dữ liệu tải về không hợp lệ.");
                    }

                    await output.WriteAsync(message.Payload, cancellationToken).ConfigureAwait(false);
                    received += message.Payload.Length;
                    progress?.Report(new FileTransferProgress(received, length));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await messageIO.WriteAsync(
                    ProtocolMessage.Empty(MessageType.FileCancel),
                    CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            if (!committed)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new IOException($"Không xóa được tệp tải dở '{temporaryPath}'.", ex);
                }
            }
        }
    }

    private async Task<Stream> ConnectAsync(string host, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            return await _transportFactory
                .ConnectAsync(host, _port, noDelay: true, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Không mở được kênh chia sẻ tệp {host}:{_port} trong 5 giây.", ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            throw new InvalidOperationException(
                $"Không mở được kênh chia sẻ tệp {host}:{_port}. Kiểm tra tường lửa cổng 5002.", ex);
        }
    }

    private static async Task AuthenticateAsync(
        MessageIO messageIO,
        string sessionToken,
        CancellationToken cancellationToken)
    {
        await messageIO.WriteAsync(
            ProtocolMessage.FromText(MessageType.ChannelAuth, sessionToken),
            cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<SharedDirectoryEntry> ParseDirectoryListing(string payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return Array.Empty<SharedDirectoryEntry>();
        }

        var entries = new List<SharedDirectoryEntry>();
        foreach (string row in payload.Split('\n'))
        {
            string[] fields = row.Split('\t');
            if (fields.Length != 4 ||
                string.IsNullOrWhiteSpace(fields[0]) ||
                fields[0] is "." or ".." ||
                fields[0].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long length) ||
                length < 0 ||
                !long.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long modified) ||
                fields[3] is not ("D" or "F"))
            {
                throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Danh sách thư mục chia sẻ không hợp lệ.");
            }

            entries.Add(new SharedDirectoryEntry(
                fields[0],
                length,
                DateTimeOffset.FromUnixTimeMilliseconds(modified).UtcDateTime,
                fields[3] == "D"));
        }

        return entries;
    }

    private static bool TryParseOffer(string payload, out string fileName, out long length, out string sha256)
    {
        fileName = string.Empty;
        length = 0;
        sha256 = string.Empty;
        string[] fields = payload.Split('|', 3);
        if (fields.Length != 3 ||
            string.IsNullOrWhiteSpace(fields[0]) ||
            Path.GetFileName(fields[0]) != fields[0] ||
            fields[0].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
            length < 0 ||
            length > MaxFileSizeBytes ||
            fields[2].Length != 64 ||
            fields[2].Any(static character => !Uri.IsHexDigit(character)))
        {
            return false;
        }

        fileName = fields[0];
        sha256 = fields[2].ToUpperInvariant();
        return true;
    }

    private static void ValidateConnectionArguments(string host, string sessionToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionToken);
    }
}
