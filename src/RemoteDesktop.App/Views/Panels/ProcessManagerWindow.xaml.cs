using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using RemoteDesktop.Controller.SystemOps;

namespace RemoteDesktop.App.Views.Panels;

public partial class ProcessManagerWindow : Window
{
    private readonly RemoteProcessClient _processClient;
    private readonly ObservableCollection<RemoteProcess> _processes = new();
    private readonly ICollectionView _processesView;

    public ProcessManagerWindow(RemoteProcessClient processClient)
    {
        _processClient = processClient ?? throw new ArgumentNullException(nameof(processClient));
        InitializeComponent();

        _processesView = CollectionViewSource.GetDefaultView(_processes);
        _processesView.Filter = FilterProcess;
        DataContext = this;
        Loaded += async (_, _) => await RefreshAsync();
    }

    public ICollectionView ProcessesView => _processesView;

    private bool FilterProcess(object item)
    {
        return item is RemoteProcess process &&
               process.Name.Contains(SearchTextBox?.Text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private void OnSearchTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _processesView.Refresh();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        KillButton.IsEnabled = ProcessGrid.SelectedItem is RemoteProcess;
    }

    private async void OnKillClick(object sender, RoutedEventArgs e)
    {
        if (ProcessGrid.SelectedItem is not RemoteProcess process)
        {
            return;
        }

        MessageBoxResult confirmation = MessageBox.Show(
            this,
            $"Bạn có chắc muốn kết thúc tiến trình {process.Name} (PID {process.ProcessId}) trên máy Host?",
            "Xác nhận kết thúc tiến trình",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirmation != MessageBoxResult.Yes)
        {
            return;
        }

        KillButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        StatusText.Text = $"Đang kết thúc {process.Name} (PID {process.ProcessId})...";
        try
        {
            await _processClient.KillProcessAsync(process.ProcessId);
            StatusText.Text = $"{process.Name} (PID {process.ProcessId}) đã được kết thúc.";
            await RefreshAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(
                this,
                ex.Message,
                "Không thể kết thúc tiến trình",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            KillButton.IsEnabled = ProcessGrid.SelectedItem is RemoteProcess;
        }
    }

    private async Task RefreshAsync()
    {
        RefreshButton.IsEnabled = false;
        StatusText.Text = "Đang lấy danh sách tiến trình...";
        try
        {
            IReadOnlyList<RemoteProcess> processes = await _processClient.GetProcessesAsync();
            _processes.Clear();
            foreach (RemoteProcess process in processes)
            {
                _processes.Add(process);
            }

            _processesView.Refresh();
            StatusText.Text = $"Đã tải {processes.Count} tiến trình.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or FormatException)
        {
            StatusText.Text = $"Không tải được danh sách tiến trình: {ex.Message}";
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private void OnGridSorting(object sender, DataGridSortingEventArgs e)
    {
        if (e.Column.SortMemberPath != nameof(RemoteProcess.MemoryMegabytes))
        {
            return;
        }

        e.Handled = true;
        ListSortDirection direction = e.Column.SortDirection != ListSortDirection.Ascending
            ? ListSortDirection.Ascending
            : ListSortDirection.Descending;
        e.Column.SortDirection = direction;
        _processesView.SortDescriptions.Clear();
        _processesView.SortDescriptions.Add(
            new SortDescription(nameof(RemoteProcess.MemoryMegabytes), direction));
    }
}
