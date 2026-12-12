using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;

namespace RemoteDesktop.Tests;

/// <summary>US14: chứng chỉ tự ký, known_hosts (TOFU) và bắt tay TLS thật qua loopback.</summary>
public sealed class TlsAndCertTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rdm-us14-" + Guid.NewGuid().ToString("N"));
    private readonly List<X509Certificate2> _certs = new();

    public TlsAndCertTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        foreach (X509Certificate2 cert in _certs)
        {
            cert.Dispose();
        }

        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string PfxPath(string name = "host_cert.pfx") => Path.Combine(_dir, name);

    private KnownHostsStore NewStore() => new(Path.Combine(_dir, "known_hosts.json"));

    private X509Certificate2 NewCert(string name = "host_cert.pfx")
    {
        X509Certificate2 cert = SelfSignedCertGenerator.LoadOrCreate(PfxPath(name));
        _certs.Add(cert);
        return cert;
    }

    // ---------- Chứng chỉ ----------

    [Fact]
    public void Certificate_CreatedThenReloaded_IsRsa2048OneYear()
    {
        X509Certificate2 first = NewCert();
        Assert.True(File.Exists(PfxPath()));
        Assert.True(first.HasPrivateKey);

        using RSA? rsa = first.GetRSAPublicKey();
        Assert.NotNull(rsa);
        Assert.Equal(2048, rsa!.KeySize);

        double days = (first.NotAfter - first.NotBefore).TotalDays;
        Assert.InRange(days, 364, 367);
        Assert.Contains(first.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages.Cast<Oid>(),
            o => o.Value == "1.3.6.1.5.5.7.3.1");

        X509Certificate2 second = NewCert();
        Assert.Equal(first.Thumbprint, second.Thumbprint);
        Assert.Equal(SelfSignedCertGenerator.GetSha256Fingerprint(first), SelfSignedCertGenerator.GetSha256Fingerprint(second));
    }

    [Fact]
    public void Certificate_CorruptPfx_IsRegenerated()
    {
        File.WriteAllText(PfxPath(), "not a pfx");
        X509Certificate2 cert = NewCert();
        Assert.True(cert.HasPrivateKey);
    }

    [Fact]
    public void Fingerprint_Format_Is64HexWith31Colons()
    {
        string fp = SelfSignedCertGenerator.GetSha256Fingerprint(NewCert());

        Assert.Equal(95, fp.Length);
        Assert.Equal(31, fp.Count(c => c == ':'));
        Assert.Equal(64, fp.Count(Uri.IsHexDigit));
        Assert.Equal(fp.ToUpperInvariant(), fp);
        Assert.Matches("^([0-9A-F]{2}:){31}[0-9A-F]{2}$", fp);
    }

    // ---------- known_hosts ----------

    [Fact]
    public void KnownHosts_UnknownTrustedMismatchRemove_Cycle()
    {
        KnownHostsStore store = NewStore();
        const string host = "192.168.1.10";
        string fp1 = SelfSignedCertGenerator.FormatFingerprint(new string('A', 64));
        string fp2 = SelfSignedCertGenerator.FormatFingerprint(new string('B', 64));

        Assert.Equal(KnownHostStatus.Unknown, store.Check(host, fp1));

        store.Trust(host, fp1);
        Assert.Equal(KnownHostStatus.Trusted, store.Check(host, fp1));
        Assert.Equal(KnownHostStatus.Trusted, new KnownHostsStore(store.FilePath).Check(host, fp1.ToLowerInvariant()));

        Assert.Equal(KnownHostStatus.Mismatch, store.Check(host, fp2));
        Assert.Equal(KnownHostStatus.Unknown, store.Check("192.168.1.11", fp1));

        Assert.True(store.Remove(host));
        Assert.False(store.Remove(host));
        Assert.Equal(KnownHostStatus.Unknown, store.Check(host, fp2));
    }

    [Fact]
    public async Task KnownHosts_ConcurrentTrust_KeepsAllEntries()
    {
        KnownHostsStore store = NewStore();
        await Task.WhenAll(Enumerable.Range(1, 20).Select(i =>
            Task.Run(() => store.Trust($"10.0.0.{i}", new string((char)('A' + i % 6), 64)))));

        for (int i = 1; i <= 20; i++)
        {
            Assert.NotNull(store.GetFingerprint($"10.0.0.{i}"));
        }
    }

    // ---------- TLS qua TCP loopback ----------

    [Fact]
    public async Task Tls_FirstConnectionTrusted_ExchangesMessagesOverTls()
    {
        X509Certificate2 cert = NewCert();
        KnownHostsStore store = NewStore();
        int prompts = 0;
        var serverFactory = new TlsTransportFactory(serverCertificate: cert);
        var clientFactory = new TlsTransportFactory(knownHosts: store, trustPrompt: (p, _) =>
        {
            Interlocked.Increment(ref prompts);
            Assert.Equal(SelfSignedCertGenerator.GetSha256Fingerprint(cert), p.Fingerprint);
            return Task.FromResult(true);
        });

        using var listener = StartListener(out int port);
        Task<ProtocolMessage?> serverTask = EchoOnceAsync(listener, serverFactory);

        await using Stream stream = await clientFactory.ConnectAsync("127.0.0.1", port, true);
        SslStream ssl = Assert.IsType<SslStream>(stream);
        Assert.True(ssl.SslProtocol is SslProtocols.Tls12 or SslProtocols.Tls13, $"Giao thức: {ssl.SslProtocol}");

        using var io = new MessageIO(stream, leaveOpen: true);
        await io.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, "A7K9Q2"));
        ProtocolMessage? received = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("A7K9Q2", received!.GetText());
        ProtocolMessage? reply = await io.ReadAsync(isAuthenticated: false);
        Assert.Equal(MessageType.Pong, reply!.Type);

        Assert.Equal(1, prompts);
        Assert.Equal(KnownHostStatus.Trusted, store.Check("127.0.0.1", SelfSignedCertGenerator.GetSha256Fingerprint(cert)));
    }

    [Fact]
    public async Task Tls_KnownHostMatching_DoesNotPromptAgain()
    {
        X509Certificate2 cert = NewCert();
        KnownHostsStore store = NewStore();
        store.Trust("127.0.0.1", SelfSignedCertGenerator.GetSha256Fingerprint(cert));
        int prompts = 0;
        var serverFactory = new TlsTransportFactory(serverCertificate: cert);
        var clientFactory = new TlsTransportFactory(knownHosts: store, trustPrompt: (_, _) =>
        {
            Interlocked.Increment(ref prompts);
            return Task.FromResult(false);
        });

        using var listener = StartListener(out int port);
        // 2 kết nối liên tiếp mô phỏng kênh phụ 5001/5002.
        for (int i = 0; i < 2; i++)
        {
            Task<ProtocolMessage?> serverTask = EchoOnceAsync(listener, serverFactory);
            await using Stream stream = await clientFactory.ConnectAsync("127.0.0.1", port);
            using var io = new MessageIO(stream, leaveOpen: true);
            await io.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, "A7K9Q2"));
            await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(0, prompts);
    }

    [Fact]
    public async Task Tls_UserRejectsTofu_ConnectionClosedAndNothingSaved()
    {
        X509Certificate2 cert = NewCert();
        KnownHostsStore store = NewStore();
        var serverFactory = new TlsTransportFactory(serverCertificate: cert);
        var clientFactory = new TlsTransportFactory(knownHosts: store, trustPrompt: (_, _) => Task.FromResult(false));

        using var listener = StartListener(out int port);
        Task<ProtocolMessage?> serverTask = EchoOnceAsync(listener, serverFactory);

        TlsTrustException ex = await Assert.ThrowsAsync<TlsTrustException>(
            () => clientFactory.ConnectAsync("127.0.0.1", port));
        Assert.Equal(TlsTrustFailure.UserRejected, ex.Failure);

        // Server không bao giờ nhận được gói AUTH nào (kết nối bị đóng / hết dữ liệu).
        ProtocolMessage? received = await serverTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(received);
        Assert.Null(store.GetFingerprint("127.0.0.1"));
    }

    [Fact]
    public async Task Tls_NoPromptCallback_RejectsUnknownHost()
    {
        X509Certificate2 cert = NewCert();
        var serverFactory = new TlsTransportFactory(serverCertificate: cert);
        var clientFactory = new TlsTransportFactory(knownHosts: NewStore());

        using var listener = StartListener(out int port);
        _ = EchoOnceAsync(listener, serverFactory);

        TlsTrustException ex = await Assert.ThrowsAsync<TlsTrustException>(
            () => clientFactory.ConnectAsync("127.0.0.1", port));
        Assert.Equal(TlsTrustFailure.UserRejected, ex.Failure);
    }

    [Fact]
    public async Task Tls_CertificateChanged_RejectedInHandshakeBeforeAuth()
    {
        X509Certificate2 original = NewCert("original.pfx");
        X509Certificate2 attacker = NewCert("attacker.pfx");
        KnownHostsStore store = NewStore();
        string trustedFp = SelfSignedCertGenerator.GetSha256Fingerprint(original);
        store.Trust("127.0.0.1", trustedFp);

        TlsFingerprintMismatch? reported = null;
        int prompts = 0;
        var serverFactory = new TlsTransportFactory(serverCertificate: attacker);
        var clientFactory = new TlsTransportFactory(
            knownHosts: store,
            trustPrompt: (_, _) =>
            {
                Interlocked.Increment(ref prompts);
                return Task.FromResult(true);
            },
            mismatchNotifier: m =>
            {
                reported = m;
                return Task.CompletedTask;
            });

        using var listener = StartListener(out int port);
        Task<ProtocolMessage?> serverTask = EchoOnceAsync(listener, serverFactory);

        TlsTrustException ex = await Assert.ThrowsAsync<TlsTrustException>(
            () => clientFactory.ConnectAsync("127.0.0.1", port));

        Assert.Equal(TlsTrustFailure.FingerprintMismatch, ex.Failure);
        Assert.Equal(trustedFp, ex.StoredFingerprint);
        Assert.Equal(SelfSignedCertGenerator.GetSha256Fingerprint(attacker), ex.ReceivedFingerprint);
        Assert.Contains(trustedFp, ex.Message);
        Assert.Contains(ex.ReceivedFingerprint!, ex.Message);
        Assert.Equal(ex.ReceivedFingerprint, reported!.ReceivedFingerprint);
        Assert.Equal(0, prompts);

        // Bản ghi cũ không bị ghi đè và server không nhận được gói ứng dụng nào.
        Assert.Equal(trustedFp, store.GetFingerprint("127.0.0.1"));
        Assert.Null(await serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Tls_ServerWithoutTls_ClientGetsHandshakeFailure()
    {
        KnownHostsStore store = NewStore();
        var clientFactory = new TlsTransportFactory(knownHosts: store, trustPrompt: (_, _) => Task.FromResult(true));

        using var listener = StartListener(out int port);
        Task serverTask = Task.Run(async () =>
        {
            using TcpClient c = await listener.AcceptTcpClientAsync();
            await c.GetStream().WriteAsync(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
            await Task.Delay(500);
        });

        TlsTrustException ex = await Assert.ThrowsAsync<TlsTrustException>(
            () => clientFactory.ConnectAsync("127.0.0.1", port).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(TlsTrustFailure.HandshakeFailed, ex.Failure);
        await serverTask;
    }

    private static TcpListener StartListener(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    /// <summary>Server: chấp nhận 1 kết nối, bắt tay TLS, đọc 1 gói, trả PONG; trả null nếu kết nối bị đóng/handshake lỗi.</summary>
    private static async Task<ProtocolMessage?> EchoOnceAsync(TcpListener listener, TlsTransportFactory factory)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        try
        {
            using Stream stream = await factory.CreateServerStreamAsync(client);
            using var io = new MessageIO(stream, leaveOpen: true);
            ProtocolMessage? message = await io.ReadAsync(isAuthenticated: false);
            if (message is not null)
            {
                await io.WriteAsync(new ProtocolMessage(MessageType.Pong, message.Payload));
            }

            return message;
        }
        catch (Exception ex) when (ex is IOException or ProtocolException or AuthenticationException)
        {
            return null;
        }
    }
}
