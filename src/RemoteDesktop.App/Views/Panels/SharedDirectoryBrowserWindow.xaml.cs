using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using RemoteDesktop.Controller.Files;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.App.Views.Panels;

public partial class SharedDirectoryBrowserWindow : Window
{
    private readonly string _host;
    private readonly string _sessionToken;
    private readonly SharedDirectoryBrowser _browser;
    private readonly ObservableCollection<SharedDirectoryEntryView> _entries = new();
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _downloadCancellation;
    private string _currentPath = string.Empty;
    private bool _isLoading;

    public SharedDirectoryBrowserWindow(
        string host,
        string sessionToken,
        SharedDirectoryBrowser browser)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionToken);
        _host = host;
        _sessionToken = sessionToken;
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        InitializeComponent();
        EntriesGrid.ItemsSource = _entries;
        Loaded += async (_, _) => await LoadDirectoryAsync(string.Empty);
        Closed += (_, _) =>
        {
            _downloadCancellation?.Cancel();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    private async Task LoadDirectoryAsync(string relativePath)
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        UpButton.IsEnabled = false;
        DownloadButton.IsEnabled = false;
        StatusText.Text = "Đang đọc thư mục chia sẻ trên Host...";
        try
        {
            IReadOnlyList<SharedDirectoryEntry> entries = await _browser.ListDirectoryAsync(
                _host,
                _sessionToken,
                relativePath,
                _lifetime.Token);
            _currentPath = relativePath;
            PathText.Text = string.IsNullOrEmpty(relativePath)
                ? "Thư mục chia sẻ gốc"
                : relativePath;
            _entries.Clear();
            foreach (SharedDirectoryEntry entry in entries.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.Name))
            {
                _entries.Add(new SharedDirectoryEntryView(entry));
            }

            UpButton.IsEnabled = !string.IsNullOrEmpty(_currentPath);
            StatusText.Text = $"Đã tải danh sách: {_entries.Count} mục.";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                   or TimeoutException or ProtocolException or ArgumentException)
        {
            StatusText.Text = $"Không thể mở thư mục: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
            UpButton.IsEnabled = !string.IsNullOrEmpty(_currentPath);
            UpdateDownloadButton();
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await LoadDirectoryAsync(_currentPath);
    }

    private async void OnUpClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath))
        {
            return;
        }

        string? parent = Path.GetDirectoryName(_currentPath);
        await LoadDirectoryAsync(parent ?? string.Empty);
    }

    private async void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntriesGrid.SelectedItem is SharedDirectoryEntryView { IsDirectory: true } entry)
        {
            string childPath = string.IsNullOrEmpty(_currentPath)
                ? entry.Name
                : Path.Combine(_currentPath, entry.Name);
            await LoadDirectoryAsync(childPath);
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateDownloadButton();
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_downloadCancellation is not null)
        {
            _downloadCancellation.Cancel();
            StatusText.Text = "Đang hủy tải xuống...";
            return;
        }

        if (EntriesGrid.SelectedItem is not SharedDirectoryEntryView { IsDirectory: false } entry)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Chọn nơi lưu tệp tải từ Host",
            FileName = entry.Name,
            AddExtension = true,
            OverwritePrompt = true,
            CheckPathExists = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _downloadCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        DownloadButton.Content = "Hủy tải";
        UpButton.IsEnabled = false;
        EntriesGrid.IsEnabled = false;
        DownloadProgressBar.Value = 0;
        var progress = new Progress<FileTransferProgress>(update =>
        {
            DownloadProgressBar.Value = update.TotalBytes == 0
                ? 100
                : Math.Clamp(update.BytesSent * 100d / update.TotalBytes, 0, 100);
            StatusText.Text = update.TotalBytes == 0
                ? "Đang xác minh tệp rỗng..."
                : $"Đã tải {FormatSize(update.BytesSent)} / {FormatSize(update.TotalBytes)}";
        });

        try
        {
            string relativePath = string.IsNullOrEmpty(_currentPath)
                ? entry.Name
                : Path.Combine(_currentPath, entry.Name);
            FileTransferResult result = await _browser.DownloadFileAsync(
                _host,
                _sessionToken,
                relativePath,
                dialog.FileName,
                progress,
                _downloadCancellation.Token);
            DownloadProgressBar.Value = 100;
            StatusText.Text = $"Đã xác minh SHA-256: {result.Sha256}";
        }
        catch (OperationCanceledException) when (_downloadCancellation.IsCancellationRequested)
        {
            StatusText.Text = "Đã hủy tải; tệp tạm đã được xóa.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException
                                   or TimeoutException or ProtocolException or CryptographicException or ArgumentException)
        {
            StatusText.Text = $"Không tải được tệp: {ex.Message}";
        }
        finally
        {
            _downloadCancellation.Dispose();
            _downloadCancellation = null;
            DownloadButton.Content = "Tải tệp";
            EntriesGrid.IsEnabled = true;
            UpButton.IsEnabled = !string.IsNullOrEmpty(_currentPath);
            UpdateDownloadButton();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        if (_downloadCancellation is not null)
        {
            _downloadCancellation.Cancel();
            StatusText.Text = "Đang hủy tải xuống...";
            return;
        }

        Close();
    }

    private void UpdateDownloadButton()
    {
        DownloadButton.IsEnabled = !_isLoading &&
            EntriesGrid.SelectedItem is SharedDirectoryEntryView { IsDirectory: false };
    }

    private static string FormatSize(long bytes) => $"{bytes / (1024d * 1024d):N2} MB";

    private sealed class SharedDirectoryEntryView(SharedDirectoryEntry entry)
    {
        public string Name { get; } = entry.Name;
        public long Length { get; } = entry.Length;
        public DateTime LastModifiedUtc { get; } = entry.LastModifiedUtc;
        public bool IsDirectory { get; } = entry.IsDirectory;
        public string TypeLabel => IsDirectory ? "Thư mục" : "Tệp";
    }
}
