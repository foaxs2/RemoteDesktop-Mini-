using RemoteDesktop.Host.SystemOps;

namespace RemoteDesktop.Tests;

public class CommandExecutorTests
{
    [Fact]
    public async Task RunAsync_TasklistReturnsCsvAndZeroExitCode()
    {
        CommandExecutionResult result = await CommandExecutor.RunAsync(
            "tasklist",
            new[] { "/fo", "csv", "/nh" },
            timeoutSec: 10);

        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardOutput));
        Assert.Contains('"', result.StandardOutput);
        Assert.Contains(',', result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_InvalidTasklistArgumentReturnsNonZeroExitCode()
    {
        CommandExecutionResult result = await CommandExecutor.RunAsync(
            "tasklist",
            new[] { "/definitely-invalid-arg" },
            timeoutSec: 10);

        Assert.NotEqual(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardOutput + result.StandardError));
    }

    [Fact]
    public async Task RunAsync_RejectsCommandOutsideWhitelistWithoutStartingIt()
    {
        string markerPath = Path.Combine(
            Path.GetTempPath(),
            $"CommandExecutorTests_{Guid.NewGuid():N}.txt");

        try
        {
            UnauthorizedAccessException exception = await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => CommandExecutor.RunAsync(
                    "cmd",
                    new[] { "/c", $"echo executed > \"{markerPath}\"" },
                    timeoutSec: 10));

            Assert.Equal("Lệnh không được phép", exception.Message);
            Assert.False(File.Exists(markerPath));
        }
        finally
        {
            if (File.Exists(markerPath))
            {
                File.Delete(markerPath);
            }
        }
    }
}
