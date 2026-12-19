using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.Capture;

/// <summary>Kết quả mã hóa một khung: các gói cần gửi (1 <c>FRAME</c> hoặc nhiều <c>FRAME_PART</c>, có thể rỗng).</summary>
public sealed record EncodedFrameUpdate(IReadOnlyList<ProtocolMessage> Messages, bool IsFullFrame, int DirtyTiles, int TotalTiles)
{
    public static EncodedFrameUpdate Empty(int totalTiles) => new(Array.Empty<ProtocolMessage>(), false, 0, totalTiles);

    public long PayloadBytes => Messages.Sum(m => (long)m.Payload.Length);
}

/// <summary>
/// US27: chia khung (đã scale) thành lưới ô <see cref="TileSize"/>×<see cref="TileSize"/>, so sánh với khung
/// <b>đã gửi</b> gần nhất và chỉ gửi các ô đổi bằng <c>FRAME_PART</c>
/// (16 byte đầu <c>x,y,w,h</c> Int32 Big-Endian + JPEG của vùng). Các ô đổi liền kề được gộp thành hình chữ nhật
/// để giảm số gói. Gửi full <c>FRAME</c> khi: khung đầu, đổi kích thước, bị yêu cầu (định kỳ 5 s / đổi chất lượng),
/// hoặc vùng đổi ≥ <see cref="FullFrameAreaRatio"/> diện tích (rẻ hơn gửi từng ô).
/// So sánh với khung đã gửi (không phải khung vừa chụp) nên khung bị bỏ ở hàng đợi US21 không làm mất thay đổi.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DirtyRectEncoder
{
    public const int DefaultTileSize = 64;
    public const int FramePartHeaderSize = 16;
    public const double FullFrameAreaRatio = 0.5;

    private const int BytesPerPixel = 3;

    private byte[] _previous = Array.Empty<byte>();
    private byte[] _current = Array.Empty<byte>();
    private int _width;
    private int _height;
    private bool _hasPrevious;

    public DirtyRectEncoder(int tileSize = DefaultTileSize)
    {
        if (tileSize is < 8 or > 512)
        {
            throw new ArgumentOutOfRangeException(nameof(tileSize), tileSize, "Kích thước ô phải trong khoảng 8..512 (thường 64 hoặc 128).");
        }

        TileSize = tileSize;
    }

    public int TileSize { get; }

    /// <summary>Quên khung đã gửi: lần mã hóa kế tiếp chắc chắn là full <c>FRAME</c>.</summary>
    public void Reset() => _hasPrevious = false;

    /// <summary>Scale <paramref name="source"/> theo <paramref name="quality"/>.Scale rồi tạo các gói cần gửi.</summary>
    public EncodedFrameUpdate Encode(Bitmap source, StreamQuality quality, bool forceFull)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(quality);

        Size target = ScreenCaptureService.ComputeTargetSize(source.Width, source.Height, quality.Scale);
        using Bitmap scaled = target == source.Size && source.PixelFormat == PixelFormat.Format24bppRgb
            ? (Bitmap)source.Clone()
            : ScreenCaptureService.ScaleTo(source, target);

        int width = scaled.Width;
        int height = scaled.Height;
        int totalTiles = TileCount(width, TileSize) * TileCount(height, TileSize);
        CopyPixels(scaled, width, height);

        bool sizeChanged = width != _width || height != _height;
        if (forceFull || !_hasPrevious || sizeChanged)
        {
            return CommitFull(scaled, quality, totalTiles);
        }

        IReadOnlyList<Rectangle> dirty = FindDirtyRects(_previous, _current, width, height, BytesPerPixel, TileSize, out int dirtyTiles);
        if (dirtyTiles == 0)
        {
            return EncodedFrameUpdate.Empty(totalTiles);
        }

        long dirtyArea = dirty.Sum(r => (long)r.Width * r.Height);
        if (dirtyArea >= FullFrameAreaRatio * width * height)
        {
            return CommitFull(scaled, quality, totalTiles);
        }

        var messages = new List<ProtocolMessage>(dirty.Count);
        foreach (Rectangle rect in dirty)
        {
            using Bitmap region = scaled.Clone(rect, PixelFormat.Format24bppRgb);
            byte[] jpeg = ScreenCaptureService.EncodeJpegOnly(region, quality.Quality);
            messages.Add(new ProtocolMessage(MessageType.FramePart, BuildFramePartPayload(rect, jpeg)));
        }

        SwapBuffers();
        return new EncodedFrameUpdate(messages, IsFullFrame: false, dirtyTiles, totalTiles);
    }

    /// <summary>
    /// So sánh 2 buffer pixel liền dòng (stride = width × bytesPerPixel) theo lưới ô, trả các hình chữ nhật đổi:
    /// ô đổi liền nhau trên cùng hàng ô được gộp ngang, rồi các dải giống hệt (cùng x, w) ở hàng ô kế tiếp được gộp dọc.
    /// </summary>
    public static IReadOnlyList<Rectangle> FindDirtyRects(
        ReadOnlySpan<byte> previous,
        ReadOnlySpan<byte> current,
        int width,
        int height,
        int bytesPerPixel,
        int tileSize,
        out int dirtyTiles)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerPixel);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tileSize);
        int stride = checked(width * bytesPerPixel);
        int required = checked(stride * height);
        if (previous.Length < required || current.Length < required)
        {
            throw new ArgumentException("Buffer pixel ngắn hơn kích thước khung khai báo.");
        }

        int cols = TileCount(width, tileSize);
        int rows = TileCount(height, tileSize);
        dirtyTiles = 0;

        var result = new List<Rectangle>();
        // Dải đang mở từ hàng ô trước, khóa = (x, w), để gộp dọc.
        var open = new Dictionary<(int X, int W), int>();

        for (int ty = 0; ty < rows; ty++)
        {
            int y0 = ty * tileSize;
            int h = Math.Min(tileSize, height - y0);
            var stillOpen = new Dictionary<(int X, int W), int>();

            int tx = 0;
            while (tx < cols)
            {
                if (!IsTileDirty(previous, current, stride, bytesPerPixel, tx * tileSize, y0, Math.Min(tileSize, width - tx * tileSize), h))
                {
                    tx++;
                    continue;
                }

                int runStart = tx;
                while (tx < cols &&
                       IsTileDirty(previous, current, stride, bytesPerPixel, tx * tileSize, y0, Math.Min(tileSize, width - tx * tileSize), h))
                {
                    tx++;
                }

                dirtyTiles += tx - runStart;
                int x = runStart * tileSize;
                int w = Math.Min(tx * tileSize, width) - x;
                var key = (x, w);
                if (open.TryGetValue(key, out int index))
                {
                    Rectangle r = result[index];
                    result[index] = new Rectangle(r.X, r.Y, r.Width, r.Height + h);
                    stillOpen[key] = index;
                }
                else
                {
                    result.Add(new Rectangle(x, y0, w, h));
                    stillOpen[key] = result.Count - 1;
                }
            }

            open = stillOpen;
        }

        return result;
    }

    /// <summary>Payload <c>FRAME_PART</c>: <c>x,y,w,h</c> (4 × Int32 Big-Endian) rồi tới JPEG.</summary>
    public static byte[] BuildFramePartPayload(Rectangle rect, byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        byte[] payload = new byte[FramePartHeaderSize + jpeg.Length];
        Span<byte> header = payload.AsSpan(0, FramePartHeaderSize);
        BinaryPrimitives.WriteInt32BigEndian(header[0..4], rect.X);
        BinaryPrimitives.WriteInt32BigEndian(header[4..8], rect.Y);
        BinaryPrimitives.WriteInt32BigEndian(header[8..12], rect.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[12..16], rect.Height);
        jpeg.CopyTo(payload.AsSpan(FramePartHeaderSize));
        return payload;
    }

    private static bool IsTileDirty(
        ReadOnlySpan<byte> previous,
        ReadOnlySpan<byte> current,
        int stride,
        int bytesPerPixel,
        int x,
        int y,
        int w,
        int h)
    {
        int offsetInRow = x * bytesPerPixel;
        int length = w * bytesPerPixel;
        for (int row = y; row < y + h; row++)
        {
            int start = row * stride + offsetInRow;
            if (!previous.Slice(start, length).SequenceEqual(current.Slice(start, length)))
            {
                return true;
            }
        }

        return false;
    }

    private static int TileCount(int length, int tileSize) => (length + tileSize - 1) / tileSize;

    private EncodedFrameUpdate CommitFull(Bitmap scaled, StreamQuality quality, int totalTiles)
    {
        byte[] jpeg = ScreenCaptureService.EncodeJpegOnly(scaled, quality.Quality);
        SwapBuffers();
        _width = scaled.Width;
        _height = scaled.Height;
        _hasPrevious = true;
        return new EncodedFrameUpdate(
            new[] { new ProtocolMessage(MessageType.Frame, jpeg) }, IsFullFrame: true, totalTiles, totalTiles);
    }

    /// <summary>Chép pixel 24bpp của ảnh đã scale vào <see cref="_current"/> (liền dòng, bỏ padding stride).</summary>
    private void CopyPixels(Bitmap scaled, int width, int height)
    {
        int rowBytes = checked(width * BytesPerPixel);
        int required = checked(rowBytes * height);
        if (_current.Length != required)
        {
            _current = new byte[required];
        }

        BitmapData data = scaled.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), _current, y * rowBytes, rowBytes);
            }
        }
        finally
        {
            scaled.UnlockBits(data);
        }
    }

    private void SwapBuffers() => (_previous, _current) = (_current, _previous);
}
