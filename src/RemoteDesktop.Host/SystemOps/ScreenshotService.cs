using System.Buffers.Binary;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Host.Capture;

namespace RemoteDesktop.Host.SystemOps;

public sealed record ScreenshotCapture(int Width, int Height, byte[] Png);

[SupportedOSPlatform("windows")]
public sealed class ScreenshotService
{
    private readonly Func<ScreenshotCapture> _capture;

    public ScreenshotService(Func<ScreenshotCapture>? capture = null)
    {
        _capture = capture ?? CapturePrimaryScreen;
    }

    public Task<ProtocolMessage?> HandleAsync(
        IPEndPoint controller,
        ProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(message);

        if (message.Type != MessageType.Screenshot)
        {
            return Task.FromResult<ProtocolMessage?>(null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            ScreenshotCapture capture = _capture();
            if (capture.Width <= 0 || capture.Height <= 0 || capture.Png.Length == 0)
            {
                throw new InvalidDataException("Ảnh chụp hoặc kích thước ảnh không hợp lệ.");
            }

            if (capture.Png.Length > ProtocolLimits.Limit32MB - sizeof(int) * 2)
            {
                throw new InvalidDataException("Ảnh PNG vượt giới hạn 32 MB của giao thức.");
            }

            byte[] payload = new byte[sizeof(int) * 2 + capture.Png.Length];
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(0, sizeof(int)), capture.Width);
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(sizeof(int), sizeof(int)), capture.Height);
            capture.Png.CopyTo(payload.AsSpan(sizeof(int) * 2));
            return Task.FromResult<ProtocolMessage?>(new ProtocolMessage(MessageType.ScreenshotResult, payload));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or ExternalException or IOException or InvalidOperationException or ArgumentException)
        {
            return Task.FromResult<ProtocolMessage?>(
                ProtocolMessage.FromText(MessageType.Error, $"44|Không chụp được màn hình: {ex.Message}"));
        }
    }

    private static ScreenshotCapture CapturePrimaryScreen()
    {
        Size screen = ScreenCaptureService.GetPrimaryScreenSize();
        using var bitmap = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(0, 0, 0, 0, screen, CopyPixelOperation.SourceCopy);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return new ScreenshotCapture(screen.Width, screen.Height, stream.ToArray());
    }
}
