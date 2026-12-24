using System.Net;
using System.Text;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Input;
using RemoteDesktop.Host.Server;
using Xunit;

namespace RemoteDesktop.Tests;

public class ClipboardSyncTests
{
    private sealed class RecordingKeyboardSimulator : IKeyboardSimulator
    {
        public List<string> Events { get; } = new();

        public void KeyDown(ushort virtualKey) => Events.Add($"DOWN:{virtualKey:X2}");

        public void KeyUp(ushort virtualKey) => Events.Add($"UP:{virtualKey:X2}");
    }

    [Fact]
    public void ApplyRemoteText_PreventsEchoBackOnLocalPoll()
    {
        var service = new ClipboardSyncService();
        string? clipboard = null;

        bool applied = service.ApplyRemoteText("Đồ án RemoteDesktop | Tiếng Việt", text => clipboard = text);
        Assert.True(applied);
        Assert.Equal("Đồ án RemoteDesktop | Tiếng Việt", clipboard);

        // Lần poll ngay sau đó đọc lại đúng chuỗi vừa ghi → phải chặn không gửi vọng ngược.
        Assert.False(service.ShouldSendLocalText("Đồ án RemoteDesktop | Tiếng Việt"));
        // Khi người dùng copy chuỗi khác → cho phép gửi.
        Assert.True(service.ShouldSendLocalText("Chuỗi mới"));
    }

    [Fact]
    public void ClipboardSync_RespectsEnableToggle()
    {
        var service = new ClipboardSyncService { IsEnabled = false };
        string? clipboard = null;

        Assert.False(service.ShouldSendLocalText("Xin chào"));
        Assert.False(service.ApplyRemoteText("Xin chào", text => clipboard = text));
        Assert.Null(clipboard);
    }

    [Fact]
    public void ClipboardSync_RejectsPayloadsExceedingLimits()
    {
        var service = new ClipboardSyncService();
        var kb = new RecordingKeyboardSimulator();
        string? clipboard = null;

        string over1Mb = new('a', ClipboardSyncService.MaxClipboardBytes + 1);
        Assert.False(service.ShouldSendLocalText(over1Mb));
        Assert.False(service.ApplyRemoteText(over1Mb, text => clipboard = text));
        Assert.Null(clipboard);

        string over64Kb = new('b', ClipboardSyncService.MaxTypeTextBytes + 1);
        Assert.False(service.HandleTypeText(over64Kb, text => clipboard = text, kb));
        Assert.Null(clipboard);
        Assert.Empty(kb.Events);
    }

    [Fact]
    public void HandleTypeText_SetsClipboardSuppressesEcho_AndSendsCtrlV()
    {
        var service = new ClipboardSyncService();
        var kb = new RecordingKeyboardSimulator();
        string? clipboard = null;

        const string vietnamese = "Báo cáo tuần | Hoàn thành 100% tiếng Việt có dấu";
        bool ok = service.HandleTypeText(vietnamese, text => clipboard = text, kb);

        Assert.True(ok);
        Assert.Equal(vietnamese, clipboard);
        Assert.Equal(new[] { "DOWN:11", "DOWN:56", "UP:56", "UP:11" }, kb.Events);
        // Không gửi ngược lại dưới dạng gói CLIPBOARD.
        Assert.False(service.ShouldSendLocalText(vietnamese));
    }

    [Fact]
    public async Task ClipboardAndTypeText_RoundTripOverLoopback()
    {
        var transport = new TcpTransportFactory();
        var hostClipboard = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hostTypeText = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var controllerClipboard = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sessionHandler = new ControlSessionHandler("A7K9Q2", (_, _) => Task.FromResult(true));
        await using var host = new HostServer(transport, sessionHandler, port: 0);
        host.MessageHandler = (_, message, _) =>
        {
            if (message.Type == MessageType.Clipboard)
            {
                hostClipboard.TrySetResult(message);
            }
            else if (message.Type == MessageType.TypeText)
            {
                hostTypeText.TrySetResult(message);
            }

            return Task.CompletedTask;
        };

        await host.StartAsync();

        await using var controller = new ControllerClient(transport);
        controller.MessageReceived += message =>
        {
            if (message.Type == MessageType.Clipboard)
            {
                controllerClipboard.TrySetResult(message);
            }
        };

        await controller.ConnectAsync(IPAddress.Loopback.ToString(), host.LocalEndpoint.Port);
        await controller.AuthenticateAsync("A7K9Q2");

        const string sampleClip = "Clipboard | Tiếng Việt có dấu";
        await controller.SendAsync(ProtocolMessage.FromText(MessageType.Clipboard, sampleClip));
        ProtocolMessage receivedClip = await hostClipboard.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sampleClip, receivedClip.GetText());

        const string sampleHostClip = "Phản hồi clipboard | từ Host";
        bool sent = await host.SendToActiveSessionAsync(ProtocolMessage.FromText(MessageType.Clipboard, sampleHostClip));
        Assert.True(sent);
        ProtocolMessage receivedHostClip = await controllerClipboard.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sampleHostClip, receivedHostClip.GetText());

        const string sampleText = "Nhập nhanh văn bản tiếng Việt | dòng 1\ndòng 2";
        await controller.SendAsync(ProtocolMessage.FromText(MessageType.TypeText, sampleText));
        ProtocolMessage receivedText = await hostTypeText.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sampleText, receivedText.GetText());
    }
}
