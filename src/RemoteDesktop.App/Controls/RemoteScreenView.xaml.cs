using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace RemoteDesktop.App.Controls;

public partial class RemoteScreenView : UserControl
{
    public RemoteScreenView()
    {
        InitializeComponent();
    }

    public void UpdateFrame(BitmapSource? frame)
    {
        if (frame is null)
        {
            ScreenImage.Source = null;
            PlaceholderPanel.Visibility = Visibility.Visible;
            return;
        }

        ScreenImage.Source = frame;
        PlaceholderPanel.Visibility = Visibility.Collapsed;
    }
}
