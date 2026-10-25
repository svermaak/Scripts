using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace FileTransfer;

internal static class Sender
{
    public static async Task<string> SendAsync(string host, string path, IProgress<string> status, IProgress<int> progress, CancellationToken ct)
    {
        var file = new FileInfo(path);

        status.Report($"Calculating checksum of {file.Name}...");
        byte[] hash;
        await using (var input = file.OpenRead()) hash = await SHA256.HashDataAsync(input, ct);

        status.Report($"Connecting to {host}:{Protocol.Port}...");
        using var client = new TcpClient();
        await client.ConnectAsync(host, Protocol.Port, ct);
        // Closing the socket is what unblocks a pending read when the user cancels.
        using var abort = ct.Register(client.Close);
        client.ReceiveTimeout = Protocol.HandshakeTimeoutMs;

        var stream = client.GetStream();
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        status.Report("Handshaking...");
        writer.Write((byte)MessageType.Hello);
        writer.Write(Protocol.Magic);
        writer.Write(Protocol.Version);
        writer.Write(Environment.MachineName);
        writer.Flush();
        Protocol.Expect(reader, MessageType.HelloAck);
        var receiverName = reader.ReadString();

        status.Report($"Waiting for {receiverName} to accept {file.Name}...");
        writer.Write((byte)MessageType.Offer);
        writer.Write(file.Name);
        writer.Write(file.Length);
        writer.Write(hash);
        writer.Flush();
        // The person at the receiver may take a while to decide and pick a folder.
        client.ReceiveTimeout = 0;
        Protocol.Expect(reader, MessageType.Accept);

        status.Report($"Sending {file.Name} to {receiverName}...");
        await using (var input = file.OpenRead()) await Protocol.CopyAsync(input, stream, file.Length, progress, null, ct);

        client.ReceiveTimeout = Protocol.HandshakeTimeoutMs;
        Protocol.Expect(reader, MessageType.Complete);
        return $"Sent {file.Name} to {receiverName}; checksum verified.";
    }
}
