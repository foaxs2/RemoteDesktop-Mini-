using System.Buffers.Binary;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>
/// US27: ghép ảnh màn hình phía Controller. <c>FRAME</c> thay toàn bộ ảnh; <c>FRAME_PART</c>
/// (<c>x,y,w,h</c> Int32 Big-Endian + JPEG) vẽ đè đúng vùng đó lên ảnh đang giữ.
/// Giữ ảnh dạng buffer BGR32 trên luồng nền rồi xuất <see cref="BitmapSource"/> đã Freeze, nên không cần
/// UI thread (tương đương WriteableBitmap nhưng dùng được trong luồng giải mã và kiểm thử được).
/// Gói ô sai (ngoài khung, sai kích thước, JPEG hỏng, chưa có khung nền) bị bỏ qua.
/// </summary>
public sealed class DirtyRectCompositor
{
    public const int FramePartHeaderSize = 16;
    private const int BytesPerPixel = 4;

    private readonly Func<byte[], BitmapSource> _decoder;
    private BitmapSource? _base;
    private byte[]? _pixels;
    private BitmapSource? _snapshot;
    private bool _snapshotStale;

    public DirtyRectCompositor(Func<byte[], BitmapSource>? decoder = null)
    {
        _decoder = decoder ?? JpegFrameDecoder.Decode;
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public bool HasFrame => _base is not null;

    /// <summary>Ảnh hiện tại (đã Freeze) hoặc <c>null</c> nếu chưa nhận full <c>FRAME</c> nào.</summary>
    public BitmapSource? Current
    {
        get
        {
            if (_pixels is null)
            {
                return _base;
            }

            if (_snapshotStale || _snapshot is null)
            {
                BitmapSource snapshot = BitmapSource.Create(
                    Width, Height, 96, 96, PixelFormats.Bgr32, null, _pixels, Width * BytesPerPixel);
                snapshot.Freeze();
                _snapshot = snapshot;
                _snapshotStale = false;
            }

            return _snapshot;
        }
    }

    /// <summary>Thay toàn bộ ảnh bằng JPEG của <c>FRAME</c>. Trả <c>false</c> nếu JPEG hỏng (giữ ảnh cũ).</summary>
    public bool ApplyFullFrame(byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        BitmapSource? frame = TryDecode(jpeg);
        if (frame is null)
        {
            return false;
        }

        _base = frame;
        _pixels = null;
        _snapshot = null;
        _snapshotStale = false;
        Width = frame.PixelWidth;
        Height = frame.PixelHeight;
        return true;
    }

    /// <summary>Vẽ đè ô của <c>FRAME_PART</c>. Trả <c>false</c> nếu gói không hợp lệ hoặc chưa có khung nền.</summary>
    public bool ApplyPart(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (_base is null || !TryParseHeader(payload, out Int32Rect rect) || !FitsInFrame(rect))
        {
            return false;
        }

        BitmapSource? tile = TryDecode(payload[FramePartHeaderSize..]);
        if (tile is null || tile.PixelWidth != rect.Width || tile.PixelHeight != rect.Height)
        {
            return false;
        }

        EnsurePixelBuffer();
        int tileStride = rect.Width * BytesPerPixel;
        byte[] tilePixels = new byte[tileStride * rect.Height];
        new FormatConvertedBitmap(tile, PixelFormats.Bgr32, null, 0).CopyPixels(tilePixels, tileStride, 0);

        int frameStride = Width * BytesPerPixel;
        for (int row = 0; row < rect.Height; row++)
        {
            Buffer.BlockCopy(
                tilePixels,
                row * tileStride,
                _pixels!,
                (rect.Y + row) * frameStride + rect.X * BytesPerPixel,
                tileStride);
        }

        _snapshotStale = true;
        return true;
    }

    /// <summary>Đọc 16 byte đầu <c>x,y,w,h</c> (Int32 Big-Endian) của payload <c>FRAME_PART</c>.</summary>
    public static bool TryParseHeader(ReadOnlySpan<byte> payload, out Int32Rect rect)
    {
        rect = Int32Rect.Empty;
        if (payload.Length <= FramePartHeaderSize)
        {
            return false;
        }

        int x = BinaryPrimitives.ReadInt32BigEndian(payload[0..4]);
        int y = BinaryPrimitives.ReadInt32BigEndian(payload[4..8]);
        int w = BinaryPrimitives.ReadInt32BigEndian(payload[8..12]);
        int h = BinaryPrimitives.ReadInt32BigEndian(payload[12..16]);
        if (x < 0 || y < 0 || w <= 0 || h <= 0)
        {
            return false;
        }

        rect = new Int32Rect(x, y, w, h);
        return true;
    }

    private bool FitsInFrame(Int32Rect rect) =>
        (long)rect.X + rect.Width <= Width && (long)rect.Y + rect.Height <= Height;

    /// <summary>Lần đầu có ô: chuyển ảnh nền sang buffer BGR32 để vẽ đè.</summary>
    private void EnsurePixelBuffer()
    {
        if (_pixels is not null)
        {
            return;
        }

        int stride = Width * BytesPerPixel;
        _pixels = new byte[stride * Height];
        new FormatConvertedBitmap(_base!, PixelFormats.Bgr32, null, 0).CopyPixels(_pixels, stride, 0);
    }

    private BitmapSource? TryDecode(byte[] jpeg)
    {
        try
        {
            return _decoder(jpeg);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException or FileFormatException)
        {
            return null;
        }
    }
}
