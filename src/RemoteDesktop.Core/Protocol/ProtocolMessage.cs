using System.Text;

namespace RemoteDesktop.Core.Protocol;

public sealed record ProtocolMessage(MessageType Type, byte[] Payload)
{
    public string GetText() => Encoding.UTF8.GetString(Payload);

    public string[] SplitText() => GetText().Split('|');

    public string[] SplitText(int maxParts)
    {
        if (maxParts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxParts), "Số phần tách phải lớn hơn 0.");
        }

        return GetText().Split('|', maxParts);
    }

    public static ProtocolMessage FromText(MessageType type, string text) =>
        new(type, Encoding.UTF8.GetBytes(text));

    public static ProtocolMessage Empty(MessageType type) =>
        new(type, Array.Empty<byte>());
}
