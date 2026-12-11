using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.SystemOps;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;
using RemoteDesktop.Host.SystemOps;

namespace RemoteDesktop.Tests;

public sealed class ProcessServiceTests
{
    private const string Password = "A7K9Q2";

    [Fact]
    public async Task ProcessList_RoundTripsThroughAuthenticatedHost()
    {
        bool commandWasCalled = false;
        var service = new ProcessService((exe, args, timeout, _) =>
        {
            commandWasCalled = true;
            Assert.Equal("tasklist", exe);
            Assert.Equal(["/fo", "csv", "/nh"], args);
            Assert.Equal(15, timeout);
            return Task.FromResult(new CommandExecutionResult(
                0,
                "\"notepad.exe\",\"1234\",\"Console\",\"1\",\"12,345 K\"\r\n\"chrome.exe\",\"5678\",\"Console\",\"1\",\"1,024 K\"\r\n",
                string.Empty));
        });

        await using var host = CreateHost();
        host.MessageResponseHandler = service.HandleAsync;
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);

        await using var remoteProcessClient = new RemoteProcessClient(controller);
        IReadOnlyList<RemoteProcess> processes = await remoteProcessClient
            .GetProcessesAsync()
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(commandWasCalled);
        Assert.Equal(["notepad.exe", "chrome.exe"], processes.Select(process => process.Name));
        Assert.Equal([1234, 5678], processes.Select(process => process.ProcessId));
        Assert.Equal(12345m / 1024m, processes[0].MemoryMegabytes);
    }

    [Fact]
    public async Task ProcessList_CommandFailure_ReturnsProtocolError()
    {
        var service = new ProcessService((_, _, _, _) =>
            Task.FromResult(new CommandExecutionResult(1, string.Empty, "tasklist failed")));
        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.Empty(MessageType.ProcessList));

        Assert.NotNull(response);
        Assert.Equal(MessageType.Error, response.Type);
        Assert.StartsWith("40|", response.GetText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnrelatedMessage_IsNotHandledByProcessService()
    {
        var service = new ProcessService((_, _, _, _) =>
            throw new InvalidOperationException("Command executor should not be invoked."));

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.Empty(MessageType.Ping));

        Assert.Null(response);
    }

    [Fact]
    public async Task Kill_InvalidPidIsRejectedWithoutRunningACommand()
    {
        int commandCalls = 0;
        var service = new ProcessService((_, _, _, _) =>
        {
            commandCalls++;
            return Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty));
        });

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.FromText(MessageType.Kill, "12; shutdown"));

        Assert.NotNull(response);
        Assert.Equal(MessageType.KillResult, response.Type);
        Assert.Equal("ERR|PID không hợp lệ.", response.GetText());
        Assert.Equal(0, commandCalls);
    }

    [Fact]
    public async Task Kill_MissingProcessReturnsNotFound()
    {
        var service = new ProcessService((exe, args, _, _) =>
        {
            Assert.Equal("taskkill", exe);
            Assert.Equal(["/PID", "99999", "/F"], args);
            return Task.FromResult(new CommandExecutionResult(128, string.Empty, "process not found"));
        });

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.FromText(MessageType.Kill, "99999"));

        Assert.NotNull(response);
        Assert.Equal("ERR|Không tìm thấy tiến trình.", response.GetText());
    }

    [Fact]
    public async Task Kill_AccessDeniedReturnsPermissionError()
    {
        var service = new ProcessService((_, _, _, _) =>
            Task.FromResult(new CommandExecutionResult(5, string.Empty, "Access is denied.")));

        ProtocolMessage? response = await service.HandleAsync(
            new IPEndPoint(IPAddress.Loopback, 12345),
            ProtocolMessage.FromText(MessageType.Kill, "4"));

        Assert.NotNull(response);
        Assert.Equal("ERR|Không đủ quyền kết thúc tiến trình.", response.GetText());
    }

    [Fact]
    public async Task Kill_RoundTripsOverAuthenticatedConnection()
    {
        var service = new ProcessService((exe, args, _, _) =>
        {
            Assert.Equal("taskkill", exe);
            Assert.Equal(["/PID", "1234", "/F"], args);
            return Task.FromResult(new CommandExecutionResult(0, "SUCCESS: process terminated.", string.Empty));
        });

        await using var host = CreateHost();
        host.MessageResponseHandler = service.HandleAsync;
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);

        await using var remoteProcessClient = new RemoteProcessClient(controller);
        await remoteProcessClient.KillProcessAsync(1234).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static HostServer CreateHost()
    {
        var sessionHandler = new ControlSessionHandler(Password, (_, _) => Task.FromResult(true));
        return new HostServer(new TcpTransportFactory(), sessionHandler, IPAddress.Loopback, port: 0);
    }
}
