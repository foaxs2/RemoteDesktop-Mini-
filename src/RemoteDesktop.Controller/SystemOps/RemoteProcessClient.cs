using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.SystemOps;

public sealed class RemoteProcessClient : IAsyncDisposable
{
    private readonly ControllerClient _client;
    private int _disposed;

    public RemoteProcessClient(ControllerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<IReadOnlyList<RemoteProcess>> GetProcessesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ProtocolMessage response = await _client.RequestAsync(
            ProtocolMessage.Empty(MessageType.ProcessList),
            MessageType.ProcessListResult,
            cancellationToken).ConfigureAwait(false);
        if (response.Type == MessageType.Error)
        {
            string[] parts = response.GetText().Split('|', 2);
            throw new InvalidOperationException(
                parts.Length == 2 ? parts[1] : "Host không thể lấy danh sách tiến trình.");
        }

        if (response.Type != MessageType.ProcessListResult)
        {
            throw new IOException($"Host trả về loại phản hồi không mong đợi: {response.Type}.");
        }

        return ProcessListParser.Parse(response.GetText());
    }

    public async Task KillProcessAsync(int processId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(processId, 1);
        ProtocolMessage response = await _client.RequestAsync(
            ProtocolMessage.FromText(
                MessageType.Kill,
                processId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            MessageType.KillResult,
            cancellationToken).ConfigureAwait(false);
        if (response.Type != MessageType.KillResult)
        {
            throw new IOException($"Host trả về loại phản hồi không mong đợi: {response.Type}.");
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

        throw new IOException("Host trả về kết quả kết thúc tiến trình không hợp lệ.");
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        return ValueTask.CompletedTask;
    }
}
