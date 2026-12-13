using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RemoteDesktop.Host.Capture;

/// <summary>
/// US21: phát hiện thay đổi khung hình phía Host bằng kỹ thuật lấy mẫu điểm ảnh (pixel sampling)
/// theo bước nhảy cố định qua <see cref="Bitmap.LockBits(Rectangle, ImageLockMode, PixelFormat)"/> / span byte thô.
/// Khung đầu tiên hoặc khi đổi kích thước luôn trả <c>true</c>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class FrameChangeDetector
{
    public const int DefaultSampleStep = 16;

    private byte[] _previousSamples = Array.Empty<byte>();
    private byte[] _rowBuffer = Array.Empty<byte>();
    private int _lastWidth;
    private int _lastHeight;
    private int _lastChannels;
    private bool _hasPrevious;

    public FrameChangeDetector(int sampleStep = DefaultSampleStep)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleStep);
        SampleStep = sampleStep;
    }

    public int SampleStep { get; }

    /// <summary>Xóa trạng thái khung trước để lần kiểm tra kế tiếp luôn coi là có thay đổi.</summary>
    public void Reset()
    {
        _hasPrevious = false;
        _lastWidth = 0;
        _lastHeight = 0;
        _lastChannels = 0;
    }

    /// <summary>Kiểm tra <see cref="Bitmap"/> hiện tại có thay đổi so với khung trước hay không.</summary>
    public bool HasChanged(Bitmap frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("Kích thước ảnh không hợp lệ.", nameof(frame));
        }

        PixelFormat lockFormat = frame.PixelFormat switch
        {
            PixelFormat.Format24bppRgb => PixelFormat.Format24bppRgb,
            PixelFormat.Format32bppRgb => PixelFormat.Format32bppRgb,
            PixelFormat.Format32bppArgb => PixelFormat.Format32bppArgb,
            PixelFormat.Format32bppPArgb => PixelFormat.Format32bppPArgb,
            _ => PixelFormat.Format24bppRgb
        };

        int bytesPerPixel = lockFormat == PixelFormat.Format24bppRgb ? 3 : 4;
        int channels = lockFormat is PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb ? 4 : 3;
        int rowByteWidth = checked(width * bytesPerPixel);
        if (_rowBuffer.Length < rowByteWidth)
        {
            _rowBuffer = new byte[rowByteWidth];
        }

        var rect = new Rectangle(0, 0, width, height);
        BitmapData data = frame.LockBits(rect, ImageLockMode.ReadOnly, lockFormat);
        try
        {
            bool resetBaseline = PrepareSampleBuffer(width, height, channels);
            int sampleOffset = 0;
            bool changed = false;

            for (int y = 0; y < height; y += SampleStep)
            {
                IntPtr rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(rowPtr, _rowBuffer, 0, rowByteWidth);
                if (CompareAndUpdateRow(
                        _rowBuffer.AsSpan(0, rowByteWidth),
                        width,
                        bytesPerPixel,
                        channels,
                        ref sampleOffset,
                        resetBaseline))
                {
                    changed = true;
                }
            }

            CommitFrameState(width, height, channels);
            return resetBaseline || changed;
        }
        finally
        {
            frame.UnlockBits(data);
        }
    }

    /// <summary>Kiểm tra thay đổi trực tiếp trên buffer byte thô (không cần tạo <see cref="Bitmap"/>).</summary>
    public bool HasChanged(
        ReadOnlySpan<byte> pixelData,
        int width,
        int height,
        int stride,
        int bytesPerPixel)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerPixel);
        if (bytesPerPixel > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(bytesPerPixel), bytesPerPixel, "Hỗ trợ tối đa 4 byte/pixel.");
        }

        int rowByteWidth = checked(width * bytesPerPixel);
        if (stride < rowByteWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(stride), stride, "stride phải >= width * bytesPerPixel.");
        }

        int minimumLength = checked((height - 1) * stride + rowByteWidth);
        if (pixelData.Length < minimumLength)
        {
            throw new ArgumentException("Dữ liệu pixel ngắn hơn kích thước khung hình khai báo.", nameof(pixelData));
        }

        int channels = bytesPerPixel;
        bool resetBaseline = PrepareSampleBuffer(width, height, channels);
        int sampleOffset = 0;
        bool changed = false;

        for (int y = 0; y < height; y += SampleStep)
        {
            ReadOnlySpan<byte> rowSpan = pixelData.Slice(y * stride, rowByteWidth);
            if (CompareAndUpdateRow(
                    rowSpan,
                    width,
                    bytesPerPixel,
                    channels,
                    ref sampleOffset,
                    resetBaseline))
            {
                changed = true;
            }
        }

        CommitFrameState(width, height, channels);
        return resetBaseline || changed;
    }

    private bool PrepareSampleBuffer(int width, int height, int channels)
    {
        int sampleCols = (width + SampleStep - 1) / SampleStep;
        int sampleRows = (height + SampleStep - 1) / SampleStep;
        int requiredBytes = checked(sampleRows * sampleCols * channels);
        if (_previousSamples.Length < requiredBytes)
        {
            _previousSamples = new byte[requiredBytes];
        }

        return !_hasPrevious ||
               width != _lastWidth ||
               height != _lastHeight ||
               channels != _lastChannels;
    }

    private void CommitFrameState(int width, int height, int channels)
    {
        _lastWidth = width;
        _lastHeight = height;
        _lastChannels = channels;
        _hasPrevious = true;
    }

    private bool CompareAndUpdateRow(
        ReadOnlySpan<byte> rowSpan,
        int width,
        int bytesPerPixel,
        int channels,
        ref int sampleOffset,
        bool resetBaseline)
    {
        bool rowChanged = false;
        for (int x = 0; x < width; x += SampleStep)
        {
            int pixelOffset = x * bytesPerPixel;
            for (int c = 0; c < channels; c++)
            {
                byte current = rowSpan[pixelOffset + c];
                if (resetBaseline)
                {
                    _previousSamples[sampleOffset] = current;
                }
                else if (_previousSamples[sampleOffset] != current)
                {
                    _previousSamples[sampleOffset] = current;
                    rowChanged = true;
                }

                sampleOffset++;
            }
        }

        return rowChanged;
    }
}
