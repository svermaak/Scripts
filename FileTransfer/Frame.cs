using System.Buffers.Binary;
using System.Text;

namespace FileTransfer;

internal enum FrameType : byte
{
    Hello = 1,
    HelloAck,
    Offer,
    Accept,
    Reject,
    Data,
    Ack,
    End,
    Done,
    Failed,
}

// On the air: [length][type][seq hi][seq lo][payload...][crc16 hi][crc16 lo], where length counts type + seq + payload.
internal sealed record Frame(FrameType Type, ushort Seq, byte[] Payload)
{
    // Small frames: one misheard symbol costs a resend, so shorter frames get through more often.
    public const int MaxPayload = 32;
    public const int MinBody = 3;
    public const int MaxBody = MinBody + MaxPayload;
    public const int Overhead = 1 + MinBody + 2;

    public static Frame Control(FrameType type, ushort seq = 0) => new(type, seq, []);

    public static Frame WithText(FrameType type, string text, ushort seq = 0) => new(type, seq, Utf8Prefix(text, MaxPayload));

    public string Text => Encoding.UTF8.GetString(Payload);

    public byte[] Encode()
    {
        var bytes = new byte[Overhead + Payload.Length];
        bytes[0] = (byte)(MinBody + Payload.Length);
        bytes[1] = (byte)Type;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), Seq);
        Payload.CopyTo(bytes, 4);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(bytes.Length - 2), Checksums.Crc16(bytes.AsSpan(0, bytes.Length - 2)));
        return bytes;
    }

    public static Frame? TryDecode(byte[] bytes)
    {
        if (bytes.Length < Overhead || bytes[0] != bytes.Length - 3) return null;
        var crc = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(bytes.Length - 2));
        if (crc != Checksums.Crc16(bytes.AsSpan(0, bytes.Length - 2))) return null;
        var type = (FrameType)bytes[1];
        return Enum.IsDefined(type) ? new Frame(type, BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(2)), bytes[4..^2]) : null;
    }

    public static byte[] Utf8Prefix(string text, int maxBytes)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes) return bytes;
        // Back off to a character boundary so a long name isn't cut mid-character.
        var length = maxBytes;
        while (length > 0 && (bytes[length] & 0xC0) == 0x80) length--;
        return bytes[..length];
    }
}
