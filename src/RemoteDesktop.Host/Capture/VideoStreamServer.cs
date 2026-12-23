using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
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
    private readonly Func<byte[]>? _frameSource;
    private readonly Func<Bitmap>? _bitmapSource;
    private readonly int _sampleStep;
    private readonly int _tileSize;
    private readonly TimeSpan _fullFrameInterval;
    private StreamQuality _quality;
    private int _forceFullFrame;
    private int _partsSinceFullFrame;
    private long _lastFullFrameTimestamp;
    private long _fullFramesSent;
    private long _framePartsSent;
    private readonly object _sync = new();
    private readonly List<Task> _connections = new();
    private byte[]? _sessionToken;
    private CancellationTokenSource? _activeStream;
    private CancellationTokenSource? _shutdown;
    private Task? _acceptLoop;
    private long _framesSent;
    private long _framesSkippedUnchanged;
    private long _framesDroppedOldest;
    private bool _started;

    /// <param name="transportFactory">TCP (Sprint 1) hoặc TLS (US14) — không đổi logic kênh.</param>
    /// <param name="frameSource">Nguồn khung JPEG; mặc định dùng <see cref="ScreenCaptureService"/> kèm <see cref="FrameChangeDetector"/>.</param>
    public VideoStreamServer(
        ITransportFactory transportFactory,
        Func<byte[]>? frameSource = null,
        IPAddress? address = null,
        int port = DefaultPort,
        int targetFps = DefaultFps)
        : this(
            transportFactory,
            frameSource,
            frameSource is null ? new ScreenCaptureService().CaptureScreen : null,
            address,
            port,
            targetFps,
            FrameChangeDetector.DefaultSampleStep,
            DirtyRectEncoder.DefaultTileSize,
            DefaultFullFrameInterval)
    {
    }

    /// <summary>
    /// US28: stream màn hình đang chọn trong <paramref name="display"/>; đổi màn hình có hiệu lực từ khung kế tiếp
    /// (kích thước mới → bộ mã hóa tự gửi full <c>FRAME</c>).
    /// </summary>
    public static VideoStreamServer ForDisplay(
        ITransportFactory transportFactory,
        DisplaySelection display,
        IPAddress? address = null,
        int port = DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(display);
        var capture = new ScreenCaptureService();
        var server = new VideoStreamServer(
            transportFactory,
            frameSource: null,
            bitmapSource: () => capture.CaptureRegion(display.Current.Bounds),
            address: address,
            port: port,
            targetFps: DefaultFps,
            sampleStep: FrameChangeDetector.DefaultSampleStep,
            tileSize: DirtyRectEncoder.DefaultTileSize,
            fullFrameInterval: DefaultFullFrameInterval);
        display.SelectionChanged += monitor =>
        {
            server.RequestFullFrame();
            server.Log($"Kênh hình: chuyển sang Màn hình {monitor.Number} ({monitor.Bounds.Width}x{monitor.Bounds.Height}).");
        };
        return server;
    }

    internal static VideoStreamServer CreateWithBitmapSource(
        ITransportFactory transportFactory,
        Func<Bitmap> bitmapSource,
        IPAddress? address = null,
        int port = DefaultPort,
        int targetFps = DefaultFps,
        int sampleStep = FrameChangeDetector.DefaultSampleStep,
        int tileSize = DirtyRectEncoder.DefaultTileSize,
        TimeSpan? fullFrameInterval = null)
    {
        ArgumentNullException.ThrowIfNull(bitmapSource);
        return new VideoStreamServer(
            transportFactory,
            frameSource: null,
            bitmapSource: bitmapSource,
            address: address,
            port: port,
            targetFps: targetFps,
            sampleStep: sampleStep,
            tileSize: tileSize,
            fullFrameInterval: fullFrameInterval ?? DefaultFullFrameInterval);
    }

    private VideoStreamServer(
        ITransportFactory transportFactory,
        Func<byte[]>? frameSource,
        Func<Bitmap>? bitmapSource,
        IPAddress? address,
        int port,
        int targetFps,
        int sampleStep,
        int tileSize,
        TimeSpan fullFrameInterval)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetFps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(targetFps, 60);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleStep);
        if (fullFrameInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(fullFrameInterval), fullFrameInterval, "Chu kỳ gửi full FRAME phải > 0.");
        }

        address ??= IPAddress.Any;
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("Host chỉ hỗ trợ địa chỉ IPv4.", nameof(address));
        }

        _frameSource = frameSource;
        _bitmapSource = bitmapSource;
        _sampleStep = sampleStep;
        _tileSize = tileSize;
        _fullFrameInterval = fullFrameInterval;
        _quality = new StreamQuality(DefaultQuality, DefaultScale, targetFps);
        _listener = new TcpListener(address, port);
    }

    public event Action<string>? LogMessage;

    /// <summary>FPS mục tiêu hiện tại (đổi được bằng <see cref="SetQuality"/>).</summary>
    public int TargetFps => Quality.Fps;

    /// <summary>US27: cấu hình chất lượng / scale / FPS đang áp dụng.</summary>
    public StreamQuality Quality => Volatile.Read(ref _quality);

    /// <summary>US27: số full <c>FRAME</c> đã gửi ở chế độ chụp màn hình.</summary>
    public long FullFramesSent => Interlocked.Read(ref _fullFramesSent);

    /// <summary>US27: số gói <c>FRAME_PART</c> đã gửi.</summary>
    public long FramePartsSent => Interlocked.Read(ref _framePartsSent);

    /// <summary>US27: chu kỳ gửi lại full <c>FRAME</c> khi đang gửi <c>FRAME_PART</c>.</summary>
    public static readonly TimeSpan DefaultFullFrameInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// US27: áp dụng <c>SET_QUALITY</c> từ khung hình kế tiếp. Khung kế tiếp luôn là full <c>FRAME</c>
    /// để cả màn hình đổi độ nét ngay (và đúng kích thước mới nếu đổi scale).
    /// </summary>
    /// <summary>US28: khung kế tiếp gửi full <c>FRAME</c> (dùng khi đổi màn hình), kể cả khi màn hình đứng yên.</summary>
    public void RequestFullFrame() => Interlocked.Exchange(ref _forceFullFrame, 1);

    public void SetQuality(StreamQuality quality)
    {
        ArgumentNullException.ThrowIfNull(quality);
        if (!StreamQuality.IsValid(quality.Quality, quality.Scale, quality.Fps))
        {
            throw new ArgumentOutOfRangeException(nameof(quality), quality, "Cấu hình chất lượng không hợp lệ.");
        }

        Volatile.Write(ref _quality, quality);
        Interlocked.Exchange(ref _forceFullFrame, 1);
        Log($"Kênh hình: áp dụng chất lượng mới ({quality}).");
    }

    public long FramesSent => Interlocked.Read(ref _framesSent);

    public long FramesSkippedUnchanged => Interlocked.Read(ref _framesSkippedUnchanged);

    public long FramesDroppedOldest => Interlocked.Read(ref _framesDroppedOldest);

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
                Log($"Kênh hình: {remote.Address} đã xác thực, bắt đầu stream ({Quality}).");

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
        using var slot = new LatestFrameSlot<PendingHostFrame>(
            onDropped: _ => Interlocked.Increment(ref _framesDroppedOldest),
            disposeDropped: true);
        using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task captureTask = Task.Run(() => CaptureLoopAsync(slot, loopCts.Token), CancellationToken.None);
        Task sendTask = Task.Run(() => SendLoopAsync(messageIO, slot, loopCts.Token), CancellationToken.None);

        await Task.WhenAny(captureTask, sendTask).ConfigureAwait(false);
        loopCts.Cancel();
        slot.Complete();

        Exception? firstError = null;
        try
        {
            await captureTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (loopCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            firstError ??= ex;
        }

        try
        {
            await sendTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (loopCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            firstError ??= ex;
        }

        if (firstError is not null)
        {
            ExceptionDispatchInfo.Throw(firstError);
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task CaptureLoopAsync(
        LatestFrameSlot<PendingHostFrame> slot,
        CancellationToken cancellationToken)
    {
        FrameChangeDetector? detector = _bitmapSource is not null
            ? new FrameChangeDetector(_sampleStep)
            : null;

        while (!cancellationToken.IsCancellationRequested)
        {
            long started = Stopwatch.GetTimestamp();
            // US27: đọc FPS mỗi vòng để SET_QUALITY có hiệu lực ngay khung kế tiếp.
            var frameInterval = TimeSpan.FromSeconds(1.0 / Quality.Fps);

            if (_bitmapSource is not null)
            {
                CaptureBitmapAndPublish(slot, detector!, cancellationToken);
            }
            else
            {
                byte[] jpeg = _frameSource!();
                if (!cancellationToken.IsCancellationRequested)
                {
                    slot.Publish(PendingHostFrame.FromJpeg(jpeg));
                }
            }

            TimeSpan remaining = frameInterval - Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void CaptureBitmapAndPublish(
        LatestFrameSlot<PendingHostFrame> slot,
        FrameChangeDetector detector,
        CancellationToken cancellationToken)
    {
        Bitmap? bitmap = null;
        try
        {
            bitmap = _bitmapSource!();
            if (bitmap is null || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            // US27: màn hình đứng yên vẫn đi tiếp khi tới hạn full FRAME (sau FRAME_PART) hoặc vừa đổi chất lượng.
            if (!detector.HasChanged(bitmap) && !IsFullFrameDue())
            {
                Interlocked.Increment(ref _framesSkippedUnchanged);
                return;
            }

            PendingHostFrame pending = PendingHostFrame.FromBitmap(bitmap);
            bitmap = null;
            slot.Publish(pending);
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    private async Task SendLoopAsync(
        MessageIO messageIO,
        LatestFrameSlot<PendingHostFrame> slot,
        CancellationToken cancellationToken)
    {
        // US27: mỗi kết nối có bộ mã hóa riêng nên Controller mới luôn nhận full FRAME trước.
        var encoder = new DirtyRectEncoder(_tileSize);
        Interlocked.Exchange(ref _partsSinceFullFrame, 0);

        await foreach (PendingHostFrame pending in slot.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (pending.EncodedJpeg is { } jpeg)
            {
                // Nguồn JPEG có sẵn (test / tùy biến): luôn gửi full FRAME như US09.
                using (pending)
                {
                    await messageIO
                        .WriteAsync(new ProtocolMessage(MessageType.Frame, jpeg), cancellationToken)
                        .ConfigureAwait(false);
                }

                Interlocked.Increment(ref _framesSent);
                continue;
            }

            EncodedFrameUpdate update;
            using (pending)
            {
                bool forceFull = Interlocked.Exchange(ref _forceFullFrame, 0) == 1 || IsPeriodicFullFrameDue();
                update = encoder.Encode(pending.Bitmap!, Quality, forceFull);
            }

            if (update.Messages.Count == 0)
            {
                continue;
            }

            foreach (ProtocolMessage message in update.Messages)
            {
                await messageIO.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            }

            Interlocked.Increment(ref _framesSent);
            if (update.IsFullFrame)
            {
                Interlocked.Increment(ref _fullFramesSent);
                Interlocked.Exchange(ref _partsSinceFullFrame, 0);
                Interlocked.Exchange(ref _lastFullFrameTimestamp, Stopwatch.GetTimestamp());
            }
            else
            {
                Interlocked.Add(ref _framePartsSent, update.Messages.Count);
                Interlocked.Add(ref _partsSinceFullFrame, update.Messages.Count);
            }
        }
    }

    /// <summary>Đã gửi <c>FRAME_PART</c> và quá chu kỳ kể từ full <c>FRAME</c> gần nhất.</summary>
    private bool IsPeriodicFullFrameDue() =>
        Volatile.Read(ref _partsSinceFullFrame) > 0 &&
        Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastFullFrameTimestamp)) >= _fullFrameInterval;

    private bool IsFullFrameDue() => Volatile.Read(ref _forceFullFrame) == 1 || IsPeriodicFullFrameDue();

    private sealed class PendingHostFrame : IDisposable
    {
        private int _disposed;

        private PendingHostFrame(Bitmap? bitmap, byte[]? encodedJpeg)
        {
            Bitmap = bitmap;
            EncodedJpeg = encodedJpeg;
        }

        public Bitmap? Bitmap { get; }

        public byte[]? EncodedJpeg { get; }

        public static PendingHostFrame FromBitmap(Bitmap bitmap) => new(bitmap, encodedJpeg: null);

        public static PendingHostFrame FromJpeg(byte[] jpeg) => new(bitmap: null, encodedJpeg: jpeg);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Bitmap?.Dispose();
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
