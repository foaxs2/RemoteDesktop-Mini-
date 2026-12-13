using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Input;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>
/// US12 (nối dây App): Host gửi SCREEN_INFO ngay sau AUTH_OK; gói chuột từ Controller đi qua kênh 5000
/// tới MouseCommandHandler giống hệt cách HostWindow/ControllerWindow nối dây. Dùng chuột giả, không SendInput thật.
/// </summary>
public class MouseWiringTests
{
    private const string Password = "A7K9Q2";

    [Fact]
    public async Task ScreenInfo_IsSentRightAfterAuthOk_AndParsedByController()
    {
        await using var host = CreateHost(new FakeMouse());
        host.ScreenInfoProvider = () => MouseCommandHandler.CreateScreenInfo(1920, 1080);
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        var screenInfo = new TaskCompletionSource<HostScreenInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.MessageReceived += message =>
        {
            if (HostScreenInfo.TryParse(message, out HostScreenInfo info))
            {
                screenInfo.TrySetResult(info);
            }
        };

        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);

        HostScreenInfo received = await screenInfo.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new HostScreenInfo(1920, 1080), received);
    }

    [Fact]
    public async Task WithoutScreenInfoProvider_HostKeepsOldBehaviour()
    {
        await using var host = CreateHost(new FakeMouse());
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        int screenInfoCount = 0;
        controller.MessageReceived += message =>
        {
            if (message.Type == MessageType.ScreenInfo)
            {
                Interlocked.Increment(ref screenInfoCount);
            }
        };

        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);
        await Task.Delay(300);

        Assert.Equal(0, screenInfoCount);
    }

    [Fact]
    public async Task ClickOnView_TravelsOverControlChannel_ToHostMouse()
    {
        var fakeMouse = new FakeMouse();
        await using var host = CreateHost(fakeMouse);
        host.ScreenInfoProvider = () => MouseCommandHandler.CreateScreenInfo(1920, 1080);
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        var screenInfo = new TaskCompletionSource<HostScreenInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.MessageReceived += message =>
        {
            if (HostScreenInfo.TryParse(message, out HostScreenInfo info))
            {
                screenInfo.TrySetResult(info);
            }
        };
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);
        HostScreenInfo hostScreen = await screenInfo.Task.WaitAsync(TimeSpan.FromSeconds(3));

        await using var mouse = new RemoteMouseInput((message, ct) => controller.SendAsync(message, ct));

        // Ví dụ backlog: view 960x540, click (400, 300) → Host (800, 600); rồi cuộn lên 3 nấc.
        Assert.True(InputCoordinateMapper.TryMapToHost(400, 300, 960, 540, hostScreen, out int x, out int y));
        mouse.MoveTo(x, y);
        mouse.Press(RemoteMouseButton.Left);
        mouse.Release(RemoteMouseButton.Left);
        mouse.Wheel(-3);
        await mouse.FlushAsync();

        string[] calls = await fakeMouse.WaitForCallsAsync(4, TimeSpan.FromSeconds(3));
        Assert.Equal(["move 800,600", "down 1", "up 1", "wheel -3"], calls);
    }

    private static HostServer CreateHost(FakeMouse fakeMouse)
    {
        var handler = new ControlSessionHandler(Password, (_, _) => Task.FromResult(true));
        var host = new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0);
        var mouseHandler = new MouseCommandHandler(fakeMouse, () => (1920, 1080));
        host.MessageHandler = (_, message, _) =>
        {
            if (MouseCommandHandler.IsMouseMessage(message.Type))
            {
                mouseHandler.Handle(message);
            }

            return Task.CompletedTask;
        };
        return host;
    }

    private sealed class FakeMouse : IMouseSimulator
    {
        private readonly List<string> _calls = new();

        public void MoveTo(int x, int y) => Add($"move {x},{y}");

        public void SetButton(int button, bool isDown) => Add($"{(isDown ? "down" : "up")} {button}");

        public void Wheel(int notches) => Add($"wheel {notches}");

        public async Task<string[]> WaitForCallsAsync(int count, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                lock (_calls)
                {
                    if (_calls.Count >= count)
                    {
                        return _calls.ToArray();
                    }
                }

                await Task.Delay(20);
            }

            lock (_calls)
            {
                return _calls.ToArray();
            }
        }

        private void Add(string call)
        {
            lock (_calls)
            {
                _calls.Add(call);
            }
        }
    }
}
