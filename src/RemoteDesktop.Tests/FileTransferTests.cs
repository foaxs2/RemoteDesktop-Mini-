using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RemoteDesktop.Controller.Files;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Files;

namespace RemoteDesktop.Tests;

public sealed class FileTransferTests : IDisposable
{
    private const string SessionToken = "test-file-channel-session-token";
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "rdm-us23-" + Guid.NewGuid().ToString("N"));

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public FileTransferTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void SanitizeFileName_RemovesTraversalAndRejectsDeviceNames()
    {
        Assert.Equal("evil.txt", ReceivedFileStore.SanitizeFileName("../../evil.txt"));
        Assert.Equal("evil.txt", ReceivedFileStore.SanitizeFileName(@"..\..\evil.txt"));
        Assert.Throws<InvalidDataException>(() => ReceivedFileStore.SanitizeFileName("CON.txt"));
        Assert.Throws<InvalidDataException>(() => ReceivedFileStore.SanitizeFileName("safe|name.txt"));
    }

    [Fact]
    public void ReceivedFileStore_AddsSuffixInsteadOfOverwriting()
    {
        var store = new ReceivedFileStore(Path.Combine(_directory, "Received"));
        string firstTemporaryPath;
        using (FileStream first = store.CreateTemporaryFile())
        {
            first.WriteByte(1);
            firstTemporaryPath = first.Name;
        }

        string firstPath = store.Commit(firstTemporaryPath, "report.pdf");

        string secondTemporaryPath;
        using (FileStream second = store.CreateTemporaryFile())
        {
            second.WriteByte(2);
            secondTemporaryPath = second.Name;
        }

        string secondPath = store.Commit(secondTemporaryPath, "report.pdf");

        Assert.EndsWith("report.pdf", firstPath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("report (1).pdf", secondPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(firstPath));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(secondPath));
    }

    [Fact]
    public async Task SendFile_TlsApprovalChunksAndSha256AreVerified()
    {
        var receivedDirectory = Path.Combine(_directory, "Documents", "RemoteDesktopMini", "Received");
        var fileStore = new ReceivedFileStore(receivedDirectory);
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, offer, _) => Task.FromResult(offer.FileName == "baocao.pdf"),
            fileStore,
            IPAddress.Loopback,
            port: 0);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            string sourcePath = Path.Combine(_directory, "baocao.pdf");
            byte[] content = new byte[20 * 1024 * 1024];
            new Random(23).NextBytes(content);
            await File.WriteAllBytesAsync(sourcePath, content);

            var client = new FileTransferClient(clientTransport, server.LocalEndpoint.Port);
            var progressUpdates = new List<FileTransferProgress>();
            FileTransferResult result = await client.SendFileAsync(
                IPAddress.Loopback.ToString(),
                SessionToken,
                sourcePath,
                new InlineProgress<FileTransferProgress>(progressUpdates.Add))
                .WaitAsync(TimeSpan.FromSeconds(30));

            string savedPath = Path.Combine(receivedDirectory, "baocao.pdf");
            Assert.Equal(content.LongLength, result.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(content)), result.Sha256);
            Assert.NotEmpty(progressUpdates);
            Assert.Equal(content.LongLength, progressUpdates[^1].BytesSent);
            Assert.Equal(content.LongLength, progressUpdates[^1].TotalBytes);
            Assert.Equal(content, await File.ReadAllBytesAsync(savedPath));
            Assert.Equal(result.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(savedPath))));
            Assert.Empty(Directory.GetFiles(receivedDirectory, "*.part"));
        }
    }

    [Fact]
    public async Task HostSanitizesTraversalOfferBeforeConsentAndSaving()
    {
        var receivedDirectory = Path.Combine(_directory, "Received");
        var store = new ReceivedFileStore(receivedDirectory);
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        FileTransferOffer? promptedOffer = null;
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, offer, _) =>
            {
                promptedOffer = offer;
                return Task.FromResult(true);
            },
            store,
            IPAddress.Loopback,
            port: 0);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            byte[] content = "safe upload"u8.ToArray();
            string hash = Convert.ToHexString(SHA256.HashData(content));
            await using Stream stream = await clientTransport.ConnectAsync(
                IPAddress.Loopback.ToString(), server.LocalEndpoint.Port);
            using var messageIO = new MessageIO(stream, leaveOpen: true);
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.ChannelAuth, SessionToken));
            await messageIO.WriteAsync(ProtocolMessage.FromText(
                MessageType.FileOffer, $"../../evil.txt|{content.Length}|{hash}"));

            ProtocolMessage? accepted = await messageIO.ReadAsync(isAuthenticated: true);
            Assert.Equal(MessageType.FileAccept, accepted?.Type);
            Assert.Equal("evil.txt", promptedOffer?.FileName);
            await messageIO.WriteAsync(new ProtocolMessage(MessageType.FileChunk, content));
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.FileDone, "OK"));
            ProtocolMessage? verified = await messageIO.ReadAsync(isAuthenticated: true);

            Assert.Equal(MessageType.FileVerified, verified?.Type);
            Assert.Equal($"OK|{hash}", verified?.GetText());
            Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(receivedDirectory, "evil.txt")));
            Assert.False(File.Exists(Path.Combine(_directory, "evil.txt")));
        }
    }

    [Fact]
    public async Task HostRejectsInvalidSessionTokenWithoutPrompting()
    {
        var store = new ReceivedFileStore(Path.Combine(_directory, "Received"));
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        int permissionCalls = 0;
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, _, _) =>
            {
                Interlocked.Increment(ref permissionCalls);
                return Task.FromResult(true);
            },
            store,
            IPAddress.Loopback,
            port: 0);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            await using Stream stream = await clientTransport.ConnectAsync(
                IPAddress.Loopback.ToString(), server.LocalEndpoint.Port);
            using var messageIO = new MessageIO(stream, leaveOpen: true);
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.ChannelAuth, "wrong-token"));
            Assert.Null(await messageIO.ReadAsync(isAuthenticated: true).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, Volatile.Read(ref permissionCalls));
            Assert.False(Directory.Exists(store.DirectoryPath));
        }
    }

    [Fact]
    public async Task HostRejectsHashMismatchAndRemovesPartialUpload()
    {
        var store = new ReceivedFileStore(Path.Combine(_directory, "Received"));
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        var logs = new List<string>();
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, _, _) => Task.FromResult(true),
            store,
            IPAddress.Loopback,
            port: 0);
        server.LogMessage += logs.Add;
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            byte[] content = "checksum mismatch"u8.ToArray();
            await using Stream stream = await clientTransport.ConnectAsync(
                IPAddress.Loopback.ToString(), server.LocalEndpoint.Port);
            using var messageIO = new MessageIO(stream, leaveOpen: true);
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.ChannelAuth, SessionToken));
            await messageIO.WriteAsync(ProtocolMessage.FromText(
                MessageType.FileOffer, $"bad.txt|{content.Length}|{new string('0', 64)}"));
            Assert.Equal(MessageType.FileAccept,
                (await messageIO.ReadAsync(isAuthenticated: true))?.Type);
            await messageIO.WriteAsync(new ProtocolMessage(MessageType.FileChunk, content));
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.FileDone, "OK"));
            ProtocolMessage? reply = await messageIO.ReadAsync(isAuthenticated: true);

            Assert.True(reply?.Type == MessageType.FileVerified, string.Join(Environment.NewLine, logs));
            Assert.StartsWith("ERR|", reply?.GetText());
            Assert.True(SpinWait.SpinUntil(
                () => !Directory.Exists(store.DirectoryPath) ||
                      Directory.GetFiles(store.DirectoryPath, "*.part").Length == 0,
                TimeSpan.FromSeconds(5)));
            Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.txt"));
        }
    }

    [Fact]
    public async Task HostRejectsOfferWhenPermissionIsDenied()
    {
        var store = new ReceivedFileStore(Path.Combine(_directory, "Received"));
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, _, _) => Task.FromResult(false),
            store,
            IPAddress.Loopback,
            port: 0);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            string sourcePath = Path.Combine(_directory, "denied.txt");
            await File.WriteAllTextAsync(sourcePath, "denied");
            var client = new FileTransferClient(clientTransport, server.LocalEndpoint.Port);

            FileTransferRejectedException error = await Assert.ThrowsAsync<FileTransferRejectedException>(
                () => client.SendFileAsync(IPAddress.Loopback.ToString(), SessionToken, sourcePath));

            Assert.Contains("từ chối", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(store.DirectoryPath));
        }
    }

    [Fact]
    public async Task HostRejectsOversizedOfferBeforeAskingPermission()
    {
        var store = new ReceivedFileStore(Path.Combine(_directory, "Received"));
        using var certificate = SelfSignedCertGenerator.LoadOrCreate(Path.Combine(_directory, "host.pfx"));
        ITransportFactory clientTransport = CreateTrustedClientTransport(certificate);
        int permissionCalls = 0;
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, _, _) =>
            {
                Interlocked.Increment(ref permissionCalls);
                return Task.FromResult(true);
            },
            store,
            IPAddress.Loopback,
            port: 0);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        await using (server.ConfigureAwait(false))
        {
            await using Stream stream = await clientTransport.ConnectAsync(
                IPAddress.Loopback.ToString(), server.LocalEndpoint.Port);
            using var messageIO = new MessageIO(stream, leaveOpen: true);
            await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.ChannelAuth, SessionToken));
            await messageIO.WriteAsync(ProtocolMessage.FromText(
                MessageType.FileOffer,
                $"big.bin|{FileChannelServer.MaxFileSizeBytes + 1}|{new string('0', 64)}"));

            ProtocolMessage? reply = await messageIO.ReadAsync(isAuthenticated: true);
            Assert.Equal(MessageType.FileReject, reply?.Type);
            Assert.Equal(0, Volatile.Read(ref permissionCalls));
            Assert.False(Directory.Exists(store.DirectoryPath));
        }
    }

    [Fact]
    public async Task SendFile_RejectsFilesOver500MbBeforeConnecting()
    {
        string oversizedPath = Path.Combine(_directory, "oversized.bin");
        await using (var file = new FileStream(oversizedPath, FileMode.CreateNew, FileAccess.Write))
        {
            file.SetLength(FileTransferClient.MaxFileSizeBytes + 1);
        }

        var client = new FileTransferClient(new TlsTransportFactory(
            knownHosts: new KnownHostsStore(Path.Combine(_directory, "known-hosts.json"))));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.SendFileAsync("127.0.0.1", SessionToken, oversizedPath));
    }

    private ITransportFactory CreateTrustedClientTransport(X509Certificate2 certificate)
    {
        var knownHosts = new KnownHostsStore(Path.Combine(_directory, "known-hosts.json"));
        knownHosts.Trust(IPAddress.Loopback.ToString(), SelfSignedCertGenerator.GetSha256Fingerprint(certificate));
        return new TlsTransportFactory(knownHosts: knownHosts);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
