using System.IO;
using System.Windows.Media.Imaging;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>
/// Giải mã JPEG thành <see cref="BitmapSource"/> đã <c>Freeze()</c> để có thể tạo trên luồng nền
/// rồi gán sang UI thread qua Dispatcher mà không rò rỉ bộ nhớ.
/// </summary>
public static class JpegFrameDecoder
{
    public static BitmapSource Decode(byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        if (jpeg.Length == 0)
        {
            throw new ArgumentException("Khung hình rỗng.", nameof(jpeg));
        }

        using var stream = new MemoryStream(jpeg, writable: false);
        var image = new BitmapImage();
        image.BeginInit();
        // OnLoad: đọc hết dữ liệu ngay để có thể đóng MemoryStream sau khi EndInit.
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
