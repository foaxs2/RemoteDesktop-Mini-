using System.Net;
using System.Globalization;
using System.Text.RegularExpressions;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.SystemOps;

public sealed class ProcessService
{
    private static readonly string[] TaskListArguments = ["/fo", "csv", "/nh"];
    private static readonly Regex ProcessIdPattern = new("^[0-9]+$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>> _runCommand;

    public ProcessService(
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>>? runCommand = null)
    {
        _runCommand = runCommand ?? CommandExecutor.RunAsync;
    }

    public async Task<ProtocolMessage?> HandleAsync(
        IPEndPoint controller,
        ProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(message);

        if (message.Type == MessageType.Kill)
        {
            return await KillProcessAsync(message, cancellationToken).ConfigureAwait(false);
        }

        if (message.Type != MessageType.ProcessList)
        {
            return null;
        }

        try
        {
            CommandExecutionResult result = await _runCommand(
                "tasklist",
                TaskListArguments,
                15,
                cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                string error = string.IsNullOrWhiteSpace(result.StandardError)
                    ? $"tasklist thoát với mã {result.ExitCode}."
                    : result.StandardError.Trim();
                return ProtocolMessage.FromText(MessageType.Error, $"40|{error}");
            }

            return ProtocolMessage.FromText(MessageType.ProcessListResult, result.StandardOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            return ProtocolMessage.FromText(MessageType.Error, $"40|Không thể lấy danh sách tiến trình: {ex.Message}");
        }
    }

    private async Task<ProtocolMessage> KillProcessAsync(
        ProtocolMessage message,
        CancellationToken cancellationToken)
    {
        string processIdText = message.GetText();
        if (!ProcessIdPattern.IsMatch(processIdText) ||
            !int.TryParse(processIdText, NumberStyles.None, CultureInfo.InvariantCulture, out int processId) ||
            processId <= 0)
        {
            return KillResult("ERR|PID không hợp lệ.");
        }

        try
        {
            CommandExecutionResult result = await _runCommand(
                "taskkill",
                ["/PID", processId.ToString(CultureInfo.InvariantCulture), "/F"],
                15,
                cancellationToken).ConfigureAwait(false);

            if (result.ExitCode == 0)
            {
                return KillResult("OK");
            }

            string commandOutput = $"{result.StandardOutput}\n{result.StandardError}";
            if (result.ExitCode == 128 ||
                commandOutput.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                commandOutput.Contains("không tìm thấy", StringComparison.OrdinalIgnoreCase))
            {
                return KillResult("ERR|Không tìm thấy tiến trình.");
            }

            if (result.ExitCode == 5 ||
                commandOutput.Contains("access is denied", StringComparison.OrdinalIgnoreCase) ||
                commandOutput.Contains("access denied", StringComparison.OrdinalIgnoreCase))
            {
                return KillResult("ERR|Không đủ quyền kết thúc tiến trình.");
            }

            string details = string.IsNullOrWhiteSpace(commandOutput)
                ? $"taskkill thoát với mã {result.ExitCode}."
                : commandOutput.Trim();
            return KillResult($"ERR|Không thể kết thúc tiến trình: {details}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException)
        {
            return KillResult($"ERR|Không thể kết thúc tiến trình: {ex.Message}");
        }
    }

    private static ProtocolMessage KillResult(string payload) =>
        ProtocolMessage.FromText(MessageType.KillResult, payload);
}
