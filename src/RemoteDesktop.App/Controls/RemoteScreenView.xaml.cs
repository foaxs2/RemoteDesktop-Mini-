using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace RemoteDesktop.App.Controls;

public partial class RemoteScreenView : UserControl
{
    private readonly HashSet<ushort> _heldKeys = new();

    public RemoteScreenView()
    {
        InitializeComponent();

        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        LostKeyboardFocus += (_, _) => ReleaseAllKeys();
        MouseDown += (_, _) => Focus();
    }

    public event Action<ushort, bool>? KeyAction;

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

    public void ReleaseAllKeys()
    {
        if (_heldKeys.Count == 0)
        {
            return;
        }

        foreach (ushort vk in _heldKeys.ToArray())
        {
            KeyAction?.Invoke(vk, false);
        }

        _heldKeys.Clear();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        ushort vk = ToVirtualKey(e);
        if (vk == 0)
        {
            return;
        }

        e.Handled = true;
        _heldKeys.Add(vk);
        KeyAction?.Invoke(vk, true);
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        ushort vk = ToVirtualKey(e);
        if (vk == 0)
        {
            return;
        }

        e.Handled = true;
        _heldKeys.Remove(vk);
        KeyAction?.Invoke(vk, false);
    }

    private static ushort ToVirtualKey(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.None)
        {
            return 0;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        return vk is > 0 and <= ushort.MaxValue ? (ushort)vk : (ushort)0;
    }
}
