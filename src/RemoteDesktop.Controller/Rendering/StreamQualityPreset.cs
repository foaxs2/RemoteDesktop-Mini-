using System.Globalization;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>US27: 3 mức chất lượng gửi bằng <c>SET_QUALITY|quality|scale|fps</c>.</summary>
public sealed record StreamQualityPreset(string Name, float Quality, float Scale, int Fps)
{
    public static StreamQualityPreset Low { get; } = new("Thấp", 0.4f, 0.5f, 8);

    public static StreamQualityPreset Medium { get; } = new("Vừa", 0.6f, 0.7f, 12);

    public static StreamQualityPreset High { get; } = new("Cao", 0.8f, 1.0f, 15);

    /// <summary>Theo thứ tự hiển thị trên ComboBox: Thấp, Vừa, Cao.</summary>
    public static IReadOnlyList<StreamQualityPreset> All { get; } = new[] { Low, Medium, High };

    /// <summary>Lấy mức theo vị trí ComboBox; ngoài khoảng → <see cref="Medium"/>.</summary>
    public static StreamQualityPreset FromIndex(int index) =>
        index >= 0 && index < All.Count ? All[index] : Medium;

    /// <param name="monitor">US28: số màn hình muốn xem (1..16); <c>null</c> = giữ màn đang xem.</param>
    public ProtocolMessage ToMessage(int? monitor = null)
    {
        if (monitor is < 1 or > HostScreenInfo.MaxMonitors)
        {
            throw new ArgumentOutOfRangeException(nameof(monitor), monitor, "Số màn hình phải trong khoảng 1..16.");
        }

        string payload = string.Create(CultureInfo.InvariantCulture, $"{Quality:0.##}|{Scale:0.##}|{Fps}");
        return ProtocolMessage.FromText(
            MessageType.SetQuality,
            monitor is { } m ? string.Create(CultureInfo.InvariantCulture, $"{payload}|{m}") : payload);
    }

    /// <summary>Nhãn ngắn cho StatusBar, ví dụ <c>Vừa · JPEG 60% · 70% · 12 FPS</c>.</summary>
    public string StatusText => string.Create(
        CultureInfo.InvariantCulture,
        $"{Name} · JPEG {Quality * 100:0}% · {Scale * 100:0}% · {Fps} FPS");
}
