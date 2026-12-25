using RemoteDesktop.Controller.Client;
using Xunit;

namespace RemoteDesktop.Tests;

public class AutoReconnectTests
{
    [Fact]
    public async Task TryReconnectAsync_SucceedsOnFirstAttempt()
    {
        var service = new AutoReconnectService(maxAttempts: 3, retryDelay: TimeSpan.Zero);
        var reported = new List<string>();
        int calls = 0;

        bool result = await service.TryReconnectAsync(
            (attempt, _) =>
            {
                calls++;
                return Task.FromResult(attempt == 1);
            },
            (attempt, max) => reported.Add(AutoReconnectService.FormatRetryMessage(attempt, max)));

        Assert.True(result);
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "Mất kết nối, đang thử lại (1/3)..." }, reported);
    }

    [Fact]
    public async Task TryReconnectAsync_RetriesUntilSuccess()
    {
        var service = new AutoReconnectService(maxAttempts: 3, retryDelay: TimeSpan.Zero);
        var reported = new List<string>();
        int calls = 0;

        bool result = await service.TryReconnectAsync(
            (attempt, _) =>
            {
                calls++;
                if (attempt == 1)
                {
                    throw new IOException("Tạm thời mất mạng");
                }

                return Task.FromResult(attempt == 2);
            },
            (attempt, max) => reported.Add(AutoReconnectService.FormatRetryMessage(attempt, max)));

        Assert.True(result);
        Assert.Equal(2, calls);
        Assert.Equal(
            new[]
            {
                "Mất kết nối, đang thử lại (1/3)...",
                "Mất kết nối, đang thử lại (2/3)..."
            },
            reported);
    }

    [Fact]
    public async Task TryReconnectAsync_ReturnsFalseAfterThreeFailedAttempts()
    {
        var service = new AutoReconnectService(maxAttempts: 3, retryDelay: TimeSpan.Zero);
        int calls = 0;

        bool result = await service.TryReconnectAsync(
            (_, _) =>
            {
                calls++;
                return Task.FromResult(false);
            });

        Assert.False(result);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("Quá 10 giây không nhận được phản hồi PONG từ Host.", true)]
    [InlineData("Mất kết nối với Host.", true)]
    [InlineData("Host đã ngắt kết nối", false)]
    [InlineData("Controller đã ngắt kết nối", false)]
    [InlineData("Host đã từ chối yêu cầu kết nối.", false)]
    [InlineData("Sai mật khẩu", false)]
    [InlineData("IP của bạn đang bị khóa 60 giây", false)]
    [InlineData("Host đang có phiên khác hoạt động", false)]
    public void ShouldAutoReconnect_FiltersExpectedDisconnectReasons(string reason, bool expected)
    {
        Assert.Equal(expected, AutoReconnectService.ShouldAutoReconnect(reason));
    }
}
