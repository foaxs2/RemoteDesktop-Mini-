using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Tests;

/// <summary>US12: quy đổi tọa độ chuột ở nhiều tỉ lệ & viền đen letterbox.</summary>
public class CoordinateMapperTests
{
    private static readonly HostScreenInfo FullHd = new(1920, 1080);

    [Fact]
    public void BacklogExample_Panel960x540_Click400x300_MapsTo800x600()
    {
        bool mapped = InputCoordinateMapper.TryMapToHost(400, 300, 960, 540, FullHd, out int x, out int y);

        Assert.True(mapped);
        Assert.InRange(x, 798, 802);
        Assert.InRange(y, 598, 602);
    }

    [Theory]
    // Pillarbox: view rộng hơn 16:9 → viền đen trái/phải 20 px mỗi bên.
    [InlineData(1000, 540, 420, 300, 800, 600)]
    // Letterbox: view cao hơn 16:9 → viền đen trên/dưới 30 px mỗi bên.
    [InlineData(960, 600, 400, 330, 800, 600)]
    // View lớn hơn màn Host (phóng to 2x).
    [InlineData(3840, 2160, 1600, 1200, 800, 600)]
    // Góc trên trái / dưới phải của ảnh.
    [InlineData(960, 540, 0, 0, 0, 0)]
    [InlineData(960, 540, 960, 540, 1919, 1079)]
    public void TryMapToHost_SubtractsLetterboxAndScales(
        double viewW, double viewH, double px, double py, int expectedX, int expectedY)
    {
        bool mapped = InputCoordinateMapper.TryMapToHost(px, py, viewW, viewH, FullHd, out int x, out int y);

        Assert.True(mapped);
        Assert.InRange(x, expectedX - 2, expectedX + 2);
        Assert.InRange(y, expectedY - 2, expectedY + 2);
    }

    [Theory]
    [InlineData(1000, 540, 10, 300)]   // trong viền đen bên trái
    [InlineData(1000, 540, 995, 300)]  // trong viền đen bên phải
    [InlineData(960, 600, 400, 10)]    // trong viền đen phía trên
    [InlineData(960, 600, 400, 590)]   // trong viền đen phía dưới
    [InlineData(960, 540, -1, 10)]
    public void TryMapToHost_PointOnBlackBars_ReturnsFalse(double viewW, double viewH, double px, double py)
    {
        Assert.False(InputCoordinateMapper.TryMapToHost(px, py, viewW, viewH, FullHd, out _, out _));
    }

    [Fact]
    public void TryMapToHostClamped_PointOnBlackBar_SnapsToNearestEdge()
    {
        bool mapped = InputCoordinateMapper.TryMapToHostClamped(5, 300, 1000, 540, FullHd, out int x, out int y);

        Assert.True(mapped);
        Assert.Equal(0, x);
        Assert.InRange(y, 598, 602);
    }

    [Fact]
    public void Scale125Percent_HostPhysical1920x1080_StillMapsToPhysicalPixels()
    {
        // Host Scale 125%: SCREEN_INFO vẫn là pixel vật lý 1920x1080 (App bật PerMonitorV2).
        // Controller vẽ trong view 1228.8x691.2 DIP: điểm giữa phải ra giữa màn Host.
        bool mapped = InputCoordinateMapper.TryMapToHost(614.4, 345.6, 1228.8, 691.2, FullHd, out int x, out int y);

        Assert.True(mapped);
        Assert.InRange(x, 958, 962);
        Assert.InRange(y, 538, 542);
    }

    [Theory]
    [InlineData(0, 540)]
    [InlineData(960, 0)]
    [InlineData(double.NaN, 540)]
    public void TryMapToHost_InvalidView_ReturnsFalse(double viewW, double viewH)
    {
        Assert.False(InputCoordinateMapper.TryMapToHost(10, 10, viewW, viewH, FullHd, out _, out _));
    }

    [Fact]
    public void GetImageRect_ComputesCenteredUniformRect()
    {
        var rect = InputCoordinateMapper.GetImageRect(1000, 540, FullHd);

        Assert.Equal(20, rect.X, 3);
        Assert.Equal(0, rect.Y, 3);
        Assert.Equal(960, rect.Width, 3);
        Assert.Equal(540, rect.Height, 3);
    }

    [Theory]
    [InlineData("1920|1080", true, 1920, 1080)]
    [InlineData("1366|768", true, 1366, 768)]
    [InlineData("1920", false, 0, 0)]
    [InlineData("1920|1080|1", false, 0, 0)]
    [InlineData("-1|1080", false, 0, 0)]
    [InlineData("0|1080", false, 0, 0)]
    [InlineData("abc|def", false, 0, 0)]
    [InlineData("99999|1080", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void HostScreenInfo_TryParse(string payload, bool ok, int w, int h)
    {
        bool parsed = HostScreenInfo.TryParse(payload, out HostScreenInfo info);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal(new HostScreenInfo(w, h), info);
        }
    }

    [Fact]
    public void HostScreenInfo_TryParse_RequiresScreenInfoMessageType()
    {
        Assert.True(HostScreenInfo.TryParse(ProtocolMessage.FromText(MessageType.ScreenInfo, "1920|1080"), out _));
        Assert.False(HostScreenInfo.TryParse(ProtocolMessage.FromText(MessageType.Chat, "1920|1080"), out _));
    }
}
