using System.Windows;
using System.Windows.Threading;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.App.Views;

/// <summary>
/// US05: hộp thoại Cho phép / Từ chối kết nối trên Host, tự từ chối khi hết giờ.
/// Hộp thoại chỉ báo kết quả vào <see cref="PermissionRequest"/>; việc đóng hộp thoại
/// khi hết giờ / bị hủy do bên gọi (<c>HostWindow</c>) đảm nhiệm.
/// </summary>
public partial class PermissionPromptDialog : Window
{
    private readonly PermissionRequest _request;
    private readonly DispatcherTimer _timer;

    public PermissionPromptDialog(PermissionRequest request, string controllerAddress)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
        InitializeComponent();

        TitleText.Text = $"Yêu cầu điều khiển từ {controllerAddress}";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => UpdateCountdown();
        UpdateCountdown();
        _timer.Start();

        // Bấm nút Cho phép / Từ chối hoặc Alt+F4 cũng chỉ ghi nhận kết quả đầu tiên.
        Closed += (_, _) => _timer.Stop();
        Closing += (_, _) => _request.Deny();
    }

    private void UpdateCountdown()
    {
        TimeSpan remaining = _request.Remaining;
        int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        CountdownText.Text = $"Tự động từ chối sau {seconds} giây";
        CountdownBar.Value = Math.Clamp(remaining.TotalSeconds / _request.Timeout.TotalSeconds, 0, 1);
    }

    private void OnAllowClick(object sender, RoutedEventArgs e)
    {
        _request.Allow();
    }

    private void OnDenyClick(object sender, RoutedEventArgs e)
    {
        _request.Deny();
    }
}
