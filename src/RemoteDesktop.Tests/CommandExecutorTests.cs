using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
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

        string firstRow = result.StandardOutput
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .First();
        string[] fields = ParseCsvRow(firstRow);

        Assert.Equal(5, fields.Length);
        Assert.False(string.IsNullOrWhiteSpace(fields[0]));
        Assert.True(int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out _));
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

    [Fact]
    public async Task RunProcessAsync_KillsProcessTreeWhenTimeoutExpires()
    {
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(
            () => CommandExecutor.RunProcessAsync(
                CreateLongRunningProcessStartInfo(),
                timeoutSec: 1,
                CancellationToken.None));

        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RunProcessAsync_KillsProcessTreeWhenCallerCancels()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CommandExecutor.RunProcessAsync(
                CreateLongRunningProcessStartInfo(),
                timeoutSec: 10,
                cancellation.Token));

        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    private static string[] ParseCsvRow(string row)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < row.Length; i++)
        {
            char character = row[i];
            if (character == '"')
            {
                if (inQuotes && i + 1 < row.Length && row[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (character == ',' && !inQuotes)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(character);
            }
        }

        if (inQuotes)
        {
            throw new FormatException("Dòng CSV không đóng dấu ngoặc kép.");
        }

        fields.Add(field.ToString());
        return fields.ToArray();
    }

    private static ProcessStartInfo CreateLongRunningProcessStartInfo()
    {
        string systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(systemDirectory, "ping.exe"),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("30");
        startInfo.ArgumentList.Add(IPAddress.Loopback.ToString());
        return startInfo;
    }
}
