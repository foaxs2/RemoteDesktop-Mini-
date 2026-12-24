using System.Text;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.Input;

/// <summary>
/// US26: logic đồng bộ Clipboard văn bản 2 chiều (chống vòng lặp vọng ngược, giới hạn 1 MB)
/// và xử lý gói TYPE_TEXT (tối đa 64 KB, ghi Clipboard + mô phỏng Ctrl+V).
/// </summary>
public sealed class ClipboardSyncService
{
    public const ushort VkControl = 0x11;
    public const ushort VkV = 0x56;

    private readonly object _gate = new();
    private bool _isEnabled = true;
    private string? _lastText;

    public bool IsEnabled
    {
        get
        {
            lock (_gate)
            {
                return _isEnabled;
            }
        }
        set
        {
            lock (_gate)
            {
                _isEnabled = value;
            }
        }
    }

    public static int MaxClipboardBytes =>
        ProtocolLimits.GetEffectiveMaxPayloadBytes(MessageType.Clipboard, isAuthenticated: true);

    public static int MaxTypeTextBytes =>
        ProtocolLimits.GetEffectiveMaxPayloadBytes(MessageType.TypeText, isAuthenticated: true);

    public void Reset()
    {
        lock (_gate)
        {
            _lastText = null;
        }
    }

    /// <summary>
    /// Kiểm tra nội dung Clipboard cục bộ có nên gửi sang bên kia hay không.
    /// Trả <c>false</c> khi đang tắt, rỗng, trùng nội dung vừa gửi/nhận (chống vọng ngược), hoặc vượt quá 1 MB UTF-8.
    /// </summary>
    public bool ShouldSendLocalText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > MaxClipboardBytes)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_isEnabled)
            {
                return false;
            }

            if (string.Equals(_lastText, text, StringComparison.Ordinal))
            {
                return false;
            }

            _lastText = text;
            return true;
        }
    }

    /// <summary>
    /// Áp dụng nội dung Clipboard nhận từ đối phương và lưu lại để lần poll tiếp theo không gửi vọng ngược lại.
    /// </summary>
    public bool ApplyRemoteText(string? text, Action<string> setClipboard)
    {
        ArgumentNullException.ThrowIfNull(setClipboard);

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > MaxClipboardBytes)
        {
            return false;
        }

        lock (_gate)
        {
            if (!_isEnabled)
            {
                return false;
            }

            if (string.Equals(_lastText, text, StringComparison.Ordinal))
            {
                return false;
            }

            _lastText = text;
        }

        setClipboard(text);
        return true;
    }

    /// <summary>
    /// Xử lý gói <see cref="MessageType.TypeText"/> phía Host: kiểm tra giới hạn 64 KB,
    /// ghi vào Clipboard (đánh dấu chống vọng ngược) rồi mô phỏng <c>Ctrl+V</c>.
    /// </summary>
    public bool HandleTypeText(
        string? text,
        Action<string> setClipboard,
        IKeyboardSimulator keyboardSimulator)
    {
        ArgumentNullException.ThrowIfNull(setClipboard);
        ArgumentNullException.ThrowIfNull(keyboardSimulator);

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > MaxTypeTextBytes)
        {
            return false;
        }

        lock (_gate)
        {
            // Đánh dấu nội dung đã ghi để bộ poll Clipboard không gửi ngược lại sang Controller.
            _lastText = text;
        }

        setClipboard(text);
        SendCtrlV(keyboardSimulator);
        return true;
    }

    public static void SendCtrlV(IKeyboardSimulator keyboardSimulator)
    {
        ArgumentNullException.ThrowIfNull(keyboardSimulator);

        keyboardSimulator.KeyDown(VkControl);
        try
        {
            keyboardSimulator.KeyDown(VkV);
            keyboardSimulator.KeyUp(VkV);
        }
        finally
        {
            keyboardSimulator.KeyUp(VkControl);
        }
    }
}
