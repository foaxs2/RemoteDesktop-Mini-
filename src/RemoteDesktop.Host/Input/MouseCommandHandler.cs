using System.Globalization;
using System.Runtime.Versioning;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Host.Capture;

namespace RemoteDesktop.Host.Input;

/// <summary>
/// US12: kiểm tra và thực thi các gói chuột (<c>MOUSE_MOVE</c>/<c>PRESS</c>/<c>RELEASE</c>/<c>WHEEL</c>)
/// nhận trên kênh 5000 sau khi đã xác thực. Payload sai định dạng bị bỏ qua (trả <c>false</c>) chứ không
/// làm sập phiên. Tọa độ bị kẹp trong độ phân giải đã báo qua <c>SCREEN_INFO</c>.
/// </summary>
public sealed class MouseCommandHandler
{
    public const int MaxWheelNotches = 20;

    private readonly IMouseSimulator _simulator;
    private readonly Func<System.Drawing.Rectangle> _targetBounds;

    /// <param name="simulator">Bộ mô phỏng chuột (mặc định Win32 <c>SendInput</c>).</param>
    /// <param name="screenSize">Độ phân giải màn hình chính (mặc định đọc từ Windows mỗi lần dùng).</param>
    public MouseCommandHandler(IMouseSimulator simulator, Func<(int Width, int Height)>? screenSize = null)
    {
        _simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
        Func<(int Width, int Height)> size = screenSize ?? DefaultScreenSize;
        _targetBounds = () =>
        {
            var (width, height) = size();
            return new System.Drawing.Rectangle(0, 0, width, height);
        };
    }

    /// <summary>
    /// US28: điều khiển màn hình đang chọn. Tọa độ trong <c>MOUSE_MOVE</c> tính trên màn đó (gốc 0,0 ở góc trái trên
    /// của màn) và được cộng thêm vị trí của màn trên desktop ảo trước khi gọi <c>SendInput</c>.
    /// </summary>
    public MouseCommandHandler(IMouseSimulator simulator, Func<System.Drawing.Rectangle> targetBounds)
    {
        _simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
        _targetBounds = targetBounds ?? throw new ArgumentNullException(nameof(targetBounds));
    }

    /// <summary>Ghi log cảnh báo khi gặp payload sai hoặc SendInput bị chặn.</summary>
    public event Action<string>? LogMessage;

    public static bool IsMouseMessage(MessageType type) =>
        type is MessageType.MouseMove or MessageType.MousePress or MessageType.MouseRelease or MessageType.MouseWheel;

    /// <summary>Xử lý một gói chuột. Trả <c>true</c> nếu đã thực thi.</summary>
    public bool Handle(ProtocolMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        string payload = message.GetText();
        try
        {
            switch (message.Type)
            {
                case MessageType.MouseMove when TryParseMove(payload, out int x, out int y):
                    System.Drawing.Rectangle bounds = _targetBounds();
                    _simulator.MoveTo(
                        bounds.Left + Math.Clamp(x, 0, Math.Max(0, bounds.Width - 1)),
                        bounds.Top + Math.Clamp(y, 0, Math.Max(0, bounds.Height - 1)));
                    return true;

                case MessageType.MousePress when TryParseButton(payload, out int pressed):
                    _simulator.SetButton(pressed, isDown: true);
                    return true;

                case MessageType.MouseRelease when TryParseButton(payload, out int released):
                    _simulator.SetButton(released, isDown: false);
                    return true;

                case MessageType.MouseWheel when TryParseWheel(payload, out int notches):
                    _simulator.Wheel(notches);
                    return true;
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            LogMessage?.Invoke($"Không mô phỏng được chuột ({ex.Message}). Cửa sổ Admin/UAC chặn SendInput.");
            return false;
        }

        if (IsMouseMessage(message.Type))
        {
            LogMessage?.Invoke($"Bỏ qua gói {message.Type} sai định dạng.");
        }

        return false;
    }

    /// <summary><c>x|y</c> — số nguyên không âm, tối đa 5 chữ số.</summary>
    public static bool TryParseMove(string? payload, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (string.IsNullOrEmpty(payload) || payload.Length > 11)
        {
            return false;
        }

        int separator = payload.IndexOf('|');
        return separator > 0 &&
               separator == payload.LastIndexOf('|') &&
               TryParseCoordinate(payload.AsSpan(0, separator), out x) &&
               TryParseCoordinate(payload.AsSpan(separator + 1), out y);
    }

    /// <summary><c>1</c> trái, <c>2</c> giữa, <c>3</c> phải.</summary>
    public static bool TryParseButton(string? payload, out int button)
    {
        button = payload switch
        {
            "1" => 1,
            "2" => 2,
            "3" => 3,
            _ => 0
        };
        return button != 0;
    }

    /// <summary>Số nấc cuộn khác 0, trong khoảng ±20.</summary>
    public static bool TryParseWheel(string? payload, out int notches)
    {
        notches = 0;
        return !string.IsNullOrEmpty(payload) &&
               payload.Length <= 4 &&
               int.TryParse(payload, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out notches) &&
               notches != 0 &&
               Math.Abs(notches) <= MaxWheelNotches;
    }

    /// <summary>Tạo gói <c>SCREEN_INFO|rộng|cao</c> để Host gửi ngay sau <c>AUTH_OK</c>.</summary>
    [SupportedOSPlatform("windows")]
    public static ProtocolMessage CreateScreenInfo(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return ProtocolMessage.FromText(
            MessageType.ScreenInfo,
            string.Create(CultureInfo.InvariantCulture, $"{width}|{height}"));
    }

    /// <summary>Gói <c>SCREEN_INFO</c> theo độ phân giải vật lý thật của màn hình chính.</summary>
    [SupportedOSPlatform("windows")]
    public static ProtocolMessage CreateScreenInfo()
    {
        var (width, height) = DefaultScreenSize();
        return CreateScreenInfo(width, height);
    }

    private static bool TryParseCoordinate(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 99999;

    [SupportedOSPlatform("windows")]
    private static (int Width, int Height) DefaultScreenSize()
    {
        var size = ScreenCaptureService.GetPrimaryScreenSize();
        return (size.Width, size.Height);
    }
}
