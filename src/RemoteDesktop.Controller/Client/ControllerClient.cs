using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Controller.Client;

public enum ControllerConnectionStatus
{
    Disconnected,
    Connecting,
    AwaitingAuthentication,
    Authenticating,
    WaitingForPermission,
    Connected
}

public sealed class ConnectionStatusChangedEventArgs(
    ControllerConnectionStatus status,
    string? errorMessage = null) : EventArgs
{
    public ControllerConnectionStatus Status { get; } = status;

    public string? ErrorMessage { get; } = errorMessage;
}

public sealed class ControllerClient : IAsyncDisposable
{
    public const int DefaultPort = 5000;
    public const string DefaultControllerDisconnectReason = "Controller đã ngắt kết nối";
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DisconnectSendTimeout = TimeSpan.FromSeconds(2);

    private readonly ITransportFactory _transportFactory;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private MessageIO? _messageIO;
    private CancellationTokenSource? _connectionLifetime;
    private Task? _receiveTask;
    private Task? _heartbeatTask;
    private TaskCompletionSource<string>? _authenticationCompletion;
    private TaskCompletionSource<ProtocolMessage>? _pendingRequest;
    private int _pendingResponseType = -1;
    private long _lastPongTimestamp;
    private int _status;
    private int _disconnecting;
    private int _disposed;

    public ControllerClient(ITransportFactory transportFactory)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
    }

    public event EventHandler<ConnectionStatusChangedEventArgs>? StatusChanged;

    public event Action<long>? PingUpdated;

    public event Action<ProtocolMessage>? MessageReceived;

    public event Action<string>? ConnectionError;

    public ControllerConnectionStatus Status => (ControllerConnectionStatus)Volatile.Read(ref _status);

    public long? LastPingMilliseconds { get; private set; }

    public string? SessionToken { get; private set; }

    public async Task ConnectAsync(string address, CancellationToken cancellationToken = default)
    {
        IPEndPoint endpoint = ParseEndpoint(address);
        await ConnectAsync(endpoint.Address.ToString(), endpoint.Port, cancellationToken).ConfigureAwait(false);
    }

    public async Task ConnectAsync(
        string host,
        int port,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        if (!IPAddress.TryParse(host, out IPAddress? address) ||
            address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Vui lòng nhập địa chỉ IPv4 hợp lệ của Host.", nameof(host));
        }

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Status != ControllerConnectionStatus.Disconnected)
            {
                throw new InvalidOperationException("Controller đang kết nối hoặc đã kết nối tới Host.");
            }

            SetStatus(ControllerConnectionStatus.Connecting);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);

            Stream stream;
            try
            {
                stream = await _transportFactory
                    .ConnectAsync(host, port, noDelay: true, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                string message = $"Không thể kết nối tới {address}:{port} trong 5 giây.";
                SetStatus(ControllerConnectionStatus.Disconnected, message);
                ConnectionError?.Invoke(message);
                throw new TimeoutException(message, ex);
            }
            catch (SocketException ex)
            {
                string message = $"Không kết nối được tới {address}:{port}. Kiểm tra IP Host, cổng 5000 và kết nối mạng.";
                SetStatus(ControllerConnectionStatus.Disconnected, message);
                ConnectionError?.Invoke(message);
                throw new InvalidOperationException(message, ex);
            }
            catch (IOException ex)
            {
                string message = $"Không kết nối được tới {address}:{port}. Kiểm tra IP Host, cổng 5000 và kết nối mạng.";
                SetStatus(ControllerConnectionStatus.Disconnected, message);
                ConnectionError?.Invoke(message);
                throw new InvalidOperationException(message, ex);
            }
            catch (OperationCanceledException)
            {
                SetStatus(ControllerConnectionStatus.Disconnected);
                throw;
            }

            _messageIO = new MessageIO(stream, leaveOpen: false);
            _connectionLifetime = new CancellationTokenSource();
            SessionToken = null;
            SetStatus(ControllerConnectionStatus.AwaitingAuthentication);

            CancellationToken lifetimeToken = _connectionLifetime.Token;
            _receiveTask = ReceiveMessagesAsync(lifetimeToken);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task<string> AuthenticateAsync(
        string password,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length != PasswordHelper.PasswordLength)
        {
            throw new ArgumentException("Mật khẩu phải có đúng 6 ký tự.", nameof(password));
        }

        if (Status != ControllerConnectionStatus.AwaitingAuthentication || _messageIO is null)
        {
            throw new InvalidOperationException("Controller chưa sẵn sàng xác thực với Host.");
        }

        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _authenticationCompletion = completion;
        SetStatus(ControllerConnectionStatus.Authenticating);

        try
        {
            await _messageIO
                .WriteAsync(ProtocolMessage.FromText(MessageType.Auth, password), cancellationToken)
                .ConfigureAwait(false);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            HandleConnectionLost("Đã hủy quá trình xác thực.");
            throw;
        }
        catch (IOException)
        {
            HandleConnectionLost("Mất kết nối với Host trong khi xác thực.");
            throw;
        }
    }

    public Task SendAsync(ProtocolMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Status != ControllerConnectionStatus.Connected || _messageIO is null)
        {
            throw new InvalidOperationException("Controller chưa kết nối tới Host.");
        }

        return _messageIO.WriteAsync(message, cancellationToken);
    }

    /// <summary>
    /// US15: chủ động ngắt kết nối — gửi <c>DISCONNECT|&lt;lý do&gt;</c> qua kênh 5000 trước khi đóng luồng.
    /// </summary>
    public async Task DisconnectAsync(
        string reason = DefaultControllerDisconnectReason,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _disconnecting, 1) != 0)
        {
            return;
        }

        string normalizedReason = string.IsNullOrWhiteSpace(reason) ? DefaultControllerDisconnectReason : reason;
        MessageIO? messageIO = _messageIO;
        bool sentDisconnect = false;
        if (Status == ControllerConnectionStatus.Connected && messageIO is not null)
        {
            try
            {
                using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                sendTimeout.CancelAfter(DisconnectSendTimeout);
                await messageIO
                    .WriteAsync(ProtocolMessage.FromText(MessageType.Disconnect, normalizedReason), sendTimeout.Token)
                    .ConfigureAwait(false);
                sentDisconnect = true;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or ProtocolException)
            {
                // Best-effort trước khi đóng kênh.
            }
        }

        if (sentDisconnect && _receiveTask is not null)
        {
            // Chờ ngắn để Host đọc gói DISCONNECT và đóng trước (tránh gửi TCP RST làm mất gói trên Windows).
            try
            {
                await _receiveTask.WaitAsync(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        _connectionLifetime?.Cancel();
        Volatile.Read(ref _pendingRequest)?.TrySetException(new IOException(normalizedReason));
        _authenticationCompletion?.TrySetException(new IOException(normalizedReason));

        if (_heartbeatTask is not null)
        {
            await _heartbeatTask.ConfigureAwait(false);
        }

        messageIO?.Dispose();
        if (_receiveTask is not null)
        {
            await _receiveTask.ConfigureAwait(false);
        }

        _messageIO = null;
        SessionToken = null;
        if (Status != ControllerConnectionStatus.Disconnected)
        {
            SetStatus(ControllerConnectionStatus.Disconnected, normalizedReason);
        }
    }

    public async Task<ProtocolMessage> RequestAsync(
        ProtocolMessage request,
        MessageType responseType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Status != ControllerConnectionStatus.Connected || _messageIO is null)
        {
            throw new InvalidOperationException("Controller chưa kết nối tới Host.");
        }

        await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (Status != ControllerConnectionStatus.Connected || _messageIO is null)
            {
                throw new InvalidOperationException("Controller chưa kết nối tới Host.");
            }

            var completion = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingResponseType, (int)responseType);
            Volatile.Write(ref _pendingRequest, completion);
            bool requestSent = false;
            try
            {
                await _messageIO.WriteAsync(request, cancellationToken).ConfigureAwait(false);
                requestSent = true;
                ProtocolMessage response = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return response;
            }
            catch (OperationCanceledException) when (requestSent && cancellationToken.IsCancellationRequested)
            {
                HandleConnectionLost("Đã hủy yêu cầu đang chờ phản hồi từ Host.");
                throw;
            }
            finally
            {
                if (ReferenceEquals(Volatile.Read(ref _pendingRequest), completion))
                {
                    Volatile.Write(ref _pendingRequest, null);
                    Volatile.Write(ref _pendingResponseType, -1);
                }
            }
        }
        finally
        {
            _requestLock.Release();
        }
    }

    private static IPEndPoint ParseEndpoint(string address)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);

        if (IPEndPoint.TryParse(address, out IPEndPoint? endpoint) &&
            endpoint.Address.AddressFamily == AddressFamily.InterNetwork &&
            endpoint.Port is >= 1 and <= 65535)
        {
            return endpoint;
        }

        if (IPAddress.TryParse(address, out IPAddress? ipAddress) &&
            ipAddress.AddressFamily == AddressFamily.InterNetwork)
        {
            return new IPEndPoint(ipAddress, DefaultPort);
        }

        throw new ArgumentException(
            "Địa chỉ Host không hợp lệ. Nhập IPv4, ví dụ 192.168.1.10:5000.",
            nameof(address));
    }

    private async Task ReceiveMessagesAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ProtocolMessage? message = await _messageIO!
                    .ReadAsync(
                        isAuthenticated: Status == ControllerConnectionStatus.Connected,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (message is null)
                {
                    if (Volatile.Read(ref _disconnecting) == 0)
                    {
                        HandleConnectionLost("Host đã ngắt kết nối.");
                    }

                    return;
                }

                if (message.Type == MessageType.AuthPending)
                {
                    if (Status != ControllerConnectionStatus.Authenticating)
                    {
                        HandleConnectionLost("Host gửi AUTH_PENDING ngoài luồng xác thực.");
                        return;
                    }

                    SetStatus(ControllerConnectionStatus.WaitingForPermission);
                }
                else if (message.Type == MessageType.AuthOk)
                {
                    CompleteAuthentication(message);
                }
                else if (message.Type == MessageType.AuthFail)
                {
                    RejectAuthentication(message.GetText());
                    return;
                }
                else if (message.Type == MessageType.Rejected)
                {
                    RejectAuthentication("Chủ máy đã từ chối yêu cầu kết nối.");
                    return;
                }
                else if (message.Type == MessageType.AuthLocked)
                {
                    string raw = message.GetText().Trim();
                    string text = int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0
                        ? $"IP bị tạm khóa do nhập sai mật khẩu quá 5 lần. Vui lòng thử lại sau {seconds} giây."
                        : string.IsNullOrEmpty(raw)
                            ? "IP bị tạm khóa do nhập sai mật khẩu quá nhiều lần."
                            : $"IP bị tạm khóa: {raw}";
                    RejectAuthentication(text);
                    return;
                }
                else if (message.Type == MessageType.Busy)
                {
                    RejectAuthentication("Host đang có phiên khác hoạt động");
                    return;
                }
                else if (Status != ControllerConnectionStatus.Connected)
                {
                    HandleConnectionLost("Host gửi lệnh trước khi xác thực hoàn tất.");
                    return;
                }
                else if (message.Type == MessageType.Disconnect)
                {
                    string reason = message.GetText().Trim();
                    HandleConnectionLost(string.IsNullOrEmpty(reason) ? "Host đã ngắt kết nối." : reason);
                    return;
                }
                else if (message.Type == MessageType.Pong)
                {
                    ProcessPong(message);
                }
                else if ((int)message.Type == Volatile.Read(ref _pendingResponseType) ||
                         message.Type == MessageType.Error)
                {
                    Volatile.Read(ref _pendingRequest)?.TrySetResult(message);
                }
                else
                {
                    MessageReceived?.Invoke(message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
            if (!cancellationToken.IsCancellationRequested && Volatile.Read(ref _disconnecting) == 0)
            {
                HandleConnectionLost("Mất kết nối với Host.");
            }
        }
        catch (ProtocolException)
        {
            HandleConnectionLost("Host gửi dữ liệu không hợp lệ.");
        }
        catch (SocketException)
        {
            if (!cancellationToken.IsCancellationRequested && Volatile.Read(ref _disconnecting) == 0)
            {
                HandleConnectionLost("Mất kết nối với Host.");
            }
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void CompleteAuthentication(ProtocolMessage message)
    {
        if (Status is not (ControllerConnectionStatus.Authenticating or ControllerConnectionStatus.WaitingForPermission))
        {
            HandleConnectionLost("Host gửi AUTH_OK ngoài luồng xác thực.");
            return;
        }

        byte[] tokenBytes;
        try
        {
            tokenBytes = Convert.FromBase64String(message.GetText());
        }
        catch (FormatException)
        {
            HandleConnectionLost("Host gửi session token không hợp lệ.");
            return;
        }

        try
        {
            if (tokenBytes.Length != PasswordHelper.SessionTokenLength)
            {
                HandleConnectionLost("Host gửi session token không hợp lệ.");
                return;
            }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(tokenBytes);
        }

        SessionToken = message.GetText();
        Interlocked.Exchange(ref _lastPongTimestamp, Stopwatch.GetTimestamp());
        SetStatus(ControllerConnectionStatus.Connected);
        _heartbeatTask = SendHeartbeatsAsync(_connectionLifetime!.Token);
        _authenticationCompletion?.TrySetResult(SessionToken);
    }

    private void RejectAuthentication(string reason)
    {
        var exception = new InvalidOperationException(reason);
        _authenticationCompletion?.TrySetException(exception);
        HandleConnectionLost(reason);
    }

    private async Task SendHeartbeatsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await _messageIO!
                    .WriteAsync(
                        ProtocolMessage.FromText(
                            MessageType.Ping,
                            timestamp.ToString(CultureInfo.InvariantCulture)),
                        cancellationToken)
                    .ConfigureAwait(false);

                await Task.Delay(HeartbeatInterval, cancellationToken).ConfigureAwait(false);

                long lastPongTimestamp = Interlocked.Read(ref _lastPongTimestamp);
                if (Stopwatch.GetElapsedTime(lastPongTimestamp) > HeartbeatTimeout)
                {
                    HandleConnectionLost("Không nhận được phản hồi từ Host trong 10 giây.");
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                HandleConnectionLost("Mất kết nối với Host.");
            }
        }
    }

    private void ProcessPong(ProtocolMessage message)
    {
        if (!long.TryParse(message.GetText(), NumberStyles.None, CultureInfo.InvariantCulture, out long sentAt))
        {
            HandleConnectionLost("Host gửi phản hồi PONG không hợp lệ.");
            return;
        }

        long ping = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - sentAt);
        Interlocked.Exchange(ref _lastPongTimestamp, Stopwatch.GetTimestamp());
        LastPingMilliseconds = ping;
        PingUpdated?.Invoke(ping);
    }

    private void HandleConnectionLost(string message)
    {
        if (Status == ControllerConnectionStatus.Disconnected)
        {
            return;
        }

        _connectionLifetime?.Cancel();
        Volatile.Read(ref _pendingRequest)?.TrySetException(new IOException("Mất kết nối với Host."));
        _authenticationCompletion?.TrySetException(new IOException(message));
        SetStatus(ControllerConnectionStatus.Disconnected, message);
        ConnectionError?.Invoke(message);
    }

    private void SetStatus(ControllerConnectionStatus status, string? errorMessage = null)
    {
        Interlocked.Exchange(ref _status, (int)status);
        StatusChanged?.Invoke(this, new ConnectionStatusChangedEventArgs(status, errorMessage));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _connectionLifetime?.Cancel();
        Volatile.Read(ref _pendingRequest)?.TrySetException(new ObjectDisposedException(nameof(ControllerClient)));
        if (_heartbeatTask is not null)
        {
            await _heartbeatTask.ConfigureAwait(false);
        }

        _messageIO?.Dispose();
        if (_receiveTask is not null)
        {
            await _receiveTask.ConfigureAwait(false);
        }

        _connectionLifetime?.Dispose();
        _connectLock.Dispose();

        if (Status != ControllerConnectionStatus.Disconnected)
        {
            SetStatus(ControllerConnectionStatus.Disconnected);
        }
    }
}
