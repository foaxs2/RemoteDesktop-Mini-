using System.Buffers.Binary;

namespace RemoteDesktop.Core.Protocol;

/// <summary>
/// Đọc/ghi khung gói tin nhị phân Big-Endian:
/// [Int32 PayloadLength][Int32 MessageTypeCode][Payload bytes].
/// </summary>
public sealed class MessageIO : IDisposable
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private bool _disposed;

    public MessageIO(Stream stream, bool leaveOpen = true)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _leaveOpen = leaveOpen;
    }

    public Task WriteAsync(ProtocolMessage message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return WriteAsync(_stream, message, _writeLock, cancellationToken);
    }

    public Task<ProtocolMessage?> ReadAsync(bool isAuthenticated = true, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ReadAsync(_stream, isAuthenticated, cancellationToken);
    }

    public static async Task WriteAsync(
        Stream stream,
        ProtocolMessage message,
        SemaphoreSlim? writeLock = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(message.Payload);

        MessageType validType = MessageTypeExtensions.FromCode((int)message.Type);
        int maxPayload = ProtocolLimits.GetMaxPayloadBytes(validType);
        if (message.Payload.Length > maxPayload)
        {
            throw new ProtocolException(
                ProtocolErrorCode.PayloadTooLarge,
                $"Payload của gói {validType} ({message.Payload.Length} bytes) vượt giới hạn tối đa {maxPayload} bytes.");
        }

        byte[] header = new byte[ProtocolLimits.HeaderSize];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0, 4), message.Payload.Length);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4, 4), (int)validType);

        if (writeLock is not null)
        {
            await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            if (message.Payload.Length > 0)
            {
                await stream.WriteAsync(message.Payload, cancellationToken).ConfigureAwait(false);
            }

            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            writeLock?.Release();
        }
    }

    public static async Task<ProtocolMessage?> ReadAsync(
        Stream stream,
        bool isAuthenticated = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[ProtocolLimits.HeaderSize];
        int firstRead = await stream.ReadAsync(header.AsMemory(0, ProtocolLimits.HeaderSize), cancellationToken)
            .ConfigureAwait(false);

        if (firstRead == 0)
        {
            return null;
        }

        if (firstRead < ProtocolLimits.HeaderSize)
        {
            try
            {
                await stream.ReadExactlyAsync(header.AsMemory(firstRead), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (EndOfStreamException ex)
            {
                throw new ProtocolException(
                    ProtocolErrorCode.UnexpectedEndOfStream,
                    "Luồng mạng bị đóng đột ngột khi đang đọc header gói tin.",
                    ex);
            }
        }

        int payloadLength = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(0, 4));
        int typeCode = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4, 4));

        if (payloadLength < 0)
        {
            throw new ProtocolException(
                ProtocolErrorCode.NegativePayloadLength,
                $"Độ dài payload không hợp lệ (âm): {payloadLength}.");
        }

        MessageType type = MessageTypeExtensions.FromCode(typeCode);

        int maxAllowed = ProtocolLimits.GetEffectiveMaxPayloadBytes(type, isAuthenticated);
        if (payloadLength > maxAllowed)
        {
            throw new ProtocolException(
                ProtocolErrorCode.PayloadTooLarge,
                $"Payload của gói {type} ({payloadLength} bytes) vượt giới hạn cho phép ({maxAllowed} bytes, authenticated={isAuthenticated}).");
        }

        if (payloadLength == 0)
        {
            return ProtocolMessage.Empty(type);
        }

        byte[] payload = new byte[payloadLength];
        try
        {
            await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException ex)
        {
            throw new ProtocolException(
                ProtocolErrorCode.UnexpectedEndOfStream,
                $"Luồng mạng bị đóng đột ngột khi đang đọc payload ({payloadLength} bytes) của gói {type}.",
                ex);
        }

        return new ProtocolMessage(type, payload);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _writeLock.Dispose();
        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }
}
