using System.Runtime.InteropServices;

namespace FileTransfer;

// Turns microphone samples back into frames. Positions are absolute sample counts since the last reset.
internal sealed class Demodulator(Action<byte[]> onFrame)
{
    private const int Hop = 240;
    private const int AlignStep = 24;
    private const double PurityThreshold = 0.4;
    // 80 ms of sync tone A before we believe it is a preamble and not a stray whistle.
    private const int MinPreambleHops = 16;
    private const int MaxMissedHops = 8;
    private const int Window = Modem.WindowSamples;

    private enum State { Search, WaitForStart, Align, Decode }

    private readonly List<float> buffer = [];
    private readonly List<int> nibbles = [];
    private long bufferStart;
    private State state;
    private long position = Window;
    private int preambleHops;
    private int missedHops;
    private long startEstimate;
    private long frameStart;
    private int expectedNibbles;

    private long BufferEnd => bufferStart + buffer.Count;

    public void Append(ReadOnlySpan<float> samples)
    {
        buffer.AddRange(samples);
        while (Step()) { }
    }

    public void Reset()
    {
        bufferStart = BufferEnd;
        buffer.Clear();
        Restart(bufferStart);
    }

    private bool Step() => state switch
    {
        State.Align => Align(),
        State.Decode => DecodeNibble(),
        _ => Scan(),
    };

    // Slides a window along in 5 ms hops looking for sync tone A, then for the switch to B.
    private bool Scan()
    {
        if (position > BufferEnd) return false;
        var window = Slice(position - Window, Window);

        if (state == State.Search)
        {
            preambleHops = Modem.Purity(window, Modem.SyncA) > PurityThreshold ? preambleHops + 1 : 0;
            if (preambleHops >= MinPreambleHops)
            {
                state = State.WaitForStart;
                missedHops = 0;
            }
        }
        else if (Modem.Purity(window, Modem.SyncB) > PurityThreshold)
        {
            startEstimate = position;
            state = State.Align;
        }
        else if (Modem.Purity(window, Modem.SyncA) > PurityThreshold)
        {
            missedHops = 0;
        }
        else if (++missedHops > MaxMissedHops)
        {
            Restart(position - Window);
        }

        position += Hop;
        Trim(position - 4 * Window);
        return true;
    }

    // Pins down the A-to-B edge to within half a millisecond: the point where the window before is
    // most purely A and the window after is most purely B.
    private bool Align()
    {
        var from = startEstimate - 2 * Window;
        if (startEstimate + Window > BufferEnd) return false;

        var best = from;
        var bestScore = double.MinValue;
        for (var t = from; t <= startEstimate; t += AlignStep)
        {
            var score = Modem.Purity(Slice(t - Window, Window), Modem.SyncA) + Modem.Purity(Slice(t, Window), Modem.SyncB);
            if (score <= bestScore) continue;
            best = t;
            bestScore = score;
        }

        frameStart = best;
        nibbles.Clear();
        expectedNibbles = 2;
        state = State.Decode;
        return true;
    }

    private bool DecodeNibble()
    {
        var start = frameStart + (long)Modem.SymbolSamples * (nibbles.Count + 1) + Modem.GuardSamples;
        if (start + Window > BufferEnd) return false;
        nibbles.Add(Modem.DetectNibble(Slice(start, Window)));

        if (nibbles.Count == 2)
        {
            var length = nibbles[0] << 4 | nibbles[1];
            if (length is < Frame.MinBody or > Frame.MaxBody)
            {
                // Not a real frame (noise that looked like a preamble): go back to listening.
                Restart(start);
                return true;
            }
            expectedNibbles = 2 * (Frame.Overhead + length - Frame.MinBody);
        }

        if (nibbles.Count == expectedNibbles)
        {
            onFrame(nibbles.Chunk(2).Select(pair => (byte)(pair[0] << 4 | pair[1])).ToArray());
            Restart(start + Window);
        }
        return true;
    }

    private void Restart(long from)
    {
        state = State.Search;
        preambleHops = 0;
        position = from + Window;
        Trim(from);
    }

    private ReadOnlySpan<float> Slice(long start, int length) =>
        CollectionsMarshal.AsSpan(buffer).Slice((int)(start - bufferStart), length);

    private void Trim(long keepFrom)
    {
        var count = (int)Math.Clamp(keepFrom - bufferStart, 0, buffer.Count);
        if (count == 0) return;
        buffer.RemoveRange(0, count);
        bufferStart += count;
    }
}
