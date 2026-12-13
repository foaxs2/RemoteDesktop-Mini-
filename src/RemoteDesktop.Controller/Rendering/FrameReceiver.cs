using System.IO;
using System.Net.Sockets;
using System.Windows.Media.Imaging;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>
/// US09: mở kênh hình 5001, gửi <c>CHANNEL_AUTH|token</c> rồi nhận liên tục gói <c>FRAME</c>,
/// giải mã JPEG thành <see cref="BitmapSource"/> đã Freeze trên luồng nền và báo FPS mỗi giây.
/// UI chỉ cần gán khung qua <c>Dispatcher.InvokeAsync</c> trong handler <see cref="FrameReady"/>.
/// </summary>
public sealed class FrameReceiver : IAsyncDisposable
{
    public const int DefaultPort = 5001;
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultMetricsInterval = TimeSpan.FromMilliseconds(500);

    private readonly ITransportFactory _transportFactory;
    private readonly Func<byte[], BitmapSource> _decoder;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _metricsInterval;
    private readonly StreamMetricsTracker _metricsTracker;
    private CancellationTokenSource? _lifetime;
    private MessageIO? _messageIO;
    private Task? _receiveTask;
    private long _framesReceived;
    private long _bytesReceived;
    private long _droppedFrames;
    private int _disposed;

    public FrameReceiver(ITransportFactory transportFactory, Func<byte[], BitmapSource>? decoder = null)
        : this(transportFactory, decoder, TimeProvider.System, DefaultMetricsInterval)
    {
    }

    public FrameReceiver(
        ITransportFactory transportFactory,
        Func<byte[], BitmapSource>? decoder,
        TimeProvider timeProvider,
        TimeSpan? metricsInterval = null)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _decoder = decoder ?? JpegFrameDecoder.Decode;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _metricsInterval = metricsInterval ?? DefaultMetricsInterval;
        if (_metricsInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(metricsInterval), metricsInterval, "Chu kỳ cập nhật thông số phải > 0.");
        }

        _metricsTracker = new StreamMetricsTracker(_timeProvider);
    }

    /// <summary>Khung hình mới đã giải mã (đã Freeze, gọi trên luồng nền).</summary>
    public event Action<BitmapSource>? FrameReady;

    /// <summary>Số khung nhận được trong giây vừa qua.</summary>
    public event Action<int>? FpsUpdated;

    /// <summary>US21: thông số FPS và KB/s theo cửa sổ trượt 1 giây (cập nhật định kỳ).</summary>
    public event Action<StreamMetricsSnapshot>? MetricsUpdated;

    /// <summary>Kênh hình bị đóng (Host ngắt, sai token, lỗi mạng). Tham số là lý do tiếng Việt.</summary>
    public event Action<string>? Disconnected;

    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    public bool IsRunning => _receiveTask is { IsCompleted: false };

    public StreamMetricsSnapshot GetMetricsSnapshot() => _metricsTracker.GetSnapshot();

    /// <summary>Kết nối kênh 5001 và bắt đầu nhận hình bằng token phiên từ <c>AUTH_OK</c>.</summary>
    public async Task StartAsync(
        string host,
        int port,
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionToken);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (_lifetime is not null)
        {
            throw new InvalidOperationException("FrameReceiver đã được khởi động.");
        }

        Stream stream;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(ConnectTimeout);
            try
            {
                stream = await _transportFactory
                    .ConnectAsync(host, port, noDelay: false, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Không mở được kênh hình {host}:{port} trong 5 giây.", ex);
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                throw new InvalidOperationException(
                    $"Không mở được kênh hình {host}:{port}. Kiểm tra tường lửa cổng 5001.", ex);
            }
        }

        _messageIO = new MessageIO(stream, leaveOpen: false);
        try
        {
            await _messageIO
                .WriteAsync(ProtocolMessage.FromText(MessageType.ChannelAuth, sessionToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            _messageIO.Dispose();
            _messageIO = null;
            throw;
        }

        _lifetime = new CancellationTokenSource();
        _receiveTask = RunReceiverAsync(_messageIO, _lifetime.Token);
    }

    private async Task RunReceiverAsync(MessageIO messageIO, CancellationToken cancellationToken)
    {
        using var slot = new LatestFrameSlot<byte[]>(
            onDropped: _ => Interlocked.Increment(ref _droppedFrames),
            disposeDropped: false);
        using var decoderCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var metricsCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task decodeTask = Task.Run(() => DecodeLoopAsync(slot, decoderCts.Token), CancellationToken.None);
        Task metricsTask = Task.Run(() => MetricsLoopAsync(metricsCts.Token), CancellationToken.None);

        string reason = "Kênh hình đã đóng.";
        try
        {
            reason = await ReceiveLoopAsync(messageIO, slot, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            slot.Complete();
            if (cancellationToken.IsCancellationRequested)
            {
                decoderCts.Cancel();
            }

            metricsCts.Cancel();

            try
            {
                await decodeTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (decoderCts.IsCancellationRequested)
            {
            }

            try
            {
                await metricsTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (metricsCts.IsCancellationRequested)
            {
            }

            _metricsTracker.Reset();
            FpsUpdated?.Invoke(0);
            MetricsUpdated?.Invoke(new StreamMetricsSnapshot(0, 0.0));
            Disconnected?.Invoke(reason);
        }
    }

    private async Task<string> ReceiveLoopAsync(
        MessageIO messageIO,
        LatestFrameSlot<byte[]> slot,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ProtocolMessage? message = await messageIO
                    .ReadAsync(isAuthenticated: true, cancellationToken)
                    .ConfigureAwait(false);

                if (message is null)
                {
                    return "Host đã đóng kênh hình (sai token hoặc phiên đã kết thúc).";
                }

                if (message.Type == MessageType.FramePart)
                {
                    // US27 (dirty rect) sẽ xử lý FRAME_PART; hiện bỏ qua để không vẽ sai.
                    continue;
                }

                if (message.Type != MessageType.Frame)
                {
                    return $"Host gửi gói {message.Type} không hợp lệ trên kênh hình.";
                }

                Interlocked.Increment(ref _framesReceived);
                Interlocked.Add(ref _bytesReceived, message.Payload.Length);
                _metricsTracker.RecordBytes(message.Payload.Length);
                slot.Publish(message.Payload);
            }

            return "Đã dừng nhận hình.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return "Đã dừng nhận hình.";
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            return cancellationToken.IsCancellationRequested ? "Đã dừng nhận hình." : "Mất kết nối kênh hình.";
        }
        catch (ProtocolException)
        {
            return "Host gửi dữ liệu hình không hợp lệ.";
        }
    }

    private async Task DecodeLoopAsync(LatestFrameSlot<byte[]> slot, CancellationToken cancellationToken)
    {
        await foreach (byte[] jpeg in slot.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            BitmapSource? frame = TryDecode(jpeg);
            if (frame is not null)
            {
                _metricsTracker.RecordFrame();
                FrameReady?.Invoke(frame);
            }
        }
    }

    private async Task MetricsLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_metricsInterval, _timeProvider);
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            StreamMetricsSnapshot snapshot = _metricsTracker.GetSnapshot();
            FpsUpdated?.Invoke(snapshot.Fps);
            MetricsUpdated?.Invoke(snapshot);
        }
    }

    private BitmapSource? TryDecode(byte[] jpeg)
    {
        try
        {
            return _decoder(jpeg);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            // Khung hỏng: bỏ qua, giữ khung trước trên màn hình.
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime?.Cancel();
        _messageIO?.Dispose();
        if (_receiveTask is not null)
        {
            try
            {
                await _receiveTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _lifetime?.Dispose();
    }
}
