namespace FileTransfer;

internal static class Receiver
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    // After saying Done, keep listening briefly in case the sender missed it and asks again.
    private static readonly TimeSpan LingerTimeout = TimeSpan.FromSeconds(6);

    public static async Task<string> ReceiveAsync(Func<FileOffer, string?> chooseSavePath, IProgress<string> status, IProgress<int> progress, CancellationToken ct)
    {
        using var link = new AudioLink();
        status.Report("Listening for a sender...\nPoint this microphone at the other computer's speaker.");

        var senderName = "the sender";
        FileOffer? offer = null;
        string? savePath = null;
        using var received = new MemoryStream();
        ushort nextSeq = 0;

        while (true)
        {
            var frame = offer is null
                ? await link.ReceiveAsync(ct)
                : await link.ReceiveAsync(IdleTimeout, ct) ?? throw new ProtocolException($"{senderName} went quiet; the transfer was abandoned.");

            switch (frame.Type)
            {
                case FrameType.Hello when offer is null:
                    if (frame.Seq != Protocol.Version)
                    {
                        await link.SendAsync(Frame.WithText(FrameType.Reject, $"Receiver speaks protocol version {Protocol.Version}."), ct);
                        throw new ProtocolException("The sender is running an incompatible version of this app.");
                    }
                    senderName = frame.Text;
                    await link.SendAsync(Frame.WithText(FrameType.HelloAck, Environment.MachineName, Protocol.Version), ct);
                    status.Report($"Handshake done with {senderName}. Waiting for the file offer...");
                    break;

                case FrameType.Offer when offer is null:
                    offer = Protocol.ReadOffer(frame, senderName);
                    savePath = chooseSavePath(offer);
                    // The sender kept repeating the offer while the dialog was open; those repeats are answered now.
                    link.DiscardPending();
                    if (savePath is null)
                    {
                        await link.SendAsync(Frame.Control(FrameType.Reject), ct);
                        return $"Declined {offer.FileName} from {senderName}.";
                    }
                    await link.SendAsync(Frame.Control(FrameType.Accept), ct);
                    status.Report($"Receiving {offer.FileName} from {senderName}...");
                    break;

                case FrameType.Offer:
                    // Our Accept was not heard; say it again.
                    await link.SendAsync(Frame.Control(FrameType.Accept), ct);
                    break;

                case FrameType.Data when offer is not null:
                    if (frame.Seq == nextSeq)
                    {
                        received.Write(frame.Payload);
                        nextSeq++;
                        progress.Report(offer.Size == 0 ? 100 : (int)(received.Length * 100 / offer.Size));
                        status.Report($"Receiving {offer.FileName} from {senderName}: {received.Length:N0} of {offer.Size:N0} bytes...");
                    }
                    // Acknowledge repeats too: the sender resends when it misses our Ack.
                    if (frame.Seq < nextSeq) await link.SendAsync(Frame.Control(FrameType.Ack, frame.Seq), ct);
                    break;

                case FrameType.End when offer is not null && savePath is not null:
                    var data = received.ToArray();
                    if (data.Length != offer.Size || Checksums.Crc32(data) != offer.Crc32)
                    {
                        await link.SendAsync(Frame.WithText(FrameType.Failed, "Checksum mismatch: file discarded."), ct);
                        throw new ProtocolException("Checksum mismatch: the received file was discarded.");
                    }
                    await File.WriteAllBytesAsync(savePath, data, ct);
                    await link.SendAsync(Frame.Control(FrameType.Done), ct);
                    while (await link.ReceiveAsync(LingerTimeout, ct) is { Type: FrameType.End }) await link.SendAsync(Frame.Control(FrameType.Done), ct);
                    return $"Saved {offer.FileName} from {senderName} to {savePath}; checksum verified.";
            }
        }
    }
}
