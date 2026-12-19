using System.Net;
using System.Runtime.InteropServices;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RemoteDesktop.Controller.Files;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Files;

namespace RemoteDesktop.Tests;

public sealed class FileSecurityTests : IDisposable
{
    private const string SessionToken = "test-shared-browser-session-token";
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "rdm-us24-" + Guid.NewGuid().ToString("N"));

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public FileSecurityTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("../../Windows/System32")]
    [InlineData(@"..\..\Windows\System32")]
    [InlineData(@"C:\Windows\System32")]
    public void SafePathValidator_RejectsTraversalAndAbsolutePaths(string relativePath)
    {
        string shared = CreateSharedRoot();
        var validator = new SafePathValidator(shared);

        Assert.Throws<InvalidDataException>(() => validator.GetContainedPath(relativePath));
    }

    [Fact]
    public void SafePathValidator_RejectsSymlinkResolvedOutsideSharedRoot()
    {
        string shared = CreateSharedRoot();
        string outside = Path.Combine(_directory, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "not shared");
        CreateJunction(Path.Combine(shared, "HeThong"), outside);

        var validator = new SafePathValidator(shared);

        Assert.Throws<InvalidDataException>(() => validator.GetExistingDirectory("HeThong"));
        Assert.Throws<InvalidDataException>(() => validator.GetExistingFile(Path.Combine("HeThong", "secret.txt")));
    }

    [Fact]
    public async Task SharedBrowser_ListsDirectoriesAndDownloadsVerifiedFile()
    {
        string shared = CreateSharedRoot();
        string nested = Path.Combine(shared, "Anh");
        Directory.CreateDirectory(nested);
        byte[] content = new byte[128 * 1024 + 19];
        new Random(24).NextBytes(content);
        await File.WriteAllBytesAsync(Path.Combine(shared, "tailieu.docx"), content);
        await File.WriteAllBytesAsync(Path.Combine(nested, "photo.bin"), "nested"u8.ToArray());

        FileTransferOffer? requestedDownload = null;
        await using var harness = await CreateServerAsync(shared, (_, offer, _) =>
        {
            requestedDownload = offer;
            return Task.FromResult(true);
        });
        var browser = new SharedDirectoryBrowser(harness.ClientTransport, harness.Port);

        IReadOnlyList<SharedDirectoryEntry> rootEntries = await browser.ListDirectoryAsync(
            IPAddress.Loopback.ToString(), SessionToken);
        Assert.Contains(rootEntries, entry => entry.Name == "tailieu.docx" && !entry.IsDirectory);
        Assert.Contains(rootEntries, entry => entry.Name == "Anh" && entry.IsDirectory);

        IReadOnlyList<SharedDirectoryEntry> nestedEntries = await browser.ListDirectoryAsync(
            IPAddress.Loopback.ToString(), SessionToken, "Anh");
        Assert.Contains(nestedEntries, entry => entry.Name == "photo.bin" && !entry.IsDirectory);

        string destination = Path.Combine(_directory, "tailieu.docx");
        var progressUpdates = new List<FileTransferProgress>();
        FileTransferResult result = await browser.DownloadFileAsync(
            IPAddress.Loopback.ToString(),
            SessionToken,
            "tailieu.docx",
            destination,
            new InlineProgress<FileTransferProgress>(progressUpdates.Add))
            .WaitAsync(TimeSpan.FromSeconds(15));

        string expectedHash = Convert.ToHexString(SHA256.HashData(content));
        Assert.Equal(expectedHash, result.Sha256);
        Assert.Equal("tailieu.docx", requestedDownload?.FileName);
        Assert.Equal(content.LongLength, requestedDownload?.Length);
        Assert.Equal(content, await File.ReadAllBytesAsync(destination));
        Assert.NotEmpty(progressUpdates);
        Assert.Equal(content.LongLength, progressUpdates[^1].BytesSent);
        Assert.Equal(content.LongLength, progressUpdates[^1].TotalBytes);
    }

    [Fact]
    public async Task SharedBrowser_RejectsTraversalAndExternalJunction()
    {
        string shared = CreateSharedRoot();
        string outside = Path.Combine(_directory, "outside-system");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "not shared");
        CreateJunction(Path.Combine(shared, "HeThong"), outside);

        await using var harness = await CreateServerAsync(shared, (_, _, _) => Task.FromResult(true));
        var browser = new SharedDirectoryBrowser(harness.ClientTransport, harness.Port);

        await Assert.ThrowsAsync<FileTransferRejectedException>(() =>
            browser.ListDirectoryAsync(IPAddress.Loopback.ToString(), SessionToken, "../../Windows/System32"));
        await Assert.ThrowsAsync<FileTransferRejectedException>(() =>
            browser.ListDirectoryAsync(IPAddress.Loopback.ToString(), SessionToken, "HeThong"));
        await Assert.ThrowsAsync<FileTransferRejectedException>(() =>
            browser.DownloadFileAsync(
                IPAddress.Loopback.ToString(),
                SessionToken,
                Path.Combine("HeThong", "secret.txt"),
                Path.Combine(_directory, "secret.txt")));
        Assert.False(File.Exists(Path.Combine(_directory, "secret.txt")));
    }

    [Fact]
    public async Task SharedBrowser_DeniedDownloadDoesNotCreateDestination()
    {
        string shared = CreateSharedRoot();
        await File.WriteAllTextAsync(Path.Combine(shared, "private.txt"), "test");
        await using var harness = await CreateServerAsync(shared, (_, _, _) => Task.FromResult(false));
        var browser = new SharedDirectoryBrowser(harness.ClientTransport, harness.Port);
        string destination = Path.Combine(_directory, "private.txt");

        await Assert.ThrowsAsync<FileTransferRejectedException>(() =>
            browser.DownloadFileAsync(
                IPAddress.Loopback.ToString(), SessionToken, "private.txt", destination));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_directory, ".rdm-download-*.part"));
    }

    [Fact]
    public async Task SharedBrowser_Cancel100MbDownloadRemovesPartialFile()
    {
        string shared = CreateSharedRoot();
        string source = Path.Combine(shared, "large.bin");
        await using (var file = new FileStream(source, FileMode.CreateNew, FileAccess.Write))
        {
            file.SetLength(100L * 1024 * 1024);
        }

        await using var harness = await CreateServerAsync(shared, (_, _, _) => Task.FromResult(true));
        var browser = new SharedDirectoryBrowser(harness.ClientTransport, harness.Port);
        using var cancellation = new CancellationTokenSource();
        string destination = Path.Combine(_directory, "large.bin");
        var progress = new InlineProgress<FileTransferProgress>(update =>
        {
            if (update.BytesSent >= 256 * 1024)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            browser.DownloadFileAsync(
                IPAddress.Loopback.ToString(),
                SessionToken,
                "large.bin",
                destination,
                progress,
                cancellation.Token).WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_directory, ".rdm-download-*.part"));
    }

    private string CreateSharedRoot()
    {
        string path = Path.Combine(_directory, "Shared");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CreateJunction(string junctionPath, string targetPath)
    {
        Directory.CreateDirectory(junctionPath);
        string target = Path.GetFullPath(targetPath);
        string substituteName = @"\??\" + target;
        byte[] substituteBytes = System.Text.Encoding.Unicode.GetBytes(substituteName);
        byte[] printBytes = System.Text.Encoding.Unicode.GetBytes(target);
        int pathBufferLength = substituteBytes.Length + sizeof(char) + printBytes.Length + sizeof(char);
        byte[] reparseBuffer = new byte[8 + 8 + pathBufferLength];

        BinaryPrimitives.WriteUInt32LittleEndian(reparseBuffer.AsSpan(0, 4), 0xA0000003);
        BinaryPrimitives.WriteUInt16LittleEndian(
            reparseBuffer.AsSpan(4, 2),
            checked((ushort)(8 + pathBufferLength)));
        BinaryPrimitives.WriteUInt16LittleEndian(reparseBuffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(reparseBuffer.AsSpan(10, 2), checked((ushort)substituteBytes.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(
            reparseBuffer.AsSpan(12, 2),
            checked((ushort)(substituteBytes.Length + sizeof(char))));
        BinaryPrimitives.WriteUInt16LittleEndian(reparseBuffer.AsSpan(14, 2), checked((ushort)printBytes.Length));
        substituteBytes.CopyTo(reparseBuffer, 16);
        printBytes.CopyTo(reparseBuffer, 16 + substituteBytes.Length + sizeof(char));

        using SafeFileHandle handle = CreateFile(
            junctionPath,
            0x40000000,
            0,
            IntPtr.Zero,
            3,
            0x00200000 | 0x02000000,
            IntPtr.Zero);
        if (handle.IsInvalid ||
            !DeviceIoControl(
                handle,
                0x000900A4,
                reparseBuffer,
                reparseBuffer.Length,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            Directory.Delete(junctionPath);
            throw new IOException($"Could not create test junction. Win32 error: {error}.");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        byte[] inputBuffer,
        int inputBufferSize,
        IntPtr outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);

    private async Task<TestServer> CreateServerAsync(
        string sharedRoot,
        Func<IPEndPoint, FileTransferOffer, CancellationToken, Task<bool>> permission)
    {
        string certificatePath = Path.Combine(_directory, "host-" + Guid.NewGuid().ToString("N") + ".pfx");
        X509Certificate2 certificate = SelfSignedCertGenerator.LoadOrCreate(certificatePath);
        var knownHosts = new KnownHostsStore(Path.Combine(_directory, "known-hosts.json"));
        knownHosts.Trust(IPAddress.Loopback.ToString(), SelfSignedCertGenerator.GetSha256Fingerprint(certificate));
        ITransportFactory clientTransport = new TlsTransportFactory(knownHosts: knownHosts);
        var server = new FileChannelServer(
            new TlsTransportFactory(serverCertificate: certificate),
            (_, _, _) => Task.FromResult(false),
            address: IPAddress.Loopback,
            port: 0,
            sharedRootProvider: () => sharedRoot,
            requestDownloadPermission: permission);
        server.SetSessionToken(SessionToken);
        await server.StartAsync();
        return new TestServer(server, certificate, clientTransport, server.LocalEndpoint.Port);
    }

    private sealed class TestServer(
        FileChannelServer server,
        X509Certificate2 certificate,
        ITransportFactory clientTransport,
        int port) : IAsyncDisposable
    {
        public ITransportFactory ClientTransport { get; } = clientTransport;
        public int Port { get; } = port;

        public async ValueTask DisposeAsync()
        {
            await server.DisposeAsync();
            certificate.Dispose();
        }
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
