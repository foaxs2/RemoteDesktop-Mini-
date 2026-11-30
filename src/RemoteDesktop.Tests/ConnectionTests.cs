using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Security;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

public class ConnectionTests
{
    private const string TestPassword = "A7K9Q2";

    [Fact]
    public async Task ControllerConnectsToHost_LogsClientAndReportsPing()
    {
        await using var host = CreateHost();
        var hostLog = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.LogMessage += message => hostLog.TrySetResult(message);
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        var firstPing = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPing = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pingCount = 0;
        controller.PingUpdated += milliseconds =>
        {
            if (Interlocked.Increment(ref pingCount) == 1)
            {
                firstPing.TrySetResult(milliseconds);
            }
            else
            {
                secondPing.TrySetResult(milliseconds);
            }
        };

        await controller.ConnectAsync($"127.0.0.1:{host.LocalEndpoint.Port}");
        await controller.AuthenticateAsync(TestPassword);

        long pingMilliseconds = await firstPing.Task.WaitAsync(TimeSpan.FromSeconds(2));
        long nextPingMilliseconds = await secondPing.Task.WaitAsync(TimeSpan.FromSeconds(4));
        string logMessage = await hostLog.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(ControllerConnectionStatus.Connected, controller.Status);
        Assert.InRange(pingMilliseconds, 0, 5000);
        Assert.InRange(nextPingMilliseconds, 0, 5000);
        Assert.Equal("Controller 127.0.0.1 đã kết nối", logMessage);
    }

    [Fact]
    public async Task ControllerRejectsInvalidHostAddressWithVietnameseMessage()
    {
        await using var controller = new ControllerClient(new TcpTransportFactory());

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(
            () => controller.ConnectAsync("192.168.1.999:5000"));

        Assert.Contains("IPv4", exception.Message);
        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
    }

    [Fact]
    public async Task ControllerReportsUnreachableHostInVietnamese()
    {
        var temporaryListener = new TcpListener(IPAddress.Loopback, 0);
        temporaryListener.Start();
        int unusedPort = ((IPEndPoint)temporaryListener.LocalEndpoint).Port;
        temporaryListener.Stop();

        await using var controller = new ControllerClient(new TcpTransportFactory());

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConnectAsync("127.0.0.1", unusedPort));

        Assert.Contains("Không kết nối được", exception.Message);
        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
    }

    [Fact]
    public async Task ControllerTimesOutForUnresponsiveHostWithinFiveSeconds()
    {
        await using var controller = new ControllerClient(new HangingTransportFactory());
        var stopwatch = Stopwatch.StartNew();

        TimeoutException exception = await Assert.ThrowsAsync<TimeoutException>(
            () => controller.ConnectAsync("192.168.1.250"));

        Assert.True(stopwatch.Elapsed <= TimeSpan.FromSeconds(6));
        Assert.Contains("192.168.1.250:5000", exception.Message);
        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
    }

    [Fact]
    public async Task HostRepliesToPingWithTheSameTimestamp()
    {
        var factory = new TcpTransportFactory();
        await using var host = CreateHost(factory);
        var hostLog = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.LogMessage += message => hostLog.TrySetResult(message);
        await host.StartAsync();

        using Stream stream = await factory.ConnectAsync(
            IPAddress.Loopback.ToString(),
            host.LocalEndpoint.Port,
            noDelay: true);
        using var messageIO = new MessageIO(stream, leaveOpen: false);
        await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, TestPassword));
        ProtocolMessage? pending = await messageIO.ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));
        ProtocolMessage? authorized = await messageIO.ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));
        const string timestamp = "1733900000000";

        await messageIO.WriteAsync(
            ProtocolMessage.FromText(MessageType.Ping, timestamp));
        ProtocolMessage? response = await messageIO
            .ReadAsync(isAuthenticated: false)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.NotNull(response);
        Assert.NotNull(pending);
        Assert.Equal(MessageType.AuthPending, pending.Type);
        Assert.NotNull(authorized);
        Assert.Equal(MessageType.AuthOk, authorized.Type);
        Assert.Equal(MessageType.Pong, response.Type);
        Assert.Equal(timestamp, response.GetText());
        Assert.Equal("Controller 127.0.0.1 đã kết nối", await hostLog.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task ControllerCancellationDuringConnectLeavesItDisconnected()
    {
        await using var controller = new ControllerClient(new HangingTransportFactory());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.ConnectAsync("192.168.1.10", ControllerClient.DefaultPort, cancellation.Token));

        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
    }

    [Fact]
    public async Task ControllerReportsWhenHostClosesConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        try
        {
            await using var controller = new ControllerClient(new TcpTransportFactory());
            var disconnected = new TaskCompletionSource<ConnectionStatusChangedEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            controller.StatusChanged += (_, args) =>
            {
                if (args.Status == ControllerConnectionStatus.Disconnected && args.ErrorMessage is not null)
                {
                    disconnected.TrySetResult(args);
                }
            };

            Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync();
            await controller.ConnectAsync($"127.0.0.1:{port}");
            using TcpClient hostConnection = await acceptTask.WaitAsync(TimeSpan.FromSeconds(2));
            hostConnection.Dispose();

            ConnectionStatusChangedEventArgs status = await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(ControllerConnectionStatus.Disconnected, status.Status);
            Assert.Contains(status.ErrorMessage, new[] { "Host đã ngắt kết nối.", "Mất kết nối với Host." });
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class HangingTransportFactory : ITransportFactory
    {
        public async Task<Stream> ConnectAsync(
            string host,
            int port,
            bool noDelay = false,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The connect operation should time out.");
        }

        public Task<Stream> CreateClientStreamAsync(
            TcpClient client,
            string targetHost,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Stream> CreateServerStreamAsync(
            TcpClient client,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static HostServer CreateHost(TcpTransportFactory? factory = null) =>
        new(
            factory ?? new TcpTransportFactory(),
            new ControlSessionHandler(TestPassword, (_, _) => Task.FromResult(true)),
            IPAddress.Loopback,
            port: 0);
}
