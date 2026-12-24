using System.Net;
using System.Text;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;
using Xunit;

namespace RemoteDesktop.Tests;

public class ChatTests
{
    [Fact]
    public async Task ChatMessages_RoundTripBothWays_PreservingPipesAndVietnamese()
    {
        var transport = new TcpTransportFactory();
        var hostReceived = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controllerReceived = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sessionHandler = new ControlSessionHandler("A7K9Q2", (_, _) => Task.FromResult(true));
        await using var host = new HostServer(transport, sessionHandler, port: 0);
        host.MessageHandler = (_, message, _) =>
        {
            if (message.Type == MessageType.Chat)
            {
                hostReceived.TrySetResult(message);
            }

            return Task.CompletedTask;
        };

        await host.StartAsync();

        await using var controller = new ControllerClient(transport);
        controller.MessageReceived += message =>
        {
            if (message.Type == MessageType.Chat)
            {
                controllerReceived.TrySetResult(message);
            }
        };

        await controller.ConnectAsync(IPAddress.Loopback.ToString(), host.LocalEndpoint.Port);
        await controller.AuthenticateAsync("A7K9Q2");

        const string controllerText = "Xin chào | bạn nhé | Tiếng Việt có dấu";
        await controller.SendAsync(ProtocolMessage.FromText(MessageType.Chat, controllerText));

        ProtocolMessage fromController = await hostReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MessageType.Chat, fromController.Type);
        Assert.Equal(controllerText, fromController.GetText());

        const string hostText = "Đã nhận | OK | phản hồi từ Host";
        bool sent = await host.SendToActiveSessionAsync(ProtocolMessage.FromText(MessageType.Chat, hostText));
        Assert.True(sent);

        ProtocolMessage fromHost = await controllerReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MessageType.Chat, fromHost.Type);
        Assert.Equal(hostText, fromHost.GetText());
    }

    [Fact]
    public async Task SendToActiveSessionAsync_ReturnsFalse_WhenNoSessionActive()
    {
        var transport = new TcpTransportFactory();
        var sessionHandler = new ControlSessionHandler("A7K9Q2", (_, _) => Task.FromResult(true));
        await using var host = new HostServer(transport, sessionHandler, port: 0);
        await host.StartAsync();

        bool sent = await host.SendToActiveSessionAsync(ProtocolMessage.FromText(MessageType.Chat, "Hello"));
        Assert.False(sent);
    }

    [Fact]
    public async Task ChatMessage_Exceeding16Kb_ThrowsProtocolException()
    {
        int maxBytes = ProtocolLimits.GetEffectiveMaxPayloadBytes(MessageType.Chat, isAuthenticated: true);
        Assert.Equal(16 * 1024, maxBytes);

        byte[] oversized = Encoding.UTF8.GetBytes(new string('A', maxBytes + 1));
        using var stream = new MemoryStream();
        var io = new MessageIO(stream);

        await Assert.ThrowsAsync<ProtocolException>(
            () => io.WriteAsync(new ProtocolMessage(MessageType.Chat, oversized)));
    }
}
