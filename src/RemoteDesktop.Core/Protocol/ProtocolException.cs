namespace RemoteDesktop.Core.Protocol;

public enum ProtocolErrorCode
{
    Unknown = 0,
    UnknownMessageType = 1,
    NegativePayloadLength = 2,
    PayloadTooLarge = 3,
    UnexpectedEndOfStream = 4,
    InvalidPayloadFormat = 5
}

public sealed class ProtocolException : Exception
{
    public ProtocolErrorCode ErrorCode { get; }

    public ProtocolException(string message, Exception? innerException = null)
        : this(ProtocolErrorCode.Unknown, message, innerException)
    {
    }

    public ProtocolException(ProtocolErrorCode errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }
}
