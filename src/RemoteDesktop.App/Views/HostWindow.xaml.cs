using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Input;
using RemoteDesktop.Host.Server;
using RemoteDesktop.Host.SystemOps;

namespace RemoteDesktop.App.Views;

public partial class HostWindow : Window
{
    private static readonly string[] VirtualAdapterKeywords =
    [
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v",
        "vethernet", "wsl", "tailscale", "zerotier", "loopback", "tunnel"
    ];

    private readonly ObservableCollection<string> _logs = new();
    private readonly ITransportFactory _transportFactory = new TcpTransportFactory();
    private readonly SemaphoreSlim _serverLock = new(1, 1);
    private string _currentPassword = string.Empty;
    private string _sharedFolder;
    private bool _isConnected;
    private HostServer? _hostServer;
    private VideoStreamServer? _videoServer;
    private readonly MouseCommandHandler _mouseHandler = new(new Win32InputSimulator());

    public HostWindow()
    {
        InitializeComponent();

        SessionLogList.ItemsSource = _logs;
        _sharedFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "RemoteDesktopMini",
            "Shared");

        InitializeHostSession();
        _mouseHandler.LogMessage += AppendLog;
        Loaded += async (_, _) => await StartServersAsync();
        Closed += async (_, _) => await StopServersAsync();
    }

    // ---------- US09 (TV2): chạy kênh điều khiển 5000 + kênh hình 5001 ----------

    private async Task StartServersAsync()
    {
        await _serverLock.WaitAsync();
        try
        {
            _videoServer = new VideoStreamServer(_transportFactory);
            _videoServer.LogMessage += AppendLog;
            await _videoServer.StartAsync();
            await StartControlServerLockedAsync();
            AppendLog("Đã mở cổng 5000 (điều khiển) và 5001 (hình ảnh).");
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            AppendLog($"Không mở được cổng 5000/5001: {ex.Message}. Có thể một Host khác đang chạy.");
            UpdateConnectionStatus(isConnected: false, statusText: "Lỗi mở cổng");
        }
        finally
        {
            _serverLock.Release();
        }
    }

    private async Task StartControlServerLockedAsync()
    {
        var sessionHandler = new ControlSessionHandler(_currentPassword, AskPermissionAsync);
        var server = new HostServer(_transportFactory, sessionHandler);
        var processService = new ProcessService();
        var screenshotService = new ScreenshotService();
        var powerService = new PowerService();
        server.LogMessage += AppendLog;
        server.ConnectionError += ex => AppendLog($"Lỗi kết nối: {ex.Message}");
        powerService.LogMessage += AppendLog;
        server.SessionAuthenticated += OnSessionAuthenticated;
        server.SessionEnded += OnSessionEnded;

        // US12 (TV2): báo độ phân giải vật lý ngay sau AUTH_OK và thực thi gói chuột bằng SendInput.
        server.ScreenInfoProvider = MouseCommandHandler.CreateScreenInfo;
        server.MessageResponseHandler = async (controller, message, cancellationToken) =>
        {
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
            if (MouseCommandHandler.IsMouseMessage(message.Type))
            {
                _mouseHandler.Handle(message);
            }

            return Task.CompletedTask;
        };
        await server.StartAsync();
        _hostServer = server;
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

    private void OnSessionAuthenticated(IPEndPoint controller, string sessionToken)
    {
        _videoServer?.SetSessionToken(sessionToken);
        Dispatcher.InvokeAsync(() =>
            UpdateConnectionStatus(isConnected: true, statusText: $"Đang được điều khiển bởi {controller.Address}"));
    }

    private void OnSessionEnded(IPEndPoint controller)
    {
        _videoServer?.SetSessionToken(null);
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
        }
        else
        {
            StatusPillBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF3C7"));
            StatusPillDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
            StatusPillText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#92400E"));
        }
    }

    public void AppendLog(string message)
    {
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
        if (_isConnected)
        {
            UpdateConnectionStatus(isConnected: false, statusText: "Đã ngắt kết nối");
            AppendLog("Chủ máy đã ngắt kết nối phiên hiện tại.");
            _videoServer?.SetSessionToken(null);
            await RestartControlServerAsync();
        }
        else
        {
            Close();
        }
    }
}
