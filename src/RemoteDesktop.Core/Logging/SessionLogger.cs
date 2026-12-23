namespace RemoteDesktop.Core.Logging;

/// <summary>
/// US16: ghi nhật ký phiên làm việc ra tệp <c>logs/session-yyyy-MM-dd.log</c>.
/// </summary>
public sealed class SessionLogger
{
    private readonly string _logDirectory;
    private readonly object _sync = new();

    public SessionLogger(string? logDirectory = null)
    {
        _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "logs")
            : logDirectory;
    }

    public string CurrentLogFilePath =>
        Path.Combine(_logDirectory, $"session-{DateTime.Now:yyyy-MM-dd}.log");

    public void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
        lock (_sync)
        {
            Directory.CreateDirectory(_logDirectory);
            File.AppendAllText(CurrentLogFilePath, line);
        }
    }
}
