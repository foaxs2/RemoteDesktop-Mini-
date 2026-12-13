using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.App.Views;

public partial class ConnectWindow : Window
{
    private static readonly string LastIpFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RemoteDesktopMini",
        "last_ip.txt");

    public ConnectWindow()
    {
        InitializeComponent();
        LoadLastIp();
    }

    private void LoadLastIp()
    {
        try
        {
            if (File.Exists(LastIpFilePath))
            {
                string savedIp = File.ReadAllText(LastIpFilePath).Trim();
                if (!string.IsNullOrWhiteSpace(savedIp))
                {
                    IpTextBox.Text = savedIp;
                }
            }
        }
        catch
        {
            // Ignore settings read errors.
        }
    }

    private void SaveLastIp(string ip)
    {
        try
        {
            if (RememberIpCheckBox.IsChecked == true)
            {
                string? dir = Path.GetDirectoryName(LastIpFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllText(LastIpFilePath, ip);
            }
            else if (File.Exists(LastIpFilePath))
            {
                File.Delete(LastIpFilePath);
            }
        }
        catch
        {
            // Ignore settings write errors.
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        string ip = IpTextBox.Text.Trim();
        if (!IPAddress.TryParse(ip, out IPAddress? parsedIp) || parsedIp.AddressFamily != AddressFamily.InterNetwork)
        {
            ShowError("Địa chỉ IPv4 không hợp lệ (ví dụ: 192.168.1.10).");
            IpTextBox.Focus();
            return;
        }

        string password = PasswordTextBox.Text.Trim().ToUpperInvariant();
        if (!PasswordHelper.IsValidPassword(password))
        {
            ShowError("Mật khẩu phiên phải gồm đúng 6 ký tự hợp lệ (A-Z, 2-9, không gồm O/0/I/1).");
            PasswordTextBox.Focus();
            return;
        }

        SaveLastIp(ip);

        var controllerWindow = new ControllerWindow(ip, password);
        controllerWindow.Show();
        Close();
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
