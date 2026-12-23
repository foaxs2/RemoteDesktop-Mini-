using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.Capture;

/// <summary>Một màn hình của Host. <see cref="Number"/> đánh từ 1 (Màn hình 1 = màn chính).</summary>
public readonly record struct HostMonitor(int Number, Rectangle Bounds, bool IsPrimary);

/// <summary>
/// US28 (hướng No-go của US22): danh sách màn hình của Host và màn hình đang được stream/điều khiển.
/// Màn hình 1 luôn là màn chính, các màn còn lại sắp theo vị trí (trái → phải, trên → dưới).
/// Tọa độ <see cref="HostMonitor.Bounds"/> là pixel trên desktop ảo (App bật PerMonitorV2 nên là pixel vật lý).
/// Danh sách đọc lại mỗi lần dùng: rút bớt màn hình thì tự quay về Màn hình 1.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DisplaySelection
{
    public const int MaxMonitors = 16;

    private readonly Func<IReadOnlyList<(Rectangle Bounds, bool IsPrimary)>> _enumerate;
    private int _currentNumber = 1;

    /// <param name="enumerate">Nguồn danh sách màn hình (mặc định Win32 <c>EnumDisplayMonitors</c>; test truyền danh sách giả).</param>
    public DisplaySelection(Func<IReadOnlyList<(Rectangle Bounds, bool IsPrimary)>>? enumerate = null)
    {
        _enumerate = enumerate ?? EnumerateWin32Monitors;
    }

    public event Action<HostMonitor>? SelectionChanged;

    /// <summary>Danh sách màn hình hiện tại (Màn hình 1 = màn chính).</summary>
    public IReadOnlyList<HostMonitor> Monitors
    {
        get
        {
            IReadOnlyList<(Rectangle Bounds, bool IsPrimary)> raw = _enumerate();
            var ordered = raw
                .Where(m => m.Bounds.Width > 0 && m.Bounds.Height > 0)
                .OrderByDescending(m => m.IsPrimary)
                .ThenBy(m => m.Bounds.Left)
                .ThenBy(m => m.Bounds.Top)
                .Take(MaxMonitors)
                .Select((m, i) => new HostMonitor(i + 1, m.Bounds, m.IsPrimary))
                .ToList();
            return ordered.Count > 0
                ? ordered
                : new[] { new HostMonitor(1, FallbackPrimaryBounds(), true) };
        }
    }

    /// <summary>Màn hình đang chọn; nếu màn đó vừa bị rút ra thì trả Màn hình 1.</summary>
    public HostMonitor Current
    {
        get
        {
            IReadOnlyList<HostMonitor> monitors = Monitors;
            int number = Volatile.Read(ref _currentNumber);
            return monitors.FirstOrDefault(m => m.Number == number) is { Number: > 0 } found ? found : monitors[0];
        }
    }

    /// <summary>Chọn màn hình theo số (1..N). Trả <c>false</c> nếu không tồn tại.</summary>
    public bool TrySelect(int number)
    {
        HostMonitor? target = Monitors.FirstOrDefault(m => m.Number == number);
        if (target is not { Number: > 0 } monitor)
        {
            return false;
        }

        if (Interlocked.Exchange(ref _currentNumber, number) != number)
        {
            SelectionChanged?.Invoke(monitor);
        }

        return true;
    }

    /// <summary>Gói <c>SCREEN_INFO|rộng|cao|màn đang xem|số màn</c> theo màn hình đang chọn.</summary>
    public ProtocolMessage CreateScreenInfo()
    {
        IReadOnlyList<HostMonitor> monitors = Monitors;
        HostMonitor current = Current;
        return CreateScreenInfo(current.Bounds.Width, current.Bounds.Height, current.Number, monitors.Count);
    }

    public static ProtocolMessage CreateScreenInfo(int width, int height, int current, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfLessThan(current, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, current);
        return ProtocolMessage.FromText(
            MessageType.ScreenInfo,
            string.Create(CultureInfo.InvariantCulture, $"{width}|{height}|{current}|{count}"));
    }

    private static Rectangle FallbackPrimaryBounds()
    {
        Size size = ScreenCaptureService.GetPrimaryScreenSize();
        return new Rectangle(0, 0, size.Width, size.Height);
    }

    private static IReadOnlyList<(Rectangle Bounds, bool IsPrimary)> EnumerateWin32Monitors()
    {
        var result = new List<(Rectangle, bool)>();
        MonitorEnumProc callback = (IntPtr monitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                NativeRect r = info.Monitor;
                result.Add((Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), (info.Flags & MonitorInfoPrimary) != 0));
            }

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return result;
    }

    private const uint MonitorInfoPrimary = 1;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
