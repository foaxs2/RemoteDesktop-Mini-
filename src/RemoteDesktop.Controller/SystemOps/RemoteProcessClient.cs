using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.SystemOps;

public sealed class RemoteProcessClient : IAsyncDisposable
{
    private readonly ControllerClient _client;
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private TaskCompletionSource<ProtocolMessage>? _pendingResponse;
    private int _disposed;

    public RemoteProcessClient(ControllerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _client.MessageReceived += OnMessageReceived;
        _client.ConnectionError += OnConnectionError;
        _client.StatusChanged += OnStatusChanged;
    }

    public async Task<IReadOnlyList<RemoteProcess>> GetProcessesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_client.Status != ControllerConnectionStatus.Connected)
            {
                throw new InvalidOperationException("Controller chưa kết nối tới Host.");
            }

            var pending = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingResponse = pending;
            bool requestSent = false;
            try
            {
                await _client.SendAsync(ProtocolMessage.Empty(MessageType.ProcessList), cancellationToken)
                    .ConfigureAwait(false);
                requestSent = true;

                ProtocolMessage response = await pending.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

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
            catch (OperationCanceledException) when (requestSent && cancellationToken.IsCancellationRequested)
            {
                await pending.Task.ConfigureAwait(false);
                throw;
            }
            finally
            {
                if (ReferenceEquals(_pendingResponse, pending))
                {
                    _pendingResponse = null;
                }
            }
        }
        finally
        {
            _requestLock.Release();
        }
    }

    public async Task KillProcessAsync(int processId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(processId, 1);
        await _requestLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_client.Status != ControllerConnectionStatus.Connected)
            {
                throw new InvalidOperationException("Controller chưa kết nối tới Host.");
            }

            var pending = new TaskCompletionSource<ProtocolMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingResponse = pending;
            bool requestSent = false;
            try
            {
                await _client.SendAsync(
                    ProtocolMessage.FromText(MessageType.Kill, processId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    cancellationToken).ConfigureAwait(false);
                requestSent = true;

                ProtocolMessage response = await pending.Task.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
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
            catch (OperationCanceledException) when (requestSent && cancellationToken.IsCancellationRequested)
            {
                await pending.Task.ConfigureAwait(false);
                throw;
            }
            finally
            {
                if (ReferenceEquals(_pendingResponse, pending))
                {
                    _pendingResponse = null;
                }
            }
        }
        finally
        {
            _requestLock.Release();
        }
    }

    private void OnMessageReceived(ProtocolMessage message)
    {
        if (message.Type is MessageType.ProcessListResult or MessageType.KillResult or MessageType.Error)
        {
            Volatile.Read(ref _pendingResponse)?.TrySetResult(message);
        }
    }

    private void OnConnectionError(string message)
    {
        Volatile.Read(ref _pendingResponse)?.TrySetException(new IOException(message));
    }

    private void OnStatusChanged(object? sender, ConnectionStatusChangedEventArgs args)
    {
        if (args.Status == ControllerConnectionStatus.Disconnected)
        {
            Volatile.Read(ref _pendingResponse)?.TrySetException(
                new IOException(args.ErrorMessage ?? "Mất kết nối với Host."));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _client.MessageReceived -= OnMessageReceived;
        _client.ConnectionError -= OnConnectionError;
        _client.StatusChanged -= OnStatusChanged;
        Volatile.Read(ref _pendingResponse)?.TrySetException(
            new ObjectDisposedException(nameof(RemoteProcessClient)));
        await _requestLock.WaitAsync().ConfigureAwait(false);
        _requestLock.Release();
        _requestLock.Dispose();
    }
}
