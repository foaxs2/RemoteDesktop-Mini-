using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Host.Capture;

/// <summary>
/// US09: kênh hình 5001. Gói đầu tiên bắt buộc là <c>CHANNEL_AUTH|token</c> (so sánh
/// <see cref="CryptographicOperations.FixedTimeEquals"/>), sai token hoặc sai loại gói → đóng kênh.
/// Sau khi xác thực, Host chụp màn hình và gửi <c>FRAME</c> liên tục ở ~<see cref="TargetFps"/> FPS.
/// Chỉ phục vụ 1 Controller tại một thời điểm: kết nối hợp lệ mới thay thế luồng cũ.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VideoStreamServer : IAsyncDisposable
{
    public const int DefaultPort = 5001;
    public const int DefaultFps = 10;
    public const float DefaultQuality = 0.6f;
    public const float DefaultScale = 0.7f;

    /// <summary>Thời gian tối đa chờ gói <c>CHANNEL_AUTH</c> sau khi mở kết nối.</summary>
    public static readonly TimeSpan ChannelAuthTimeout = TimeSpan.FromSeconds(5);

    private readonly TcpListener _listener;
    private readonly ITransportFactory _transportFactory;
    private readonly Func<byte[]> _frameSource;
    private readonly object _sync = new();
    private readonly List<Task> _connections = new();
    private byte[]? _sessionToken;
    private CancellationTokenSource? _activeStream;
    private CancellationTokenSource? _shutdown;
    private Task? _acceptLoop;
    private bool _started;

    /// <param name="transportFactory">TCP (Sprint 1) hoặc TLS (US14) — không đổi logic kênh.</param>
    /// <param name="frameSource">Nguồn khung JPEG; mặc định <see cref="ScreenCaptureService"/> (q0.6, s0.7).</param>
    public VideoStreamServer(
        ITransportFactory transportFactory,
        Func<byte[]>? frameSource = null,
        IPAddress? address = null,
        int port = DefaultPort,
        int targetFps = DefaultFps)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetFps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetFps, 60);

        address ??= IPAddress.Any;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host chỉ hỗ trợ địa chỉ IPv4.", nameof(address));
        }

        if (frameSource is null)
        {
            var capture = new ScreenCaptureService();
            frameSource = () => capture.Capture(DefaultQuality, DefaultScale);
        }

        _frameSource = frameSource;
        TargetFps = targetFps;
        _listener = new TcpListener(address, port);
    }

    public event Action<string>? LogMessage;

    public int TargetFps { get; }

    public IPEndPoint LocalEndpoint =>
        _listener.LocalEndpoint as IPEndPoint
        ?? throw new InvalidOperationException("Kênh hình chưa mở cổng lắng nghe.");

    /// <summary>Có Controller đang nhận hình hay không.</summary>
    public bool IsStreaming
    {
        get
        {
            lock (_sync)
            {
                return _activeStream is not null;
            }
        }
    }

    /// <summary>
    /// Đặt token phiên hợp lệ (lấy từ <c>AUTH_OK</c> trên kênh 5000). Truyền <c>null</c> khi phiên kết thúc:
    /// luồng hình đang chạy sẽ bị đóng và mọi <c>CHANNEL_AUTH</c> sau đó đều bị từ chối.
    /// </summary>
    public void SetSessionToken(string? sessionToken)
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            if (_sessionToken is not null)
            {
                CryptographicOperations.ZeroMemory(_sessionToken);
            }

            _sessionToken = string.IsNullOrEmpty(sessionToken) ? null : Encoding.UTF8.GetBytes(sessionToken);
            previous = _activeStream;
            _activeStream = null;
        }

        TryCancel(previous);
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("VideoStreamServer đã được khởi động.");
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
                Task connection = HandleConnectionAsync(client, cancellationToken);
                lock (_connections)
                {
                    _connections.RemoveAll(static t => t.IsCompleted);
                    _connections.Add(connection);
                }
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
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken shutdownToken)
    {
        using (client)
        {
            var remote = (IPEndPoint)client.Client.RemoteEndPoint!;
            CancellationTokenSource? streamLifetime = null;
            try
            {
                using Stream stream = await _transportFactory
                    .CreateServerStreamAsync(client, shutdownToken)
                    .ConfigureAwait(false);
                using var messageIO = new MessageIO(stream, leaveOpen: true);

                ProtocolMessage? first;
                using (var authTimeout = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken))
                {
                    authTimeout.CancelAfter(ChannelAuthTimeout);
                    try
                    {
                        first = await messageIO
                            .ReadAsync(isAuthenticated: false, authTimeout.Token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!shutdownToken.IsCancellationRequested)
                    {
                        Log($"Kênh hình: {remote.Address} không gửi CHANNEL_AUTH trong 5 giây → đóng kênh.");
                        return;
                    }
                }

                if (first is null)
                {
                    return;
                }

                if (first.Type != MessageType.ChannelAuth || !IsValidToken(first.Payload))
                {
                    Log($"Kênh hình: {remote.Address} gửi CHANNEL_AUTH sai token → đóng kênh.");
                    return;
                }

                streamLifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
                CancellationTokenSource? replaced;
                lock (_sync)
                {
                    replaced = _activeStream;
                    _activeStream = streamLifetime;
                }

                TryCancel(replaced);
                Log($"Kênh hình: {remote.Address} đã xác thực, bắt đầu stream ~{TargetFps} FPS.");

                await StreamFramesAsync(messageIO, streamLifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or SocketException or ProtocolException or ObjectDisposedException)
            {
                Log($"Kênh hình: kết nối {remote.Address} kết thúc ({ex.GetType().Name}).");
            }
            finally
            {
                if (streamLifetime is not null)
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_activeStream, streamLifetime))
                        {
                            _activeStream = null;
                        }
                    }

                    streamLifetime.Dispose();
                }
            }
        }
    }

    private async Task StreamFramesAsync(MessageIO messageIO, CancellationToken cancellationToken)
    {
        var frameInterval = TimeSpan.FromSeconds(1.0 / TargetFps);
        while (!cancellationToken.IsCancellationRequested)
        {
            long started = Stopwatch.GetTimestamp();

            // Chụp + nén trên thread pool để không chặn luồng I/O.
            byte[] jpeg = await Task.Run(_frameSource, cancellationToken).ConfigureAwait(false);
            await messageIO
                .WriteAsync(new ProtocolMessage(MessageType.Frame, jpeg), cancellationToken)
                .ConfigureAwait(false);

            TimeSpan remaining = frameInterval - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private bool IsValidToken(byte[] candidate)
    {
        lock (_sync)
        {
            return _sessionToken is not null && CryptographicOperations.FixedTimeEquals(_sessionToken, candidate);
        }
    }

    private void Log(string message) => LogMessage?.Invoke(message);

    private static void TryCancel(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Luồng đó vừa tự kết thúc và đã giải phóng CTS.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        _shutdown!.Cancel();
        _listener.Stop();

        if (_acceptLoop is not null)
        {
            await _acceptLoop.ConfigureAwait(false);
        }

        Task[] pending;
        lock (_connections)
        {
            pending = _connections.ToArray();
            _connections.Clear();
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
        SetSessionToken(null);
        _shutdown.Dispose();
    }
}
