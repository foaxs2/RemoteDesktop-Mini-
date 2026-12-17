using System.IO;

namespace RemoteDesktop.Host.Files;

public sealed class SafePathValidator
{
    private readonly string _root;

    public SafePathValidator(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory => _root;

    public string GetExistingDirectory(string relativePath)
    {
        string path = GetContainedPath(relativePath);
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException("Thư mục không tồn tại trong vùng chia sẻ.");
        }

        return ResolveExistingPath(path, allowDirectory: true);
    }

    public string GetExistingFile(string relativePath)
    {
        string path = GetContainedPath(relativePath);
        if (!File.Exists(path) || Directory.Exists(path))
        {
            throw new FileNotFoundException("Tệp không tồn tại trong vùng chia sẻ.");
        }

        return ResolveExistingPath(path, allowDirectory: false);
    }

    public string GetContainedPath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("Đường dẫn tuyệt đối không được phép trong vùng chia sẻ.");
        }

        string normalized = relativePath
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        string[] segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(static segment => segment is "." or ".."))
        {
            throw new InvalidDataException("Đường dẫn thoát khỏi thư mục chia sẻ.");
        }

        string candidate = Path.GetFullPath(Path.Combine(_root, normalized));
        EnsureInsideRoot(candidate, allowRoot: true);
        return candidate;
    }

    private string ResolveExistingPath(string path, bool allowDirectory)
    {
        if (!Directory.Exists(_root))
        {
            throw new DirectoryNotFoundException("Thư mục chia sẻ trên Host không tồn tại.");
        }

        string resolvedRoot = ResolveLink(new DirectoryInfo(_root)) ?? _root;
        resolvedRoot = Path.GetFullPath(resolvedRoot);
        string relative = Path.GetRelativePath(_root, path);
        string current = resolvedRoot;
        if (relative != ".")
        {
            foreach (string segment in relative.Split(
                         [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                if (!File.Exists(current) && !Directory.Exists(current))
                {
                    throw new FileNotFoundException("Đường dẫn không tồn tại trong vùng chia sẻ.");
                }

                FileAttributes attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    FileSystemInfo link = (attributes & FileAttributes.Directory) != 0
                        ? new DirectoryInfo(current)
                        : new FileInfo(current);
                    current = Path.GetFullPath(
                        ResolveLink(link)
                        ?? throw new InvalidDataException("Không thể xác minh liên kết trong thư mục chia sẻ."));
                    EnsureInsideRoot(current, allowRoot: true, resolvedRoot);
                }

                EnsureInsideRoot(current, allowRoot: true, resolvedRoot);
            }
        }

        if (allowDirectory && !Directory.Exists(current))
        {
            throw new DirectoryNotFoundException("Đường dẫn không phải là thư mục.");
        }

        if (!allowDirectory && (!File.Exists(current) || Directory.Exists(current)))
        {
            throw new FileNotFoundException("Đường dẫn không phải là tệp.");
        }

        return current;
    }

    private static string? ResolveLink(FileSystemInfo path)
    {
        try
        {
            return path.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        }
        catch (IOException ex)
        {
            throw new InvalidDataException("Không thể phân giải liên kết trong thư mục chia sẻ.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidDataException("Không thể truy cập liên kết trong thư mục chia sẻ.", ex);
        }
    }

    private void EnsureInsideRoot(string candidate, bool allowRoot, string? root = null)
    {
        string normalizedRoot = Path.GetFullPath(root ?? _root);
        string normalizedCandidate = Path.GetFullPath(candidate);
        if (allowRoot && string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string prefix = Path.EndsInDirectorySeparator(normalizedRoot)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        if (!normalizedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Đường dẫn thoát khỏi thư mục chia sẻ.");
        }
    }
}
