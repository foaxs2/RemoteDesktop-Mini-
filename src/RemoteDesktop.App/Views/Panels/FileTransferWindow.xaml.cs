using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;
using RemoteDesktop.Controller.Files;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.App.Views.Panels;

public partial class FileTransferWindow : Window
{
    private readonly string _hostIp;
    private readonly string _sessionToken;
    private readonly FileTransferClient _fileClient;
    private CancellationTokenSource? _transferCancellation;
    private string? _selectedFile;
    private bool _isSending;

    public FileTransferWindow(string hostIp, string sessionToken, ITransportFactory transportFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostIp);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionToken);
        _hostIp = hostIp;
        _sessionToken = sessionToken;
        _fileClient = new FileTransferClient(transportFactory ?? throw new ArgumentNullException(nameof(transportFactory)));
        InitializeComponent();
        Closed += (_, _) => _transferCancellation?.Cancel();
    }

    private void OnChooseFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Chọn tệp gửi sang Host",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var file = new FileInfo(dialog.FileName);
        if (file.Length > FileTransferClient.MaxFileSizeBytes)
        {
            MessageBox.Show(
                this,
                "Dung lượng tệp vượt giới hạn 500 MB.",
                "Không thể gửi tệp",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _selectedFile = file.FullName;
        FileNameText.Text = $"{file.Name} · {FormatSize(file.Length)}";
        StatusText.Text = "Tệp được gửi sau khi chủ máy Host chấp thuận.";
        TransferProgressBar.Value = 0;
        SendButton.IsEnabled = true;
    }

    private async void OnSendClick(object sender, RoutedEventArgs e)
    {
        if (_isSending || _selectedFile is null)
        {
            return;
        }

        _isSending = true;
        SendButton.IsEnabled = false;
        ChooseFileButton.IsEnabled = false;
        CancelButton.Content = "Hủy";
        _transferCancellation = new CancellationTokenSource();

        var progress = new Progress<FileTransferProgress>(update =>
        {
            TransferProgressBar.Value = update.TotalBytes == 0
                ? 100
                : Math.Clamp(update.BytesSent * 100d / update.TotalBytes, 0, 100);
            StatusText.Text = update.TotalBytes == 0
                ? "Đang xác minh tệp rỗng..."
                : $"Đã gửi {FormatSize(update.BytesSent)} / {FormatSize(update.TotalBytes)}";
        });

        try
        {
            StatusText.Text = "Đang chờ chủ máy Host chấp thuận...";
            FileTransferResult result = await _fileClient.SendFileAsync(
                _hostIp,
                _sessionToken,
                _selectedFile,
                progress,
                _transferCancellation.Token);
            TransferProgressBar.Value = 100;
            StatusText.Text = $"Đã xác minh SHA-256: {result.Sha256}";
        }
        catch (OperationCanceledException) when (_transferCancellation.IsCancellationRequested)
        {
            StatusText.Text = "Đã hủy truyền tệp.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                   or TimeoutException or CryptographicException or ArgumentException)
        {
            StatusText.Text = $"Không gửi được tệp: {ex.Message}";
        }
        finally
        {
            _isSending = false;
            _transferCancellation.Dispose();
            _transferCancellation = null;
            ChooseFileButton.IsEnabled = true;
            SendButton.IsEnabled = _selectedFile is not null;
            CancelButton.Content = "Đóng";
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_isSending)
        {
            _transferCancellation?.Cancel();
            StatusText.Text = "Đang hủy truyền tệp...";
            return;
        }

        Close();
    }

    private static string FormatSize(long bytes) =>
        $"{bytes / (1024d * 1024d):N2} MB";
}
