using System.Globalization;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>
/// Độ phân giải vật lý màn hình Host đang xem, nhận qua <c>SCREEN_INFO|rộng|cao</c> (US12)
/// hoặc <c>SCREEN_INFO|rộng|cao|màn đang xem|số màn</c> (US28 — Host có nhiều màn hình).
/// </summary>
public readonly record struct HostScreenInfo(int Width, int Height, int CurrentMonitor = 1, int MonitorCount = 1)
{
    public const int MaxMonitors = 16;

    /// <summary>Phân tích payload <c>SCREEN_INFO</c> (ví dụ <c>1920|1080</c> hoặc <c>1920|1080|2|2</c>).</summary>
    public static bool TryParse(string? payload, out HostScreenInfo info)
    {
        info = default;
        if (string.IsNullOrEmpty(payload))
        {
            return false;
        }

        string[] parts = payload.Split('|');
        if (parts.Length is not (2 or 4) ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) ||
            width is < 1 or > 16384 ||
            height is < 1 or > 16384)
        {
            return false;
        }

        int current = 1;
        int count = 1;
        if (parts.Length == 4 &&
            (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out current) ||
             !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
             count is < 1 or > MaxMonitors ||
             current < 1 || current > count))
        {
            return false;
        }

        info = new HostScreenInfo(width, height, current, count);
        return true;
    }

    public static bool TryParse(ProtocolMessage message, out HostScreenInfo info)
    {
        ArgumentNullException.ThrowIfNull(message);
        info = default;
        return message.Type == MessageType.ScreenInfo && TryParse(message.GetText(), out info);
    }
}

/// <summary>
/// US12: quy đổi tọa độ chuột trên <c>RemoteScreenView</c> (ảnh <c>Stretch="Uniform"</c>, căn giữa)
/// sang tọa độ pixel vật lý trên màn hình Host, trừ viền đen letterbox/pillarbox.
/// Đơn vị của view là DIP của WPF; vì view và ảnh dùng cùng đơn vị nên tỉ lệ đúng ở mọi mức Scale 100–150%.
/// </summary>
public static class InputCoordinateMapper
{
    /// <summary>Vùng ảnh thực sự được vẽ bên trong view (sau khi giữ tỉ lệ).</summary>
    public static (double X, double Y, double Width, double Height) GetImageRect(
        double viewWidth,
        double viewHeight,
        HostScreenInfo host)
    {
        // !(x > 0) loại luôn NaN (NaN <= 0 là false nên không dùng được).
        if (!(viewWidth > 0) || !(viewHeight > 0) || double.IsInfinity(viewWidth) || double.IsInfinity(viewHeight) ||
            host.Width <= 0 || host.Height <= 0)
        {
            return (0, 0, 0, 0);
        }

        double scale = Math.Min(viewWidth / host.Width, viewHeight / host.Height);
        double width = host.Width * scale;
        double height = host.Height * scale;
        return ((viewWidth - width) / 2, (viewHeight - height) / 2, width, height);
    }

    /// <summary>
    /// Trả về tọa độ Host tương ứng, hoặc <c>false</c> nếu điểm nằm trên viền đen (ngoài ảnh).
    /// </summary>
    public static bool TryMapToHost(
        double viewX,
        double viewY,
        double viewWidth,
        double viewHeight,
        HostScreenInfo host,
        out int hostX,
        out int hostY)
    {
        hostX = 0;
        hostY = 0;
        var (left, top, width, height) = GetImageRect(viewWidth, viewHeight, host);
        if (width <= 0 || height <= 0 || double.IsNaN(viewX) || double.IsNaN(viewY))
        {
            return false;
        }

        double relativeX = viewX - left;
        double relativeY = viewY - top;
        if (relativeX < 0 || relativeY < 0 || relativeX > width || relativeY > height)
        {
            return false;
        }

        hostX = Math.Clamp((int)Math.Round(relativeX * host.Width / width), 0, host.Width - 1);
        hostY = Math.Clamp((int)Math.Round(relativeY * host.Height / height), 0, host.Height - 1);
        return true;
    }

    /// <summary>
    /// Như <see cref="TryMapToHost"/> nhưng kẹp điểm ngoài ảnh về mép gần nhất — dùng khi đang kéo thả
    /// (chuột đã nhấn) để thao tác không bị “kẹt” khi rê ra viền đen.
    /// </summary>
    public static bool TryMapToHostClamped(
        double viewX,
        double viewY,
        double viewWidth,
        double viewHeight,
        HostScreenInfo host,
        out int hostX,
        out int hostY)
    {
        var (left, top, width, height) = GetImageRect(viewWidth, viewHeight, host);
        if (width <= 0 || height <= 0 || double.IsNaN(viewX) || double.IsNaN(viewY))
        {
            hostX = 0;
            hostY = 0;
            return false;
        }

        return TryMapToHost(
            Math.Clamp(viewX, left, left + width),
            Math.Clamp(viewY, top, top + height),
            viewWidth,
            viewHeight,
            host,
            out hostX,
            out hostY);
    }
}
