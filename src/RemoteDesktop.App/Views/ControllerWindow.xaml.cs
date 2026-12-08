using System.Windows;

namespace RemoteDesktop.App.Views;

public partial class ControllerWindow : Window
{
    private readonly string _hostIp;
    private readonly string _password;

    public ControllerWindow(string hostIp, string password)
    {
        InitializeComponent();
        _hostIp = hostIp;
        _password = password;

        Title = $"RemoteDesktop Mini — Điều khiển {_hostIp}";
        ConnectionStatusText.Text = $"TCP · {_hostIp}:5000 (Sẵn sàng)";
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
