using System.Diagnostics;

namespace RemoteDesktop.Host.SystemOps;

public static class CommandExecutor
{
    private const string DeniedCommandMessage = "Lệnh không được phép";

    private static readonly IReadOnlyDictionary<string, string> AllowedCommands =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["tasklist"] = "tasklist.exe",
            ["taskkill"] = "taskkill.exe",
            ["shutdown"] = "shutdown.exe"
        };

    public static async Task<CommandExecutionResult> RunAsync(
        string exe,
        IReadOnlyList<string> args,
        int timeoutSec,
        CancellationToken cancellationToken = default)
    {
        if (exe is null || !AllowedCommands.TryGetValue(exe, out string? executableName))
        {
            throw new UnauthorizedAccessException(DeniedCommandMessage);
        }

        ArgumentNullException.ThrowIfNull(args);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeoutSec, 1);
        cancellationToken.ThrowIfCancellationRequested();

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("CommandExecutor chỉ hỗ trợ Windows.");
        }

        string systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(systemDirectory, executableName),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string argument in args)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return await RunProcessAsync(startInfo, timeoutSec, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<CommandExecutionResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        int timeoutSec,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeoutSec, 1);
        cancellationToken.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Không thể khởi chạy lệnh {startInfo.FileName}.");
        }

        Task<string> standardOutputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync();

        using var timeoutSource = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeoutSource.Token);

        try
        {
            await process.WaitForExitAsync(linkedSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                }
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(standardOutputTask, standardErrorTask).ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            throw new TimeoutException(
                $"Lệnh {startInfo.FileName} vượt quá thời gian chờ {timeoutSec} giây.");
        }

        await Task.WhenAll(standardOutputTask, standardErrorTask).ConfigureAwait(false);
        return new CommandExecutionResult(
            process.ExitCode,
            await standardOutputTask.ConfigureAwait(false),
            await standardErrorTask.ConfigureAwait(false));
    }
}
