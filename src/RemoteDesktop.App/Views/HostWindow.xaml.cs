using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteDesktop.Core.Logging;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Files;
using RemoteDesktop.Host.Input;
using RemoteDesktop.Host.Server;
using RemoteDesktop.Host.SystemOps;
using RemoteDesktop.App.Views.Panels;

namespace RemoteDesktop.App.Views;

public partial class HostWindow : Window
{
    private static readonly string[] VirtualAdapterKeywords =
    [
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v",
        "vethernet", "wsl", "tailscale", "zerotier", "loopback", "tunnel"
    ];

    private readonly ObservableCollection<string> _logs = new();
    private readonly ITransportFactory? _transportFactory;
    private readonly X509Certificate2? _hostCertificate;
    private readonly string? _startupError;
    private readonly string _fingerprint = string.Empty;
    private readonly SemaphoreSlim _serverLock = new(1, 1);
    private readonly AuthRateLimiter _rateLimiter = new();
    private string _currentPassword = string.Empty;
    private string _sharedFolder;
    private bool _isConnected;
    private HostServer? _hostServer;
    private VideoStreamServer? _videoServer;
    private FileChannelServer? _fileServer;
    // US28 (TV2): màn hình đang stream/điều khiển; chuột tính tọa độ theo đúng màn đó.
    private readonly DisplaySelection _display = new();
    private readonly MouseCommandHandler _mouseHandler;
    private readonly KeyboardCommandHandler _keyboardHandler = new(new Win32InputSimulator());
    private readonly SessionLogger _sessionLogger = new();
    private HostOverlayWindow? _overlayWindow;
    private readonly ObservableCollection<ChatMessageItem> _chatMessages = new();
    private ChatWindow? _chatWindow;
    private readonly DispatcherTimer _chatBlinkTimer;
    private bool _chatHasUnread;
    private bool _chatBlinkVisible;
    private string _connectedControllerIp = string.Empty;
    private readonly Win32InputSimulator _inputSimulator = new();
    private readonly ClipboardSyncService _clipboardSync = new();
    private readonly DispatcherTimer _clipboardPollTimer;
    private bool _clipboardPollInFlight;

    public HostWindow()
    {
        _mouseHandler = new MouseCommandHandler(_inputSimulator, () => _display.Current.Bounds);
        InitializeComponent();
        _clipboardPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _clipboardPollTimer.Tick += async (_, _) => await PollAndSendClipboardAsync();
        _chatBlinkTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _chatBlinkTimer.Tick += (_, _) =>
        {
            if (!_chatHasUnread)
            {
                _chatBlinkTimer.Stop();
                HostChatUnreadBadge.Visibility = Visibility.Collapsed;
                return;
            }

            _chatBlinkVisible = !_chatBlinkVisible;
            HostChatUnreadBadge.Visibility = _chatBlinkVisible ? Visibility.Visible : Visibility.Collapsed;
        };

        SessionLogList.ItemsSource = _logs;
        _sharedFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "RemoteDesktopMini",
            "Shared");

        // US14: sinh/nạp chứng chỉ tự ký; lỗi thì không mở cổng (không bao giờ hạ xuống TCP thuần).
        try
        {
            _hostCertificate = SelfSignedCertGenerator.LoadOrCreate();
            _fingerprint = SelfSignedCertGenerator.GetSha256Fingerprint(_hostCertificate);
            _transportFactory = new TlsTransportFactory(serverCertificate: _hostCertificate);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            _startupError = $"Không tạo/nạp được chứng chỉ TLS: {ex.Message}";
        }

        InitializeHostSession();
        _mouseHandler.LogMessage += AppendLog;
        Loaded += async (_, _) => await StartServersAsync();
        Closed += async (_, _) =>
        {
            await StopServersAsync();
            _hostCertificate?.Dispose();
        };
    }

    // ---------- US09 (TV2): chạy kênh điều khiển 5000 + kênh hình 5001 ----------

    private async Task StartServersAsync()
    {
        if (_transportFactory is null)
        {
            AppendLog(_startupError ?? "Chưa có chứng chỉ TLS nên không mở cổng.");
            UpdateConnectionStatus(isConnected: false, statusText: "Lỗi chứng chỉ TLS");
            return;
        }

        await _serverLock.WaitAsync();
        try
        {
            try
            {
                Directory.CreateDirectory(_sharedFolder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppendLog($"Không tạo được thư mục chia sẻ '{_sharedFolder}': {ex.Message}");
            }

            _fileServer = new FileChannelServer(
                _transportFactory!,
                AskFileTransferPermissionAsync,
                sharedRootProvider: () => _sharedFolder,
                requestDownloadPermission: AskFileDownloadPermissionAsync);
            _fileServer.LogMessage += AppendLog;
            await _fileServer.StartAsync();
            _videoServer = VideoStreamServer.ForDisplay(_transportFactory!, _display);
            _videoServer.LogMessage += AppendLog;
            await _videoServer.StartAsync();
            await StartControlServerLockedAsync();
            AppendLog("Đã mở cổng 5000 (điều khiển), 5001 (hình ảnh) và 5002 (truyền tệp).");
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            AppendLog($"Không mở được cổng 5000/5001/5002: {ex.Message}. Có thể một Host khác đang chạy.");
            if (_hostServer is not null)
            {
                await _hostServer.DisposeAsync();
                _hostServer = null;
            }

            if (_videoServer is not null)
            {
                await _videoServer.DisposeAsync();
                _videoServer = null;
            }

            if (_fileServer is not null)
            {
                await _fileServer.DisposeAsync();
                _fileServer = null;
            }

            UpdateConnectionStatus(isConnected: false, statusText: "Lỗi mở cổng");
        }
        finally
        {
            _serverLock.Release();
        }
    }

    private async Task StartControlServerLockedAsync()
    {
        var sessionHandler = new ControlSessionHandler(_currentPassword, AskPermissionAsync, _rateLimiter);
        var server = new HostServer(_transportFactory!, sessionHandler);
        var processService = new ProcessService();
        var screenshotService = new ScreenshotService();
        var powerService = new PowerService();
        server.LogMessage += AppendLog;
        server.ConnectionError += ex => AppendLog($"Lỗi kết nối: {ex.Message}");
        powerService.LogMessage += AppendLog;
        server.SessionAuthenticated += OnSessionAuthenticated;
        server.SessionEnded += OnSessionEnded;

        // US12 (TV2): báo độ phân giải vật lý ngay sau AUTH_OK và thực thi gói chuột bằng SendInput.
        // US28: SCREEN_INFO|rộng|cao|màn đang xem|số màn theo màn hình đang chọn.
        server.ScreenInfoProvider = _display.CreateScreenInfo;
        server.MessageResponseHandler = async (controller, message, cancellationToken) =>
        {
            if (message.Type == MessageType.SetQuality)
            {
                return HandleSetQuality(message);
            }

            ProtocolMessage? response = await processService
                .HandleAsync(controller, message, cancellationToken)
                .ConfigureAwait(false);
            response ??= await screenshotService
                .HandleAsync(controller, message, cancellationToken)
                .ConfigureAwait(false);
            return response ?? await powerService
                .HandleAsync(controller, message, cancellationToken)
                .ConfigureAwait(false);
        };
        server.MessageHandler = (_, message, _) =>
        {
            if (message.Type == MessageType.Chat)
            {
                // US25: nguyên payload UTF-8, KHÔNG tách dấu '|'.
                string text = message.GetText();
                Dispatcher.InvokeAsync(() => HandleIncomingChat(text));
            }
            else if (message.Type == MessageType.Clipboard)
            {
                // US26: đồng bộ Clipboard văn bản 2 chiều, nguyên payload UTF-8.
                string text = message.GetText();
                Dispatcher.InvokeAsync(() => ApplyRemoteClipboard(text));
            }
            else if (message.Type == MessageType.TypeText)
            {
                // US26: ghi Clipboard (chống vọng ngược) rồi mô phỏng Ctrl+V để dán tiếng Việt có dấu.
                string text = message.GetText();
                Dispatcher.InvokeAsync(() => HandleIncomingTypeText(text));
            }
            else if (MouseCommandHandler.IsMouseMessage(message.Type))
            {
                _mouseHandler.Handle(message);
            }
            else if (KeyboardCommandHandler.IsKeyboardMessage(message.Type))
            {
                _keyboardHandler.Handle(message);
            }

            return Task.CompletedTask;
        };
        await server.StartAsync();
        _hostServer = server;
    }

    /// <summary>
    /// US27 + US28 (TV2): áp dụng chất lượng / scale / FPS và (nếu có trường thứ 4) đổi màn hình,
    /// rồi trả lại <c>SCREEN_INFO</c> mới để Controller quy đổi chuột theo đúng màn đang xem.
    /// </summary>
    private ProtocolMessage? HandleSetQuality(ProtocolMessage message)
    {
        if (!StreamQuality.TryParse(message, out StreamQuality quality))
        {
            AppendLog("Bỏ qua gói SET_QUALITY sai định dạng.");
            return null;
        }

        if (quality.Monitor is { } monitor && !_display.TrySelect(monitor))
        {
            AppendLog($"Host không có Màn hình {monitor}, giữ màn hình đang xem.");
        }

        _videoServer?.SetQuality(quality);
        return _display.CreateScreenInfo();
    }

    /// <summary>Dừng rồi mở lại kênh 5000 — dùng khi đổi mật khẩu hoặc chủ máy bấm Ngắt kết nối.</summary>
    private async Task RestartControlServerAsync()
    {
        await _serverLock.WaitAsync();
        try
        {
            if (_hostServer is not null)
            {
                await _hostServer.DisposeAsync();
                _hostServer = null;
            }

            if (_videoServer is not null)
            {
                await StartControlServerLockedAsync();
            }
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            AppendLog($"Không mở lại được cổng 5000: {ex.Message}");
        }
        finally
        {
            _serverLock.Release();
        }
    }

    private async Task StopServersAsync()
    {
        await _serverLock.WaitAsync();
        try
        {
            if (_hostServer is not null)
            {
                await _hostServer.DisposeAsync();
                _hostServer = null;
            }

            if (_videoServer is not null)
            {
                await _videoServer.DisposeAsync();
                _videoServer = null;
            }

            if (_fileServer is not null)
            {
                await _fileServer.DisposeAsync();
                _fileServer = null;
            }
        }
        finally
        {
            _serverLock.Release();
        }
    }

    /// <summary>
    /// US05: hộp thoại Cho phép / Từ chối có đếm ngược 30 giây. Từ chối, đóng hộp thoại,
    /// hết giờ hoặc bị hủy (Controller ngắt / Host dừng) đều trả <c>false</c> → Host gửi <c>REJECTED</c>.
    /// </summary>
    private async Task<bool> AskPermissionAsync(IPEndPoint controller, CancellationToken cancellationToken)
    {
        using var request = new PermissionRequest(PermissionRequest.DefaultTimeout, cancellationToken);

        PermissionOutcome outcome = await await Dispatcher.InvokeAsync(async () =>
        {
            AppendLog($"Controller {controller.Address} yêu cầu kết nối, đang chờ chủ máy cho phép (tối đa 30 giây)...");
            var dialog = new PermissionPromptDialog(request, controller.Address.ToString());
            if (IsLoaded)
            {
                dialog.Owner = this;
            }

            dialog.Show();
            dialog.Activate();

            PermissionOutcome result = await request.Outcome;
            dialog.Close();
            return result;
        });

        AppendLog(outcome switch
        {
            PermissionOutcome.Allowed => "Chủ máy đã cho phép.",
            PermissionOutcome.Denied => "Chủ máy đã từ chối.",
            PermissionOutcome.TimedOut => "Quá 30 giây không phản hồi, tự động từ chối.",
            _ => "Yêu cầu kết nối đã bị hủy (Controller ngắt kết nối)."
        });

        return outcome == PermissionOutcome.Allowed;
    }

    private async Task<bool> AskFileTransferPermissionAsync(
        IPEndPoint controller,
        FileTransferOffer offer,
        CancellationToken cancellationToken)
    {
        return await AskFilePermissionAsync(controller, offer, isDownload: false, cancellationToken);
    }

    private async Task<bool> AskFileDownloadPermissionAsync(
        IPEndPoint controller,
        FileTransferOffer offer,
        CancellationToken cancellationToken)
    {
        return await AskFilePermissionAsync(controller, offer, isDownload: true, cancellationToken);
    }

    private async Task<bool> AskFilePermissionAsync(
        IPEndPoint controller,
        FileTransferOffer offer,
        bool isDownload,
        CancellationToken cancellationToken)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        FileOfferPromptDialog? dialog = null;
        await Dispatcher.InvokeAsync(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                decision.TrySetResult(false);
                return;
            }

            string action = isDownload ? "tải từ Host" : "gửi đến Host";
            AppendLog($"Controller {controller.Address} yêu cầu {action} {offer.FileName} ({offer.Length} byte).");
            dialog = new FileOfferPromptDialog(controller, offer, isDownload) { Owner = this };
            dialog.DecisionMade += allowed => decision.TrySetResult(allowed);
            dialog.Closed += (_, _) => decision.TrySetResult(false);
            dialog.Show();
        });

        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (dialog?.IsVisible == true)
                {
                    dialog.Close();
                }

                decision.TrySetResult(false);
            })));

        return await decision.Task.ConfigureAwait(false);
    }

    private void OnSessionAuthenticated(IPEndPoint controller, string sessionToken)
    {
        _videoServer?.SetSessionToken(sessionToken);
        _fileServer?.SetSessionToken(sessionToken);
        Dispatcher.InvokeAsync(() =>
            UpdateConnectionStatus(isConnected: true, statusText: $"Đang được điều khiển bởi {controller.Address}"));
    }

    private void OnSessionEnded(IPEndPoint controller)
    {
        _videoServer?.SetSessionToken(null);
        _fileServer?.SetSessionToken(null);
        AppendLog($"Phiên với {controller.Address} đã kết thúc.");
        Dispatcher.InvokeAsync(() => UpdateConnectionStatus(isConnected: false, statusText: "Đang chờ kết nối"));
    }

    private void InitializeHostSession()
    {
        string lanIp = GetLocalLanIPv4();
        IpAddressText.Text = lanIp;

        RegeneratePassword(logChange: false);
        SharedFolderText.Text = _sharedFolder;
        UpdateConnectionStatus(isConnected: false, statusText: "Đang chờ kết nối");

        AppendLog($"Khởi tạo chế độ Host trên IP {lanIp}:5000");
        if (_fingerprint.Length > 0)
        {
            FingerprintText.Text = _fingerprint;
            FingerprintText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1E40AF"));
            AppendLog("TLS 1.2/1.3 đã bật cho cổng 5000/5001. Hãy đọc vân tay SHA-256 cho người điều khiển đối chiếu.");
        }
        else
        {
            FingerprintText.Text = _startupError ?? "Chưa có chứng chỉ TLS";
            FingerprintText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
        }
        AppendLog("Đang chờ Controller kết nối...");
    }

    private void RegeneratePassword(bool logChange)
    {
        _currentPassword = PasswordHelper.GeneratePassword();
        PasswordText.Text = _currentPassword;

        if (logChange)
        {
            AppendLog("Đã tạo mật khẩu phiên mới.");
        }
    }

    public void UpdateConnectionStatus(bool isConnected, string statusText)
    {
        _isConnected = isConnected;
        StatusPillText.Text = statusText;

        if (isConnected)
        {
            StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DCFCE7"));
            StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"));
            StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#166534"));

            _connectedControllerIp = statusText.Replace("Đang được điều khiển bởi ", string.Empty);
            _clipboardSync.Reset();
            _clipboardPollTimer.Start();
            if (_overlayWindow is null)
            {
                _overlayWindow = new HostOverlayWindow(_connectedControllerIp);
                _overlayWindow.DisconnectRequested += () => OnDisconnectClick(this, new RoutedEventArgs());
                _overlayWindow.Show();
            }
        }
        else
        {
            StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF3C7"));
            StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
            StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E"));

            _connectedControllerIp = string.Empty;
            _clipboardPollTimer.Stop();
            _clipboardSync.Reset();
            SetChatUnread(false);
            _chatWindow?.ForceClose();
            _chatWindow = null;
            _chatMessages.Clear();

            _overlayWindow?.Close();
            _overlayWindow = null;
        }
    }

    private void OnClipboardSyncToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || HostClipboardSyncCheckBox is null)
        {
            return;
        }

        bool enabled = HostClipboardSyncCheckBox.IsChecked == true;
        _clipboardSync.IsEnabled = enabled;
        AppendLog(enabled ? "Đã bật đồng bộ Clipboard 2 chiều." : "Đã tắt đồng bộ Clipboard 2 chiều.");
    }

    private async Task PollAndSendClipboardAsync()
    {
        if (_clipboardPollInFlight || !_isConnected || _hostServer is null || !_clipboardSync.IsEnabled)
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
                await _hostServer.SendToActiveSessionAsync(ProtocolMessage.FromText(MessageType.Clipboard, text!));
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
        try
        {
            _clipboardSync.ApplyRemoteText(text, value => Clipboard.SetText(value));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            AppendLog("Không ghi được Clipboard (đang bị ứng dụng khác khóa).");
        }
    }

    private async void HandleIncomingTypeText(string text)
    {
        try
        {
            // Tách việc ghi Clipboard trên UI thread và chờ ngắn trước khi gửi Ctrl+V để ứng dụng đích nhận kịp.
            bool valid = _clipboardSync.HandleTypeText(
                text,
                value => Clipboard.SetText(value),
                new Win32NoOpKeyboard());
            if (!valid)
            {
                AppendLog("Bỏ qua gói TYPE_TEXT rỗng hoặc vượt giới hạn 64 KB.");
                return;
            }

            await Task.Delay(50);
            ClipboardSyncService.SendCtrlV(_inputSimulator);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            AppendLog("Không thể dán TYPE_TEXT vì Clipboard đang bị khóa.");
        }
        catch (Exception ex)
        {
            AppendLog($"Lỗi xử lý TYPE_TEXT: {ex.Message}");
        }
    }

    private sealed class Win32NoOpKeyboard : IKeyboardSimulator
    {
        public void KeyDown(ushort virtualKey) { }

        public void KeyUp(ushort virtualKey) { }
    }

    private void HandleIncomingChat(string text)
    {
        _chatMessages.Add(new ChatMessageItem("Controller", text, DateTime.Now, isFromSelf: false));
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
            HostChatUnreadBadge.Visibility = Visibility.Visible;
            if (!_chatBlinkTimer.IsEnabled)
            {
                _chatBlinkTimer.Start();
            }
        }
        else
        {
            _chatBlinkTimer.Stop();
            _chatBlinkVisible = false;
            HostChatUnreadBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnChatClick(object sender, RoutedEventArgs e)
    {
        if (!_isConnected || _hostServer is null)
        {
            MessageBox.Show(
                this,
                "Chưa có Controller nào đang kết nối.",
                "Chưa kết nối",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SetChatUnread(false);
        if (_chatWindow is null)
        {
            string title = string.IsNullOrWhiteSpace(_connectedControllerIp)
                ? "Chat với Controller"
                : $"Chat với Controller ({_connectedControllerIp})";
            _chatWindow = new ChatWindow(title, _chatMessages, SendChatAsync)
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
        if (!_isConnected || _hostServer is null)
        {
            throw new InvalidOperationException("Chưa có Controller nào đang kết nối.");
        }

        bool sent = await _hostServer.SendToActiveSessionAsync(ProtocolMessage.FromText(MessageType.Chat, text));
        if (!sent)
        {
            throw new InvalidOperationException("Phiên kết nối đã đóng.");
        }

        _chatMessages.Add(new ChatMessageItem("Bạn", text, DateTime.Now, isFromSelf: true));
    }

    public void AppendLog(string message)
    {
        _sessionLogger.Log(message);
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (Dispatcher.CheckAccess())
        {
            _logs.Add(entry);
            LogCountText.Text = $"{_logs.Count} sự kiện";
            SessionLogList.ScrollIntoView(entry);
        }
        else
        {
            Dispatcher.InvokeAsync(() =>
            {
                _logs.Add(entry);
                LogCountText.Text = $"{_logs.Count} sự kiện";
                SessionLogList.ScrollIntoView(entry);
            });
        }
    }

    private static string GetLocalLanIPv4()
    {
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                string desc = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (VirtualAdapterKeywords.Any(desc.Contains))
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    if (IPAddress.IsLoopback(ip.Address))
                    {
                        continue;
                    }

                    byte[] bytes = ip.Address.GetAddressBytes();
                    if (bytes[0] == 169 && bytes[1] == 254)
                    {
                        continue;
                    }

                    return ip.Address.ToString();
                }
            }
        }
        catch
        {
            // Fallback to loopback if network enumeration fails.
        }

        return IPAddress.Loopback.ToString();
    }

    private void OnCopyIpClick(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(IpAddressText.Text);
        AppendLog($"Đã sao chép IP: {IpAddressText.Text}");
    }

    private void OnCopyFingerprintClick(object sender, RoutedEventArgs e)
    {
        if (_fingerprint.Length == 0)
        {
            return;
        }

        Clipboard.SetText(_fingerprint);
        AppendLog("Đã sao chép vân tay SHA-256.");
    }

    private void OnCopyPasswordClick(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_currentPassword);
        AppendLog("Đã sao chép mật khẩu phiên.");
    }

    private async void OnChangePasswordClick(object sender, RoutedEventArgs e)
    {
        RegeneratePassword(logChange: true);
        // Mật khẩu nằm trong ControlSessionHandler nên phải mở lại kênh 5000 để áp dụng (phiên đang chạy sẽ bị ngắt).
        await RestartControlServerAsync();
    }

    private void OnSelectSharedFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Chọn thư mục chia sẻ cho phiên Host",
            InitialDirectory = Directory.Exists(_sharedFolder) ? _sharedFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _sharedFolder = dialog.FolderName;
            SharedFolderText.Text = _sharedFolder;
            AppendLog($"Đã đổi thư mục chia sẻ: {_sharedFolder}");
        }
    }

    private async void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_isConnected && _hostServer is not null)
        {
            UpdateConnectionStatus(isConnected: false, statusText: "Đang chờ kết nối");
            AppendLog("Chủ máy đã ngắt kết nối phiên hiện tại.");
            await _hostServer.DisconnectActiveSessionAsync();
        }
        else
        {
            Close();
        }
    }
}
