namespace RemoteDesktop.Controller.Client;

/// <summary>
/// US29: tự động thử kết nối lại khi mất kết nối bất ngờ (ví dụ quá 10s không nhận PONG).
/// Mặc định thử tối đa 3 lần, mỗi lần cách nhau 3 giây.
/// </summary>
public sealed class AutoReconnectService
{
    public const int DefaultMaxAttempts = 3;
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(3);

    private readonly int _maxAttempts;
    private readonly TimeSpan _retryDelay;
    private readonly TimeProvider _timeProvider;

    public AutoReconnectService(
        int maxAttempts = DefaultMaxAttempts,
        TimeSpan? retryDelay = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        TimeSpan effectiveDelay = retryDelay ?? DefaultRetryDelay;
        if (effectiveDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(retryDelay), effectiveDelay, "Thời gian chờ phải >= 0.");
        }

        _maxAttempts = maxAttempts;
        _retryDelay = effectiveDelay;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int MaxAttempts => _maxAttempts;

    public TimeSpan RetryDelay => _retryDelay;

    public static string FormatRetryMessage(int attempt, int maxAttempts) =>
        $"Mất kết nối, đang thử lại ({attempt}/{maxAttempts})...";

    /// <summary>
    /// Không tự kết nối lại nếu hai bên chủ động ngắt phiên hoặc bị từ chối xác thực.
    /// </summary>
    public static bool ShouldAutoReconnect(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return true;
        }

        string lower = reason.ToLowerInvariant();
        return !(lower.Contains("host đã ngắt kết nối", StringComparison.Ordinal) ||
                 lower.Contains("controller đã ngắt kết nối", StringComparison.Ordinal) ||
                 lower.Contains("từ chối", StringComparison.Ordinal) ||
                 lower.Contains("sai mật khẩu", StringComparison.Ordinal) ||
                 lower.Contains("khóa", StringComparison.Ordinal) ||
                 lower.Contains("phiên khác hoạt động", StringComparison.Ordinal) ||
                 lower.Contains("vân tay", StringComparison.Ordinal) ||
                 lower.Contains("đã hủy", StringComparison.Ordinal));
    }

    public async Task<bool> TryReconnectAsync(
        Func<int, CancellationToken, Task<bool>> attemptAsync,
        Action<int, int>? onAttempt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attemptAsync);

        for (int attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onAttempt?.Invoke(attempt, _maxAttempts);

            bool succeeded = false;
            try
            {
                succeeded = await attemptAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                succeeded = false;
            }

            if (succeeded)
            {
                return true;
            }

            if (attempt < _maxAttempts && _retryDelay > TimeSpan.Zero)
            {
                await Task.Delay(_retryDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }
}
