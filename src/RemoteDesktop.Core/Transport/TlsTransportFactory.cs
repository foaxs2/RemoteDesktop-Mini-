using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using RemoteDesktop.Core.Security;

namespace RemoteDesktop.Core.Transport;

/// <summary>
/// US14: <see cref="ITransportFactory"/> bọc cả 3 kênh (5000/5001/5002) bằng <see cref="SslStream"/> (TLS 1.2/1.3).
/// Host: dùng chứng chỉ tự ký. Controller: xác nhận vân tay SHA-256 theo cơ chế TOFU với <see cref="KnownHostsStore"/>.
/// </summary>
public sealed class TlsTransportFactory : ITransportFactory
{
    public const SslProtocols AllowedProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    private static readonly TimeSpan ServerHandshakeTimeout = TimeSpan.FromSeconds(10);

    private readonly X509Certificate2? _serverCertificate;
    private readonly KnownHostsStore? _knownHosts;
    private readonly Func<TlsTrustPrompt, CancellationToken, Task<bool>>? _trustPrompt;
    private readonly Func<TlsFingerprintMismatch, Task>? _mismatchNotifier;

    /// <param name="serverCertificate">Chứng chỉ Host (bắt buộc nếu dùng <see cref="CreateServerStreamAsync"/>). Factory không sở hữu/dispose.</param>
    /// <param name="knownHosts">Kho vân tay (bắt buộc nếu dùng phía Controller).</param>
    /// <param name="trustPrompt">Hỏi người dùng khi Host lần đầu; trả <c>true</c> = Tin cậy. Không có callback → từ chối.</param>
    /// <param name="mismatchNotifier">Báo UI khi vân tay đổi (gọi trước khi ném <see cref="TlsTrustException"/>).</param>
    public TlsTransportFactory(
        X509Certificate2? serverCertificate = null,
        KnownHostsStore? knownHosts = null,
        Func<TlsTrustPrompt, CancellationToken, Task<bool>>? trustPrompt = null,
        Func<TlsFingerprintMismatch, Task>? mismatchNotifier = null)
    {
        _serverCertificate = serverCertificate;
        _knownHosts = knownHosts;
        _trustPrompt = trustPrompt;
        _mismatchNotifier = mismatchNotifier;
    }

    public async Task<Stream> ConnectAsync(
        string host,
        int port,
        bool noDelay = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = noDelay };
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            return await CreateClientStreamAsync(client, host, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<Stream> CreateClientStreamAsync(
        TcpClient client,
        string targetHost,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHost);
        if (_knownHosts is null)
        {
            throw new InvalidOperationException("TlsTransportFactory phía Controller cần KnownHostsStore.");
        }

        string? receivedFingerprint = null;
        string? storedFingerprint = null;
        bool mismatch = false;

        bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            if (certificate is null)
            {
                return false;
            }

            using var cert2 = new X509Certificate2(certificate);
            receivedFingerprint = SelfSignedCertGenerator.GetSha256Fingerprint(cert2);
            switch (_knownHosts.Check(targetHost, receivedFingerprint))
            {
                case KnownHostStatus.Trusted:
                case KnownHostStatus.Unknown: // hỏi người dùng sau khi bắt tay, trước khi gửi bất kỳ gói nào
                    return true;
                default:
                    mismatch = true;
                    storedFingerprint = _knownHosts.GetFingerprint(targetHost);
                    return false;
            }
        }

        SslStream ssl = new(client.GetStream(), leaveInnerStreamOpen: false, Validate);
        try
        {
            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = targetHost,
                    EnabledSslProtocols = AllowedProtocols,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            await ssl.DisposeAsync().ConfigureAwait(false);

            if (mismatch && receivedFingerprint is not null)
            {
                string stored = storedFingerprint ?? "(không rõ)";
                if (_mismatchNotifier is not null)
                {
                    await _mismatchNotifier(new TlsFingerprintMismatch(targetHost, stored, receivedFingerprint))
                        .ConfigureAwait(false);
                }

                throw new TlsTrustException(
                    TlsTrustFailure.FingerprintMismatch,
                    $"CẢNH BÁO: vân tay chứng chỉ của {targetHost} đã thay đổi (có thể bị giả mạo MITM). " +
                    $"Đã lưu: {stored}. Vừa nhận: {receivedFingerprint}. Kết nối bị ngắt trước khi gửi mật khẩu.",
                    stored,
                    receivedFingerprint,
                    ex);
            }

            throw new TlsTrustException(
                TlsTrustFailure.HandshakeFailed,
                $"Không thiết lập được kênh TLS tới {targetHost}. Hãy chắc chắn Host dùng cùng phiên bản có mã hóa TLS.",
                inner: ex);
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        if (receivedFingerprint is not null && _knownHosts.Check(targetHost, receivedFingerprint) == KnownHostStatus.Unknown)
        {
            // Hộp thoại người dùng không bị ràng buộc bởi timeout kết nối 5 giây.
            bool trusted = false;
            try
            {
                trusted = _trustPrompt is not null &&
                    await _trustPrompt(new TlsTrustPrompt(targetHost, receivedFingerprint), CancellationToken.None)
                        .ConfigureAwait(false);
            }
            catch
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            if (!trusted)
            {
                await ssl.DisposeAsync().ConfigureAwait(false);
                throw new TlsTrustException(
                    TlsTrustFailure.UserRejected,
                    $"Bạn đã hủy: chưa tin cậy vân tay chứng chỉ của {targetHost}. Kết nối bị ngắt, chưa gửi mật khẩu.",
                    receivedFingerprint: receivedFingerprint);
            }

            _knownHosts.Trust(targetHost, receivedFingerprint);
        }

        return ssl;
    }

    public async Task<Stream> CreateServerStreamAsync(
        TcpClient client,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (_serverCertificate is null)
        {
            throw new InvalidOperationException("TlsTransportFactory phía Host cần chứng chỉ máy chủ.");
        }

        SslStream ssl = new(client.GetStream(), leaveInnerStreamOpen: false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ServerHandshakeTimeout);
        try
        {
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = _serverCertificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = AllowedProtocols,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                },
                timeout.Token).ConfigureAwait(false);
            return ssl;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw new IOException("Bắt tay TLS quá 10 giây, đóng kết nối.");
        }
        catch (AuthenticationException ex)
        {
            // Quy về IOException để HostServer/VideoStreamServer xử lý như mất kết nối thông thường.
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw new IOException("Bắt tay TLS với Controller thất bại.", ex);
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
