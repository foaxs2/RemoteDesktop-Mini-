using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Host.Input;

namespace RemoteDesktop.Tests;

/// <summary>
/// US12: throttle MOUSE_MOVE 30 ms phía Controller, kiểm tra payload phía Host và các phép tính Win32.
/// Không gọi SendInput thật để test không điều khiển chuột của máy chạy test.
/// </summary>
public class MouseInputTests
{
    [Fact]
    public async Task MoveTo_200MovesIn300ms_ThrottledTo30msAndLastPositionDelivered()
    {
        var sent = new List<ProtocolMessage>();
        await using var mouse = new RemoteMouseInput((m, _) =>
        {
            lock (sent)
            {
                sent.Add(m);
            }

            return Task.CompletedTask;
        });

        // Đo cả cửa sổ thời gian ở luồng test. Không đo khoảng cách từng cặp gói lúc gửi, vì trên máy CI
        // chậm hàng đợi gửi có thể khựng rồi xả 2 gói sát nhau dù throttle lúc xếp hàng vẫn đúng 30 ms.
        var window = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 1; i <= 200; i++)
        {
            mouse.MoveTo(i, i);
            await Task.Delay(1);
        }

        await Task.Delay(100);
        window.Stop();
        await mouse.FlushAsync();

        List<ProtocolMessage> moves;
        lock (sent)
        {
            moves = sent.Where(m => m.Type == MessageType.MouseMove).ToList();
        }

        // Throttle 30 ms: trong cửa sổ T ms không thể có quá T/30 + 2 gói (gói đầu gửi ngay + gói xả cuối).
        int maxAllowed = (int)(window.ElapsedMilliseconds / 30) + 2;
        Assert.InRange(moves.Count, 2, maxAllowed);
        Assert.True(moves.Count < 200, "MOUSE_MOVE không được throttle.");
        Assert.Equal("200|200", moves[^1].GetText());
    }

    [Fact]
    public async Task Click_SendsPendingMoveBeforePressAndRelease()
    {
        var sent = new List<ProtocolMessage>();
        await using var mouse = new RemoteMouseInput((m, _) =>
        {
            lock (sent)
            {
                sent.Add(m);
            }

            return Task.CompletedTask;
        }, TimeSpan.FromSeconds(10));

        mouse.MoveTo(1, 1);      // gửi ngay (gói đầu tiên)
        mouse.MoveTo(800, 600);  // bị throttle, đang chờ
        mouse.Press(RemoteMouseButton.Left);
        mouse.Release(RemoteMouseButton.Left);
        await mouse.FlushAsync();

        string[] trace = sent.Select(m => $"{m.Type}:{m.GetText()}").ToArray();
        Assert.Equal(
            ["MouseMove:1|1", "MouseMove:800|600", "MousePress:1", "MouseRelease:1"],
            trace);
    }

    [Fact]
    public async Task DragAndRightClickAndWheel_ProduceProtocolPayloads()
    {
        var sent = new List<ProtocolMessage>();
        await using var mouse = new RemoteMouseInput((m, _) =>
        {
            lock (sent)
            {
                sent.Add(m);
            }

            return Task.CompletedTask;
        }, TimeSpan.Zero);

        mouse.MoveTo(100, 100);
        mouse.Press(RemoteMouseButton.Left);
        mouse.MoveTo(300, 200);
        mouse.Release(RemoteMouseButton.Left);
        mouse.Press(RemoteMouseButton.Right);
        mouse.Release(RemoteMouseButton.Right);
        mouse.Wheel(-3);
        mouse.Wheel(0);
        mouse.Wheel(99);
        await mouse.FlushAsync();

        string[] trace = sent.Select(m => $"{m.Type}:{m.GetText()}").ToArray();
        Assert.Equal(
            [
                "MouseMove:100|100", "MousePress:1", "MouseMove:300|200", "MouseRelease:1",
                "MousePress:3", "MouseRelease:3", "MouseWheel:-3", "MouseWheel:20"
            ],
            trace);
    }

    [Fact]
    public async Task ReleaseAll_ReleasesEveryHeldButton()
    {
        var sent = new List<ProtocolMessage>();
        await using var mouse = new RemoteMouseInput((m, _) =>
        {
            lock (sent)
            {
                sent.Add(m);
            }

            return Task.CompletedTask;
        });

        mouse.Press(RemoteMouseButton.Left);
        mouse.Press(RemoteMouseButton.Middle);
        mouse.ReleaseAll();
        await mouse.FlushAsync();

        Assert.Empty(mouse.PressedButtons);
        Assert.Equal(2, sent.Count(m => m.Type == MessageType.MouseRelease));
    }

    [Fact]
    public async Task SendFailure_IsReportedAndQueueKeepsRunning()
    {
        int calls = 0;
        var errors = new List<Exception>();
        await using var mouse = new RemoteMouseInput((_, _) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new IOException("mất kết nối");
            }

            return Task.CompletedTask;
        });
        mouse.SendFailed += errors.Add;

        mouse.Press(RemoteMouseButton.Left);
        mouse.Release(RemoteMouseButton.Left);
        await mouse.FlushAsync();

        Assert.Single(errors);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Press_InvalidButton_Throws()
    {
        await using var mouse = new RemoteMouseInput((_, _) => Task.CompletedTask);

        Assert.Throws<ArgumentOutOfRangeException>(() => mouse.Press((RemoteMouseButton)4));
    }

    // ---------------- Host ----------------

    [Fact]
    public void HostHandler_ExecutesValidCommandsAndClampsToScreen()
    {
        var fake = new FakeMouse();
        var handler = new MouseCommandHandler(fake, () => (1920, 1080));

        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "800|600")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MouseMove, "5000|5000")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MousePress, "1")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MouseRelease, "1")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MousePress, "3")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MouseRelease, "3")));
        Assert.True(handler.Handle(ProtocolMessage.FromText(MessageType.MouseWheel, "-3")));

        Assert.Equal(
            ["move 800,600", "move 1919,1079", "down 1", "up 1", "down 3", "up 3", "wheel -3"],
            fake.Calls);
    }

    [Theory]
    [InlineData(MessageType.MouseMove, "800")]
    [InlineData(MessageType.MouseMove, "800|600|1")]
    [InlineData(MessageType.MouseMove, "-5|10")]
    [InlineData(MessageType.MouseMove, "a|b")]
    [InlineData(MessageType.MouseMove, "999999|1")]
    [InlineData(MessageType.MousePress, "0")]
    [InlineData(MessageType.MousePress, "4")]
    [InlineData(MessageType.MousePress, "left")]
    [InlineData(MessageType.MouseRelease, "")]
    [InlineData(MessageType.MouseWheel, "0")]
    [InlineData(MessageType.MouseWheel, "21")]
    [InlineData(MessageType.MouseWheel, "x")]
    [InlineData(MessageType.KeyPress, "17")]
    public void HostHandler_RejectsMalformedPayloadsWithoutSimulating(MessageType type, string payload)
    {
        var fake = new FakeMouse();
        var handler = new MouseCommandHandler(fake, () => (1920, 1080));

        Assert.False(handler.Handle(ProtocolMessage.FromText(type, payload)));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void CreateScreenInfo_FormatsWidthAndHeight()
    {
        ProtocolMessage message = MouseCommandHandler.CreateScreenInfo(1920, 1080);

        Assert.Equal(MessageType.ScreenInfo, message.Type);
        Assert.Equal("1920|1080", message.GetText());
        Assert.True(HostScreenInfo.TryParse(message, out HostScreenInfo parsed));
        Assert.Equal(new HostScreenInfo(1920, 1080), parsed);
    }

    [Theory]
    // Desktop ảo chỉ có màn chính 1920x1080.
    [InlineData(0, 0, 0, 0, 1920, 1080, 0, 0)]
    [InlineData(1919, 1079, 0, 0, 1920, 1080, 65535, 65535)]
    [InlineData(960, 540, 0, 0, 1920, 1080, 32785, 32798)]
    // Màn phụ 1920px nằm bên trái màn chính → desktop ảo bắt đầu ở x = -1920.
    [InlineData(0, 0, -1920, 0, 3840, 1080, 32776, 0)]
    public void ToAbsolute_NormalizesIntoVirtualDesktop(
        int x, int y, int left, int top, int width, int height, int expectedDx, int expectedDy)
    {
        var (dx, dy) = Win32InputSimulator.ToAbsolute(x, y, left, top, width, height);

        Assert.InRange(dx, expectedDx - 20, expectedDx + 20);
        Assert.InRange(dy, expectedDy - 20, expectedDy + 20);
    }

    [Fact]
    public void WheelData_ProtocolNegativeIsScrollUp()
    {
        // PROTOCOL.md: âm = cuộn lên; Windows: mouseData dương = cuộn lên.
        Assert.Equal(360, Win32InputSimulator.ToWheelData(-3));
        Assert.Equal(-120, Win32InputSimulator.ToWheelData(1));
    }

    [Fact]
    public void ButtonFlags_MatchWin32Constants()
    {
        Assert.Equal(0x0002u, Win32InputSimulator.GetButtonFlag(1, isDown: true));
        Assert.Equal(0x0004u, Win32InputSimulator.GetButtonFlag(1, isDown: false));
        Assert.Equal(0x0020u, Win32InputSimulator.GetButtonFlag(2, isDown: true));
        Assert.Equal(0x0010u, Win32InputSimulator.GetButtonFlag(3, isDown: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32InputSimulator.GetButtonFlag(4, isDown: true));
    }

    [Fact]
    public void InputStruct_HasWin32Size()
    {
        Assert.Equal(IntPtr.Size == 8 ? 40 : 28, Win32InputSimulator.InputStructSize);
    }

    private sealed class FakeMouse : IMouseSimulator
    {
        public List<string> Calls { get; } = new();

        public void MoveTo(int x, int y) => Calls.Add($"move {x},{y}");

        public void SetButton(int button, bool isDown) => Calls.Add($"{(isDown ? "down" : "up")} {button}");

        public void Wheel(int notches) => Calls.Add($"wheel {notches}");
    }
}
