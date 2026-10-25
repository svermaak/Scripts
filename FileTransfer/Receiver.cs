using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace FileTransfer;

internal static class Receiver
{
    public static async Task<string> ReceiveAsync(Func<FileOffer, string?> chooseSavePath, IProgress<string> status, IProgress<int> progress, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Any, Protocol.Port);
        listener.Start();
        TcpClient client;
        try
        {
            var addresses = string.Join(", ", Protocol.LocalAddresses());
            status.Report($"Waiting for a sender...\nThis computer: {Environment.MachineName} ({addresses}), port {Protocol.Port}");
            client = await listener.AcceptTcpClientAsync(ct);
        }
        finally
        {
            // One transfer per click: stop listening as soon as a sender connects.
            listener.Stop();
        }

        using (client) return await HandleAsync(client, chooseSavePath, status, progress, ct);
    }

    private static async Task<string> HandleAsync(TcpClient client, Func<FileOffer, string?> chooseSavePath, IProgress<string> status, IProgress<int> progress, CancellationToken ct)
    {
        using var abort = ct.Register(client.Close);
        client.ReceiveTimeout = Protocol.HandshakeTimeoutMs;

        var stream = client.GetStream();
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        status.Report("Handshaking...");
        Protocol.Expect(reader, MessageType.Hello);
        var magic = reader.ReadString();
        var version = reader.ReadInt32();
        if (magic != Protocol.Magic || version != Protocol.Version)
        {
            Protocol.Write(writer, MessageType.Reject, $"Incompatible app version (receiver speaks version {Protocol.Version}).");
            throw new ProtocolException("The sender is not a compatible version of this app.");
        }
        var senderName = reader.ReadString();
        Protocol.Write(writer, MessageType.HelloAck, Environment.MachineName);

        Protocol.Expect(reader, MessageType.Offer);
        var offer = ReadOffer(reader, senderName);

        var savePath = chooseSavePath(offer);
        if (savePath is null)
        {
            Protocol.Write(writer, MessageType.Reject, $"{Environment.MachineName} declined the file.");
            return $"Declined {offer.FileName} from {senderName}.";
        }
        Protocol.Write(writer, MessageType.Accept);

        status.Report($"Receiving {offer.FileName} from {senderName}...");
        var partPath = savePath + ".part";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = File.Create(partPath)) await Protocol.CopyAsync(stream, output, offer.Size, progress, hash, ct);

            if (!hash.GetHashAndReset().AsSpan().SequenceEqual(offer.Sha256))
            {
                Protocol.Write(writer, MessageType.Failed, "Checksum mismatch: the file was corrupted in transit.");
                throw new ProtocolException("Checksum mismatch: the received file was discarded.");
            }
            File.Move(partPath, savePath, overwrite: true);
        }
        finally
        {
            // Never leave a half-written file behind if anything above failed.
            if (File.Exists(partPath)) File.Delete(partPath);
        }

        Protocol.Write(writer, MessageType.Complete);
        return $"Saved {offer.FileName} from {senderName} to {savePath}; checksum verified.";
    }

    private static FileOffer ReadOffer(BinaryReader reader, string senderName)
    {
        // Strip any directory parts so a sender can't suggest a path outside the chosen folder.
        var name = Path.GetFileName(reader.ReadString());
        var size = reader.ReadInt64();
        var sha256 = reader.ReadBytes(Protocol.HashLength);
        if (size < 0 || sha256.Length != Protocol.HashLength) throw new ProtocolException("The sender's file offer was malformed.");
        return new FileOffer(senderName, string.IsNullOrWhiteSpace(name) ? "received-file" : name, size, sha256);
    }
}
