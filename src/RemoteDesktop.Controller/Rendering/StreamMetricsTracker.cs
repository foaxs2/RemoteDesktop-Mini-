namespace RemoteDesktop.Controller.Rendering;

/// <summary>Thông số hiệu năng kênh hình tại một thời điểm: FPS và băng thông nhận (KB/s).</summary>
public readonly record struct StreamMetricsSnapshot(int Fps, double KilobytesPerSecond);

/// <summary>
/// US21: bộ đếm FPS và băng thông nhận (KB/s) theo cửa sổ trượt 1 giây (thread-safe).
/// Tự động giảm về <c>0</c> / <c>0.0</c> khi quá cửa sổ thời gian không có khung mới.
/// </summary>
public sealed class StreamMetricsTracker
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(1);

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _window;
    private readonly Queue<Sample> _samples = new();
    private readonly object _sync = new();
    private long _windowFrames;
    private long _windowBytes;

    public StreamMetricsTracker(TimeProvider? timeProvider = null, TimeSpan? window = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _window = window ?? DefaultWindow;
        if (_window <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(window), window, "Cửa sổ đo phải lớn hơn 0.");
        }
    }

    public void RecordFrame() => Record(frames: 1, bytes: 0);

    public void RecordBytes(long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        if (bytes > 0)
        {
            Record(frames: 0, bytes: bytes);
        }
    }

    public void Record(int frames, long bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);

        lock (_sync)
        {
            long now = _timeProvider.GetTimestamp();
            PruneExpiredLocked(now);
            if (frames == 0 && bytes == 0)
            {
                return;
            }

            _samples.Enqueue(new Sample(now, frames, bytes));
            _windowFrames += frames;
            _windowBytes += bytes;
        }
    }

    public StreamMetricsSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            long now = _timeProvider.GetTimestamp();
            PruneExpiredLocked(now);

            double seconds = _window.TotalSeconds;
            int fps = (int)Math.Round(_windowFrames / seconds);
            double kbps = _windowBytes / 1024.0 / seconds;
            return new StreamMetricsSnapshot(fps, kbps);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _samples.Clear();
            _windowFrames = 0;
            _windowBytes = 0;
        }
    }

    private void PruneExpiredLocked(long now)
    {
        while (_samples.Count > 0)
        {
            Sample oldest = _samples.Peek();
            if (_timeProvider.GetElapsedTime(oldest.Timestamp, now) < _window)
            {
                break;
            }

            _samples.Dequeue();
            _windowFrames -= oldest.Frames;
            _windowBytes -= oldest.Bytes;
        }
    }

    private readonly record struct Sample(long Timestamp, int Frames, long Bytes);
}
