using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteDesktop.Core.Security;

public enum KnownHostStatus
{
    /// <summary>IP chưa có trong known_hosts.json (lần đầu kết nối).</summary>
    Unknown,

    /// <summary>IP đã có và vân tay khớp.</summary>
    Trusted,

    /// <summary>IP đã có nhưng vân tay khác — nghi ngờ MITM hoặc Host cài lại chứng chỉ.</summary>
    Mismatch
}

/// <summary>
/// US14: danh sách vân tay Host đã tin cậy (TOFU) theo địa chỉ, lưu ở
/// <c>%LocalAppData%\RemoteDesktopMini\known_hosts.json</c>. An toàn luồng; luôn đọc lại tệp
/// nên nhiều kênh (5000/5001/5002) dùng chung kết quả mới nhất.
/// </summary>
public sealed class KnownHostsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly object _sync = new();

    public KnownHostsStore(string? path = null)
    {
        _path = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RemoteDesktopMini",
        "known_hosts.json");

    public string FilePath => _path;

    public KnownHostStatus Check(string host, string fingerprint)
    {
        string? stored = GetFingerprint(host);
        if (stored is null)
        {
            return KnownHostStatus.Unknown;
        }

        return Normalize(stored) == Normalize(fingerprint) ? KnownHostStatus.Trusted : KnownHostStatus.Mismatch;
    }

    public string? GetFingerprint(string host)
    {
        string key = NormalizeHost(host);
        lock (_sync)
        {
            return Load().TryGetValue(key, out KnownHostEntry? entry) ? entry.Fingerprint : null;
        }
    }

    public void Trust(string host, string fingerprint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        string key = NormalizeHost(host);
        lock (_sync)
        {
            Dictionary<string, KnownHostEntry> entries = Load();
            entries[key] = new KnownHostEntry
            {
                Host = key,
                Fingerprint = SelfSignedCertGenerator.FormatFingerprint(fingerprint),
                TrustedAtUtc = DateTime.UtcNow
            };
            Save(entries);
        }
    }

    /// <summary>Xóa bản ghi của Host (khi Host cài lại chứng chỉ). Trả về <c>true</c> nếu có bản ghi bị xóa.</summary>
    public bool Remove(string host)
    {
        string key = NormalizeHost(host);
        lock (_sync)
        {
            Dictionary<string, KnownHostEntry> entries = Load();
            if (!entries.Remove(key))
            {
                return false;
            }

            Save(entries);
            return true;
        }
    }

    private static string NormalizeHost(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return host.Trim().ToLowerInvariant();
    }

    private static string Normalize(string fingerprint) =>
        SelfSignedCertGenerator.FormatFingerprint(fingerprint);

    private Dictionary<string, KnownHostEntry> Load()
    {
        var result = new Dictionary<string, KnownHostEntry>(StringComparer.Ordinal);
        if (!File.Exists(_path))
        {
            return result;
        }

        try
        {
            using FileStream stream = File.OpenRead(_path);
            KnownHostsFile? file = JsonSerializer.Deserialize<KnownHostsFile>(stream, JsonOptions);
            foreach (KnownHostEntry entry in file?.Hosts ?? [])
            {
                if (!string.IsNullOrWhiteSpace(entry.Host) && !string.IsNullOrWhiteSpace(entry.Fingerprint))
                {
                    result[entry.Host.Trim().ToLowerInvariant()] = entry;
                }
            }
        }
        catch (JsonException)
        {
            // Tệp hỏng: coi như chưa tin cậy ai (an toàn) — người dùng sẽ được hỏi lại.
        }

        return result;
    }

    private void Save(Dictionary<string, KnownHostEntry> entries)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var file = new KnownHostsFile { Hosts = [.. entries.Values.OrderBy(e => e.Host, StringComparer.Ordinal)] };
        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(file, JsonOptions));
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private sealed class KnownHostsFile
    {
        [JsonPropertyName("hosts")]
        public List<KnownHostEntry> Hosts { get; set; } = [];
    }

    private sealed class KnownHostEntry
    {
        [JsonPropertyName("host")]
        public string Host { get; set; } = string.Empty;

        [JsonPropertyName("fingerprint")]
        public string Fingerprint { get; set; } = string.Empty;

        [JsonPropertyName("trustedAtUtc")]
        public DateTime TrustedAtUtc { get; set; }
    }
}
