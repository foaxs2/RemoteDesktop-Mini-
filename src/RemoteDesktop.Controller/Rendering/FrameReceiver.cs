using System.Diagnostics;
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

    private readonly ITransportFactory _transportFactory;
    private readonly Func<byte[], BitmapSource> _decoder;
    private CancellationTokenSource? _lifetime;
    private MessageIO? _messageIO;
    private Task? _receiveTask;
    private long _framesReceived;
    private long _bytesReceived;
    private int _disposed;

    public FrameReceiver(ITransportFactory transportFactory, Func<byte[], BitmapSource>? decoder = null)
    {
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _decoder = decoder ?? JpegFrameDecoder.Decode;
    }

    /// <summary>Khung hình mới đã giải mã (đã Freeze, gọi trên luồng nền).</summary>
    public event Action<BitmapSource>? FrameReady;

    /// <summary>Số khung nhận được trong giây vừa qua.</summary>
    public event Action<int>? FpsUpdated;

    /// <summary>Kênh hình bị đóng (Host ngắt, sai token, lỗi mạng). Tham số là lý do tiếng Việt.</summary>
    public event Action<string>? Disconnected;

    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    public bool IsRunning => _receiveTask is { IsCompleted: false };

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
        _receiveTask = ReceiveLoopAsync(_messageIO, _lifetime.Token);
    }

    private async Task ReceiveLoopAsync(MessageIO messageIO, CancellationToken cancellationToken)
    {
        string reason = "Kênh hình đã đóng.";
        int framesThisSecond = 0;
        long windowStart = Stopwatch.GetTimestamp();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ProtocolMessage? message = await messageIO
                    .ReadAsync(isAuthenticated: true, cancellationToken)
                    .ConfigureAwait(false);

                if (message is null)
                {
                    reason = "Host đã đóng kênh hình (sai token hoặc phiên đã kết thúc).";
                    return;
                }

                if (message.Type == MessageType.FramePart)
                {
                    // US27 (dirty rect) sẽ xử lý FRAME_PART; hiện bỏ qua để không vẽ sai.
                    continue;
                }

                if (message.Type != MessageType.Frame)
                {
                    reason = $"Host gửi gói {message.Type} không hợp lệ trên kênh hình.";
                    return;
                }

                Interlocked.Increment(ref _framesReceived);
                Interlocked.Add(ref _bytesReceived, message.Payload.Length);

                BitmapSource? frame = TryDecode(message.Payload);
                if (frame is not null)
                {
                    FrameReady?.Invoke(frame);
                }

                framesThisSecond++;
                TimeSpan elapsed = Stopwatch.GetElapsedTime(windowStart);
                if (elapsed >= TimeSpan.FromSeconds(1))
                {
                    FpsUpdated?.Invoke((int)Math.Round(framesThisSecond / elapsed.TotalSeconds));
                    framesThisSecond = 0;
                    windowStart = Stopwatch.GetTimestamp();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reason = "Đã dừng nhận hình.";
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            reason = cancellationToken.IsCancellationRequested ? "Đã dừng nhận hình." : "Mất kết nối kênh hình.";
        }
        catch (ProtocolException)
        {
            reason = "Host gửi dữ liệu hình không hợp lệ.";
        }
        finally
        {
            FpsUpdated?.Invoke(0);
            Disconnected?.Invoke(reason);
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
