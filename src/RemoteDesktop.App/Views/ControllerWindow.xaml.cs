using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Security;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteDesktop.App.Settings;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Controller.SystemOps;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Controller.Files;
using RemoteDesktop.Host.Input;
using RemoteDesktop.App.Views.Panels;

namespace RemoteDesktop.App.Views;

public partial class ControllerWindow : Window
{
    private readonly string _hostIp;
    private readonly string _password;
    private readonly KnownHostsStore _knownHosts = new();
    private readonly ITransportFactory _transportFactory;
    private readonly CancellationTokenSource _lifetime = new();
    private ControllerClient? _client;
    private FrameReceiver? _frameReceiver;
    private readonly LatestFrameSlot<BitmapSource> _uiFrameSlot = new();
    private int _renderScheduled;
    private bool _closing;
    private RemoteMouseInput? _mouse;
    private RemoteProcessClient? _processClient;
    private RemoteScreenshotClient? _screenshotClient;
    private RemotePowerClient? _powerClient;
    private ProcessManagerWindow? _processManagerWindow;
    private FileTransferWindow? _fileTransferWindow;
    private SharedDirectoryBrowserWindow? _sharedDirectoryWindow;
    private readonly ObservableCollection<ChatMessageItem> _chatMessages = new();
    private ChatWindow? _chatWindow;
    private readonly DispatcherTimer _chatBlinkTimer;
    private bool _chatHasUnread;
    private bool _chatBlinkVisible;
    private readonly ClipboardSyncService _clipboardSync = new();
    private readonly DispatcherTimer _clipboardPollTimer;
    private bool _clipboardPollInFlight;
    private string? _sessionToken;
    private HostScreenInfo? _hostScreen;
    private int _wheelRemainder;
    private readonly AutoReconnectService _autoReconnect = new();
    private bool _reconnecting;

    public ControllerWindow(string hostIp, string password)
    {
        InitializeComponent();
        _hostIp = hostIp;
        _password = password;
        _transportFactory = CreateTlsTransportFactory();
        _clipboardPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _clipboardPollTimer.Tick += async (_, _) => await PollAndSendClipboardAsync();
        _chatBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _chatBlinkTimer.Tick += (_, _) =>
        {
            if (!_chatHasUnread)
            {
                _chatBlinkTimer.Stop();
                ChatUnreadBadge.Visibility = Visibility.Collapsed;
                return;
            }

            _chatBlinkVisible = !_chatBlinkVisible;
            ChatUnreadBadge.Visibility = _chatBlinkVisible ? Visibility.Visible : Visibility.Collapsed;
        };

        Title = $"RemoteDesktop Mini — Điều khiển {_hostIp}";
        ConnectionStatusText.Text = $"TLS · {_hostIp}:5000 (Đang kết nối...)";

        // US09 (TV2): tự kết nối 5000 → xác thực → mở kênh hình 5001 khi cửa sổ hiện lên.
        Loaded += async (_, _) => await ConnectAndStreamAsync();
        Closed += async (_, _) => await CleanupAsync();

        // US12 (TV2): bắt chuột trên vùng hiển thị màn hình Host.
        ScreenView.MouseMove += OnScreenMouseMove;
        ScreenView.MouseDown += OnScreenMouseDown;
        ScreenView.MouseUp += OnScreenMouseUp;
        ScreenView.MouseWheel += OnScreenMouseWheel;
        ScreenView.LostMouseCapture += (_, _) => _mouse?.ReleaseAll();
        ScreenView.KeyAction += OnScreenKeyAction;
        Deactivated += (_, _) =>
        {
            _mouse?.ReleaseAll();
            ScreenView.ReleaseAllKeys();
        };
    }

    /// <summary>US14: TLS + TOFU cho cả kênh 5000/5001/5002; hộp thoại luôn mở trên UI thread.</summary>
    private TlsTransportFactory CreateTlsTransportFactory() => new(
        knownHosts: _knownHosts,
        trustPrompt: async (prompt, _) =>
        {
            DispatcherOperation<bool?> operation = Dispatcher.InvokeAsync(() =>
            {
                var dialog = TlsFingerprintDialog.ForFirstConnection(prompt.Host, prompt.Fingerprint);
                if (IsLoaded)
                {
                    dialog.Owner = this;
                }

                return dialog.ShowDialog();
            });
            return await operation == true;
        },
        mismatchNotifier: async mismatch =>
        {
            DispatcherOperation operation = Dispatcher.InvokeAsync(() =>
            {
                var dialog = TlsFingerprintDialog.ForMismatch(
                    mismatch.Host, mismatch.StoredFingerprint, mismatch.ReceivedFingerprint, _knownHosts);
                if (IsLoaded)
                {
                    dialog.Owner = this;
                }

                dialog.ShowDialog();
            });
            await operation;
        });

    private async Task ConnectAndStreamAsync()
    {
        CancellationToken token = _lifetime.Token;
        _client = new ControllerClient(_transportFactory);
        _processClient = new RemoteProcessClient(_client);
        _screenshotClient = new RemoteScreenshotClient(_client);
        _powerClient = new RemotePowerClient(_client);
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

        _sessionToken = sessionToken;
        _clipboardSync.Reset();
        _clipboardPollTimer.Start();
        // US27 (TV2): báo Host mức chất lượng đang chọn ngay khi vào phiên.
        await SendQualityAsync();

        _frameReceiver = new FrameReceiver(_transportFactory);
        _frameReceiver.FrameReady += OnFrameReady;
        _frameReceiver.MetricsUpdated += metrics => Dispatcher.InvokeAsync(() => UpdateStreamMetrics(metrics));
        _frameReceiver.Disconnected += reason => Dispatcher.InvokeAsync(() =>
        {
            if (!_closing)
            {
                ConnectionStatusText.Text = $"Kênh hình: {reason}";
                FpsText.Text = "FPS: 0";
                BandwidthText.Text = "0.0 KB/s";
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

    // ---------- US27 (TV2): SET_QUALITY 3 mức Thấp / Vừa / Cao ----------

    private async void OnQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        await SendQualityAsync();
    }

    /// <param name="monitor">US28: số màn hình muốn xem; <c>null</c> = giữ màn đang xem.</param>
    private async Task SendQualityAsync(int? monitor = null)
    {
        StreamQualityPreset preset = StreamQualityPreset.FromIndex(QualityComboBox.SelectedIndex);
        QualityStatusText.Text = preset.StatusText;
        if (_closing || _client?.Status != ControllerConnectionStatus.Connected)
        {
            return;
        }

        try
        {
            await _client.SendAsync(preset.ToMessage(monitor), _lifetime.Token);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
        {
            // Mất kết nối: trạng thái đã được ControllerClient báo qua ConnectionError.
        }
    }

    private void UpdateStreamMetrics(StreamMetricsSnapshot metrics)
    {
        if (_closing)
        {
            return;
        }

        FpsText.Text = $"FPS: {metrics.Fps}";
        BandwidthText.Text = string.Create(CultureInfo.InvariantCulture, $"{metrics.KilobytesPerSecond:0.0} KB/s");
    }

    /// <summary>
    /// Nhận khung trên luồng nền. Chỉ giữ khung mới nhất qua <see cref="LatestFrameSlot{T}"/> và tối đa 1 lần vẽ đang chờ trên UI thread,
    /// để UI bận không làm hàng đợi Dispatcher (và RAM) phình ra.
    /// </summary>
    private void OnFrameReady(BitmapSource frame)
    {
        if (_closing || !_uiFrameSlot.Publish(frame))
        {
            return;
        }

        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
        {
            Dispatcher.InvokeAsync(RenderPendingFrame);
        }
    }

    private void RenderPendingFrame()
    {
        Interlocked.Exchange(ref _renderScheduled, 0);
        if (_closing || !_uiFrameSlot.TryTakeLatest(out BitmapSource? frame) || frame is null)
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
        if (message.Type == MessageType.Chat)
        {
            // US25: nguyên payload UTF-8, KHÔNG tách dấu '|'.
            string text = message.GetText();
            Dispatcher.InvokeAsync(() => HandleIncomingChat(text));
            return;
        }

        if (message.Type == MessageType.Clipboard)
        {
            // US26: đồng bộ Clipboard văn bản 2 chiều, nguyên payload UTF-8.
            string text = message.GetText();
            Dispatcher.InvokeAsync(() => ApplyRemoteClipboard(text));
            return;
        }

        if (HostScreenInfo.TryParse(message, out HostScreenInfo info))
        {
            Dispatcher.InvokeAsync(() =>
            {
                _hostScreen = info;
                ResolutionText.Text = info.MonitorCount > 1
                    ? $"Màn hình {info.CurrentMonitor}/{info.MonitorCount} · {info.Width}×{info.Height}"
                    : $"Độ phân giải Host: {info.Width}×{info.Height}";
                UpdateMonitorChoices(info);
            });
        }
    }

    private void HandleIncomingChat(string text)
    {
        if (_closing)
        {
            return;
        }

        _chatMessages.Add(new ChatMessageItem("Host", text, DateTime.Now, isFromSelf: false));
        if (_chatWindow is not { IsVisible: true })
        {
            SetChatUnread(true);
        }
    }

    private void SetChatUnread(bool hasUnread)
    {
        _chatHasUnread = hasUnread;
        if (hasUnread)
        {
            _chatBlinkVisible = true;
            ChatUnreadBadge.Visibility = Visibility.Visible;
            if (!_chatBlinkTimer.IsEnabled)
            {
                _chatBlinkTimer.Start();
            }
        }
        else
        {
            _chatBlinkTimer.Stop();
            _chatBlinkVisible = false;
            ChatUnreadBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnChatClick(object sender, RoutedEventArgs e)
    {
        if (_client?.Status != ControllerConnectionStatus.Connected)
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi mở Chat.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SetChatUnread(false);
        if (_chatWindow is null)
        {
            _chatWindow = new ChatWindow($"Chat với Host ({_hostIp})", _chatMessages, SendChatAsync)
            {
                Owner = this
            };
        }

        if (!_chatWindow.IsVisible)
        {
            _chatWindow.Show();
        }

        _chatWindow.Activate();
    }

    private async Task SendChatAsync(string text)
    {
        if (_client is not { Status: ControllerConnectionStatus.Connected } client)
        {
            throw new InvalidOperationException("Chưa kết nối với Host.");
        }

        await client.SendAsync(ProtocolMessage.FromText(MessageType.Chat, text), _lifetime.Token);
        _chatMessages.Add(new ChatMessageItem("Bạn", text, DateTime.Now, isFromSelf: true));
    }

    // ---------- US26 (TV3): Đồng bộ Clipboard 2 chiều & Gửi văn bản tiếng Việt (TYPE_TEXT) ----------

    private void OnClipboardSyncToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || ClipboardSyncCheckBox is null)
        {
            return;
        }

        bool enabled = ClipboardSyncCheckBox.IsChecked == true;
        _clipboardSync.IsEnabled = enabled;
    }

    private async Task PollAndSendClipboardAsync()
    {
        if (_closing ||
            _clipboardPollInFlight ||
            _client?.Status != ControllerConnectionStatus.Connected ||
            !_clipboardSync.IsEnabled)
        {
            return;
        }

        _clipboardPollInFlight = true;
        try
        {
            string? text = null;
            try
            {
                if (Clipboard.ContainsText())
                {
                    text = Clipboard.GetText();
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return;
            }

            if (_clipboardSync.ShouldSendLocalText(text))
            {
                await _client.SendAsync(ProtocolMessage.FromText(MessageType.Clipboard, text!), _lifetime.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            _clipboardPollInFlight = false;
        }
    }

    private void ApplyRemoteClipboard(string text)
    {
        if (_closing)
        {
            return;
        }

        try
        {
            _clipboardSync.ApplyRemoteText(text, value => Clipboard.SetText(value));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }

    private void OnTypeTextClick(object sender, RoutedEventArgs e)
    {
        if (_client?.Status != ControllerConnectionStatus.Connected)
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi gửi văn bản.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new TypeTextDialog(SendTypeTextAsync)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private async Task SendTypeTextAsync(string text)
    {
        if (_client is not { Status: ControllerConnectionStatus.Connected } client)
        {
            throw new InvalidOperationException("Chưa kết nối với Host.");
        }

        await client.SendAsync(ProtocolMessage.FromText(MessageType.TypeText, text), _lifetime.Token);
    }

    // ---------- US28 (TV2): chọn màn hình của Host ----------

    private bool _updatingMonitorChoices;

    /// <summary>Đồng bộ ComboBox Màn hình theo SCREEN_INFO (không gửi lệnh ngược lại Host).</summary>
    private void UpdateMonitorChoices(HostScreenInfo info)
    {
        _updatingMonitorChoices = true;
        try
        {
            if (MonitorComboBox.Items.Count != info.MonitorCount)
            {
                MonitorComboBox.Items.Clear();
                for (int i = 1; i <= info.MonitorCount; i++)
                {
                    MonitorComboBox.Items.Add($"Màn hình {i}");
                }
            }

            MonitorComboBox.SelectedIndex = info.CurrentMonitor - 1;
            Visibility visibility = info.MonitorCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            MonitorComboBox.Visibility = visibility;
            MonitorLabel.Visibility = visibility;
        }
        finally
        {
            _updatingMonitorChoices = false;
        }
    }

    private async void OnMonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingMonitorChoices || MonitorComboBox.SelectedIndex < 0 || _hostScreen is not { } host)
        {
            return;
        }

        int monitor = MonitorComboBox.SelectedIndex + 1;
        if (monitor == host.CurrentMonitor)
        {
            return;
        }

        // Nhả nút chuột đang giữ trước khi đổi màn hình để Host không bị kẹt kéo thả giữa 2 màn.
        _mouse?.ReleaseAll();
        await SendQualityAsync(monitor);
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

    private async void OnScreenKeyAction(ushort virtualKey, bool isDown)
    {
        if (_client is not { Status: ControllerConnectionStatus.Connected } client)
        {
            return;
        }

        try
        {
            var msg = ProtocolMessage.FromText(
                isDown ? MessageType.KeyPress : MessageType.KeyRelease,
                virtualKey.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await client.SendAsync(msg);
        }
        catch
        {
            // Ignore send errors if connection is closing.
        }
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
            ControllerConnectionStatus.Connecting => $"TLS · {_hostIp}:5000 (Đang kết nối...)",
            ControllerConnectionStatus.AwaitingAuthentication or ControllerConnectionStatus.Authenticating =>
                $"TLS · {_hostIp}:5000 (Đang xác thực...)",
            ControllerConnectionStatus.WaitingForPermission => $"TLS · {_hostIp}:5000 (Chờ chủ máy cho phép...)",
            ControllerConnectionStatus.Connected => $"TLS · {_hostIp}:5000 (Đã kết nối)",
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
        BandwidthText.Text = "-- KB/s";
        PingText.Text = "Ping: -- ms";

        if (!_reconnecting && _sessionToken is not null && AutoReconnectService.ShouldAutoReconnect(message))
        {
            _ = RunAutoReconnectAsync();
        }
    }

    private async Task RunAutoReconnectAsync()
    {
        if (_closing || _reconnecting)
        {
            return;
        }

        _reconnecting = true;
        _mouse?.ReleaseAll();
        ScreenView.ReleaseAllKeys();
        ReconnectOverlay.Visibility = Visibility.Visible;
        ReconnectSubtitleText.Text = "Vui lòng chờ hoặc kiểm tra kết nối mạng LAN / Wi-Fi.";

        try
        {
            bool reconnected = await _autoReconnect.TryReconnectAsync(
                async (_, ct) =>
                {
                    await ResetConnectionsForReconnectAsync();
                    return await ConnectAndStreamInternalAsync(showFatalError: false, ct);
                },
                (attempt, max) => Dispatcher.InvokeAsync(() =>
                {
                    if (!_closing)
                    {
                        string text = AutoReconnectService.FormatRetryMessage(attempt, max);
                        ReconnectStatusText.Text = text;
                        ConnectionStatusText.Text = text;
                    }
                }),
                _lifetime.Token);

            if (_closing)
            {
                return;
            }

            if (reconnected)
            {
                ReconnectOverlay.Visibility = Visibility.Collapsed;
            }
            else
            {
                string failedText = $"Không thể kết nối lại sau {_autoReconnect.MaxAttempts} lần thử.";
                ReconnectStatusText.Text = failedText;
                ReconnectSubtitleText.Text = "Bạn có thể đóng phiên và kết nối lại thủ công.";
                ConnectionStatusText.Text = failedText;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _reconnecting = false;
        }
    }

    private async Task ResetConnectionsForReconnectAsync()
    {
        if (_mouse is not null)
        {
            await _mouse.DisposeAsync();
            _mouse = null;
        }

        if (_processClient is not null)
        {
            await _processClient.DisposeAsync();
            _processClient = null;
        }

        _screenshotClient = null;
        _powerClient = null;

        if (_frameReceiver is not null)
        {
            await _frameReceiver.DisposeAsync();
            _frameReceiver = null;
        }

        if (_client is not null)
        {
            await _client.DisposeAsync();
            _client = null;
        }
    }

    private async Task<bool> ConnectAndStreamInternalAsync(bool showFatalError, CancellationToken token)
    {
        _client = new ControllerClient(_transportFactory);
        _processClient = new RemoteProcessClient(_client);
        _screenshotClient = new RemoteScreenshotClient(_client);
        _powerClient = new RemotePowerClient(_client);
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
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or ArgumentException)
        {
            if (showFatalError)
            {
                ShowFatalError(ex.Message);
            }

            return false;
        }

        _sessionToken = sessionToken;
        await SendQualityAsync();

        _frameReceiver = new FrameReceiver(_transportFactory);
        _frameReceiver.FrameReady += OnFrameReady;
        _frameReceiver.MetricsUpdated += metrics => Dispatcher.InvokeAsync(() => UpdateStreamMetrics(metrics));
        _frameReceiver.Disconnected += reason => Dispatcher.InvokeAsync(() =>
        {
            if (!_closing)
            {
                ConnectionStatusText.Text = $"Kênh hình: {reason}";
                FpsText.Text = "FPS: 0";
                BandwidthText.Text = "0.0 KB/s";
            }
        });

        try
        {
            await _frameReceiver.StartAsync(_hostIp, FrameReceiver.DefaultPort, sessionToken, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException)
        {
            ConnectionStatusText.Text = ex.Message;
        }

        return true;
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
        _uiFrameSlot.Dispose();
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

        // US15: gửi DISCONNECT|Controller đã ngắt kết nối qua kênh 5000 trước khi đóng 3 kênh.
        if (_client is not null && _client.Status == ControllerConnectionStatus.Connected)
        {
            await _client.DisconnectAsync();
        }

        _processManagerWindow?.Close();
        _processManagerWindow = null;
        _sharedDirectoryWindow?.Close();
        _sharedDirectoryWindow = null;
        _fileTransferWindow?.Close();
        _fileTransferWindow = null;
        _clipboardPollTimer.Stop();
        _clipboardSync.Reset();
        SetChatUnread(false);
        _chatWindow?.ForceClose();
        _chatWindow = null;
        _sessionToken = null;
        if (_processClient is not null)
        {
            await _processClient.DisposeAsync();
        }

        _processClient = null;
        _screenshotClient = null;
        _powerClient = null;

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

    private bool _isFullscreen;
    private WindowStyle _savedWindowStyle;
    private WindowState _savedWindowState;
    private ResizeMode _savedResizeMode;

    private void OnToggleFullscreenClick(object sender, RoutedEventArgs e)
    {
        ToggleFullscreen();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            e.Handled = true;
            ToggleFullscreen();
            return;
        }

        // US29: phím tắt Ctrl+Shift+S để chụp ảnh màn hình gốc nhanh.
        if (e.Key == Key.S &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            OnScreenshotClick(this, new RoutedEventArgs());
            return;
        }

        if (e.Key == Key.Escape && _isFullscreen)
        {
            e.Handled = true;
            ToggleFullscreen();
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void ToggleFullscreen()
    {
        if (!_isFullscreen)
        {
            _savedWindowStyle = WindowStyle;
            _savedWindowState = WindowState;
            _savedResizeMode = ResizeMode;

            ToolbarBorder.Visibility = Visibility.Collapsed;
            StatusBarBorder.Visibility = Visibility.Collapsed;
            ViewportBorder.Padding = new Thickness(0);

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            FullscreenButton.Content = "Thoát toàn màn hình (F11)";
            _isFullscreen = true;
        }
        else
        {
            ToolbarBorder.Visibility = Visibility.Visible;
            StatusBarBorder.Visibility = Visibility.Visible;
            ViewportBorder.Padding = new Thickness(16);

            WindowStyle = _savedWindowStyle;
            ResizeMode = _savedResizeMode;
            WindowState = _savedWindowState;
            FullscreenButton.Content = "Toàn màn hình (F11)";
            _isFullscreen = false;
        }
    }

    private void OnFeaturePendingClick(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            "Tính năng này đang phát triển (Sprint 3).",
            "Thông báo",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void OnFileTransferClick(object sender, RoutedEventArgs e)
    {
        ControllerClient? client = _client;
        string? sessionToken = client?.SessionToken;
        if (client?.Status != ControllerConnectionStatus.Connected ||
            string.IsNullOrWhiteSpace(sessionToken))
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi gửi tệp.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_fileTransferWindow is { IsVisible: true })
        {
            _fileTransferWindow.Activate();
            return;
        }

        _fileTransferWindow = new FileTransferWindow(_hostIp, sessionToken, _transportFactory)
        {
            Owner = this
        };
        _fileTransferWindow.Closed += (_, _) => _fileTransferWindow = null;
        _fileTransferWindow.Show();
    }

    private void OnPowerMenuClick(object sender, RoutedEventArgs e)
    {
        if (PowerMenuButton.ContextMenu is not { } menu)
        {
            return;
        }

        menu.PlacementTarget = PowerMenuButton;
        menu.IsOpen = true;
    }

    private async void OnPowerActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag })
        {
            return;
        }

        string[] command = tag.Split('|');
        if (command.Length != 2 ||
            !int.TryParse(command[1], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int delaySeconds))
        {
            return;
        }

        string action = command[0] switch
        {
            "SHUTDOWN" => "tắt máy",
            "RESTART" => "khởi động lại",
            _ => string.Empty
        };
        if (action.Length == 0)
        {
            return;
        }

        if (!EnsurePowerClientConnected())
        {
            return;
        }

        string schedule = $"lên lịch {action} Host sau {delaySeconds} giây";
        if (MessageBox.Show(
                this,
                $"Bạn sắp {schedule}. Bạn có muốn tiếp tục?",
                "Xác nhận lệnh nguồn",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                $"Xác nhận lần cuối: {schedule}?",
                "Xác nhận lần hai",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (command[0] == "SHUTDOWN")
            {
                await _powerClient!.ScheduleShutdownAsync(delaySeconds, _lifetime.Token);
            }
            else
            {
                await _powerClient!.ScheduleRestartAsync(delaySeconds, _lifetime.Token);
            }

            MessageBox.Show(
                this,
                $"Host đã xác nhận lệnh {action} sau {delaySeconds} giây.",
                "Lệnh nguồn đã được lên lịch",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            ShowPowerError(ex.Message);
        }
    }

    private async void OnPowerCancelClick(object sender, RoutedEventArgs e)
    {
        if (!EnsurePowerClientConnected() ||
            MessageBox.Show(
                this,
                "Gửi yêu cầu hủy lệnh tắt máy/khởi động lại đang chờ trên Host?",
                "Xác nhận hủy lệnh",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _powerClient!.CancelAsync(_lifetime.Token);
            MessageBox.Show(
                this,
                "Host đã xác nhận yêu cầu hủy lệnh.",
                "Đã gửi yêu cầu hủy",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            ShowPowerError(ex.Message);
        }
    }

    private bool EnsurePowerClientConnected()
    {
        if (_client?.Status == ControllerConnectionStatus.Connected && _powerClient is not null)
        {
            return true;
        }

        MessageBox.Show(
            this,
            "Hãy kết nối và xác thực với Host trước khi gửi lệnh nguồn.",
            "Chưa kết nối",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return false;
    }

    private void ShowPowerError(string message)
    {
        MessageBox.Show(
            this,
            $"Host không thể thực hiện lệnh nguồn: {message}",
            "Lỗi lệnh nguồn",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private async void OnScreenshotClick(object sender, RoutedEventArgs e)
    {
        if (_client?.Status != ControllerConnectionStatus.Connected || _screenshotClient is null)
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi chụp ảnh màn hình.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            string? lastDirectory = AppSettingsStore.LoadLastScreenshotDirectory();
            string defaultDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrWhiteSpace(defaultDirectory) || !Directory.Exists(defaultDirectory))
            {
                defaultDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }

            var dialog = new OpenFolderDialog
            {
                Title = "Chọn thư mục lưu ảnh chụp màn hình",
                InitialDirectory = !string.IsNullOrWhiteSpace(lastDirectory) && Directory.Exists(lastDirectory)
                    ? lastDirectory
                    : defaultDirectory
            };
            if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                return;
            }

            AppSettingsStore.SaveLastScreenshotDirectory(dialog.FolderName);
            SavedScreenshot screenshot = await _screenshotClient.CaptureAndSaveAsync(dialog.FolderName, _lifetime.Token);
            MessageBoxResult openFolder = MessageBox.Show(
                this,
                $"Đã lưu ảnh {screenshot.Width}×{screenshot.Height} tại:\n{screenshot.Path}\n\nMở thư mục lưu?",
                "Chụp ảnh màn hình thành công",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (openFolder == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Path.GetDirectoryName(screenshot.Path)!,
                    UseShellExecute = true
                });
            }
        }
        catch (OperationCanceledException) when (_closing)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException or JsonException or Win32Exception or SecurityException)
        {
            MessageBox.Show(
                this,
                $"Không thể chụp hoặc lưu ảnh màn hình: {ex.Message}",
                "Lỗi chụp ảnh",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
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

    private void OnSharedDirectoryClick(object sender, RoutedEventArgs e)
    {
        if (_client?.Status != ControllerConnectionStatus.Connected ||
            _sessionToken is null)
        {
            MessageBox.Show(
                this,
                "Hãy kết nối và xác thực với Host trước khi duyệt thư mục chia sẻ.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_sharedDirectoryWindow is { IsVisible: true })
        {
            _sharedDirectoryWindow.Activate();
            return;
        }

        var browser = new SharedDirectoryBrowser(_transportFactory);
        _sharedDirectoryWindow = new SharedDirectoryBrowserWindow(_hostIp, _sessionToken, browser)
        {
            Owner = this
        };
        _sharedDirectoryWindow.Closed += (_, _) => _sharedDirectoryWindow = null;
        _sharedDirectoryWindow.Show();
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
