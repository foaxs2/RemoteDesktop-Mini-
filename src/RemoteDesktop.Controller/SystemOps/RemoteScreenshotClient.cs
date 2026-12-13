using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.SystemOps;

public sealed record SavedScreenshot(string Path, int Width, int Height);

public sealed class RemoteScreenshotClient
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly ControllerClient _client;

    public RemoteScreenshotClient(ControllerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<SavedScreenshot> CaptureAndSaveAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (_client.Status != ControllerConnectionStatus.Connected)
        {
            throw new InvalidOperationException("Controller chưa kết nối tới Host.");
        }

        Directory.CreateDirectory(directory);
        ProtocolMessage response = await _client.RequestAsync(
            ProtocolMessage.Empty(MessageType.Screenshot),
            MessageType.ScreenshotResult,
            cancellationToken).ConfigureAwait(false);
        if (response.Type == MessageType.Error)
        {
            string[] parts = response.GetText().Split('|', 2);
            throw new InvalidOperationException(
                parts.Length == 2 ? parts[1] : "Host không thể chụp ảnh màn hình.");
        }

        if (response.Type != MessageType.ScreenshotResult)
        {
            throw new IOException($"Host trả về loại phản hồi không mong đợi: {response.Type}.");
        }

        (int width, int height, byte[] png) = ParseScreenshot(response.Payload);
        string path = await SaveUniquePngAsync(directory, png, cancellationToken).ConfigureAwait(false);
        return new SavedScreenshot(path, width, height);
    }

    public static (int Width, int Height, byte[] Png) ParseScreenshot(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        const int protocolHeaderLength = sizeof(int) * 2;
        const int pngHeaderLength = 33;
        if (payload.Length < protocolHeaderLength + pngHeaderLength)
        {
            throw new InvalidDataException("Dữ liệu ảnh chụp bị thiếu hoặc không hợp lệ.");
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, sizeof(int)));
        int height = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(sizeof(int), sizeof(int)));
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("Kích thước ảnh chụp không hợp lệ.");
        }

        ReadOnlySpan<byte> png = payload.AsSpan(8);
        if (!png[..PngSignature.Length].SequenceEqual(PngSignature))
        {
            throw new InvalidDataException("Host không trả về dữ liệu PNG hợp lệ.");
        }

        if (!png.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            throw new InvalidDataException("Ảnh PNG không có phần đầu IHDR hợp lệ.");
        }

        int pngWidth = BinaryPrimitives.ReadInt32BigEndian(png.Slice(16, sizeof(int)));
        int pngHeight = BinaryPrimitives.ReadInt32BigEndian(png.Slice(20, sizeof(int)));
        if (pngWidth != width || pngHeight != height)
        {
            throw new InvalidDataException("Kích thước PNG không trùng với metadata của ảnh chụp.");
        }

        return (width, height, payload.AsSpan(8).ToArray());
    }

    private static async Task<string> SaveUniquePngAsync(
        string directory,
        byte[] png,
        CancellationToken cancellationToken)
    {
        DateTime baseTimestamp = DateTime.Now;
        for (int offsetSeconds = 0; offsetSeconds < 100_000; offsetSeconds++)
        {
            string timestamp = baseTimestamp.AddSeconds(offsetSeconds)
                .ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string fileName = $"screenshot_{timestamp}.png";
            string path = Path.Combine(directory, fileName);
            FileStream stream;
            try
            {
                stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    useAsync: true);
            }
            catch (IOException) when (File.Exists(path))
            {
                continue;
            }

            try
            {
                await using (stream)
                {
                    await stream.WriteAsync(png, cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                File.Delete(path);
                throw;
            }

            return path;
        }

        throw new IOException("Không thể tạo tên tệp ảnh chụp duy nhất.");
    }
}
