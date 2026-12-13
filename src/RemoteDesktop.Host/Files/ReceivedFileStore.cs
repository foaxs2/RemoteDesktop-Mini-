using System.IO;

namespace RemoteDesktop.Host.Files;

public sealed class ReceivedFileStore
{
    private const int MaxCollisionAttempts = 1000;
    private readonly string _directory;
    private readonly string? _parentDirectory;

    public ReceivedFileStore(string? directory = null)
    {
        _directory = Path.GetFullPath(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "RemoteDesktopMini",
            "Received"));
        _parentDirectory = Path.GetDirectoryName(_directory);
    }

    public string DirectoryPath => _directory;

    public static string SanitizeFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        string normalized = fileName
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        string name = Path.GetFileName(normalized).TrimEnd(' ', '.');
        if (name.Length is 0 or > 255 ||
            name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('|') ||
            name.Any(char.IsControl))
        {
            throw new InvalidDataException("Tên tệp không hợp lệ.");
        }

        string stem = Path.GetFileNameWithoutExtension(name);
        string deviceName = stem.TrimEnd(' ', '.');
        if (deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            (deviceName.Length == 4 &&
             (deviceName.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
              deviceName.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
             deviceName[3] is >= '1' and <= '9'))
        {
            throw new InvalidDataException("Tên tệp hệ thống không được phép.");
        }

        return name;
    }

    public FileStream CreateTemporaryFile()
    {
        EnsureSafeDirectory();
        return new FileStream(
            Path.Combine(_directory, $".upload-{Guid.NewGuid():N}.part"),
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public string Commit(string temporaryPath, string requestedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryPath);
        string fileName = SanitizeFileName(requestedFileName);
        string fullTemporaryPath = Path.GetFullPath(temporaryPath);
        string expectedPrefix = _directory.EndsWith(Path.DirectorySeparatorChar)
            ? _directory
            : _directory + Path.DirectorySeparatorChar;
        if (!fullTemporaryPath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Tệp tạm nằm ngoài thư mục nhận.");
        }

        EnsureSafeDirectory();
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int attempt = 0; attempt < MaxCollisionAttempts; attempt++)
        {
            string candidateName = attempt == 0 ? fileName : $"{stem} ({attempt}){extension}";
            string destination = Path.Combine(_directory, candidateName);
            try
            {
                EnsureSafeDirectory();
                File.Move(fullTemporaryPath, destination, overwrite: false);
                return destination;
            }
            catch (IOException) when (File.Exists(destination))
            {
            }
        }

        throw new IOException("Không tìm được tên tệp khả dụng trong thư mục nhận.");
    }

    public void EnsureSafeDirectory()
    {
        if (_parentDirectory is null)
        {
            throw new InvalidOperationException("Không xác định được thư mục nhận.");
        }

        RejectExistingReparsePoints();
        Directory.CreateDirectory(_parentDirectory);
        Directory.CreateDirectory(_directory);
        RejectExistingReparsePoints();
    }

    private void RejectExistingReparsePoints()
    {
        for (DirectoryInfo? current = new DirectoryInfo(_directory); current is not null; current = current.Parent)
        {
            if (current.Exists)
            {
                RejectReparsePoint(current.FullName);
            }
        }
    }

    private static void RejectReparsePoint(string path)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Không thể lưu vào thư mục nhận là liên kết hoặc junction.");
        }
    }
}
