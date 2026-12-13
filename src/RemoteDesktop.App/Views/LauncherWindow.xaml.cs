using System.Windows;

namespace RemoteDesktop.App.Views;

public partial class LauncherWindow : Window
{
    public LauncherWindow()
    {
        InitializeComponent();
    }

    private void OnOpenHostClick(object sender, RoutedEventArgs e)
    {
        var hostWindow = new HostWindow
        {
            Owner = this
        };
        Hide();
        hostWindow.Closed += (_, _) => Show();
        hostWindow.Show();
    }

    private void OnOpenControllerClick(object sender, RoutedEventArgs e)
    {
        var connectWindow = new ConnectWindow
        {
            Owner = this
        };
        connectWindow.ShowDialog();
    }
}
