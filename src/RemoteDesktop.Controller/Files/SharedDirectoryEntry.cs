namespace RemoteDesktop.Controller.Files;

public sealed record SharedDirectoryEntry(
    string Name,
    long Length,
    DateTime LastModifiedUtc,
    bool IsDirectory);
