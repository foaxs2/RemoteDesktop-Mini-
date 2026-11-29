namespace RemoteDesktop.Core.Protocol;

public static class ProtocolLimits
{
    public const int HeaderSize = 8;

    public const int Limit1KB = 1024;
    public const int Limit4KB = 4 * 1024;
    public const int Limit8KB = 8 * 1024;
    public const int Limit16KB = 16 * 1024;
    public const int Limit64KB = 64 * 1024;
    public const int Limit1MB = 1024 * 1024;
    public const int Limit32MB = 32 * 1024 * 1024;

    public const int PreAuthMaxPayloadBytes = Limit1KB;
    public const int PostAuthMaxPayloadBytes = Limit32MB;

    public static int GetMaxPayloadBytes(MessageType type) => type switch
    {
        // Nhóm 1: Xác thực (1-8)
        MessageType.Auth => Limit1KB,
        MessageType.AuthPending => Limit1KB,
        MessageType.AuthOk => Limit1KB,
        MessageType.AuthFail => Limit1KB,
        MessageType.AuthLocked => Limit1KB,
        MessageType.Rejected => Limit1KB,
        MessageType.Busy => Limit1KB,
        MessageType.ChannelAuth => Limit1KB,

        // Nhóm 2: Quản lý phiên (9-13)
        MessageType.ScreenInfo => Limit1KB,
        MessageType.Ping => Limit1KB,
        MessageType.Pong => Limit1KB,
        MessageType.Disconnect => Limit1KB,
        MessageType.Error => Limit16KB,

        // Nhóm 3: Hình ảnh màn hình (20-22)
        MessageType.Frame => Limit32MB,
        MessageType.FramePart => Limit32MB,
        MessageType.SetQuality => Limit1KB,

        // Nhóm 4: Điều khiển chuột & bàn phím (30-36)
        MessageType.MouseMove => Limit1KB,
        MessageType.MousePress => Limit1KB,
        MessageType.MouseRelease => Limit1KB,
        MessageType.MouseWheel => Limit1KB,
        MessageType.KeyPress => Limit1KB,
        MessageType.KeyRelease => Limit1KB,
        MessageType.TypeText => Limit64KB,

        // Nhóm 5: Chức năng hệ thống (40-47)
        MessageType.ProcessList => Limit1KB,
        MessageType.ProcessListResult => Limit32MB,
        MessageType.Kill => Limit1KB,
        MessageType.KillResult => Limit16KB,
        MessageType.Screenshot => Limit1KB,
        MessageType.ScreenshotResult => Limit32MB,
        MessageType.Power => Limit1KB,
        MessageType.PowerResult => Limit16KB,

        // Nhóm 6: Chat & Clipboard (50-51)
        MessageType.Chat => Limit16KB,
        MessageType.Clipboard => Limit1MB,

        // Nhóm 7: Truyền & Quản lý tệp tin (60-69)
        MessageType.FileOffer => Limit4KB,
        MessageType.FileAccept => Limit1KB,
        MessageType.FileReject => Limit4KB,
        MessageType.FileChunk => Limit8KB,
        MessageType.FileDone => Limit1KB,
        MessageType.FileVerified => Limit4KB,
        MessageType.FileCancel => Limit1KB,
        MessageType.ListDir => Limit4KB,
        MessageType.ListDirResult => Limit32MB,
        MessageType.FileGet => Limit4KB,

        _ => throw new ProtocolException(
            ProtocolErrorCode.UnknownMessageType,
            $"Mã gói tin không hợp lệ: {(int)type}.")
    };

    public static int GetEffectiveMaxPayloadBytes(MessageType type, bool isAuthenticated)
    {
        int typeLimit = GetMaxPayloadBytes(type);
        int sessionLimit = isAuthenticated ? PostAuthMaxPayloadBytes : PreAuthMaxPayloadBytes;
        return Math.Min(typeLimit, sessionLimit);
    }
}
