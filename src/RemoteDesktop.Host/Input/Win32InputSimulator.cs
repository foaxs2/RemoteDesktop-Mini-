using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RemoteDesktop.Host.Input;

/// <summary>Mô phỏng chuột trên Host (tách interface để kiểm thử không phải điều khiển chuột thật).</summary>
public interface IMouseSimulator
{
    /// <summary>
    /// Di chuột tới pixel (x, y) trên desktop ảo (tọa độ vật lý, gốc 0,0 = góc trái trên màn chính;
    /// màn phụ có thể có tọa độ âm hoặc lớn hơn độ rộng màn chính — US28).
    /// </summary>
    void MoveTo(int x, int y);

    /// <summary>Nhấn (down) hoặc nhả (up) nút: 1 trái, 2 giữa, 3 phải.</summary>
    void SetButton(int button, bool isDown);

    /// <summary>Cuộn: âm = lên, dương = xuống (quy ước PROTOCOL.md).</summary>
    void Wheel(int notches);
}

/// <summary>Mô phỏng bàn phím trên Host (tách interface để kiểm thử không phải nhấn phím thật).</summary>
public interface IKeyboardSimulator
{
    void KeyDown(ushort virtualKey);
    void KeyUp(ushort virtualKey);
}

/// <summary>
/// US12 &amp; US13: mô phỏng chuột và bàn phím bằng Win32 <c>SendInput</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32InputSimulator : IMouseSimulator, IKeyboardSimulator
{
    public const int WheelDelta = 120;

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;

    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventVirtualDesk = 0x4000;
    private const uint MouseEventAbsolute = 0x8000;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public void MoveTo(int x, int y)
    {
        var desktop = GetVirtualDesktop();
        (int dx, int dy) = ToAbsolute(x, y, desktop.Left, desktop.Top, desktop.Width, desktop.Height);
        Send(new MouseInput
        {
            Dx = dx,
            Dy = dy,
            Flags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk
        });
    }

    public void SetButton(int button, bool isDown) =>
        Send(new MouseInput { Flags = GetButtonFlag(button, isDown) });

    public void Wheel(int notches)
    {
        if (notches == 0)
        {
            return;
        }

        Send(new MouseInput
        {
            MouseData = unchecked((uint)ToWheelData(notches)),
            Flags = MouseEventWheel
        });
    }

    public void KeyDown(ushort virtualKey) => SendKey(virtualKey, isDown: true);

    public void KeyUp(ushort virtualKey) => SendKey(virtualKey, isDown: false);

    private static void SendKey(ushort virtualKey, bool isDown)
    {
        uint flags = isDown ? 0u : KeyEventKeyUp;
        if (IsExtendedKey(virtualKey))
        {
            flags |= KeyEventExtendedKey;
        }

        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = flags
                }
            }
        };

        if (SendInput(1, ref input, Marshal.SizeOf<Input>()) != 1)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput bàn phím bị Windows từ chối.");
        }
    }

    private static bool IsExtendedKey(ushort vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or // PageUp, PageDown, End, Home
        0x25 or 0x26 or 0x27 or 0x28 or // Arrow keys
        0x2D or 0x2E or                 // Insert, Delete
        0x5B or 0x5C or 0x5D or         // LWin, RWin, Apps
        0xA3 or 0xA5;                   // RControl, RMenu (Right Alt)

    /// <summary>
    /// Đổi pixel (gốc màn hình chính) sang tọa độ chuẩn hóa 0..65535 của desktop ảo
    /// (desktop ảo có thể bắt đầu ở tọa độ âm khi màn phụ nằm bên trái/trên).
    /// </summary>
    public static (int Dx, int Dy) ToAbsolute(int x, int y, int desktopLeft, int desktopTop, int desktopWidth, int desktopHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(desktopWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(desktopHeight);

        static int Normalize(int value, int origin, int size)
        {
            if (size == 1)
            {
                return 0;
            }

            long offset = Math.Clamp((long)value - origin, 0, size - 1);
            return (int)Math.Round(offset * 65535.0 / (size - 1));
        }

        return (Normalize(x, desktopLeft, desktopWidth), Normalize(y, desktopTop, desktopHeight));
    }

    /// <summary>Giá trị <c>mouseData</c> cho <c>MOUSEEVENTF_WHEEL</c>: Windows dương = cuộn lên nên đổi dấu.</summary>
    public static int ToWheelData(int notches) => -notches * WheelDelta;

    public static uint GetButtonFlag(int button, bool isDown) => button switch
    {
        1 => isDown ? MouseEventLeftDown : MouseEventLeftUp,
        2 => isDown ? MouseEventMiddleDown : MouseEventMiddleUp,
        3 => isDown ? MouseEventRightDown : MouseEventRightUp,
        _ => throw new ArgumentOutOfRangeException(nameof(button), button, "Nút chuột phải là 1, 2 hoặc 3.")
    };

    private static (int Left, int Top, int Width, int Height) GetVirtualDesktop() => (
        GetSystemMetrics(SmXVirtualScreen),
        GetSystemMetrics(SmYVirtualScreen),
        Math.Max(1, GetSystemMetrics(SmCxVirtualScreen)),
        Math.Max(1, GetSystemMetrics(SmCyVirtualScreen)));

    private static void Send(MouseInput mouse)
    {
        Span<Input> inputs = stackalloc Input[1];
        inputs[0] = new Input { Type = InputMouse, Data = new InputUnion { Mouse = mouse } };
        uint sent = SendInput(1, ref inputs[0], Marshal.SizeOf<Input>());
        if (sent != 1)
        {
            // Bị chặn bởi UIPI (cửa sổ Admin/UAC) — giới hạn bảo mật của Windows, ghi nhận lỗi để log.
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput bị Windows từ chối.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    /// <summary>INPUT của Win32: Sequential để runtime tự căn lề union đúng cả x86 (offset 4) và x64 (offset 8).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    /// <summary>Kích thước struct INPUT gửi cho SendInput (x64 = 40 byte, x86 = 28 byte).</summary>
    internal static int InputStructSize => Marshal.SizeOf<Input>();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, ref Input inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
