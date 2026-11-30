namespace RemoteDesktop.Host.SystemOps;

public sealed record CommandExecutionResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);
