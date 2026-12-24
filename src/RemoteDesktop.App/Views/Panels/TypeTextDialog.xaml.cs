using System.Text;
using System.Windows;
using System.Windows.Controls;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.App.Views.Panels;

public partial class TypeTextDialog : Window
{
    private readonly int _maxBytes = ProtocolLimits.GetEffectiveMaxPayloadBytes(MessageType.TypeText, isAuthenticated: true);
    private readonly Func<string, Task> _sendTextAsync;

    public TypeTextDialog(Func<string, Task> sendTextAsync)
    {
        InitializeComponent();
        _sendTextAsync = sendTextAsync;
        UpdateByteCount();
        Loaded += (_, _) => TextInput.Focus();
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateByteCount();
    }

    private void UpdateByteCount()
    {
        int bytes = Encoding.UTF8.GetByteCount(TextInput.Text ?? string.Empty);
        ByteCountText.Text = $"{bytes:N0} / {_maxBytes:N0} byte";
        if (bytes > _maxBytes)
        {
            ValidationText.Text = "Văn bản vượt quá giới hạn 64 KB UTF-8.";
            ValidationText.Visibility = Visibility.Visible;
            SendButton.IsEnabled = false;
        }
        else
        {
            ValidationText.Text = string.Empty;
            ValidationText.Visibility = Visibility.Collapsed;
            SendButton.IsEnabled = !string.IsNullOrEmpty(TextInput.Text);
        }
    }

    private async void OnSendClick(object sender, RoutedEventArgs e)
    {
        string text = TextInput.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        int bytes = Encoding.UTF8.GetByteCount(text);
        if (bytes > _maxBytes)
        {
            ValidationText.Text = $"Văn bản quá dài ({bytes:N0} / {_maxBytes:N0} byte).";
            ValidationText.Visibility = Visibility.Visible;
            return;
        }

        SendButton.IsEnabled = false;
        TextInput.IsEnabled = false;
        try
        {
            await _sendTextAsync(text);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ValidationText.Text = $"Không gửi được văn bản: {ex.Message}";
            ValidationText.Visibility = Visibility.Visible;
            SendButton.IsEnabled = true;
            TextInput.IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
