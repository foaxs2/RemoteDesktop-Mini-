using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.SystemOps;

public sealed class RemotePowerClient
{
    private static readonly HashSet<int> AllowedDelays = [30, 60, 300];
    private readonly ControllerClient _client;

    public RemotePowerClient(ControllerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task ScheduleShutdownAsync(int delaySeconds, CancellationToken cancellationToken = default) =>
        SendScheduledCommandAsync("SHUTDOWN", delaySeconds, cancellationToken);

    public Task ScheduleRestartAsync(int delaySeconds, CancellationToken cancellationToken = default) =>
        SendScheduledCommandAsync("RESTART", delaySeconds, cancellationToken);

    public Task CancelAsync(CancellationToken cancellationToken = default) =>
        SendAsync("CANCEL", cancellationToken);

    private Task SendScheduledCommandAsync(
        string operation,
        int delaySeconds,
        CancellationToken cancellationToken)
    {
        if (!AllowedDelays.Contains(delaySeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(delaySeconds),
                "Thời gian chờ chỉ được là 30, 60 hoặc 300 giây.");
        }

        return SendAsync($"{operation}|{delaySeconds}", cancellationToken);
    }

    private async Task SendAsync(string payload, CancellationToken cancellationToken)
    {
        ProtocolMessage response = await _client.RequestAsync(
            ProtocolMessage.FromText(MessageType.Power, payload),
            MessageType.PowerResult,
            cancellationToken).ConfigureAwait(false);

        if (response.Type != MessageType.PowerResult)
        {
            throw new IOException($"Host trả về loại phản hồi nguồn không mong đợi: {response.Type}.");
        }

        string[] parts = response.GetText().Split('|', 2);
        if (parts.Length == 1 && parts[0] == "OK")
        {
            return;
        }

        if (parts.Length == 2 && parts[0] == "ERR")
        {
            throw new InvalidOperationException(parts[1]);
        }

        throw new IOException("Host trả về kết quả lệnh nguồn không hợp lệ.");
    }
}
