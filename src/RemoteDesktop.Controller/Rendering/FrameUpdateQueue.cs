using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>
/// US27: hàng đợi cập nhật hình giữ đúng thứ tự. Khác <c>LatestFrameSlot</c> của US21 (chỉ giữ khung mới nhất),
/// các <c>FRAME_PART</c> không được bỏ vì mỗi gói chỉ chứa một phần màn hình. Một <c>FRAME</c> mới thay toàn bộ ảnh
/// nên xóa mọi gói đang chờ trước nó (vẫn giữ tinh thần "bỏ khung cũ" của US21).
/// Nếu ô dồn quá <see cref="MaxPendingParts"/> (máy quá chậm), ô mới bị bỏ cho tới full <c>FRAME</c> kế tiếp (≤ 5 s).
/// </summary>
internal sealed class FrameUpdateQueue : IDisposable
{
    public const int MaxPendingParts = 512;

    private readonly object _sync = new();
    private readonly List<ProtocolMessage> _pending = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly Action<int> _onDropped;
    private int _pendingParts;
    private bool _skipPartsUntilFullFrame;
    private bool _completed;

    public FrameUpdateQueue(Action<int> onDropped)
    {
        _onDropped = onDropped ?? throw new ArgumentNullException(nameof(onDropped));
    }

    public void Publish(ProtocolMessage message)
    {
        int dropped = 0;
        lock (_sync)
        {
            if (_completed)
            {
                return;
            }

            if (message.Type == MessageType.Frame)
            {
                dropped = _pending.Count;
                _pending.Clear();
                _pendingParts = 0;
                _skipPartsUntilFullFrame = false;
            }
            else if (_skipPartsUntilFullFrame || _pendingParts >= MaxPendingParts)
            {
                _skipPartsUntilFullFrame = true;
                _onDropped(1);
                return;
            }
            else
            {
                _pendingParts++;
            }

            _pending.Add(message);
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }

        if (dropped > 0)
        {
            _onDropped(dropped);
        }
    }

    /// <summary>Chờ rồi lấy toàn bộ cập nhật đang chờ (theo thứ tự); trả rỗng khi đã <see cref="Complete"/>.</summary>
    public async Task<IReadOnlyList<ProtocolMessage>> TakeBatchAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_sync)
            {
                if (_pending.Count > 0)
                {
                    ProtocolMessage[] batch = _pending.ToArray();
                    _pending.Clear();
                    _pendingParts = 0;
                    return batch;
                }

                if (_completed)
                {
                    return Array.Empty<ProtocolMessage>();
                }
            }

            await _signal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            _completed = true;
            if (_signal.CurrentCount == 0)
            {
                _signal.Release();
            }
        }
    }

    public void Dispose() => _signal.Dispose();
}
