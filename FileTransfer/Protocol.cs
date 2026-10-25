using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace FileTransfer;

internal enum MessageType : byte
{
    Hello = 1,
    HelloAck = 2,
    Offer = 3,
    Accept = 4,
    Reject = 5,
    Complete = 6,
    Failed = 7,
}

internal sealed record FileOffer(string SenderName, string FileName, long Size, byte[] Sha256);

internal sealed class ProtocolException(string message) : Exception(message);

// Wire format: every message starts with a MessageType byte, followed by fields written with BinaryWriter.
//   Sender -> Hello(magic, version, machine name)    Receiver -> HelloAck(machine name) | Reject(reason)
//   Sender -> Offer(file name, size, SHA-256)        Receiver -> Accept | Reject(reason)
//   Sender -> raw file bytes                         Receiver -> Complete | Failed(reason)
internal static class Protocol
{
    public const int Port = 50505;
    public const string Magic = "FILETRANSFER";
    public const int Version = 1;
    public const int HashLength = 32;
    public const int HandshakeTimeoutMs = 30_000;
    private const int ChunkSize = 81_920;

    public static void Expect(BinaryReader reader, MessageType expected)
    {
        var actual = (MessageType)reader.ReadByte();
        if (actual == expected) return;
        if (actual is MessageType.Reject or MessageType.Failed) throw new ProtocolException(reader.ReadString());
        throw new ProtocolException($"Expected {expected} but received {actual}.");
    }

    public static void Write(BinaryWriter writer, MessageType type, params string[] fields)
    {
        writer.Write((byte)type);
        foreach (var field in fields) writer.Write(field);
        writer.Flush();
    }

    public static async Task CopyAsync(Stream source, Stream destination, long length, IProgress<int> progress, IncrementalHash? hash, CancellationToken ct)
    {
        var buffer = new byte[ChunkSize];
        long done = 0;
        var lastPercent = -1;
        while (done < length)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - done)), ct);
            if (read == 0) throw new EndOfStreamException("The connection closed before the whole file was transferred.");
            hash?.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
            done += read;

            // Only report whole-percent changes so large files don't flood the UI thread.
            var percent = (int)(done * 100 / length);
            if (percent == lastPercent) continue;
            lastPercent = percent;
            progress.Report(percent);
        }
        await destination.FlushAsync(ct);
    }

    public static IEnumerable<string> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString());
}
