using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace RemoteDesktop.Core.Security;

/// <summary>
/// US14: sinh / nạp chứng chỉ tự ký RSA-2048 của Host và tính vân tay SHA-256 (định dạng <c>3F:8A:...</c>).
/// Chứng chỉ chỉ lưu ở <c>%LocalAppData%\RemoteDesktopMini\host_cert.pfx</c>, tuyệt đối không nằm trong repo.
/// </summary>
public static class SelfSignedCertGenerator
{
    public const int RsaKeySize = 2048;

    /// <summary>Hiệu lực 1 năm.</summary>
    public static readonly TimeSpan Validity = TimeSpan.FromDays(365);

    /// <summary>Nếu chứng chỉ đã lưu còn dưới thời gian này thì sinh cái mới.</summary>
    private static readonly TimeSpan RenewBefore = TimeSpan.FromDays(7);

    private const string SubjectName = "CN=RemoteDesktopMini Host";

    public static string DefaultPfxPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RemoteDesktopMini",
        "host_cert.pfx");

    /// <summary>
    /// Nạp chứng chỉ từ <paramref name="pfxPath"/> (mặc định <see cref="DefaultPfxPath"/>); nếu chưa có,
    /// hỏng hoặc sắp hết hạn thì sinh mới và lưu lại. Chứng chỉ trả về dùng được ngay với
    /// <c>SslStream.AuthenticateAsServerAsync</c>; bên gọi chịu trách nhiệm <c>Dispose()</c>.
    /// </summary>
    public static X509Certificate2 LoadOrCreate(string? pfxPath = null)
    {
        string path = string.IsNullOrWhiteSpace(pfxPath) ? DefaultPfxPath : pfxPath;

        if (File.Exists(path))
        {
            X509Certificate2? existing = TryLoad(path);
            if (existing is not null)
            {
                if (existing.NotAfter.ToUniversalTime() > DateTime.UtcNow + RenewBefore &&
                    existing.NotBefore.ToUniversalTime() <= DateTime.UtcNow &&
                    existing.HasPrivateKey)
                {
                    return existing;
                }

                existing.Dispose();
            }
        }

        using X509Certificate2 created = CreateSelfSigned();
        Save(created, path);
        // Nạp lại từ PFX để khóa riêng dùng được với SChannel (khóa ephemeral trong bộ nhớ thì không).
        return Reimport(created);
    }

    /// <summary>Sinh chứng chỉ tự ký RSA-2048, hiệu lực 1 năm, EKU Server Authentication.</summary>
    public static X509Certificate2 CreateSelfSigned(DateTimeOffset? now = null)
    {
        DateTimeOffset start = (now ?? DateTimeOffset.UtcNow).AddMinutes(-5);

        using RSA rsa = RSA.Create(RsaKeySize);
        var request = new CertificateRequest(
            new X500DistinguishedName(SubjectName),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication")], critical: false));

        return request.CreateSelfSigned(start, start.Add(Validity).AddMinutes(5));
    }

    /// <summary>Vân tay SHA-256 từ raw DER, dạng cặp hex HOA cách nhau bởi <c>:</c> (64 hex + 31 dấu hai chấm).</summary>
    public static string GetSha256Fingerprint(X509Certificate2 cert)
    {
        ArgumentNullException.ThrowIfNull(cert);
        return FormatFingerprint(cert.GetCertHashString(HashAlgorithmName.SHA256));
    }

    /// <summary>Chuẩn hóa chuỗi hex (có hoặc không có dấu <c>:</c>) về dạng <c>XX:XX:...</c> viết hoa.</summary>
    public static string FormatFingerprint(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        var sb = new StringBuilder(hex.Length + hex.Length / 2);
        int count = 0;
        foreach (char c in hex)
        {
            if (c is ':' or ' ' or '-')
            {
                continue;
            }

            if (count > 0 && count % 2 == 0)
            {
                sb.Append(':');
            }

            sb.Append(char.ToUpperInvariant(c));
            count++;
        }

        return sb.ToString();
    }

    private static X509Certificate2? TryLoad(string path)
    {
        try
        {
            return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static X509Certificate2 Reimport(X509Certificate2 cert)
    {
        byte[] pfx = cert.Export(X509ContentType.Pfx);
        try
        {
            return new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.Exportable);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private static void Save(X509Certificate2 cert, string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        byte[] pfx = cert.Export(X509ContentType.Pfx);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, pfx);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
