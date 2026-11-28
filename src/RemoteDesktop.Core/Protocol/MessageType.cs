namespace RemoteDesktop.Core.Protocol;

public enum MessageType : int
{
    // Nhóm 1: Xác thực (1-8)
    Auth = 1,
    AuthPending = 2,
    AuthOk = 3,
    AuthFail = 4,
    AuthLocked = 5,
    Rejected = 6,
    Busy = 7,
    ChannelAuth = 8,

    // Nhóm 2: Quản lý phiên (9-13)
    ScreenInfo = 9,
    Ping = 10,
    Pong = 11,
    Disconnect = 12,
    Error = 13,

    // Nhóm 3: Hình ảnh màn hình (20-22)
    Frame = 20,
    FramePart = 21,
    SetQuality = 22,

    // Nhóm 4: Điều khiển chuột & bàn phím (30-36)
    MouseMove = 30,
    MousePress = 31,
    MouseRelease = 32,
    MouseWheel = 33,
    KeyPress = 34,
    KeyRelease = 35,
    TypeText = 36,

    // Nhóm 5: Chức năng hệ thống (40-47)
    ProcessList = 40,
    ProcessListResult = 41,
    Kill = 42,
    KillResult = 43,
    Screenshot = 44,
    ScreenshotResult = 45,
    Power = 46,
    PowerResult = 47,

    // Nhóm 6: Chat & Clipboard (50-51)
    Chat = 50,
    Clipboard = 51,

    // Nhóm 7: Truyền & Quản lý tệp tin (60-69)
    FileOffer = 60,
    FileAccept = 61,
    FileReject = 62,
    FileChunk = 63,
    FileDone = 64,
    FileVerified = 65,
    FileCancel = 66,
    ListDir = 67,
    ListDirResult = 68,
    FileGet = 69
}

public static class MessageTypeExtensions
{
    public static bool IsDefined(int code) => Enum.IsDefined((MessageType)code);

    public static MessageType FromCode(int code)
    {
        var type = (MessageType)code;
        if (!Enum.IsDefined(type))
        {
            throw new ProtocolException(
                ProtocolErrorCode.UnknownMessageType,
                $"Mã gói tin không hợp lệ: {code}.");
        }

        return type;
    }
}
