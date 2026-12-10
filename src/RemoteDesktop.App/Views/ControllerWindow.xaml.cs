using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Controller.SystemOps;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.App.Views.Panels;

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
    private RemoteMouseInput? _mouse;
    private RemoteProcessClient? _processClient;
    private ProcessManagerWindow? _processManagerWindow;
    private HostScreenInfo? _hostScreen;
    private int _wheelRemainder;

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

        // US12 (TV2): bắt chuột trên vùng hiển thị màn hình Host.
        ScreenView.MouseMove += OnScreenMouseMove;
        ScreenView.MouseDown += OnScreenMouseDown;
        ScreenView.MouseUp += OnScreenMouseUp;
        ScreenView.MouseWheel += OnScreenMouseWheel;
        ScreenView.LostMouseCapture += (_, _) => _mouse?.ReleaseAll();
        Deactivated += (_, _) => _mouse?.ReleaseAll();
    }

    private async Task ConnectAndStreamAsync()
    {
        CancellationToken token = _lifetime.Token;
        _client = new ControllerClient(_transportFactory);
        _processClient = new RemoteProcessClient(_client);
        _client.StatusChanged += (_, e) => Dispatcher.InvokeAsync(() => ShowStatus(e.Status, e.ErrorMessage));
        _client.PingUpdated += ping => Dispatcher.InvokeAsync(() => PingText.Text = $"Ping: {ping} ms");
        _client.ConnectionError += message => Dispatcher.InvokeAsync(() => OnConnectionLost(message));
        _client.MessageReceived += OnControlMessage;

        ControllerClient client = _client;
        _mouse = new RemoteMouseInput((message, ct) => client.SendAsync(message, ct));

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
        if (_hostScreen is null)
        {
            ResolutionText.Text = $"Khung hình: {frame.PixelWidth}×{frame.PixelHeight}";
        }
    }

    // ---------- US12 (TV2): SCREEN_INFO + chuột ----------

    private void OnControlMessage(ProtocolMessage message)
    {
        if (HostScreenInfo.TryParse(message, out HostScreenInfo info))
        {
            Dispatcher.InvokeAsync(() =>
            {
                _hostScreen = info;
                ResolutionText.Text = $"Độ phân giải Host: {info.Width}×{info.Height}";
            });
        }
    }

    /// <summary>Quy đổi vị trí chuột trên ScreenView sang pixel Host; khi đang giữ nút thì kẹp về mép ảnh.</summary>
    private bool TryGetHostPoint(MouseEventArgs e, bool clampToImage, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (_hostScreen is not { } host || _mouse is null || _client?.Status != ControllerConnectionStatus.Connected)
        {
            return false;
        }

        Point p = e.GetPosition(ScreenView);
        return clampToImage
            ? InputCoordinateMapper.TryMapToHostClamped(p.X, p.Y, ScreenView.ActualWidth, ScreenView.ActualHeight, host, out x, out y)
            : InputCoordinateMapper.TryMapToHost(p.X, p.Y, ScreenView.ActualWidth, ScreenView.ActualHeight, host, out x, out y);
    }

    private void OnScreenMouseMove(object sender, MouseEventArgs e)
    {
        bool dragging = _mouse?.PressedButtons.Count > 0;
        if (TryGetHostPoint(e, dragging, out int x, out int y))
        {
            _mouse!.MoveTo(x, y);
        }
    }

    private void OnScreenMouseDown(object sender, MouseButtonEventArgs e)
    {
        ScreenView.Focus();
        if (ToRemoteButton(e.ChangedButton) is not { } button || !TryGetHostPoint(e, clampToImage: false, out int x, out int y))
        {
            return;
        }

        _mouse!.MoveTo(x, y);
        _mouse.Press(button);
        ScreenView.CaptureMouse();
        e.Handled = true;
    }

    private void OnScreenMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_mouse is null || ToRemoteButton(e.ChangedButton) is not { } button || !_mouse.PressedButtons.Contains(button))
        {
            return;
        }

        if (TryGetHostPoint(e, clampToImage: true, out int x, out int y))
        {
            _mouse.MoveTo(x, y);
        }

        _mouse.Release(button);
        if (_mouse.PressedButtons.Count == 0)
        {
            ScreenView.ReleaseMouseCapture();
        }

        e.Handled = true;
    }

    private void OnScreenMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!TryGetHostPoint(e, clampToImage: false, out int x, out int y))
        {
            return;
        }

        // WPF: Delta dương = cuộn lên (120 / nấc). PROTOCOL.md: âm = cuộn lên → đổi dấu; cộng dồn cho touchpad.
        _wheelRemainder += e.Delta;
        int notches = _wheelRemainder / 120;
        if (notches != 0)
        {
            _wheelRemainder -= notches * 120;
            _mouse!.MoveTo(x, y);
            _mouse.Wheel(-notches);
        }

        e.Handled = true;
    }

    private static RemoteMouseButton? ToRemoteButton(MouseButton button) => button switch
    {
        MouseButton.Left => RemoteMouseButton.Left,
        MouseButton.Middle => RemoteMouseButton.Middle,
        MouseButton.Right => RemoteMouseButton.Right,
        _ => null
    };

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
        _processManagerWindow?.Close();
        _processManagerWindow = null;
        if (_processClient is not null)
        {
            await _processClient.DisposeAsync();
        }

        _processClient = null;
        RemoteMouseInput? mouse = _mouse;
        _mouse = null;
        if (mouse is not null)
        {
            // Nhả nút đang giữ và chờ tối đa 0.5 s cho gói nhả kịp gửi, tránh kẹt chuột trên Host.
            mouse.ReleaseAll();
            try
            {
                await mouse.FlushAsync().WaitAsync(TimeSpan.FromMilliseconds(500));
            }
            catch (TimeoutException)
            {
            }

            await mouse.DisposeAsync();
        }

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

    private void OnProcessListClick(object sender, RoutedEventArgs e)
    {
        if (_client?.Status != ControllerConnectionStatus.Connected || _processClient is null)
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi xem danh sách tiến trình.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_processManagerWindow is { IsVisible: true })
        {
            _processManagerWindow.Activate();
            return;
        }

        _processManagerWindow = new ProcessManagerWindow(_processClient) { Owner = this };
        _processManagerWindow.Closed += (_, _) => _processManagerWindow = null;
        _processManagerWindow.Show();
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
