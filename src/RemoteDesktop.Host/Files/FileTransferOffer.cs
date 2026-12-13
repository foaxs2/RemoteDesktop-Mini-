namespace RemoteDesktop.Host.Files;

public sealed record FileTransferOffer(string FileName, long Length, string Sha256);
