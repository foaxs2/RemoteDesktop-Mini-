using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.App.Views;

public partial class ControllerWindow : Window
{
    private readonly string _hostIp;
    private readonly string _password;
    private readonly ITransportFactory _transportFactory = new TcpTransportFactory();
    private readonly CancellationTokenSource _lifetime = new();
    private ControllerClient? _client;
    private FrameReceiver? _frameReceiver;
    private BitmapSource? _pendingFrame;
    private int _renderScheduled;
    private bool _closing;

    public ControllerWindow(string hostIp, string password)
    {
        InitializeComponent();
        _hostIp = hostIp;
        _password = password;

        Title = $"RemoteDesktop Mini — Điều khiển {_hostIp}";
        ConnectionStatusText.Text = $"TCP · {_hostIp}:5000 (Đang kết nối...)";

        // US09 (TV2): tự kết nối 5000 → xác thực → mở kênh hình 5001 khi cửa sổ hiện lên.
        Loaded += async (_, _) => await ConnectAndStreamAsync();
        Closed += async (_, _) => await CleanupAsync();
    }

    private async Task ConnectAndStreamAsync()
    {
        CancellationToken token = _lifetime.Token;
        _client = new ControllerClient(_transportFactory);
        _client.StatusChanged += (_, e) => Dispatcher.InvokeAsync(() => ShowStatus(e.Status, e.ErrorMessage));
        _client.PingUpdated += ping => Dispatcher.InvokeAsync(() => PingText.Text = $"Ping: {ping} ms");
        _client.ConnectionError += message => Dispatcher.InvokeAsync(() => OnConnectionLost(message));

        string sessionToken;
        try
        {
            await _client.ConnectAsync(_hostIp, ControllerClient.DefaultPort, token);
            sessionToken = await _client.AuthenticateAsync(_password, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or ArgumentException)
        {
            ShowFatalError(ex.Message);
            return;
        }

        _frameReceiver = new FrameReceiver(_transportFactory);
        _frameReceiver.FrameReady += OnFrameReady;
        _frameReceiver.FpsUpdated += fps => Dispatcher.InvokeAsync(() => FpsText.Text = $"FPS: {fps}");
        _frameReceiver.Disconnected += reason => Dispatcher.InvokeAsync(() =>
        {
            if (!_closing)
            {
                ConnectionStatusText.Text = $"Kênh hình: {reason}";
            }
        });

        try
        {
            await _frameReceiver.StartAsync(_hostIp, FrameReceiver.DefaultPort, sessionToken, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            ConnectionStatusText.Text = ex.Message;
        }
    }

    /// <summary>
    /// Nhận khung trên luồng nền. Chỉ giữ khung mới nhất và tối đa 1 lần vẽ đang chờ trên UI thread,
    /// để UI bận không làm hàng đợi Dispatcher (và RAM) phình ra.
    /// </summary>
    private void OnFrameReady(BitmapSource frame)
    {
        Interlocked.Exchange(ref _pendingFrame, frame);
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
        {
            Dispatcher.InvokeAsync(RenderPendingFrame);
        }
    }

    private void RenderPendingFrame()
    {
        Interlocked.Exchange(ref _renderScheduled, 0);
        BitmapSource? frame = Interlocked.Exchange(ref _pendingFrame, null);
        if (frame is null || _closing)
        {
            return;
        }

        ScreenView.UpdateFrame(frame);
        ResolutionText.Text = $"Khung hình: {frame.PixelWidth}×{frame.PixelHeight}";
    }

    private void ShowStatus(ControllerConnectionStatus status, string? error)
    {
        if (_closing)
        {
            return;
        }

        ConnectionStatusText.Text = status switch
        {
            ControllerConnectionStatus.Connecting => $"TCP · {_hostIp}:5000 (Đang kết nối...)",
            ControllerConnectionStatus.AwaitingAuthentication or ControllerConnectionStatus.Authenticating =>
                $"TCP · {_hostIp}:5000 (Đang xác thực...)",
            ControllerConnectionStatus.WaitingForPermission => $"TCP · {_hostIp}:5000 (Chờ chủ máy cho phép...)",
            ControllerConnectionStatus.Connected => $"TCP · {_hostIp}:5000 (Đã kết nối)",
            _ => error ?? "Đã ngắt kết nối"
        };
    }

    private void OnConnectionLost(string message)
    {
        if (_closing)
        {
            return;
        }

        ConnectionStatusText.Text = message;
        FpsText.Text = "FPS: --";
        PingText.Text = "Ping: -- ms";
    }

    private void ShowFatalError(string message)
    {
        if (_closing)
        {
            return;
        }

        ConnectionStatusText.Text = message;
        MessageBox.Show(this, message, "Không kết nối được", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task CleanupAsync()
    {
        _closing = true;
        _lifetime.Cancel();
        if (_frameReceiver is not null)
        {
            await _frameReceiver.DisposeAsync();
        }

        if (_client is not null)
        {
            await _client.DisposeAsync();
        }

        _lifetime.Dispose();
    }

    private void OnFeaturePendingClick(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            "Chức năng này sẽ được gắn sự kiện ở US20 (Sprint 2) và Sprint 3.",
            "Thông báo",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
