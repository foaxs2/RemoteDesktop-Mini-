using System.Net;
using System.Windows;
using RemoteDesktop.Host.Files;

namespace RemoteDesktop.App.Views.Panels;

public partial class FileOfferPromptDialog : Window
{
    public FileOfferPromptDialog(IPEndPoint controller, FileTransferOffer offer, bool isDownload = false)
    {
        InitializeComponent();
        Title = isDownload ? "Yêu cầu tải tệp" : "Yêu cầu nhận tệp";
        PromptTitleText.Text = isDownload
            ? "Controller muốn tải một tệp từ Host"
            : "Controller muốn gửi một tệp đến Host";
        FileNameText.Text = offer.FileName;
        DetailsText.Text =
            $"Dung lượng: {offer.Length / (1024d * 1024d):N2} MB\nController: {controller.Address}";
    }

    public event Action<bool>? DecisionMade;

    private void OnAcceptClick(object sender, RoutedEventArgs e)
    {
        DecisionMade?.Invoke(true);
        Close();
    }

    private void OnRejectClick(object sender, RoutedEventArgs e)
    {
        DecisionMade?.Invoke(false);
        Close();
    }
}
