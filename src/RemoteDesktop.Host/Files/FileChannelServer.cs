using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Host.Files;

public sealed class FileChannelServer : IAsyncDisposable
{
    public const int DefaultPort = 5002;
    public const int ChunkSize = ProtocolLimits.Limit8KB;
    public const long MaxFileSizeBytes = 500L * 1024 * 1024;
    public static readonly TimeSpan ChannelAuthTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly ITransportFactory _transportFactory;
    private readonly ReceivedFileStore _fileStore;
    private readonly Func<IPEndPoint, FileTransferOffer, CancellationToken, Task<bool>> _requestPermission;
    private readonly Func<IPEndPoint, FileTransferOffer, CancellationToken, Task<bool>>? _requestDownloadPermission;
    private readonly Func<string> _sharedRootProvider;
    private readonly ConcurrentDictionary<int, Task> _connections = new();
    private readonly object _tokenLock = new();
    private byte[]? _sessionToken;
    private CancellationTokenSource? _sessionLifetime;
    private CancellationTokenSource? _shutdown;
    private Task? _acceptLoop;
    private int _connectionId;
    private bool _started;

    public FileChannelServer(
        ITransportFactory transportFactory,
        Func<IPEndPoint, FileTransferOffer, CancellationToken, Task<bool>> requestPermission,
        ReceivedFileStore? fileStore = null,
        IPAddress? address = null,
        int port = DefaultPort,
        Func<string>? sharedRootProvider = null,
        Func<IPEndPoint, FileTransferOffer, CancellationToken, Task<bool>>? requestDownloadPermission = null)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _requestPermission = requestPermission ?? throw new ArgumentNullException(nameof(requestPermission));
        _fileStore = fileStore ?? new ReceivedFileStore();
        _sharedRootProvider = sharedRootProvider ?? (() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "RemoteDesktopMini",
            "Shared"));
        _requestDownloadPermission = requestDownloadPermission;
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        address ??= IPAddress.Any;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host chỉ hỗ trợ địa chỉ IPv4.", nameof(address));
        }

        _listener = new TcpListener(address, port);
    }

    public event Action<string>? LogMessage;

    public IPEndPoint LocalEndpoint =>
        _listener.LocalEndpoint as IPEndPoint
        ?? throw new InvalidOperationException("Kênh truyền tệp chưa mở cổng lắng nghe.");

    public void SetSessionToken(string? sessionToken)
    {
        lock (_tokenLock)
        {
            _sessionLifetime?.Cancel();
            _sessionLifetime?.Dispose();
            _sessionLifetime = null;
            if (_sessionToken is not null)
            {
                CryptographicOperations.ZeroMemory(_sessionToken);
            }

            _sessionToken = string.IsNullOrEmpty(sessionToken)
                ? null
                : Encoding.UTF8.GetBytes(sessionToken);
            if (_sessionToken is not null)
            {
                _sessionLifetime = new CancellationTokenSource();
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("FileChannelServer đã được khởi động.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        _listener.Start();
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _started = true;
        _acceptLoop = AcceptConnectionsAsync(_shutdown.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                int id = Interlocked.Increment(ref _connectionId);
                Task task = HandleConnectionAsync(client, cancellationToken);
                _connections[id] = task;
                _ = RemoveWhenCompleteAsync(id, task);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException ex)
        {
            Log($"Lỗi mở kênh truyền tệp: {ex.Message}");
        }
    }

    private async Task RemoveWhenCompleteAsync(int id, Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        finally
        {
            _connections.TryRemove(id, out _);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken shutdownToken)
    {
        using (client)
        {
            IPEndPoint remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            string? temporaryPath = null;
            MessageIO? messageIO = null;
            Stream? transportStream = null;
            CancellationToken sessionToken = default;
            bool transferAccepted = false;
            try
            {
                transportStream = await _transportFactory
                    .CreateServerStreamAsync(client, shutdownToken)
                    .ConfigureAwait(false);
                messageIO = new MessageIO(transportStream, leaveOpen: true);

                ProtocolMessage? auth;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken))
                {
                    timeout.CancelAfter(ChannelAuthTimeout);
                    try
                    {
                        auth = await messageIO.ReadAsync(isAuthenticated: false, timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!shutdownToken.IsCancellationRequested)
                    {
                        Log($"Kênh tệp {remote.Address} hết thời gian chờ CHANNEL_AUTH.");
                        return;
                    }
                }

                if (auth?.Type != MessageType.ChannelAuth ||
                    !TryAuthenticate(auth.GetText(), out sessionToken))
                {
                    Log($"Kênh tệp {remote.Address} bị từ chối: CHANNEL_AUTH không hợp lệ.");
                    return;
                }

                Log($"Kênh tệp {remote.Address} đã xác thực.");
                using var sessionLifetime = CancellationTokenSource.CreateLinkedTokenSource(
                    shutdownToken, sessionToken);
                CancellationToken transferToken = sessionLifetime.Token;
                ProtocolMessage? request = await messageIO
                    .ReadAsync(isAuthenticated: true, transferToken)
                    .ConfigureAwait(false);
                if (request?.Type == MessageType.ListDir)
                {
                    await HandleListDirectoryAsync(messageIO, request.GetText(), transferToken)
                        .ConfigureAwait(false);
                    return;
                }

                if (request?.Type == MessageType.FileGet)
                {
                    await HandleFileGetAsync(messageIO, remote, request.GetText(), transferToken)
                        .ConfigureAwait(false);
                    return;
                }

                if (request?.Type == MessageType.FileCancel)
                {
                    Log($"Controller {remote.Address} đã hủy yêu cầu truyền tệp.");
                    return;
                }

                if (request?.Type != MessageType.FileOffer)
                {
                    await messageIO.WriteAsync(
                        ProtocolMessage.FromText(MessageType.FileReject, "Gói FILE_OFFER không hợp lệ."),
                        transferToken).ConfigureAwait(false);
                    return;
                }

                if (!TryParseOffer(request.GetText(), out FileTransferOffer? offer, out string error) ||
                    offer is null)
                {
                    await messageIO.WriteAsync(
                        ProtocolMessage.FromText(MessageType.FileReject, error), transferToken).ConfigureAwait(false);
                    return;
                }

                FileTransferOffer safeOffer;
                try
                {
                    safeOffer = offer with { FileName = ReceivedFileStore.SanitizeFileName(offer.FileName) };
                }
                catch (InvalidDataException ex)
                {
                    await messageIO.WriteAsync(
                        ProtocolMessage.FromText(MessageType.FileReject, ex.Message), transferToken).ConfigureAwait(false);
                    return;
                }

                if (!await _requestPermission(remote, safeOffer, transferToken).ConfigureAwait(false))
                {
                    await messageIO.WriteAsync(
                        ProtocolMessage.FromText(MessageType.FileReject, "Chủ máy đã từ chối nhận tệp."),
                        transferToken).ConfigureAwait(false);
                    Log($"Đã từ chối nhận {safeOffer.FileName} từ {remote.Address}.");
                    return;
                }

                _fileStore.EnsureSafeDirectory();
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileAccept, "OK"), transferToken).ConfigureAwait(false);
                transferAccepted = true;
                Log($"Đã chấp thuận nhận {safeOffer.FileName} từ {remote.Address}.");

                string actualHash;
                using (FileStream output = _fileStore.CreateTemporaryFile())
                {
                    temporaryPath = output.Name;
                    actualHash = await ReceiveFileAsync(messageIO, safeOffer, output, transferToken)
                        .ConfigureAwait(false);
                }

                _fileStore.Commit(temporaryPath, safeOffer.FileName);
                temporaryPath = null;
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileVerified, $"OK|{actualHash}"), transferToken)
                    .ConfigureAwait(false);
                Log($"Đã nhận và xác minh {safeOffer.FileName} ({safeOffer.Length} byte) từ {remote.Address}.");
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested || sessionToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException ex)
            {
                Log($"Controller {remote.Address} đã hủy truyền tệp: {ex.Message}");
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException
                                       or ProtocolException or InvalidDataException or UnauthorizedAccessException
                                       or InvalidOperationException or ArgumentException)
            {
                if (messageIO is not null && transferAccepted)
                {
                    await TrySendVerificationErrorAsync(messageIO, "Lỗi khi nhận hoặc xác minh tệp.")
                        .ConfigureAwait(false);
                }
                else if (messageIO is not null)
                {
                    await TrySendOfferRejectionAsync(messageIO, "Không thể tiếp nhận tệp.")
                        .ConfigureAwait(false);
                }

                Log($"Kênh tệp {remote.Address} đã đóng: {ex.Message}");
            }
            catch (Exception ex)
            {
                Log($"Lỗi không mong đợi trên kênh tệp {remote.Address}: {ex}");
            }
            finally
            {
                if (temporaryPath is not null)
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log($"Không xóa được tệp tải lên tạm {temporaryPath}: {ex.Message}");
                    }
                }

                messageIO?.Dispose();
                if (transportStream is not null)
                {
                    try
                    {
                        await transportStream.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                        Log($"Lỗi đóng kết nối truyền tệp {remote.Address}: {ex.Message}");
                    }
                }
            }
        }
    }

    private async Task HandleListDirectoryAsync(
        MessageIO messageIO,
        string relativePath,
        CancellationToken cancellationToken)
    {
        var validator = new SafePathValidator(_sharedRootProvider());
        string directory = validator.GetExistingDirectory(relativePath);
        var rows = new List<string>();
        foreach (string entryPath in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(entryPath);
            if (string.IsNullOrWhiteSpace(name) || name.Contains('\t') || name.Contains('\n') || name.Contains('\r'))
            {
                continue;
            }

            FileAttributes attributes = File.GetAttributes(entryPath);
            bool isDirectory = (attributes & FileAttributes.Directory) != 0;
            bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
            long length = isDirectory || isReparsePoint ? 0 : new FileInfo(entryPath).Length;
            long modified = isReparsePoint
                ? 0
                : new DateTimeOffset(isDirectory
                    ? new DirectoryInfo(entryPath).LastWriteTimeUtc
                    : new FileInfo(entryPath).LastWriteTimeUtc).ToUnixTimeMilliseconds();
            rows.Add($"{name}\t{length.ToString(CultureInfo.InvariantCulture)}\t{modified.ToString(CultureInfo.InvariantCulture)}\t{(isDirectory ? "D" : "F")}");
        }

        string payload = string.Join('\n', rows);
        if (Encoding.UTF8.GetByteCount(payload) > ProtocolLimits.Limit32MB)
        {
            throw new InvalidDataException("Danh sách thư mục vượt giới hạn giao thức.");
        }

        await messageIO.WriteAsync(
            ProtocolMessage.FromText(MessageType.ListDirResult, payload),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleFileGetAsync(
        MessageIO messageIO,
        IPEndPoint remote,
        string relativePath,
        CancellationToken cancellationToken)
    {
        if (_requestDownloadPermission is null)
        {
            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.FileReject, "Host chưa cấu hình xác nhận tải tệp."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var validator = new SafePathValidator(_sharedRootProvider());
        string filePath = validator.GetExistingFile(relativePath);
        var fileInfo = new FileInfo(filePath);
        long length = fileInfo.Length;
        if (length > MaxFileSizeBytes)
        {
            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.FileReject, "Tệp vượt giới hạn 500 MB."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        string fileName = ReceivedFileStore.SanitizeFileName(fileInfo.Name);
        var permissionOffer = new FileTransferOffer(fileName, length, string.Empty);
        if (!await _requestDownloadPermission(remote, permissionOffer, cancellationToken).ConfigureAwait(false))
        {
            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.FileReject, "Chủ máy đã từ chối gửi tệp."),
                cancellationToken).ConfigureAwait(false);
            Log($"Đã từ chối gửi {fileName} cho {remote.Address}.");
            return;
        }

        filePath = validator.GetExistingFile(relativePath);
        await using var input = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: ChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != length)
        {
            throw new IOException("Tệp nguồn đã thay đổi trước khi bắt đầu tải.");
        }

        byte[] hashBytes = await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
        string hash = Convert.ToHexString(hashBytes);
        input.Position = 0;
        await messageIO.WriteAsync(
            ProtocolMessage.FromText(
                MessageType.FileOffer,
                $"{fileName}|{length.ToString(CultureInfo.InvariantCulture)}|{hash}"),
            cancellationToken).ConfigureAwait(false);

        ProtocolMessage? acceptance = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
        if (acceptance?.Type == MessageType.FileCancel)
        {
            Log($"Controller đã hủy tải {fileName} từ {remote.Address} trước khi truyền.");
            return;
        }

        if (acceptance?.Type != MessageType.FileAccept)
        {
            throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Controller không chấp nhận tệp được yêu cầu.");
        }

        using var downloadLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<ProtocolMessage?> controllerResponse = ReadDownloadResponseAsync(
            messageIO, downloadLifetime, cancellationToken);
        byte[] buffer = new byte[ChunkSize];
        long sent = 0;
        try
        {
            while (sent < length)
            {
                int count = await input.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - sent)),
                    downloadLifetime.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    throw new EndOfStreamException("Tệp nguồn bị rút ngắn trong khi tải.");
                }

                await messageIO.WriteAsync(
                    new ProtocolMessage(MessageType.FileChunk, buffer.AsMemory(0, count).ToArray()),
                    downloadLifetime.Token).ConfigureAwait(false);
                sent += count;
                if (controllerResponse.IsCompleted)
                {
                    ProtocolMessage? earlyResponse = await controllerResponse.ConfigureAwait(false);
                    if (earlyResponse?.Type == MessageType.FileCancel)
                    {
                        Log($"Controller đã hủy tải {fileName} từ {remote.Address}.");
                        return;
                    }

                    throw new ProtocolException(ProtocolErrorCode.InvalidPayloadFormat, "Phản hồi tải tệp đến quá sớm.");
                }
            }

            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.FileDone, "OK"),
                downloadLifetime.Token).ConfigureAwait(false);
            ProtocolMessage? verification = await controllerResponse.ConfigureAwait(false);
            if (verification?.Type == MessageType.FileCancel)
            {
                Log($"Controller đã hủy tải {fileName} từ {remote.Address}.");
                return;
            }

            string expectedResponse = $"OK|{hash}";
            if (verification?.Type != MessageType.FileVerified ||
                !string.Equals(verification.GetText(), expectedResponse, StringComparison.OrdinalIgnoreCase))
            {
                string error = verification?.GetText() ?? "Controller không xác minh được tệp.";
                await messageIO.WriteAsync(
                    ProtocolMessage.FromText(MessageType.FileVerified, $"ERR|{error}"),
                    cancellationToken).ConfigureAwait(false);
                throw new InvalidDataException("Controller không xác minh được SHA-256 của tệp đã tải.");
            }

            await messageIO.WriteAsync(
                ProtocolMessage.FromText(MessageType.FileVerified, expectedResponse),
                cancellationToken).ConfigureAwait(false);
            Log($"Đã gửi và xác minh {fileName} ({length} byte) tới {remote.Address}.");
        }
        catch (OperationCanceledException) when (
            controllerResponse.IsCompletedSuccessfully &&
            controllerResponse.Result?.Type == MessageType.FileCancel &&
            !cancellationToken.IsCancellationRequested)
        {
            Log($"Controller đã hủy tải {fileName} từ {remote.Address}.");
        }
    }

    private static async Task<ProtocolMessage?> ReadDownloadResponseAsync(
        MessageIO messageIO,
        CancellationTokenSource downloadLifetime,
        CancellationToken cancellationToken)
    {
        ProtocolMessage? response = await messageIO.ReadAsync(true, cancellationToken).ConfigureAwait(false);
        if (response?.Type == MessageType.FileCancel)
        {
            await downloadLifetime.CancelAsync().ConfigureAwait(false);
        }

        return response;
    }

    private async Task<string> ReceiveFileAsync(
        MessageIO messageIO,
        FileTransferOffer offer,
        FileStream output,
        CancellationToken cancellationToken)
    {
        long received = 0;
        while (true)
        {
            ProtocolMessage? message = await messageIO
                .ReadAsync(isAuthenticated: true, cancellationToken)
                .ConfigureAwait(false);
            if (message is null)
            {
                throw new EndOfStreamException("Controller đã ngắt kết nối trước khi hoàn tất tệp.");
            }

            if (message.Type == MessageType.FileDone)
            {
                if (received != offer.Length)
                {
                    throw new InvalidDataException("Kích thước tệp nhận được không khớp thông tin đã gửi.");
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Position = 0;
                byte[] actualHash = await SHA256.HashDataAsync(output, cancellationToken).ConfigureAwait(false);
                byte[] expectedHash = Convert.FromHexString(offer.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                {
                    throw new InvalidDataException("SHA-256 của tệp nhận được không khớp.");
                }

                return Convert.ToHexString(actualHash);
            }

            if (message.Type == MessageType.FileCancel)
            {
                throw new OperationCanceledException("Controller đã hủy truyền tệp.");
            }

            if (message.Type != MessageType.FileChunk ||
                message.Payload.Length is 0 or > ChunkSize ||
                message.Payload.Length > offer.Length - received)
            {
                throw new InvalidDataException("Khối dữ liệu tệp không hợp lệ.");
            }

            await output.WriteAsync(message.Payload, cancellationToken).ConfigureAwait(false);
            received += message.Payload.Length;
        }
    }

    private static bool TryParseOffer(string payload, out FileTransferOffer? offer, out string error)
    {
        offer = null;
        string[] fields = payload.Split('|', 3);
        if (fields.Length != 3 ||
            !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long length) ||
            length < 0 ||
            length > MaxFileSizeBytes ||
            fields[2].Length != 64 ||
            fields[2].Any(static c => !Uri.IsHexDigit(c)))
        {
            error = "Thông tin tệp không hợp lệ hoặc vượt giới hạn 500 MB.";
            return false;
        }

        try
        {
            _ = ReceivedFileStore.SanitizeFileName(fields[0]);
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;
            return false;
        }

        offer = new FileTransferOffer(fields[0], length, fields[2].ToUpperInvariant());
        error = string.Empty;
        return true;
    }

    private bool TryAuthenticate(string token, out CancellationToken sessionToken)
    {
        byte[] supplied = Encoding.UTF8.GetBytes(token);
        lock (_tokenLock)
        {
            bool valid = _sessionToken is not null &&
                _sessionLifetime is not null &&
                supplied.Length == _sessionToken.Length &&
                CryptographicOperations.FixedTimeEquals(supplied, _sessionToken);
            sessionToken = valid ? _sessionLifetime!.Token : default;
            CryptographicOperations.ZeroMemory(supplied);
            return valid;
        }
    }

    private async Task TrySendVerificationErrorAsync(MessageIO messageIO, string reason)
    {
        try
        {
            await messageIO.WriteAsync(ProtocolMessage.FromText(
                MessageType.FileVerified, $"ERR|{reason}")).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or ProtocolException)
        {
            Log($"Không gửi được FILE_VERIFIED|ERR: {ex.Message}");
        }
    }

    private async Task TrySendOfferRejectionAsync(MessageIO messageIO, string reason)
    {
        try
        {
            await messageIO.WriteAsync(ProtocolMessage.FromText(
                MessageType.FileReject, reason)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or ProtocolException)
        {
            Log($"Không gửi được FILE_REJECT: {ex.Message}");
        }
    }

    private void Log(string message) => LogMessage?.Invoke(message);

    public async ValueTask DisposeAsync()
    {
        SetSessionToken(null);
        if (_shutdown is not null)
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }

        _listener.Stop();
        if (_acceptLoop is not null)
        {
            await _acceptLoop.ConfigureAwait(false);
        }

        Task[] connections = _connections.Values.ToArray();
        if (connections.Length > 0)
        {
            await Task.WhenAll(connections).ConfigureAwait(false);
        }

        _shutdown?.Dispose();
        _shutdown = null;
    }
}
