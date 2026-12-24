using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.App.Views.Panels;

public sealed class ChatMessageItem
{
    private static readonly SolidColorBrush SelfBackground = CreateBrush("#2563EB");
    private static readonly SolidColorBrush SelfBorder = CreateBrush("#1D4ED8");
    private static readonly SolidColorBrush SelfText = CreateBrush("#FFFFFF");
    private static readonly SolidColorBrush SelfMeta = CreateBrush("#DBEAFE");

    private static readonly SolidColorBrush PeerBackground = CreateBrush("#F1F5F9");
    private static readonly SolidColorBrush PeerBorder = CreateBrush("#E2E8F0");
    private static readonly SolidColorBrush PeerText = CreateBrush("#0F172A");
    private static readonly SolidColorBrush PeerMeta = CreateBrush("#64748B");

    public ChatMessageItem(string sender, string text, DateTime timestamp, bool isFromSelf)
    {
        Sender = sender;
        Text = text;
        Timestamp = timestamp;
        IsFromSelf = isFromSelf;
    }

    public string Sender { get; }

    public string Text { get; }

    public DateTime Timestamp { get; }

    public bool IsFromSelf { get; }

    public string TimeText => Timestamp.ToString("HH:mm");

    public HorizontalAlignment Alignment => IsFromSelf ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public Brush BubbleBackground => IsFromSelf ? SelfBackground : PeerBackground;

    public Brush BubbleBorder => IsFromSelf ? SelfBorder : PeerBorder;

    public Brush TextForeground => IsFromSelf ? SelfText : PeerText;

    public Brush MetaForeground => IsFromSelf ? SelfMeta : PeerMeta;

    private static SolidColorBrush CreateBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

public partial class ChatWindow : Window
{
    private readonly ObservableCollection<ChatMessageItem> _messages;
    private readonly Func<string, Task> _sendMessageAsync;
    private bool _allowClose;

    public ChatWindow(
        string title,
        ObservableCollection<ChatMessageItem> messages,
        Func<string, Task> sendMessageAsync)
    {
        InitializeComponent();
        Title = title;
        ChatTitleText.Text = title;
        _messages = messages;
        _sendMessageAsync = sendMessageAsync;

        MessagesList.ItemsSource = _messages;
        _messages.CollectionChanged += OnMessagesCollectionChanged;

        Loaded += (_, _) =>
        {
            ScrollToLatest();
            MessageInput.Focus();
        };
    }

    public void ForceClose()
    {
        _allowClose = true;
        _messages.CollectionChanged -= OnMessagesCollectionChanged;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _messages.CollectionChanged -= OnMessagesCollectionChanged;
        base.OnClosing(e);
    }

    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.InvokeAsync(ScrollToLatest);
        }
    }

    private void ScrollToLatest()
    {
        if (_messages.Count > 0)
        {
            MessagesList.ScrollIntoView(_messages[^1]);
        }
    }

    private async void OnSendClick(object sender, RoutedEventArgs e)
    {
        await SendCurrentTextAsync();
    }

    private async void OnMessageInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            await SendCurrentTextAsync();
        }
    }

    private async Task SendCurrentTextAsync()
    {
        string text = MessageInput.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        int maxBytes = ProtocolLimits.GetEffectiveMaxPayloadBytes(MessageType.Chat, isAuthenticated: true);
        int byteCount = Encoding.UTF8.GetByteCount(text);
        if (byteCount > maxBytes)
        {
            ShowValidation($"Tin nhắn quá dài ({byteCount:N0} / {maxBytes:N0} byte UTF-8).");
            return;
        }

        ClearValidation();
        SendButton.IsEnabled = false;
        MessageInput.IsEnabled = false;
        try
        {
            await _sendMessageAsync(text);
            MessageInput.Clear();
        }
        catch (Exception ex)
        {
            ShowValidation($"Không gửi được tin nhắn: {ex.Message}");
        }
        finally
        {
            SendButton.IsEnabled = true;
            MessageInput.IsEnabled = true;
            MessageInput.Focus();
        }
    }

    private void ShowValidation(string message)
    {
        ValidationText.Text = message;
        ValidationText.Visibility = Visibility.Visible;
    }

    private void ClearValidation()
    {
        ValidationText.Text = string.Empty;
        ValidationText.Visibility = Visibility.Collapsed;
    }
}
