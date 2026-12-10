using System.Net;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.SystemOps;

public sealed class ProcessService
{
    private static readonly string[] TaskListArguments = ["/fo", "csv", "/nh"];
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
}
