namespace RemoteDesktop.Controller.SystemOps;

public sealed record RemoteProcess(string Name, int ProcessId, decimal? MemoryMegabytes);
