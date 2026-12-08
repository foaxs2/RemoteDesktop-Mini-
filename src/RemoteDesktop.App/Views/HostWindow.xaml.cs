using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.App.Views;

public partial class HostWindow : Window
{
    private static readonly string[] VirtualAdapterKeywords =
    [
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v",
        "vethernet", "wsl", "tailscale", "zerotier", "loopback", "tunnel"
    ];

    private readonly ObservableCollection<string> _logs = new();
    private string _currentPassword = string.Empty;
    private string _sharedFolder;
    private bool _isConnected;

    public HostWindow()
    {
        InitializeComponent();

        SessionLogList.ItemsSource = _logs;
        _sharedFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "RemoteDesktopMini",
            "Shared");

        InitializeHostSession();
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

    private void OnChangePasswordClick(object sender, RoutedEventArgs e)
    {
        RegeneratePassword(logChange: true);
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

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (_isConnected)
        {
            UpdateConnectionStatus(isConnected: false, statusText: "Đã ngắt kết nối");
            AppendLog("Chủ máy đã ngắt kết nối phiên hiện tại.");
        }
        else
        {
            Close();
        }
    }
}
