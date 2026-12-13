using System.Net;
using System.Windows.Media.Imaging;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.Rendering;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>
/// US09 (nối dây App): HostServer báo token sau AUTH_OK và báo khi phiên kết thúc,
/// để HostWindow chuyển token cho VideoStreamServer — luồng giống hệt App thật.
/// </summary>
public class HostSessionEventsTests
{
    private const string Password = "A7K9Q2";
    private static readonly byte[] SampleJpeg = CreateSampleJpeg();

    [Fact]
    public async Task SessionAuthenticated_RaisesSameTokenAsController_AndSessionEndedOnDisconnect()
    {
        await using var host = CreateHost(approve: true);
        var authenticated = new TaskCompletionSource<(IPEndPoint, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SessionAuthenticated += (endpoint, token) => authenticated.TrySetResult((endpoint, token));
        host.SessionEnded += endpoint => ended.TrySetResult(endpoint);
        await host.StartAsync();

        var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string controllerToken = await controller.AuthenticateAsync(Password);

        (IPEndPoint endpoint, string hostToken) = await authenticated.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(controllerToken, hostToken);
        Assert.Equal(IPAddress.Loopback, endpoint.Address);
        Assert.False(ended.Task.IsCompleted);

        await controller.DisposeAsync();

        IPEndPoint endedEndpoint = await ended.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(endpoint, endedEndpoint);
    }

    [Fact]
    public async Task RejectedOrWrongPassword_DoesNotRaiseSessionEvents()
    {
        await using var host = CreateHost(approve: false);
        int events = 0;
        host.SessionAuthenticated += (_, _) => Interlocked.Increment(ref events);
        host.SessionEnded += _ => Interlocked.Increment(ref events);
        await host.StartAsync();

        await using (var rejected = new ControllerClient(new TcpTransportFactory()))
        {
            await rejected.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            await Assert.ThrowsAnyAsync<Exception>(() => rejected.AuthenticateAsync(Password));
        }

        await using (var wrong = new ControllerClient(new TcpTransportFactory()))
        {
            await wrong.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            await Assert.ThrowsAnyAsync<Exception>(() => wrong.AuthenticateAsync("BBBBBB"));
        }

        await Task.Delay(200);
        Assert.Equal(0, events);
    }

    /// <summary>Đúng cách HostWindow nối dây: SessionAuthenticated → SetSessionToken; SessionEnded → SetSessionToken(null).</summary>
    [Fact]
    public async Task AppWiring_VideoStartsAfterAuthAndStopsWhenSessionEnds()
    {
        await using var host = CreateHost(approve: true);
        await using var video = new VideoStreamServer(
            new TcpTransportFactory(), () => SampleJpeg, IPAddress.Loopback, port: 0, targetFps: 10);
        host.SessionAuthenticated += (_, token) => video.SetSessionToken(token);
        host.SessionEnded += _ => video.SetSessionToken(null);
        await host.StartAsync();
        await video.StartAsync();

        var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string token = await controller.AuthenticateAsync(Password);

        await using var receiver = new FrameReceiver(new TcpTransportFactory());
        var firstFrame = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        var videoClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.FrameReady += frame => firstFrame.TrySetResult(frame);
        receiver.Disconnected += _ => videoClosed.TrySetResult();
        await receiver.StartAsync("127.0.0.1", video.LocalEndpoint.Port, token);

        BitmapSource frame = await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(64, frame.PixelWidth);

        // Controller ngắt kênh 5000 → Host kết thúc phiên → kênh hình bị đóng theo.
        await controller.DisposeAsync();
        await videoClosed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(video.IsStreaming);
    }

    private static HostServer CreateHost(bool approve)
    {
        var handler = new ControlSessionHandler(Password, (_, _) => Task.FromResult(approve));
        return new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0);
    }

    private static byte[] CreateSampleJpeg()
    {
        using var bitmap = new System.Drawing.Bitmap(64, 36);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.Clear(System.Drawing.Color.SteelBlue);
        }

        return ScreenCaptureService.EncodeScaledJpeg(bitmap, 0.6f, 1.0f);
    }
}
