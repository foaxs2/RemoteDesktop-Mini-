using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace RemoteDesktop.Core.Transport;

/// <summary>
/// Hàng đợi dung lượng 1 (BoundedChannel FullMode.DropOldest):
/// luôn giữ phần tử mới nhất, tự động loại bỏ và giải phóng phần tử cũ nếu bên đọc chưa kịp xử lý.
/// </summary>
public sealed class LatestFrameSlot<T> : IDisposable
{
    private readonly Channel<T> _channel;
    private readonly Action<T>? _onDropped;
    private readonly bool _disposeDropped;
    private long _droppedCount;
    private int _disposed;

    public LatestFrameSlot(Action<T>? onDropped = null, bool disposeDropped = true)
    {
        _onDropped = onDropped;
        _disposeDropped = disposeDropped;
        _channel = Channel.CreateBounded<T>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = false,
                SingleWriter = false
            },
            HandleDroppedItem);
    }

    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    public bool Publish(T item)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            CleanupUnaccepted(item);
            return false;
        }

        if (_channel.Writer.TryWrite(item))
        {
            return true;
        }

        CleanupUnaccepted(item);
        return false;
    }

    public bool TryTakeLatest(out T? item) => _channel.Reader.TryRead(out item);

    public ValueTask<T> ReadAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.ReadAsync(cancellationToken);

    public ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.WaitToReadAsync(cancellationToken);

    public async IAsyncEnumerable<T> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (_channel.Reader.TryRead(out T? item))
            {
                yield return item;
            }
        }
    }

    public void Complete() => _channel.Writer.TryComplete();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        while (_channel.Reader.TryRead(out T? leftover))
        {
            CleanupUnaccepted(leftover);
        }
    }

    private void HandleDroppedItem(T dropped)
    {
        Interlocked.Increment(ref _droppedCount);
        _onDropped?.Invoke(dropped);
        if (_disposeDropped && dropped is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    private void CleanupUnaccepted(T item)
    {
        if (_disposeDropped && item is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}
