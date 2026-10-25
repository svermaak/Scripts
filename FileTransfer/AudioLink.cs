using System.Buffers.Binary;
using System.Threading.Channels;
using NAudio.Wave;

namespace FileTransfer;

// Half-duplex link over speaker and microphone: we stop listening while we talk so we don't decode ourselves.
internal sealed class AudioLink : IDisposable
{
    private static readonly WaveFormat Format = new(Modem.SampleRate, 16, 1);
    private static readonly TimeSpan EchoTail = TimeSpan.FromMilliseconds(150);

    private readonly WaveInEvent input = new() { WaveFormat = Format, BufferMilliseconds = 50 };
    private readonly Channel<Frame> frames = Channel.CreateUnbounded<Frame>();
    private readonly Demodulator demodulator;
    private readonly object gate = new();
    private volatile bool transmitting;

    public AudioLink()
    {
        demodulator = new Demodulator(OnFrameBytes);
        input.DataAvailable += OnAudio;
        input.StartRecording();
    }

    public async Task SendAsync(Frame frame, CancellationToken ct)
    {
        var samples = Modem.Modulate(frame.Encode());
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)(samples[i] * short.MaxValue));

        transmitting = true;
        try
        {
            using var source = new RawSourceWaveStream(new MemoryStream(pcm), Format);
            using var output = new WaveOutEvent();
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, e) =>
            {
                if (e.Exception is null) finished.TrySetResult();
                else finished.TrySetException(e.Exception);
            };
            output.Init(source);
            output.Play();
            using (ct.Register(output.Stop)) await finished.Task;
            ct.ThrowIfCancellationRequested();
            // Let the room's echo of our own signal fade before listening again.
            await Task.Delay(EchoTail, ct);
        }
        finally
        {
            lock (gate) demodulator.Reset();
            transmitting = false;
        }
    }

    public Task<Frame> ReceiveAsync(CancellationToken ct) => frames.Reader.ReadAsync(ct).AsTask();

    public async Task<Frame?> ReceiveAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        try
        {
            return await frames.Reader.ReadAsync(timer.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // Sends a frame and waits for the matching reply, resending if the reply doesn't come (a frame was misheard).
    public async Task<Frame> ExchangeAsync(Frame request, Func<Frame, bool> isReply, int attempts, TimeSpan timeout, CancellationToken ct)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            await SendAsync(request, ct);
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                var reply = await ReceiveAsync(deadline - DateTime.UtcNow, ct);
                if (reply is not null && isReply(reply)) return reply;
            }
        }
        throw new ProtocolException($"No answer to {request.Type} after {attempts} attempts. Check the volume and move the computers closer.");
    }

    // Drops frames heard while we were busy (for example, repeats of a question we have now answered).
    public void DiscardPending()
    {
        while (frames.Reader.TryRead(out _)) { }
    }

    public void Dispose()
    {
        input.DataAvailable -= OnAudio;
        input.StopRecording();
        input.Dispose();
        frames.Writer.TryComplete();
    }

    private void OnAudio(object? sender, WaveInEventArgs e)
    {
        if (transmitting) return;
        var samples = new float[e.BytesRecorded / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(e.Buffer.AsSpan(i * 2)) / 32768f;
        lock (gate) demodulator.Append(samples);
    }

    private void OnFrameBytes(byte[] bytes)
    {
        if (Frame.TryDecode(bytes) is { } frame) frames.Writer.TryWrite(frame);
    }
}
