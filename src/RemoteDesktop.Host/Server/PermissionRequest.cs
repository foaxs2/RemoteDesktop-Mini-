namespace RemoteDesktop.Host.Server;

/// <summary>Kết quả của một yêu cầu cho phép kết nối trên Host (US05).</summary>
public enum PermissionOutcome
{
    /// <summary>Chủ máy bấm Cho phép.</summary>
    Allowed,

    /// <summary>Chủ máy bấm Từ chối hoặc đóng hộp thoại.</summary>
    Denied,

    /// <summary>Quá thời hạn (mặc định 30 giây) mà chủ máy chưa trả lời.</summary>
    TimedOut,

    /// <summary>Bị hủy từ bên ngoài (Controller ngắt kết nối, Host dừng server...).</summary>
    Cancelled
}

/// <summary>
/// Một yêu cầu Cho phép / Từ chối có thời hạn. Chỉ kết quả ĐẦU TIÊN được ghi nhận
/// (bấm nút, hết giờ hoặc bị hủy); các lần gọi sau không có tác dụng.
/// Lớp này không phụ thuộc WPF nên kiểm thử được bằng xUnit.
/// </summary>
public sealed class PermissionRequest : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource<PermissionOutcome> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _timeoutSource;
    private readonly CancellationTokenRegistration _timeoutRegistration;
    private readonly CancellationTokenRegistration _externalRegistration;
    private readonly long _startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

    public PermissionRequest(TimeSpan timeout, CancellationToken externalToken = default)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Thời hạn phải lớn hơn 0.");
        }

        Timeout = timeout;
        _timeoutSource = new CancellationTokenSource(timeout);
        _timeoutRegistration = _timeoutSource.Token.Register(() => TryComplete(PermissionOutcome.TimedOut));
        _externalRegistration = externalToken.Register(() => TryComplete(PermissionOutcome.Cancelled));
    }

    public TimeSpan Timeout { get; }

    /// <summary>Hoàn thành khi có kết quả đầu tiên.</summary>
    public Task<PermissionOutcome> Outcome => _completion.Task;

    /// <summary>Thời gian còn lại trước khi tự từ chối (không âm).</summary>
    public TimeSpan Remaining
    {
        get
        {
            TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_startTimestamp);
            TimeSpan remaining = Timeout - elapsed;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }

    public bool Allow() => TryComplete(PermissionOutcome.Allowed);

    public bool Deny() => TryComplete(PermissionOutcome.Denied);

    public void Dispose()
    {
        _timeoutRegistration.Dispose();
        _externalRegistration.Dispose();
        _timeoutSource.Dispose();
    }

    private bool TryComplete(PermissionOutcome outcome) => _completion.TrySetResult(outcome);
}
