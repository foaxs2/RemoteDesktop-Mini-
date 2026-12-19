using System.Windows;

namespace RemoteDesktop.App.Views;

public partial class HostOverlayWindow : Window
{
    public HostOverlayWindow(string controllerEndpoint)
    {
        InitializeComponent();
        StatusText.Text = $"Đang bị điều khiển bởi {controllerEndpoint}";
        Loaded += (_, _) => PositionAtTopCenter();
    }

    public event Action? DisconnectRequested;

    private void PositionAtTopCenter()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - ActualWidth) / 2;
        Top = workArea.Top + 12;
    }

    private void OnDisconnectClick(object sender, RoutedEventArgs e)
    {
        DisconnectRequested?.Invoke();
    }
}
