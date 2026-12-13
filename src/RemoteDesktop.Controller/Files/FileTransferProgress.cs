namespace RemoteDesktop.Controller.Files;

public sealed record FileTransferProgress(long BytesSent, long TotalBytes);

public sealed record FileTransferResult(string FileName, long Length, string Sha256);
