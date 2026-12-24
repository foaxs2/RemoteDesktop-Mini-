using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Host.Server;

public sealed class HostServer : IAsyncDisposable
{
    public const int DefaultPort = 5000;
    public const string DefaultHostDisconnectReason = "Host đã ngắt kết nối";
    public static readonly TimeSpan DefaultPingTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DisconnectSendTimeout = TimeSpan.FromSeconds(2);

    private readonly TcpListener _listener;
    private readonly ITransportFactory _transportFactory;
    private readonly ControlSessionHandler _sessionHandler;
    private readonly TimeSpan _pingTimeout;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private readonly object _sessionLock = new();
    private ActiveSession? _activeSession;
    private int _sessionSlotOccupied;
    private CancellationTokenSource? _shutdown;
    private Task? _acceptLoop;
    private long _nextConnectionId;
    private bool _started;

    public HostServer(
        ITransportFactory transportFactory,
        ControlSessionHandler sessionHandler,
        IPAddress? address = null,
        int port = DefaultPort,
        TimeSpan? pingTimeout = null,
        TimeProvider? timeProvider = null)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _sessionHandler = sessionHandler ?? throw new ArgumentNullException(nameof(sessionHandler));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        TimeSpan effectivePingTimeout = pingTimeout ?? DefaultPingTimeout;
        if (effectivePingTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pingTimeout), effectivePingTimeout, "Timeout PING phải > 0.");
        }

        address ??= IPAddress.Any;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host chỉ hỗ trợ địa chỉ IPv4.", nameof(address));
        }

        _pingTimeout = effectivePingTimeout;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _listener = new TcpListener(address, port);
    }

    public event Action<string>? LogMessage;

    public event Action<Exception>? ConnectionError;

    /// <summary>
    /// US09: phiên vừa nhận <c>AUTH_OK</c>. Tham số: địa chỉ Controller và token phiên (Base64) —
    /// dùng để mở kênh phụ (<c>VideoStreamServer.SetSessionToken</c>, kênh file 5002...).
    /// </summary>
    public event Action<IPEndPoint, string>? SessionAuthenticated;

    /// <summary>US09: phiên đã xác thực vừa kết thúc (Controller ngắt, lỗi mạng, mất PING hoặc Host ngắt/dừng).</summary>
    public event Action<IPEndPoint>? SessionEnded;

    public Func<IPEndPoint, ProtocolMessage, CancellationToken, Task>? MessageHandler { get; set; }

    public Func<IPEndPoint, ProtocolMessage, CancellationToken, Task<ProtocolMessage?>>? MessageResponseHandler { get; set; }

    /// <summary>
    /// US12: tạo gói <c>SCREEN_INFO|rộng|cao</c> gửi ngay sau <c>AUTH_OK</c> (PROTOCOL.md §6.1).
    /// Để <c>null</c> thì không gửi (giữ hành vi cũ).
    /// </summary>
    public Func<ProtocolMessage>? ScreenInfoProvider { get; set; }

    /// <summary>US15: có phiên đang hoạt động (đã xác thực hoặc đang chờ chủ máy Cho phép).</summary>
    public bool HasActiveSession => Volatile.Read(ref _sessionSlotOccupied) != 0;

    public IPEndPoint LocalEndpoint =>
        _listener.LocalEndpoint as IPEndPoint
        ?? throw new InvalidOperationException("Host chưa mở cổng lắng nghe.");

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("HostServer đã được khởi động.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        _listener.Start();
        _shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _started = true;
        _acceptLoop = AcceptConnectionsAsync(_shutdown.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Gửi một gói tin từ Host xuống Controller đang giữ phiên (ví dụ gói <see cref="MessageType.Chat"/>).
    /// </summary>
    public async Task<bool> SendToActiveSessionAsync(
        ProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        ActiveSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.LifetimeToken);
        await session.MessageIO.WriteAsync(message, linked.Token).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// US15: ngắt kết nối phiên hiện tại một cách chủ động — gửi <c>DISCONNECT|&lt;lý do&gt;</c>
    /// qua kênh 5000, đóng sạch phiên, kích hoạt <see cref="SessionEnded"/> và giữ listener sẵn sàng đón phiên mới.
    /// </summary>
    public async Task<bool> DisconnectActiveSessionAsync(
        string reason = DefaultHostDisconnectReason,
        CancellationToken cancellationToken = default)
    {
        ActiveSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
        }

        if (session is null)
        {
            return false;
        }

        string normalizedReason = string.IsNullOrWhiteSpace(reason) ? DefaultHostDisconnectReason : reason;
        bool sentDisconnect = false;
        if (Interlocked.CompareExchange(ref session.DisconnectSent, 1, 0) == 0)
        {
            try
            {
                using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                sendTimeout.CancelAfter(DisconnectSendTimeout);
                await session.MessageIO
                    .WriteAsync(ProtocolMessage.FromText(MessageType.Disconnect, normalizedReason), sendTimeout.Token)
                    .ConfigureAwait(false);
                sentDisconnect = true;
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or ProtocolException)
            {
                // Socket đã đóng hoặc treo — vẫn tiếp tục hủy phiên để giải phóng tài nguyên.
            }
        }

        if (sentDisconnect)
        {
            // Chờ ngắn để Controller đọc xong gói DISCONNECT và tự đóng tránh bị TCP RST.
            try
            {
                await session.Completion.Task
                    .WaitAsync(TimeSpan.FromMilliseconds(250), cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
            catch (TimeoutException)
            {
            }
        }

        session.Cancel();
        await session.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                client.NoDelay = true;

                long connectionId = Interlocked.Increment(ref _nextConnectionId);
                Task connectionTask = HandleConnectionAsync(client, cancellationToken);
                _connections[connectionId] = connectionTask;
                _ = ObserveConnectionAsync(connectionId, connectionTask);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            IPEndPoint remoteEndpoint = (IPEndPoint)client.Client.RemoteEndPoint!;
            bool authenticated = false;
            bool slotAcquired = false;
            ActiveSession? session = null;
            CancellationTokenRegistration closeOnCancel = default;

            bool TryAcquireSlot()
            {
                if (Interlocked.CompareExchange(ref _sessionSlotOccupied, 1, 0) == 0)
                {
                    slotAcquired = true;
                    return true;
                }

                return false;
            }

            try
            {
                using Stream stream = await _transportFactory
                    .CreateServerStreamAsync(client, cancellationToken)
                    .ConfigureAwait(false);
                using var messageIO = new MessageIO(stream, leaveOpen: true);

                ProtocolMessage? firstMessage = await messageIO
                    .ReadAsync(isAuthenticated: false, cancellationToken)
                    .ConfigureAwait(false);
                if (firstMessage is null)
                {
                    return;
                }

                // US15: đang có phiên hoạt động (hoặc đang chiếm slot chờ Cho phép) → trả BUSY và đóng ngay.
                if (Volatile.Read(ref _sessionSlotOccupied) != 0)
                {
                    await messageIO.WriteAsync(ProtocolMessage.Empty(MessageType.Busy), cancellationToken)
                        .ConfigureAwait(false);
                    LogMessage?.Invoke($"Từ chối {remoteEndpoint.Address}: Host đang có phiên khác hoạt động (BUSY).");
                    return;
                }

                string? sessionToken = await _sessionHandler
                    .AuthenticateAsync(remoteEndpoint, messageIO, firstMessage, TryAcquireSlot, cancellationToken)
                    .ConfigureAwait(false);
                if (sessionToken is null)
                {
                    return;
                }

                // Đăng ký token cho kênh 5001/5002 ngay lập tức trước khi ghi SCREEN_INFO / log
                // để tránh race condition khi Controller mở kênh hình ngay sau khi nhận AUTH_OK.
                authenticated = true;
                SessionAuthenticated?.Invoke(remoteEndpoint, sessionToken);

                if (ScreenInfoProvider is { } screenInfo)
                {
                    await messageIO.WriteAsync(screenInfo(), cancellationToken).ConfigureAwait(false);
                }

                session = new ActiveSession(
                    remoteEndpoint,
                    messageIO,
                    client,
                    _timeProvider,
                    _pingTimeout,
                    cancellationToken,
                    OnPingTimeout);

                lock (_sessionLock)
                {
                    _activeSession = session;
                }

                closeOnCancel = session.LifetimeToken.Register(static state => CloseClientSafely((TcpClient)state!), client);
                session.StartWatchdog();

                LogMessage?.Invoke($"Controller {remoteEndpoint.Address} đã kết nối");

                CancellationToken sessionTokenCt = session.LifetimeToken;
                while (!sessionTokenCt.IsCancellationRequested)
                {
                    ProtocolMessage? message = await messageIO
                        .ReadAsync(isAuthenticated: true, sessionTokenCt)
                        .ConfigureAwait(false);

                    if (message is null)
                    {
                        return;
                    }

                    if (message.Type == MessageType.Disconnect)
                    {
                        string reason = message.GetText().Trim();
                        LogMessage?.Invoke(string.IsNullOrEmpty(reason)
                            ? $"Controller {remoteEndpoint.Address} đã ngắt kết nối."
                            : $"Controller {remoteEndpoint.Address} đã ngắt kết nối: {reason}");
                        return;
                    }

                    if (message.Type == MessageType.Ping)
                    {
                        session.RecordPing();
                        await messageIO
                            .WriteAsync(new ProtocolMessage(MessageType.Pong, message.Payload), sessionTokenCt)
                            .ConfigureAwait(false);
                    }
                    else if (MessageResponseHandler is not null)
                    {
                        ProtocolMessage? response = await MessageResponseHandler(
                            remoteEndpoint,
                            message,
                            sessionTokenCt).ConfigureAwait(false);
                        if (response is not null)
                        {
                            await messageIO.WriteAsync(response, sessionTokenCt).ConfigureAwait(false);
                        }
                        else if (MessageHandler is not null)
                        {
                            await MessageHandler(remoteEndpoint, message, sessionTokenCt).ConfigureAwait(false);
                        }
                    }
                    else if (MessageHandler is not null)
                    {
                        await MessageHandler(remoteEndpoint, message, sessionTokenCt).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || session?.LifetimeToken.IsCancellationRequested == true)
            {
            }
            catch (IOException ex)
            {
                if (session?.LifetimeToken.IsCancellationRequested != true)
                {
                    ConnectionError?.Invoke(ex);
                }
            }
            catch (SocketException ex)
            {
                if (session?.LifetimeToken.IsCancellationRequested != true)
                {
                    ConnectionError?.Invoke(ex);
                }
            }
            catch (ObjectDisposedException) when (session?.LifetimeToken.IsCancellationRequested == true)
            {
            }
            catch (ProtocolException ex)
            {
                ConnectionError?.Invoke(ex);
            }
            finally
            {
                closeOnCancel.Dispose();

                if (session is not null)
                {
                    lock (_sessionLock)
                    {
                        if (ReferenceEquals(_activeSession, session))
                        {
                            _activeSession = null;
                        }
                    }

                    session.DisposeTimer();
                }

                if (slotAcquired)
                {
                    Interlocked.Exchange(ref _sessionSlotOccupied, 0);
                }

                if (authenticated)
                {
                    SessionEnded?.Invoke(remoteEndpoint);
                }

                if (session is not null)
                {
                    session.MarkCompleted();
                    session.DisposeLifetime();
                }
            }
        }
    }

    private void OnPingTimeout(ActiveSession session)
    {
        LogMessage?.Invoke(
            $"Controller {session.RemoteEndpoint.Address} mất tín hiệu PING quá {_pingTimeout.TotalSeconds:0.#} giây, tự động ngắt phiên.");
        session.Cancel();
    }

    private static void CloseClientSafely(TcpClient client)
    {
        try
        {
            client.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task ObserveConnectionAsync(long connectionId, Task connectionTask)
    {
        try
        {
            await connectionTask.ConfigureAwait(false);
        }
        finally
        {
            _connections.TryRemove(connectionId, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_started)
        {
            return;
        }

        _shutdown!.Cancel();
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

        _shutdown.Dispose();
        _started = false;
    }

    private sealed class ActiveSession
    {
        private readonly TimeProvider _timeProvider;
        private readonly TimeSpan _pingTimeout;
        private readonly Action<ActiveSession> _onTimeout;
        private readonly CancellationTokenSource _lifetime;
        private readonly object _timerLock = new();
        private ITimer? _watchdog;
        private long _lastPingTimestamp;
        private bool _timerDisposed;

        public ActiveSession(
            IPEndPoint remoteEndpoint,
            MessageIO messageIO,
            TcpClient client,
            TimeProvider timeProvider,
            TimeSpan pingTimeout,
            CancellationToken shutdownToken,
            Action<ActiveSession> onTimeout)
        {
            RemoteEndpoint = remoteEndpoint;
            MessageIO = messageIO;
            Client = client;
            _timeProvider = timeProvider;
            _pingTimeout = pingTimeout;
            _onTimeout = onTimeout;
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
            _lastPingTimestamp = timeProvider.GetTimestamp();
        }

        public IPEndPoint RemoteEndpoint { get; }

        public MessageIO MessageIO { get; }

        public TcpClient Client { get; }

        public CancellationToken LifetimeToken => _lifetime.Token;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int DisconnectSent;

        public void StartWatchdog()
        {
            lock (_timerLock)
            {
                if (_timerDisposed)
                {
                    return;
                }

                _watchdog = _timeProvider.CreateTimer(
                    static state => ((ActiveSession)state!).CheckTimeout(),
                    this,
                    _pingTimeout,
                    Timeout.InfiniteTimeSpan);
            }
        }

        public void RecordPing()
        {
            Interlocked.Exchange(ref _lastPingTimestamp, _timeProvider.GetTimestamp());
            lock (_timerLock)
            {
                if (_timerDisposed || _watchdog is null)
                {
                    return;
                }

                _watchdog.Change(_pingTimeout, Timeout.InfiniteTimeSpan);
            }
        }

        public void Cancel()
        {
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void DisposeTimer()
        {
            ITimer? timer;
            lock (_timerLock)
            {
                _timerDisposed = true;
                timer = _watchdog;
                _watchdog = null;
            }

            timer?.Dispose();
        }

        public void MarkCompleted() => Completion.TrySetResult();

        public void DisposeLifetime() => _lifetime.Dispose();

        private void CheckTimeout()
        {
            long lastPing = Interlocked.Read(ref _lastPingTimestamp);
            TimeSpan elapsed = _timeProvider.GetElapsedTime(lastPing);
            if (elapsed >= _pingTimeout)
            {
                _onTimeout(this);
                return;
            }

            TimeSpan remaining = _pingTimeout - elapsed;
            lock (_timerLock)
            {
                if (_timerDisposed || _watchdog is null)
                {
                    return;
                }

                _watchdog.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
            }
        }
    }
}
