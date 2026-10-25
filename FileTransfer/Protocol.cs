using System.Buffers.Binary;

namespace FileTransfer;

internal sealed record FileOffer(string SenderName, string FileName, int Size, uint Crc32);

internal sealed class ProtocolException(string message) : Exception(message);

// Conversation (each line is a frame; every frame is resent until its answer is heard):
//   Sender: Hello(version, machine name)       Receiver: HelloAck(version, machine name) | Reject(reason)
//   Sender: Offer(size, CRC-32, file name)     Receiver: Accept | Reject
//   Sender: Data(seq, 32 bytes) ...            Receiver: Ack(seq) ...
//   Sender: End                                Receiver: Done | Failed(reason)
internal static class Protocol
{
    public const ushort Version = 1;
    // Sound is slow (roughly 8 bytes a second), so keep files small.
    public const int MaxFileBytes = 64 * 1024;
    private const int OfferHeaderBytes = 8;
    private const double TurnaroundSeconds = 0.6;

    public static Frame Offer(string fileName, byte[] data)
    {
        var name = Frame.Utf8Prefix(fileName, Frame.MaxPayload - OfferHeaderBytes);
        var payload = new byte[OfferHeaderBytes + name.Length];
        BinaryPrimitives.WriteInt32BigEndian(payload, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(4), Checksums.Crc32(data));
        name.CopyTo(payload, OfferHeaderBytes);
        return new Frame(FrameType.Offer, 0, payload);
    }

    public static FileOffer ReadOffer(Frame frame, string senderName)
    {
        if (frame.Payload.Length < OfferHeaderBytes) throw new ProtocolException("The sender's file offer was malformed.");
        var size = BinaryPrimitives.ReadInt32BigEndian(frame.Payload);
        if (size is < 0 or > MaxFileBytes) throw new ProtocolException("The sender offered a file that is too large.");
        // Strip any directory parts so a sender can't suggest a path outside the chosen folder.
        var name = Path.GetFileName(System.Text.Encoding.UTF8.GetString(frame.Payload, OfferHeaderBytes, frame.Payload.Length - OfferHeaderBytes));
        var crc = BinaryPrimitives.ReadUInt32BigEndian(frame.Payload.AsSpan(4));
        return new FileOffer(senderName, string.IsNullOrWhiteSpace(name) ? "received-file" : name, size, crc);
    }

    public static TimeSpan EstimateTransfer(int fileBytes)
    {
        var chunks = Math.Max(1, (fileBytes + Frame.MaxPayload - 1) / Frame.MaxPayload);
        var perChunk = Modem.AirtimeSeconds(Frame.Overhead + Frame.MaxPayload) + Modem.AirtimeSeconds(Frame.Overhead) + 2 * TurnaroundSeconds;
        return TimeSpan.FromSeconds(chunks * perChunk);
    }
}
