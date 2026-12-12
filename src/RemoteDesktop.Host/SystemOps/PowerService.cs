using System.ComponentModel;
using System.Globalization;
using System.Net;
using RemoteDesktop.Core.Protocol;

namespace RemoteDesktop.Host.SystemOps;

public sealed class PowerService
{
    private static readonly HashSet<int> AllowedDelays = [30, 60, 300];
    private readonly Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>> _runCommand;

    public PowerService(
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<CommandExecutionResult>>? runCommand = null)
    {
        _runCommand = runCommand ?? CommandExecutor.RunAsync;
    }

    public event Action<string>? LogMessage;

    public async Task<ProtocolMessage?> HandleAsync(
        IPEndPoint controller,
        ProtocolMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(message);

        if (message.Type != MessageType.Power)
        {
            return null;
        }

        if (!TryBuildArguments(message.GetText(), out string operation, out string[] arguments, out string error))
        {
            LogMessage?.Invoke($"Từ chối yêu cầu nguồn từ {controller.Address}: {error}");
            return PowerResult($"ERR|{error}");
        }

        try
        {
            CommandExecutionResult result = await _runCommand(
                "shutdown",
                arguments,
                15,
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                string details = string.IsNullOrWhiteSpace(result.StandardError)
                    ? $"shutdown thoát với mã {result.ExitCode}."
                    : result.StandardError.Trim();
                LogMessage?.Invoke($"Lệnh nguồn {operation} từ {controller.Address} thất bại: {details}");
                return PowerResult($"ERR|Không thể thực hiện lệnh nguồn: {details}");
            }

            string success = operation switch
            {
                "SHUTDOWN" => "đã lên lịch tắt máy",
                "RESTART" => "đã lên lịch khởi động lại",
                _ => "đã hủy lệnh tắt/khởi động lại đang chờ"
            };
            LogMessage?.Invoke($"Controller {controller.Address} {success}.");
            return PowerResult("OK");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            LogMessage?.Invoke($"Lệnh nguồn {operation} từ {controller.Address} gặp lỗi: {ex.Message}");
            return PowerResult($"ERR|Không thể thực hiện lệnh nguồn: {ex.Message}");
        }
    }

    private static bool TryBuildArguments(
        string payload,
        out string operation,
        out string[] arguments,
        out string error)
    {
        operation = string.Empty;
        arguments = [];
        error = "Tham số lệnh nguồn không hợp lệ.";

        string[] parts = payload.Split('|');
        if (parts.Length == 1 && parts[0] == "CANCEL")
        {
            operation = "CANCEL";
            arguments = ["/a"];
            return true;
        }

        if (parts.Length != 2 || parts[0] is not ("SHUTDOWN" or "RESTART"))
        {
            return false;
        }

        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int delaySeconds) ||
            !AllowedDelays.Contains(delaySeconds))
        {
            error = "Thời gian chờ chỉ được là 30, 60 hoặc 300 giây.";
            return false;
        }

        operation = parts[0];
        arguments = parts[0] == "SHUTDOWN"
            ? ["/s", "/t", delaySeconds.ToString(CultureInfo.InvariantCulture)]
            : ["/r", "/t", delaySeconds.ToString(CultureInfo.InvariantCulture)];
        return true;
    }

    private static ProtocolMessage PowerResult(string payload) =>
        ProtocolMessage.FromText(MessageType.PowerResult, payload);
}
