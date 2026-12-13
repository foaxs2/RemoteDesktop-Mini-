using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Controller.SystemOps;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;
using RemoteDesktop.Host.SystemOps;

namespace RemoteDesktop.Tests;

public sealed class PowerServiceTests
{
    private const string Password = "A7K9Q2";

    [Theory]
    [InlineData("SHUTDOWN|30", "/s", "/t", "30")]
    [InlineData("SHUTDOWN|60", "/s", "/t", "60")]
    [InlineData("SHUTDOWN|300", "/s", "/t", "300")]
    [InlineData("RESTART|30", "/r", "/t", "30")]
    [InlineData("RESTART|60", "/r", "/t", "60")]
    [InlineData("RESTART|300", "/r", "/t", "300")]
    public async Task Power_Schedule_UsesValidatedShutdownArguments(
        string payload,
        string switchArgument,
        string timerArgument,
        string delayArgument)
    {
        var service = new PowerService((exe, args, timeout, _) =>
        {
            Assert.Equal("shutdown", exe);
            Assert.Equal([switchArgument, timerArgument, delayArgument], args);
            Assert.Equal(15, timeout);
            return Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty));
        });

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.FromText(MessageType.Power, payload));

        AssertPowerResult(response, "OK");
    }

    [Fact]
    public async Task Power_Cancel_UsesAbortArgument()
    {
        var service = new PowerService((exe, args, _, _) =>
        {
            Assert.Equal("shutdown", exe);
            Assert.Equal(["/a"], args);
            return Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty));
        });

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.FromText(MessageType.Power, "CANCEL"));

        AssertPowerResult(response, "OK");
    }

    [Theory]
    [InlineData("SHUTDOWN|0")]
    [InlineData("RESTART|31")]
    [InlineData("SHUTDOWN|999999999999")]
    [InlineData("SHUTDOWN|30;shutdown")]
    [InlineData("POWEROFF|30")]
    [InlineData("CANCEL|300")]
    public async Task Power_InvalidPayloadIsRejectedWithoutRunningCommand(string payload)
    {
        int commandCalls = 0;
        var service = new PowerService((_, _, _, _) =>
        {
            commandCalls++;
            return Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty));
        });

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.FromText(MessageType.Power, payload));

        Assert.NotNull(response);
        Assert.Equal(MessageType.PowerResult, response.Type);
        Assert.StartsWith("ERR|", response.GetText(), StringComparison.Ordinal);
        Assert.Equal(0, commandCalls);
    }

    [Fact]
    public async Task Power_CommandFailureIsReturnedAsPowerResultError()
    {
        string? loggedMessage = null;
        var service = new PowerService((_, _, _, _) =>
            Task.FromResult(new CommandExecutionResult(1, string.Empty, "Access denied.")));
        service.LogMessage += message => loggedMessage = message;

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.FromText(MessageType.Power, "RESTART|300"));

        Assert.NotNull(response);
        Assert.Equal(MessageType.PowerResult, response.Type);
        Assert.StartsWith("ERR|", response.GetText(), StringComparison.Ordinal);
        Assert.Contains("Access denied", response.GetText(), StringComparison.Ordinal);
        Assert.Contains("thất bại", loggedMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Power_SuccessIsLoggedOnHost()
    {
        string? loggedMessage = null;
        var service = new PowerService((_, _, _, _) =>
            Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty)));
        service.LogMessage += message => loggedMessage = message;

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.FromText(MessageType.Power, "SHUTDOWN|30"));

        AssertPowerResult(response, "OK");
        Assert.Contains("đã lên lịch tắt máy", loggedMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Power_RestartThenCancel_RoundTripsOverAuthenticatedConnection()
    {
        var commandArguments = new List<string[]>();
        var service = new PowerService((exe, args, _, _) =>
        {
            Assert.Equal("shutdown", exe);
            commandArguments.Add(args.ToArray());
            return Task.FromResult(new CommandExecutionResult(0, string.Empty, string.Empty));
        });
        await using var host = CreateHost();
        host.MessageResponseHandler = service.HandleAsync;
        await host.StartAsync();

        await using var controller = new ControllerClient(new TcpTransportFactory());
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(Password);

        var remotePowerClient = new RemotePowerClient(controller);
        await remotePowerClient.ScheduleRestartAsync(300).WaitAsync(TimeSpan.FromSeconds(5));
        await remotePowerClient.CancelAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, commandArguments.Count);
        Assert.Equal(["/r", "/t", "300"], commandArguments[0]);
        Assert.Equal(["/a"], commandArguments[1]);
    }

    [Fact]
    public async Task Power_UnrelatedMessageIsNotHandled()
    {
        var service = new PowerService((_, _, _, _) =>
            throw new InvalidOperationException("Command executor should not be invoked."));

        ProtocolMessage? response = await service.HandleAsync(
            LoopbackController(),
            ProtocolMessage.Empty(MessageType.Ping));

        Assert.Null(response);
    }

    private static IPEndPoint LoopbackController() => new(IPAddress.Loopback, 12345);

    private static void AssertPowerResult(ProtocolMessage? response, string payload)
    {
        Assert.NotNull(response);
        Assert.Equal(MessageType.PowerResult, response.Type);
        Assert.Equal(payload, response.GetText());
    }

    private static HostServer CreateHost()
    {
        var sessionHandler = new ControlSessionHandler(Password, (_, _) => Task.FromResult(true));
        return new HostServer(new TcpTransportFactory(), sessionHandler, IPAddress.Loopback, port: 0);
    }
}
