using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Controller.Rendering;

/// <summary>Mã nút chuột theo <c>PROTOCOL.md</c>: 1 trái, 2 giữa, 3 phải.</summary>
public enum RemoteMouseButton
{
    Left = 1,
    Middle = 2,
    Right = 3
}

/// <summary>
/// US12: gửi thao tác chuột của Controller sang Host qua kênh 5000.
/// <list type="bullet">
/// <item><c>MOUSE_MOVE</c> được throttle tối đa 1 gói / 30 ms (luôn gửi vị trí cuối cùng).</item>
/// <item>Trước mỗi <c>MOUSE_PRESS</c>/<c>MOUSE_RELEASE</c>/<c>MOUSE_WHEEL</c>, vị trí đang chờ được gửi trước
/// để click/kéo thả đúng chỗ.</item>
/// <item>Mọi gói đi qua một hàng đợi một luồng nên giữ đúng thứ tự.</item>
/// </list>
/// </summary>
public sealed class RemoteMouseInput : IAsyncDisposable
{
    public static readonly TimeSpan DefaultMoveInterval = TimeSpan.FromMilliseconds(30);
    public const int MaxWheelNotches = 20;

    private readonly Func<ProtocolMessage, CancellationToken, Task> _send;
    private readonly TimeSpan _moveInterval;
    private readonly Channel<ProtocolMessage> _queue =
        Channel.CreateUnbounded<ProtocolMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();
    private readonly HashSet<RemoteMouseButton> _pressed = new();
    private readonly Task _pump;
    private (int X, int Y)? _pendingMove;
    private (int X, int Y)? _lastSentMove;
    private long _lastMoveTimestamp;
    private bool _flushScheduled;
    private int _disposed;

    /// <param name="send">Hàm gửi gói (thường là <c>ControllerClient.SendAsync</c>).</param>
    /// <param name="moveInterval">Khoảng cách tối thiểu giữa 2 gói <c>MOUSE_MOVE</c> (mặc định 30 ms).</param>
    public RemoteMouseInput(Func<ProtocolMessage, CancellationToken, Task> send, TimeSpan? moveInterval = null)
    {
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _moveInterval = moveInterval ?? DefaultMoveInterval;
        if (_moveInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(moveInterval));
        }

        _pump = PumpAsync(_lifetime.Token);
    }

    /// <summary>Gửi gói thất bại (mất kết nối...). Hàng đợi vẫn tiếp tục với gói sau.</summary>
    public event Action<Exception>? SendFailed;

    public IReadOnlyCollection<RemoteMouseButton> PressedButtons
    {
        get
        {
            lock (_sync)
            {
                return _pressed.ToArray();
            }
        }
    }

    /// <summary>Di chuột tới tọa độ Host (đã quy đổi bằng <see cref="InputCoordinateMapper"/>).</summary>
    public void MoveTo(int hostX, int hostY)
    {
        ThrowIfDisposed();
        lock (_sync)
        {
            _pendingMove = (hostX, hostY);
            if (_flushScheduled)
            {
                return;
            }

            TimeSpan wait = _moveInterval - Stopwatch.GetElapsedTime(_lastMoveTimestamp);
            if (_lastMoveTimestamp == 0 || wait <= TimeSpan.Zero)
            {
                FlushPendingMoveLocked();
                return;
            }

            _flushScheduled = true;
            _ = FlushLaterAsync(wait);
        }
    }

    public void Press(RemoteMouseButton button)
    {
        ValidateButton(button);
        lock (_sync)
        {
            FlushPendingMoveLocked();
            _pressed.Add(button);
            Enqueue(ProtocolMessage.FromText(MessageType.MousePress, ((int)button).ToString(CultureInfo.InvariantCulture)));
        }
    }

    public void Release(RemoteMouseButton button)
    {
        ValidateButton(button);
        lock (_sync)
        {
            FlushPendingMoveLocked();
            _pressed.Remove(button);
            Enqueue(ProtocolMessage.FromText(MessageType.MouseRelease, ((int)button).ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>Cuộn chuột: âm = cuộn lên, dương = cuộn xuống (đúng quy ước <c>PROTOCOL.md</c>).</summary>
    public void Wheel(int notches)
    {
        if (notches == 0)
        {
            return;
        }

        notches = Math.Clamp(notches, -MaxWheelNotches, MaxWheelNotches);
        lock (_sync)
        {
            FlushPendingMoveLocked();
            Enqueue(ProtocolMessage.FromText(MessageType.MouseWheel, notches.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>Nhả mọi nút đang giữ (gọi khi cửa sổ mất focus / mất capture) để Host không kẹt nút.</summary>
    public void ReleaseAll()
    {
        RemoteMouseButton[] pressed;
        lock (_sync)
        {
            pressed = _pressed.ToArray();
        }

        foreach (RemoteMouseButton button in pressed)
        {
            Release(button);
        }
    }

    /// <summary>Chờ đến khi mọi gói đã xếp hàng được gửi đi (dùng cho test / trước khi ngắt kết nối).</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            FlushPendingMoveLocked();
        }

        var marker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            _flushMarkers.Enqueue(marker);
            _queue.Writer.TryWrite(FlushMarkerMessage);
        }

        await marker.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static readonly ProtocolMessage FlushMarkerMessage = ProtocolMessage.Empty(MessageType.Ping);
    private readonly Queue<TaskCompletionSource> _flushMarkers = new();

    private async Task FlushLaterAsync(TimeSpan wait)
    {
        try
        {
            await Task.Delay(wait, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        lock (_sync)
        {
            _flushScheduled = false;
            FlushPendingMoveLocked();
        }
    }

    private void FlushPendingMoveLocked()
    {
        if (_pendingMove is not { } move)
        {
            return;
        }

        _pendingMove = null;
        if (_lastSentMove == move)
        {
            return;
        }

        _lastSentMove = move;
        _lastMoveTimestamp = Stopwatch.GetTimestamp();
        Enqueue(ProtocolMessage.FromText(
            MessageType.MouseMove,
            string.Create(CultureInfo.InvariantCulture, $"{move.X}|{move.Y}")));
    }

    private void Enqueue(ProtocolMessage message)
    {
        ThrowIfDisposed();
        _queue.Writer.TryWrite(message);
    }

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (ProtocolMessage message in _queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (ReferenceEquals(message, FlushMarkerMessage))
                {
                    TaskCompletionSource? marker;
                    lock (_sync)
                    {
                        _flushMarkers.TryDequeue(out marker);
                    }

                    marker?.TrySetResult();
                    continue;
                }

                try
                {
                    await _send(message, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    SendFailed?.Invoke(ex);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static void ValidateButton(RemoteMouseButton button)
    {
        if (button is not (RemoteMouseButton.Left or RemoteMouseButton.Middle or RemoteMouseButton.Right))
        {
            throw new ArgumentOutOfRangeException(nameof(button), button, "Nút chuột phải là 1, 2 hoặc 3.");
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _queue.Writer.TryComplete();
        _lifetime.Cancel();
        try
        {
            await _pump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        lock (_sync)
        {
            while (_flushMarkers.TryDequeue(out TaskCompletionSource? marker))
            {
                marker.TrySetCanceled();
            }
        }

        _lifetime.Dispose();
    }
}
