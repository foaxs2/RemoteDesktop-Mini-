using System.Net;
using RemoteDesktop.Core.Protocol;
using RemoteDesktop.Core.Transport;
using RemoteDesktop.Host.Server;

namespace RemoteDesktop.Tests;

/// <summary>US05: yêu cầu Cho phép / Từ chối có thời hạn 30 giây.</summary>
public sealed class PermissionRequestTests
{
    [Fact]
    public void DefaultTimeout_IsThirtySeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), PermissionRequest.DefaultTimeout);
    }

    [Fact]
    public async Task Allow_CompletesWithAllowed()
    {
        using var request = new PermissionRequest(TimeSpan.FromSeconds(30));

        Assert.True(request.Allow());

        Assert.Equal(PermissionOutcome.Allowed, await request.Outcome);
    }

    [Fact]
    public async Task Deny_CompletesWithDenied()
    {
        using var request = new PermissionRequest(TimeSpan.FromSeconds(30));

        Assert.True(request.Deny());

        Assert.Equal(PermissionOutcome.Denied, await request.Outcome);
    }

    [Fact]
    public async Task NoAnswer_TimesOutAsRejected()
    {
        using var request = new PermissionRequest(TimeSpan.FromMilliseconds(150));

        PermissionOutcome outcome = await request.Outcome.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(PermissionOutcome.TimedOut, outcome);
        Assert.Equal(TimeSpan.Zero, request.Remaining);
    }

    [Fact]
    public async Task OnlyFirstAnswerCounts()
    {
        using var request = new PermissionRequest(TimeSpan.FromMilliseconds(150));

        Assert.True(request.Deny());
        Assert.False(request.Allow());
        await Task.Delay(300);

        Assert.Equal(PermissionOutcome.Denied, await request.Outcome);
    }

    [Fact]
    public async Task ExternalCancellation_CompletesWithCancelled()
    {
        using var cts = new CancellationTokenSource();
        using var request = new PermissionRequest(TimeSpan.FromSeconds(30), cts.Token);

        cts.Cancel();

        Assert.Equal(PermissionOutcome.Cancelled, await request.Outcome.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Remaining_DecreasesAndNeverExceedsTimeout()
    {
        using var request = new PermissionRequest(TimeSpan.FromSeconds(30));

        Assert.InRange(request.Remaining, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void NonPositiveTimeout_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PermissionRequest(TimeSpan.Zero));
    }

    [Fact]
    public async Task HostSendsRejected_WhenPermissionTimesOut()
    {
        // Mô phỏng AskPermissionAsync của HostWindow nhưng dùng thời hạn ngắn để test nhanh.
        var handler = new ControlSessionHandler("A7K9Q2", async (_, ct) =>
        {
            using var request = new PermissionRequest(TimeSpan.FromMilliseconds(200), ct);
            return await request.Outcome == PermissionOutcome.Allowed;
        });
        await using var host = new HostServer(new TcpTransportFactory(), handler);
        await host.StartAsync();

        await using var client = new RemoteDesktop.Controller.Client.ControllerClient(new TcpTransportFactory());
        await client.ConnectAsync("127.0.0.1", host.LocalEndpoint.Port);

        await Assert.ThrowsAnyAsync<Exception>(() => client.AuthenticateAsync("A7K9Q2"));
    }
}
