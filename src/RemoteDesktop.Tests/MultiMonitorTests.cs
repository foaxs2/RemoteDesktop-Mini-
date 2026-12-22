using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Input;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>US28 (hướng No-go của US22): chọn Màn hình 1 / Màn hình 2 trên Host.</summary>
public class MultiMonitorTests
{
    private const string Password = "A7K9Q2";

    // Màn chính 2560×1440 ở (0,0); màn phụ bên trái 1920×1080 (tọa độ âm); màn thứ ba bên phải.
    private static readonly (Rectangle Bounds, bool IsPrimary)[] ThreeMonitors =
    {
        (new Rectangle(2560, 0, 1280, 1024), false),
        (new Rectangle(0, 0, 2560, 1440), true),
        (new Rectangle(-1920, 0, 1920, 1080), false),
    };

    [Fact]
    public void Monitors_PrimaryIsNumberOne_ThenLeftToRight()
    {
        var display = new DisplaySelection(() => ThreeMonitors);

        IReadOnlyList<HostMonitor> monitors = display.Monitors;

        Assert.Equal(3, monitors.Count);
        Assert.Equal(new HostMonitor(1, new Rectangle(0, 0, 2560, 1440), true), monitors[0]);
        Assert.Equal(new Rectangle(-1920, 0, 1920, 1080), monitors[1].Bounds);
        Assert.Equal(new Rectangle(2560, 0, 1280, 1024), monitors[2].Bounds);
        Assert.Equal(1, display.Current.Number);
    }

    [Fact]
    public void TrySelect_ValidNumberChangesCurrent_InvalidIsRejected()
    {
        var display = new DisplaySelection(() => ThreeMonitors);
        var changes = new List<int>();
        display.SelectionChanged += m => changes.Add(m.Number);

        Assert.True(display.TrySelect(2));
        Assert.True(display.TrySelect(2));   // chọn lại cùng màn: không phát sự kiện lần nữa
        Assert.False(display.TrySelect(4));
        Assert.False(display.TrySelect(0));

        Assert.Equal(2, display.Current.Number);
        Assert.Equal(new[] { 2 }, changes);
        Assert.Equal("1920|1080|2|3", display.CreateScreenInfo().GetText());
    }

    [Fact]
    public void Current_FallsBackToMonitorOne_WhenSelectedMonitorIsUnplugged()
    {
        var monitors = new List<(Rectangle, bool)>(ThreeMonitors);
        var display = new DisplaySelection(() => monitors.ToArray());
        display.TrySelect(3);

        monitors.RemoveAt(0); // rút màn bên phải (đang là Màn hình 3)

        Assert.Equal(1, display.Current.Number);
        Assert.Equal("2560|1440|1|2", display.CreateScreenInfo().GetText());
    }

    [Fact]
    public void NoMonitorReported_FallsBackToPrimaryScreen()
    {
        var display = new DisplaySelection(() => Array.Empty<(Rectangle, bool)>());

        HostMonitor current = display.Current;

        Assert.Equal(1, current.Number);
        Assert.True(current.Bounds.Width > 0);
        Assert.Single(display.Monitors);
    }

    [Theory]
    [InlineData("1920|1080", true, 1, 1)]
    [InlineData("1920|1080|2|2", true, 2, 2)]
    [InlineData("1280|1024|3|3", true, 3, 3)]
    [InlineData("1920|1080|3|2", false, 0, 0)]  // màn đang xem > số màn
    [InlineData("1920|1080|0|2", false, 0, 0)]
    [InlineData("1920|1080|1|0", false, 0, 0)]
    [InlineData("1920|1080|1|17", false, 0, 0)]
    [InlineData("1920|1080|1", false, 0, 0)]
    [InlineData("1920|1080|a|2", false, 0, 0)]
    public void HostScreenInfo_ParsesOptionalMonitorFields(string payload, bool ok, int current, int count)
    {
        bool parsed = HostScreenInfo.TryParse(payload, out HostScreenInfo info);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal(current, info.CurrentMonitor);
            Assert.Equal(count, info.MonitorCount);
        }
    }

    [Fact]
    public void SetQuality_WithMonitor_RoundTripsThroughHostParser()
    {
        ProtocolMessage message = StreamQualityPreset.Medium.ToMessage(monitor: 2);

        Assert.Equal("0.6|0.7|12|2", message.GetText());
        Assert.True(StreamQuality.TryParse(message, out StreamQuality quality));
        Assert.Equal(2, quality.Monitor);
        Assert.True(StreamQuality.TryParse(StreamQualityPreset.Medium.ToMessage(), out StreamQuality noMonitor));
        Assert.Null(noMonitor.Monitor);
        Assert.Throws<ArgumentOutOfRangeException>(() => StreamQualityPreset.Medium.ToMessage(monitor: 0));
    }

    [Fact]
    public void Mouse_OnSecondaryMonitor_IsOffsetIntoVirtualDesktopAndClamped()
    {
        var fake = new FakeMouse();
        var display = new DisplaySelection(() => ThreeMonitors);
        display.TrySelect(2); // màn trái, X bắt đầu ở -1920
        var handler = new MouseCommandHandler(fake, () => display.Current.Bounds);

        handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "100|200"));
        handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "5000|5000"));
        display.TrySelect(3);
        handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "10|10"));

        Assert.Equal(new[] { "move -1820,200", "move -1,1079", "move 2570,10" }, fake.Calls);
    }

    [Fact]
    public void Mouse_OldConstructor_StillUsesPrimaryOrigin()
    {
        var fake = new FakeMouse();
        var handler = new MouseCommandHandler(fake, () => (1920, 1080));

        handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "800|600"));

        Assert.Equal(new[] { "move 800,600" }, fake.Calls);
    }

    /// <summary>Luồng giống HostWindow: SET_QUALITY có trường màn hình → đổi màn → trả SCREEN_INFO mới; chuột đi theo màn mới.</summary>
    [Fact]
    public async Task EndToEnd_ControllerSelectsMonitorTwo_ThenMouseTargetsIt()
    {
        var display = new DisplaySelection(() => ThreeMonitors);
        var fake = new FakeMouse();
        var mouseHandler = new MouseCommandHandler(fake, () => display.Current.Bounds);
        var session = new ControlSessionHandler(Password, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(new TcpTransportFactory(), session, IPAddress.Loopback, port: 0)
        {
            ScreenInfoProvider = display.CreateScreenInfo,
            MessageResponseHandler = (_, message, _) =>
            {
                if (message.Type == MessageType.SetQuality && StreamQuality.TryParse(message, out StreamQuality q))
                {
                    if (q.Monitor is { } m)
                    {
                        display.TrySelect(m);
                    }

                    return Task.FromResult<ProtocolMessage?>(display.CreateScreenInfo());
                }

                return Task.FromResult<ProtocolMessage?>(null);
            },
            MessageHandler = (_, message, _) =>
            {
                mouseHandler.Handle(message);
                return Task.CompletedTask;
            },
        };
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        var infos = new List<HostScreenInfo>();
        controller.MessageReceived += message =>
        {
            if (HostScreenInfo.TryParse(message, out HostScreenInfo info))
            {
                lock (infos)
                {
                    infos.Add(info);
                }
            }
        };
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);
        await WaitUntilAsync(() => Count(infos) >= 1);

        await controller.SendAsync(StreamQualityPreset.Medium.ToMessage(monitor: 2));
        await WaitUntilAsync(() => Count(infos) >= 2);
        await controller.SendAsync(ProtocolMessage.FromText(MessageType.MouseMove, "960|540"));
        await WaitUntilAsync(() => fake.Calls.Count >= 1);

        lock (infos)
        {
            Assert.Equal(new HostScreenInfo(2560, 1440, 1, 3), infos[0]);
            Assert.Equal(new HostScreenInfo(1920, 1080, 2, 3), infos[1]);
        }

        Assert.Equal("move -960,540", Assert.Single(fake.Calls));
    }

    /// <summary>Đổi màn hình khi đang đứng yên: khung kế tiếp phải là full FRAME đúng kích thước màn mới.</summary>
    [Fact]
    public async Task EndToEnd_SwitchingMonitor_SendsFullFrameWithNewSize()
    {
        var display = new DisplaySelection(() => new[]
        {
            (new Rectangle(0, 0, 320, 180), true),
            (new Rectangle(320, 0, 200, 150), false),
        });
        string token = PasswordHelper.GenerateSessionToken();
        await using var server = VideoStreamServer.CreateWithBitmapSource(
            new TcpTransportFactory(),
            () => Solid(display.Current.Bounds.Size),
            IPAddress.Loopback,
            port: 0,
            targetFps: 20);
        display.SelectionChanged += _ => server.RequestFullFrame(); // giống VideoStreamServer.ForDisplay
        server.SetQuality(new StreamQuality(0.8f, 1.0f, 20));
        server.SetSessionToken(token);
        await server.StartAsync();

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        int width = 0;
        receiver.FrameReady += f => Volatile.Write(ref width, f.PixelWidth);
        await receiver.StartAsync("127.0.0.1", server.LocalEndpoint.Port, token);
        await WaitUntilAsync(() => Volatile.Read(ref width) == 320);

        Assert.True(display.TrySelect(2));
        await WaitUntilAsync(() => Volatile.Read(ref width) == 200);

        Assert.Equal(200, Volatile.Read(ref width));
    }

    [Fact]
    public void CaptureRegion_PrimaryBounds_ReturnsBitmapOfThatSize()
    {
        var capture = new ScreenCaptureService();
        Size screen = ScreenCaptureService.GetPrimaryScreenSize();
        try
        {
            using Bitmap bitmap = capture.CaptureRegion(new Rectangle(0, 0, screen.Width / 2, screen.Height / 2));
            Assert.Equal(screen.Width / 2, bitmap.Width);
            Assert.Equal(screen.Height / 2, bitmap.Height);
        }
        catch (Win32Exception)
        {
            // Không có desktop tương tác (CI chạy dạng service): bỏ qua như benchmark US08.
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => capture.CaptureRegion(Rectangle.Empty));
    }

    private static Bitmap Solid(Size size)
    {
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.SteelBlue);
        return bitmap;
    }

    private static int Count(List<HostScreenInfo> infos)
    {
        lock (infos)
        {
            return infos.Count;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline && !condition())
        {
            await Task.Delay(30);
        }
    }

    private sealed class FakeMouse : IMouseSimulator
    {
        private readonly List<string> _calls = new();

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_calls)
                {
                    return _calls.ToArray();
                }
            }
        }

        public void MoveTo(int x, int y) => Add($"move {x},{y}");

        public void SetButton(int button, bool isDown) => Add($"{(isDown ? "down" : "up")} {button}");

        public void Wheel(int notches) => Add($"wheel {notches}");

        private void Add(string call)
        {
            lock (_calls)
            {
                _calls.Add(call);
            }
        }
    }
}
