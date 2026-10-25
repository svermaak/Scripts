namespace FileTransfer;

internal static class Sender
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3);
    // The person at the receiver needs time to accept and choose a folder.
    private static readonly TimeSpan OfferTimeout = TimeSpan.FromSeconds(6);

    public static async Task<string> SendAsync(string path, IProgress<string> status, IProgress<int> progress, CancellationToken ct)
    {
        var data = await File.ReadAllBytesAsync(path, ct);
        if (data.Length > Protocol.MaxFileBytes) throw new ProtocolException($"Files sent by sound are limited to {Protocol.MaxFileBytes / 1024} KB.");
        var name = Path.GetFileName(path);

        using var link = new AudioLink();

        status.Report("Calling the receiver (handshake)...");
        var hello = await link.ExchangeAsync(
            Frame.WithText(FrameType.Hello, Environment.MachineName, Protocol.Version),
            f => f.Type is FrameType.HelloAck or FrameType.Reject,
            attempts: 10, ReplyTimeout, ct);
        if (hello.Type == FrameType.Reject) throw new ProtocolException(hello.Text);
        var receiverName = hello.Text;

        status.Report($"Connected to {receiverName}. Waiting for them to accept {name}...");
        var answer = await link.ExchangeAsync(
            Protocol.Offer(name, data),
            f => f.Type is FrameType.Accept or FrameType.Reject,
            attempts: 20, OfferTimeout, ct);
        if (answer.Type == FrameType.Reject) throw new ProtocolException($"{receiverName} declined the file.");

        var chunks = data.Chunk(Frame.MaxPayload).ToArray();
        for (var i = 0; i < chunks.Length; i++)
        {
            var seq = (ushort)i;
            var left = Protocol.EstimateTransfer(data.Length - i * Frame.MaxPayload);
            status.Report($"Sending {name} to {receiverName}: {i * Frame.MaxPayload:N0} of {data.Length:N0} bytes (about {Math.Ceiling(left.TotalMinutes)} min left)...");
            await link.ExchangeAsync(new Frame(FrameType.Data, seq, chunks[i]), f => f.Type == FrameType.Ack && f.Seq == seq, attempts: 8, ReplyTimeout, ct);
            progress.Report((i + 1) * 100 / chunks.Length);
        }

        status.Report("Waiting for the receiver to verify the file...");
        var result = await link.ExchangeAsync(
            Frame.Control(FrameType.End, (ushort)chunks.Length),
            f => f.Type is FrameType.Done or FrameType.Failed,
            attempts: 8, ReplyTimeout, ct);
        if (result.Type == FrameType.Failed) throw new ProtocolException(result.Text);
        return $"Sent {name} to {receiverName}; checksum verified.";
    }
}
