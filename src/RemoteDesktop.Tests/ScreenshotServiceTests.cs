using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.SystemOps;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;
using RemoteDesktop.Host.SystemOps;

namespace RemoteDesktop.Tests;

public sealed class ScreenshotServiceTests
{
    private const string Password = "A7K9Q2";
    private const int ScreenWidth = 1920;
    private const int ScreenHeight = 1080;

    [Fact]
    public async Task ScreenshotRequest_ReturnsNativeDimensionsAndPngBytes()
    {
        ScreenshotCapture capture = CreateCapture();
        var service = new ScreenshotService(() => capture);

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.Empty(MessageType.Screenshot));

        Assert.NotNull(response);
        Assert.Equal(MessageType.ScreenshotResult, response.Type);
        Assert.Equal(ScreenWidth, BinaryPrimitives.ReadInt32BigEndian(response.Payload.AsSpan(0, 4)));
        Assert.Equal(ScreenHeight, BinaryPrimitives.ReadInt32BigEndian(response.Payload.AsSpan(4, 4)));
        Assert.Equal(capture.Png, response.Payload.AsSpan(8).ToArray());
    }

    [Fact]
    public async Task ScreenshotRequest_WhenCaptureFails_ReturnsProtocolError()
    {
        var service = new ScreenshotService(() => throw new InvalidOperationException("capture failed"));

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.Empty(MessageType.Screenshot));

        Assert.NotNull(response);
        Assert.Equal(MessageType.Error, response.Type);
        Assert.StartsWith("44|", response.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoteScreenshotClient_SavesFiveUniqueFullResolutionPngs()
    {
        ScreenshotCapture capture = CreateCapture();
        var service = new ScreenshotService(() => capture);
        await using var host = CreateHost();
        host.MessageResponseHandler = service.HandleAsync;
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);

        var screenshotClient = new RemoteScreenshotClient(controller);
        string directory = Directory.CreateTempSubdirectory("RemoteDesktopMini-US18-").FullName;
        try
        {
            var screenshots = new List<SavedScreenshot>();
            for (int i = 0; i < 5; i++)
            {
                screenshots.Add(await screenshotClient.CaptureAndSaveAsync(directory)
                    .WaitAsync(TimeSpan.FromSeconds(5)));
            }

            Assert.Equal(5, screenshots.Select(screenshot => screenshot.Path).Distinct().Count());
            Assert.Equal(5, Directory.GetFiles(directory, "screenshot_*.png").Length);
            Assert.All(screenshots, screenshot =>
            {
                Assert.Equal(ScreenWidth, screenshot.Width);
                Assert.Equal(ScreenHeight, screenshot.Height);
                Assert.Matches(@"^screenshot_\d{8}_\d{6}\.png$", Path.GetFileName(screenshot.Path));
                using var bitmap = new Bitmap(screenshot.Path);
                Assert.Equal(ScreenWidth, bitmap.Width);
                Assert.Equal(ScreenHeight, bitmap.Height);
            });
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParseScreenshot_RejectsTruncatedPngAndMismatchedDimensions()
    {
        Assert.Throws<InvalidDataException>(() => RemoteScreenshotClient.ParseScreenshot(new byte[16]));

        byte[] capturePng = CreateCapture().Png;
        byte[] payload = new byte[8 + capturePng.Length];
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(0, 4), ScreenWidth - 1);
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(4, 4), ScreenHeight);
        capturePng.CopyTo(payload.AsSpan(8));

        Assert.Throws<InvalidDataException>(() => RemoteScreenshotClient.ParseScreenshot(payload));
    }

    private static ScreenshotCapture CreateCapture()
    {
        using var bitmap = new Bitmap(ScreenWidth, ScreenHeight, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.SteelBlue);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return new ScreenshotCapture(ScreenWidth, ScreenHeight, stream.ToArray());
    }

    private static HostServer CreateHost()
    {
        var sessionHandler = new ControlSessionHandler(Password, (_, _) => Task.FromResult(true));
        return new HostServer(new TcpTransportFactory(), sessionHandler, IPAddress.Loopback, port: 0);
    }
}
