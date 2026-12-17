using System.Globalization;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.Input;

/// <summary>
/// US13: kiểm tra và thực thi các gói bàn phím (<c>KEY_PRESS</c>/<c>KEY_RELEASE</c>)
/// nhận trên kênh 5000 sau khi đã xác thực.
/// </summary>
public sealed class KeyboardCommandHandler
{
    private readonly IKeyboardSimulator _simulator;

    public KeyboardCommandHandler(IKeyboardSimulator simulator)
    {
        _simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
    }

    public event Action<string>? LogMessage;

    public static bool IsKeyboardMessage(MessageType type) =>
        type is MessageType.KeyPress or MessageType.KeyRelease;

    public bool Handle(ProtocolMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!ushort.TryParse(message.GetText().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ushort vk) || vk == 0)
        {
            LogMessage?.Invoke($"Gói {message.Type} có Virtual-Key không hợp lệ.");
            return false;
        }

        try
        {
            if (message.Type == MessageType.KeyPress)
            {
                _simulator.KeyDown(vk);
                return true;
            }

            if (message.Type == MessageType.KeyRelease)
            {
                _simulator.KeyUp(vk);
                return true;
            }
        }
        catch (Exception ex)
        {
            LogMessage?.Invoke($"Không thể mô phỏng phím VK={vk}: {ex.Message}");
        }

        return false;
    }
}
