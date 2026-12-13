using System.Windows;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.App.Views;

/// <summary>
/// US14: hộp thoại xác nhận vân tay SHA-256 của Host.
/// Chế độ 1 (TOFU lần đầu): <see cref="Window.DialogResult"/> = true nghĩa là Tin cậy.
/// Chế độ 2 (cảnh báo đỏ MITM): chỉ để đóng hoặc xóa bản ghi cũ — không có cách "tin cậy" trực tiếp.
/// </summary>
public partial class TlsFingerprintDialog : Window
{
    private readonly string _host;
    private readonly KnownHostsStore? _store;

    private TlsFingerprintDialog(string host, KnownHostsStore? store)
    {
        InitializeComponent();
        _host = host;
        _store = store;
    }

    /// <summary>True nếu người dùng đã xóa vân tay cũ trong chế độ cảnh báo MITM.</summary>
    public bool StoredFingerprintRemoved { get; private set; }

    public static TlsFingerprintDialog ForFirstConnection(string host, string fingerprint)
    {
        var dialog = new TlsFingerprintDialog(host, null);
        dialog.DescriptionText.Text =
            $"Đây là lần đầu bạn kết nối tới {host}. Hãy đối chiếu mã vân tay SHA-256 bên dưới với mã đang hiển thị trên màn hình máy Host. " +
            "Chỉ chọn Tin cậy nếu hai mã trùng khớp hoàn toàn.";
        dialog.NewFingerprintText.Text = fingerprint;
        return dialog;
    }

    public static TlsFingerprintDialog ForMismatch(
        string host,
        string storedFingerprint,
        string receivedFingerprint,
        KnownHostsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var dialog = new TlsFingerprintDialog(host, store);
        dialog.Title = "Cảnh báo bảo mật";
        dialog.TitleText.Text = $"CẢNH BÁO: vân tay của {host} đã thay đổi";
        dialog.TitleText.Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#B91C1C")!;
        dialog.IconBadge.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#FEE2E2")!;
        dialog.IconGlyph.Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#B91C1C")!;
        dialog.MitmBanner.Visibility = Visibility.Visible;
        dialog.DescriptionText.Text =
            "Nếu Host vừa cài lại Windows hoặc xóa chứng chỉ, bạn có thể xóa vân tay cũ rồi kết nối lại (sẽ được hỏi tin cậy lại). " +
            "Nếu không chắc chắn, hãy Đóng và hỏi chủ máy Host mã vân tay hiện tại.";
        dialog.NewLabel.Text = "Vân tay mới nhận được (SHA-256)";
        dialog.NewFingerprintText.Text = receivedFingerprint;
        dialog.StoredFingerprintText.Text = storedFingerprint;
        dialog.StoredFingerprintBox.Visibility = Visibility.Visible;
        dialog.TofuButtons.Visibility = Visibility.Collapsed;
        dialog.MitmButtons.Visibility = Visibility.Visible;
        dialog.Loaded += (_, _) => dialog.CloseButton.Focus();
        return dialog;
    }

    private void OnTrustClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        MessageBoxResult confirm = MessageBox.Show(
            this,
            $"Xóa vân tay đã lưu của {_host}?\n\nChỉ làm vậy nếu bạn chắc chắn Host vừa cài lại chứng chỉ. " +
            "Lần kết nối tới sẽ hỏi bạn tin cậy vân tay mới.",
            "Xác nhận xóa vân tay cũ",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes || _store is null)
        {
            return;
        }

        _store.Remove(_host);
        StoredFingerprintRemoved = true;
        MessageBox.Show(
            this,
            "Đã xóa vân tay cũ. Hãy kết nối lại để xác nhận vân tay mới.",
            "Đã xóa",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        DialogResult = false;
    }
}
