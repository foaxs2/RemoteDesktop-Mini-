using System.Globalization;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.Capture;

/// <summary>
/// US27: cấu hình kênh hình nhận từ gói <c>SET_QUALITY|quality|scale|fps</c> (ví dụ <c>0.6|0.7|12</c>).
/// Host áp dụng từ khung hình kế tiếp.
/// </summary>
public sealed record StreamQuality(float Quality, float Scale, int Fps)
{
    public const int MinFps = 1;
    public const int MaxFps = 30;

    /// <summary>Mức mặc định khi Controller chưa gửi <c>SET_QUALITY</c> (giữ nguyên hành vi US09/US21).</summary>
    public static StreamQuality Default { get; } = new(
        VideoStreamServer.DefaultQuality, VideoStreamServer.DefaultScale, VideoStreamServer.DefaultFps);

    public static bool IsValid(float quality, float scale, int fps) =>
        quality is > 0f and <= 1f && scale is > 0f and <= 1f && fps is >= MinFps and <= MaxFps;

    /// <summary>Đọc payload <c>quality|scale|fps</c>; sai định dạng hoặc ngoài khoảng → <c>false</c>.</summary>
    public static bool TryParse(string? payload, out StreamQuality quality)
    {
        quality = Default;
        if (string.IsNullOrEmpty(payload) || payload.Length > 32)
        {
            return false;
        }

        string[] parts = payload.Split('|');
        if (parts.Length != 3 ||
            !float.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float q) ||
            !float.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float s) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int fps) ||
            !IsValid(q, s, fps))
        {
            return false;
        }

        quality = new StreamQuality(q, s, fps);
        return true;
    }

    public static bool TryParse(ProtocolMessage message, out StreamQuality quality)
    {
        ArgumentNullException.ThrowIfNull(message);
        quality = Default;
        return message.Type == MessageType.SetQuality && TryParse(message.GetText(), out quality);
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"q={Quality:0.##}, scale={Scale:0.##}, {Fps} FPS");
}
