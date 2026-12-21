using System.Net;

namespace RemoteDesktop.Host.Server;

/// <summary>
/// US15: giới hạn số lần nhập sai mật khẩu theo địa chỉ IP (thread-safe).
/// Sai <see cref="MaxFailedAttempts"/> lần liên tiếp → khóa IP trong <see cref="LockoutDuration"/>.
/// Hỗ trợ inject <see cref="TimeProvider"/> để unit test không phải sleep thật.
/// </summary>
public sealed class AuthRateLimiter
{
    public const int DefaultMaxFailedAttempts = 5;
    public static readonly TimeSpan DefaultLockoutDuration = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly Dictionary<IPAddress, IpAttemptState> _states = new();

    public AuthRateLimiter(
        int maxFailedAttempts = DefaultMaxFailedAttempts,
        TimeSpan? lockoutDuration = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxFailedAttempts, 0);
        TimeSpan duration = lockoutDuration ?? DefaultLockoutDuration;
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockoutDuration), duration, "Thời gian khóa IP phải > 0.");
        }

        MaxFailedAttempts = maxFailedAttempts;
        LockoutDuration = duration;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int MaxFailedAttempts { get; }

    public TimeSpan LockoutDuration { get; }

    /// <summary>
    /// Kiểm tra IP có đang bị khóa hay không. Nếu hết thời gian khóa sẽ tự reset bộ đếm.
    /// </summary>
    public bool IsLockedOut(IPAddress address, out int remainingSeconds)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress key = Normalize(address);

        lock (_sync)
        {
            if (!_states.TryGetValue(key, out IpAttemptState? state) || !state.IsLocked)
            {
                remainingSeconds = 0;
                return false;
            }

            TimeSpan remaining = GetRemainingLockout(state);
            if (remaining > TimeSpan.Zero)
            {
                remainingSeconds = ToCeilSeconds(remaining);
                return true;
            }

            _states.Remove(key);
            remainingSeconds = 0;
            return false;
        }
    }

    /// <summary>
    /// Ghi nhận 1 lần nhập sai mật khẩu cho IP.
    /// Trả về số giây còn khóa (&gt; 0) nếu IP bị khóa; trả về <c>0</c> nếu chưa đạt ngưỡng khóa.
    /// </summary>
    public int RegisterFailure(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress key = Normalize(address);

        lock (_sync)
        {
            if (_states.TryGetValue(key, out IpAttemptState? state))
            {
                if (state.IsLocked)
                {
                    TimeSpan remaining = GetRemainingLockout(state);
                    if (remaining > TimeSpan.Zero)
                    {
                        return ToCeilSeconds(remaining);
                    }

                    state.FailedAttempts = 0;
                    state.IsLocked = false;
                }
            }
            else
            {
                state = new IpAttemptState();
                _states[key] = state;
            }

            state.FailedAttempts++;
            if (state.FailedAttempts >= MaxFailedAttempts)
            {
                state.IsLocked = true;
                state.LockedAtTimestamp = _timeProvider.GetTimestamp();
                return ToCeilSeconds(LockoutDuration);
            }

            return 0;
        }
    }

    /// <summary>Reset bộ đếm và trạng thái khóa của IP (gọi khi xác thực thành công).</summary>
    public void Reset(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress key = Normalize(address);

        lock (_sync)
        {
            _states.Remove(key);
        }
    }

    private TimeSpan GetRemainingLockout(IpAttemptState state)
    {
        TimeSpan elapsed = _timeProvider.GetElapsedTime(state.LockedAtTimestamp);
        TimeSpan remaining = LockoutDuration - elapsed;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private static int ToCeilSeconds(TimeSpan remaining) =>
        Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private sealed class IpAttemptState
    {
        public int FailedAttempts { get; set; }

        public bool IsLocked { get; set; }

        public long LockedAtTimestamp { get; set; }
    }
}
