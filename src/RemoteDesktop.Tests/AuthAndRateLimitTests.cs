using System.Collections.Concurrent;
using System.Net;
using RemoteDesktop.Controller.Client;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Capture;
using RemoteDesktop.Host.Files;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>
/// US15: kiểm thử AuthRateLimiter (khóa IP 60s sau 5 lần sai), giới hạn 1 phiên (BUSY),
/// tự dọn tài nguyên khi mất PING quá 15s, và ngắt kết nối chủ động (DISCONNECT).
/// </summary>
public sealed class AuthAndRateLimitTests
{
    private const string ValidPassword = "A7K9Q2";
    private const string WrongPassword = "B8K9Q3";

    // ---------- 1. Unit tests cho AuthRateLimiter ----------

    [Fact]
    public void RateLimiter_LocksIpFor60SecondsAfterFiveFailures_AndUnlocksAfterExpiry()
    {
        var time = new ManualTimeProvider();
        var limiter = new AuthRateLimiter(timeProvider: time);
        var ip = IPAddress.Parse("192.168.1.10");

        for (int attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(0, limiter.RegisterFailure(ip));
            Assert.False(limiter.IsLockedOut(ip, out int rem));
            Assert.Equal(0, rem);
        }

        // Lần sai thứ 5 → khóa ngay 60 giây.
        Assert.Equal(60, limiter.RegisterFailure(ip));
        Assert.True(limiter.IsLockedOut(ip, out int remaining));
        Assert.Equal(60, remaining);

        // Sau 25 giây: vẫn bị khóa, còn 35 giây.
        time.Advance(TimeSpan.FromSeconds(25));
        Assert.True(limiter.IsLockedOut(ip, out remaining));
        Assert.Equal(35, remaining);
        // Thử thêm khi đang khóa không làm gia hạn thời gian khóa.
        Assert.Equal(35, limiter.RegisterFailure(ip));

        // Đủ 60 giây: tự mở khóa và reset bộ đếm.
        time.Advance(TimeSpan.FromSeconds(35));
        Assert.False(limiter.IsLockedOut(ip, out remaining));
        Assert.Equal(0, remaining);

        // Bộ đếm đã reset nên 4 lần sai tiếp theo vẫn chưa bị khóa.
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(0, limiter.RegisterFailure(ip));
        }
    }

    [Fact]
    public void RateLimiter_DoesNotAffectOtherIp_AndResetsOnSuccess()
    {
        var time = new ManualTimeProvider();
        var limiter = new AuthRateLimiter(timeProvider: time);
        var attacker = IPAddress.Parse("192.168.1.50");
        var legitimate = IPAddress.Parse("192.168.1.51");

        for (int i = 0; i < 5; i++)
        {
            limiter.RegisterFailure(attacker);
        }

        Assert.True(limiter.IsLockedOut(attacker, out int attackerRem));
        Assert.Equal(60, attackerRem);
        Assert.False(limiter.IsLockedOut(legitimate, out _));

        // IP hợp lệ sai 4 lần, sau đó đăng nhập đúng (Reset) → sai tiếp 4 lần vẫn không khóa.
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(0, limiter.RegisterFailure(legitimate));
        }

        limiter.Reset(legitimate);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(0, limiter.RegisterFailure(legitimate));
        }

        Assert.False(limiter.IsLockedOut(legitimate, out _));
    }

    [Fact]
    public void RateLimiter_ThreadSafeUnderConcurrentFailures()
    {
        var time = new ManualTimeProvider();
        var limiter = new AuthRateLimiter(maxFailedAttempts: 5, lockoutDuration: TimeSpan.FromSeconds(60), timeProvider: time);
        var ip = IPAddress.Parse("10.0.0.9");

        int[] results = new int[20];
        Parallel.For(0, results.Length, i => results[i] = limiter.RegisterFailure(ip));

        Assert.Equal(4, results.Count(r => r == 0));
        Assert.Equal(16, results.Count(r => r == 60));
        Assert.True(limiter.IsLockedOut(ip, out int remaining));
        Assert.Equal(60, remaining);
    }

    // ---------- 2. Tích hợp AUTH_LOCKED qua HostServer + ControllerClient ----------

    [Fact]
    public async Task Host_SendsAuthLockedWithRemainingSeconds_AndAllowsRetryAfter60Seconds()
    {
        var time = new ManualTimeProvider();
        var limiter = new AuthRateLimiter(timeProvider: time);
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true), limiter);
        await using var host = new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0, timeProvider: time);
        await host.StartAsync();

        var factory = new TcpTransportFactory();

        // 4 lần sai đầu nhận AUTH_FAIL.
        for (int i = 1; i <= 4; i++)
        {
            ProtocolMessage reply = await SendSingleAuthAsync(factory, host.LocalEndpoint.Port, WrongPassword);
            Assert.Equal(MessageType.AuthFail, reply.Type);
        }

        // Lần sai thứ 5 nhận AUTH_LOCKED|60.
        ProtocolMessage locked = await SendSingleAuthAsync(factory, host.LocalEndpoint.Port, WrongPassword);
        Assert.Equal(MessageType.AuthLocked, locked.Type);
        Assert.Equal("60", locked.GetText());

        // Sau 15 giây, ControllerClient thử lại nhận thông báo tiếng Việt kèm 45 giây.
        time.Advance(TimeSpan.FromSeconds(15));
        await using (var blockedClient = new ControllerClient(factory))
        {
            await blockedClient.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => blockedClient.AuthenticateAsync(ValidPassword));

            Assert.Contains("45", ex.Message);
            Assert.Contains("khóa", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(ControllerConnectionStatus.Disconnected, blockedClient.Status);
        }

        // Sau thêm 45 giây (đủ 60 giây), đăng nhập đúng thành công.
        time.Advance(TimeSpan.FromSeconds(45));
        await using var okClient = new ControllerClient(factory);
        await okClient.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string token = await okClient.AuthenticateAsync(ValidPassword);

        Assert.False(string.IsNullOrEmpty(token));
        Assert.Equal(ControllerConnectionStatus.Connected, okClient.Status);
    }

    [Fact]
    public async Task Host_ResetsRateLimitAfterSuccessfulAuthentication()
    {
        var time = new ManualTimeProvider();
        var limiter = new AuthRateLimiter(timeProvider: time);
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true), limiter);
        await using var host = new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0, timeProvider: time);
        await host.StartAsync();

        var factory = new TcpTransportFactory();

        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(MessageType.AuthFail, (await SendSingleAuthAsync(factory, host.LocalEndpoint.Port, WrongPassword)).Type);
        }

        // Đăng nhập đúng để reset bộ đếm.
        await using (var client = new ControllerClient(factory))
        {
            await client.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            await client.AuthenticateAsync(ValidPassword);
            await client.DisconnectAsync();
        }

        // Sai thêm 4 lần vẫn chỉ trả AUTH_FAIL (chưa bị khóa).
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(MessageType.AuthFail, (await SendSingleAuthAsync(factory, host.LocalEndpoint.Port, WrongPassword)).Type);
        }
    }

    // ---------- 3. Giới hạn 1 phiên hoạt động (BUSY) ----------

    [Fact]
    public async Task Host_AllowsOnlyOneActiveSession_ReturnsBusyAndProtectsFirstSession()
    {
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0);
        var ended = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SessionEnded += ep => ended.TrySetResult(ep);
        await host.StartAsync();

        var factory = new TcpTransportFactory();
        var first = new ControllerClient(factory);
        await first.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await first.AuthenticateAsync(ValidPassword);
        Assert.True(host.HasActiveSession);

        // Kiểm tra raw socket: gói trả về là BUSY với payload trống và kết nối bị đóng ngay.
        using (Stream raw = await factory.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port, noDelay: true))
        using (var io = new MessageIO(raw, leaveOpen: false))
        {
            await io.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, ValidPassword));
            ProtocolMessage? busy = await io.ReadAsync(isAuthenticated: false).WaitAsync(TimeSpan.FromSeconds(2));
            ProtocolMessage? eof = await io.ReadAsync(isAuthenticated: false).WaitAsync(TimeSpan.FromSeconds(2));

            Assert.NotNull(busy);
            Assert.Equal(MessageType.Busy, busy.Type);
            Assert.Empty(busy.Payload);
            Assert.Null(eof);
        }

        // Kiểm tra qua ControllerClient: nhận đúng thông báo tiếng Việt.
        await using (var second = new ControllerClient(factory))
        {
            await second.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => second.AuthenticateAsync(ValidPassword));
            Assert.Equal("Host đang có phiên khác hoạt động", ex.Message);
            Assert.Equal(ControllerConnectionStatus.Disconnected, second.Status);
        }

        // Phiên 1 vẫn hoạt động bình thường.
        Assert.Equal(ControllerConnectionStatus.Connected, first.Status);
        var pongSeen = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.PingUpdated += ms => pongSeen.TrySetResult(ms);
        await pongSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Đóng phiên 1 → giải phóng slot → phiên mới kết nối thành công.
        await first.DisconnectAsync();
        await first.DisposeAsync();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(host.HasActiveSession);

        await using var third = new ControllerClient(factory);
        await third.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string newToken = await third.AuthenticateAsync(ValidPassword);
        Assert.False(string.IsNullOrEmpty(newToken));
        Assert.Equal(ControllerConnectionStatus.Connected, third.Status);
    }

    [Fact]
    public async Task Host_ReturnsBusyWhileFirstSessionIsPendingPermission_AndReleasesSlotIfRejected()
    {
        var waitingForApproval = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ControlSessionHandler(ValidPassword, (_, ct) =>
        {
            waitingForApproval.TrySetResult();
            return decision.Task.WaitAsync(ct);
        });
        await using var host = new HostServer(new TcpTransportFactory(), handler, IPAddress.Loopback, port: 0);
        await host.StartAsync();

        var factory = new TcpTransportFactory();
        await using var first = new ControllerClient(factory);
        await first.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        Task<string> firstAuth = first.AuthenticateAsync(ValidPassword);
        await waitingForApproval.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Khi phiên 1 đang chờ Cho phép (AUTH_PENDING), phiên 2 cũng phải nhận BUSY.
        await using (var second = new ControllerClient(factory))
        {
            await second.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => second.AuthenticateAsync(ValidPassword));
            Assert.Equal("Host đang có phiên khác hoạt động", ex.Message);
        }

        // Từ chối phiên 1 → slot phải được giải phóng.
        decision.TrySetResult(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => firstAuth);
        Assert.False(host.HasActiveSession);
    }

    // ---------- 4. Mất PING quá 15 giây → tự dọn tài nguyên về Chờ ----------

    [Fact]
    public async Task Host_DisconnectsAndCleansAllChannels_WhenPingTimesOutAfter15Seconds()
    {
        var time = new ManualTimeProvider();
        var factory = new TcpTransportFactory();
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(
            factory,
            handler,
            IPAddress.Loopback,
            port: 0,
            pingTimeout: HostServer.DefaultPingTimeout,
            timeProvider: time);
        await using var video = new VideoStreamServer(
            factory,
            () => [0x01, 0x02],
            IPAddress.Loopback,
            port: 0);
        await using var files = new FileChannelServer(
            factory,
            (_, _, _) => Task.FromResult(false),
            address: IPAddress.Loopback,
            port: 0);

        var sessionEnded = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool videoCleared = false;
        bool fileCleared = false;
        host.SessionAuthenticated += (_, token) =>
        {
            video.SetSessionToken(token);
            files.SetSessionToken(token);
        };
        host.SessionEnded += ep =>
        {
            video.SetSessionToken(null);
            files.SetSessionToken(null);
            videoCleared = true;
            fileCleared = true;
            sessionEnded.TrySetResult(ep);
        };

        await host.StartAsync();
        await video.StartAsync();
        await files.StartAsync();

        // Dùng raw socket để chủ động kiểm soát thời điểm gửi PING (không tự động gửi mỗi 3s).
        using (Stream control = await factory.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port, noDelay: true))
        using (var io = new MessageIO(control, leaveOpen: false))
        {
            await io.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, ValidPassword));
            Assert.Equal(MessageType.AuthPending, (await io.ReadAsync(isAuthenticated: false))?.Type);
            Assert.Equal(MessageType.AuthOk, (await io.ReadAsync(isAuthenticated: false))?.Type);

            // Chờ watchdog đăng ký xong timer rồi đẩy thời gian 10s → vẫn sống.
            await WaitUntilAsync(() => time.ActiveTimerCount == 1, TimeSpan.FromSeconds(2));
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.False(sessionEnded.Task.IsCompleted);

            // Gửi PING ở t=10s → reset đồng hồ chờ 15s (hết hạn mới ở t=25s).
            await io.WriteAsync(ProtocolMessage.FromText(MessageType.Ping, "123456"));
            ProtocolMessage? pong = await io.ReadAsync(isAuthenticated: true).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.NotNull(pong);
            Assert.Equal(MessageType.Pong, pong.Type);
            Assert.Equal("123456", pong.GetText());

            // Ở t=24s (14s sau PING cuối): vẫn chưa ngắt.
            time.Advance(TimeSpan.FromSeconds(14));
            Assert.False(sessionEnded.Task.IsCompleted);

            // Đủ 15s không PING (t=25s): Host tự ngắt phiên, kích hoạt SessionEnded và dọn kênh phụ.
            time.Advance(TimeSpan.FromSeconds(1));
            await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(videoCleared);
            Assert.True(fileCleared);
            Assert.False(host.HasActiveSession);
            Assert.False(video.IsStreaming);
        }

        // Sau khi dọn, Host sẵn sàng đón phiên mới.
        await using var nextClient = new ControllerClient(factory);
        await nextClient.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        string nextToken = await nextClient.AuthenticateAsync(ValidPassword);
        Assert.False(string.IsNullOrEmpty(nextToken));
    }

    // ---------- 5. Ngắt kết nối chủ động gửi DISCONNECT ----------

    [Fact]
    public async Task HostProactiveDisconnect_SendsDisconnectMessageWithReason_AndKeepsListenerReady()
    {
        var factory = new TcpTransportFactory();
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(factory, handler, IPAddress.Loopback, port: 0);
        var ended = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SessionEnded += ep => ended.TrySetResult(ep);
        await host.StartAsync();

        var controllerDisconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var controller = new ControllerClient(factory))
        {
            controller.ConnectionError += msg => controllerDisconnected.TrySetResult(msg);
            await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
            await controller.AuthenticateAsync(ValidPassword);

            bool disconnected = await host.DisconnectActiveSessionAsync();
            Assert.True(disconnected);

            string reason = await controllerDisconnected.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("Host đã ngắt kết nối", reason);
            Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);
        }

        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(host.HasActiveSession);

        // Kiểm chứng gói DISCONNECT|<lý do tùy chỉnh> qua raw socket.
        using (Stream raw = await factory.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port, noDelay: true))
        using (var io = new MessageIO(raw, leaveOpen: false))
        {
            await io.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, ValidPassword));
            Assert.Equal(MessageType.AuthPending, (await io.ReadAsync(isAuthenticated: false))?.Type);
            Assert.Equal(MessageType.AuthOk, (await io.ReadAsync(isAuthenticated: false))?.Type);

            await WaitUntilAsync(() => host.HasActiveSession, TimeSpan.FromSeconds(2));
            Task<bool> hostDisconnectTask = host.DisconnectActiveSessionAsync("Bảo trì hệ thống");

            ProtocolMessage? disconnectMsg = await io.ReadAsync(isAuthenticated: true).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.NotNull(disconnectMsg);
            Assert.Equal(MessageType.Disconnect, disconnectMsg.Type);
            Assert.Equal("Bảo trì hệ thống", disconnectMsg.GetText());
            raw.Close();

            Assert.True(await hostDisconnectTask.WaitAsync(TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public async Task ControllerProactiveDisconnect_SendsDisconnectMessageWithReason_ToHost()
    {
        var factory = new TcpTransportFactory();
        var handler = new ControlSessionHandler(ValidPassword, (_, _) => Task.FromResult(true));
        await using var host = new HostServer(factory, handler, IPAddress.Loopback, port: 0);
        var disconnectLogged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.LogMessage += msg =>
        {
            if (msg.Contains("Controller đã ngắt kết nối", StringComparison.Ordinal))
            {
                disconnectLogged.TrySetResult(msg);
            }
        };
        host.SessionEnded += ep => ended.TrySetResult(ep);
        await host.StartAsync();

        await using var controller = new ControllerClient(factory);
        await controller.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        await controller.AuthenticateAsync(ValidPassword);

        await controller.DisconnectAsync();

        string log = await disconnectLogged.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Contains("Controller đã ngắt kết nối", log);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(host.HasActiveSession);
        Assert.Equal(ControllerConnectionStatus.Disconnected, controller.Status);

        // Sau khi Controller chủ động ngắt, Host nhận lại phiên mới bình thường.
        await using var next = new ControllerClient(factory);
        await next.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);
        Assert.False(string.IsNullOrEmpty(await next.AuthenticateAsync(ValidPassword)));
    }

    // ---------- Helpers ----------

    private static async Task<ProtocolMessage> SendSingleAuthAsync(
        ITransportFactory factory,
        int port,
        string password)
    {
        using Stream stream = await factory.ConnectAsync("127.0.0.1", port, noDelay: true);
        using var messageIO = new MessageIO(stream, leaveOpen: false);
        await messageIO.WriteAsync(ProtocolMessage.FromText(MessageType.Auth, password));
        ProtocolMessage? reply = await messageIO.ReadAsync(isAuthenticated: false).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(reply);
        return reply;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Hết thời gian chờ điều kiện kiểm thử.");
            }

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// TimeProvider giả lập có hỗ trợ ITimer để kiểm thử khóa IP 60s và timeout PING 15s mà không sleep thật.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<ManualTimer> _timers = new();
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public int ActiveTimerCount
        {
            get
            {
                lock (_sync)
                {
                    return _timers.Count(t => !t.Disposed);
                }
            }
        }

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            lock (_sync)
            {
                _timers.Add(timer);
            }

            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> toFire;
            lock (_sync)
            {
                _ticks += delta.Ticks;
                long now = _ticks;
                toFire = _timers.Where(t => t.IsDue(now)).ToList();
                foreach (ManualTimer timer in toFire)
                {
                    timer.MarkFired();
                }
            }

            foreach (ManualTimer timer in toFire)
            {
                timer.Invoke();
            }
        }

        private void RemoveTimer(ManualTimer timer)
        {
            lock (_sync)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            private long _dueTick = long.MaxValue;
            private bool _armed;

            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._sync)
                {
                    if (Disposed)
                    {
                        return false;
                    }

                    if (dueTime == Timeout.InfiniteTimeSpan)
                    {
                        _armed = false;
                        _dueTick = long.MaxValue;
                    }
                    else
                    {
                        _armed = true;
                        _dueTick = owner._ticks + dueTime.Ticks;
                    }

                    return true;
                }
            }

            public bool IsDue(long now) => !Disposed && _armed && now >= _dueTick;

            public void MarkFired()
            {
                _armed = false;
                _dueTick = long.MaxValue;
            }

            public void Invoke() => callback(state);

            public void Dispose()
            {
                lock (owner._sync)
                {
                    if (Disposed)
                    {
                        return;
                    }

                    Disposed = true;
                    _armed = false;
                    _dueTick = long.MaxValue;
                }

                owner.RemoveTimer(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
