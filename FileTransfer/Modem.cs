namespace FileTransfer;

// 16-tone FSK: each 30 ms symbol is one of 16 tones and carries 4 bits (a nibble).
// Every frame starts with a preamble (sync tone A for 240 ms, then one symbol of sync tone B);
// the A-to-B edge tells the receiver exactly where the data symbols begin.
internal static class Modem
{
    public const int SampleRate = 48_000;
    public const int SymbolSamples = 1_440;
    // The receiver skips the first 10 ms of each symbol so the room's echo of the previous tone has died down.
    public const int GuardSamples = 480;
    // 20 ms analysis window: tones on multiples of 50 Hz are orthogonal over it, so they don't bleed into each other.
    public const int WindowSamples = SymbolSamples - GuardSamples;
    public const int PreambleSymbols = 8;
    public const double SyncA = 1_200;
    public const double SyncB = 1_500;
    private const float Amplitude = 0.5f;
    private const int RampSamples = 240;
    private const int TailSamples = 4_800;

    public static double DataTone(int nibble) => 1_800 + 100 * nibble;

    public static double AirtimeSeconds(int frameBytes) =>
        ((PreambleSymbols + 1 + 2 * frameBytes) * SymbolSamples + TailSamples) / (double)SampleRate;

    public static float[] Modulate(byte[] frame)
    {
        var tones = Enumerable.Repeat(SyncA, PreambleSymbols)
            .Append(SyncB)
            .Concat(frame.SelectMany(b => new[] { DataTone(b >> 4), DataTone(b & 0xF) }))
            .ToArray();

        var signalSamples = tones.Length * SymbolSamples;
        var samples = new float[signalSamples + TailSamples];
        var phase = 0.0;
        for (var i = 0; i < signalSamples; i++)
        {
            // Continuous phase across symbols avoids clicks that would splatter energy into other tones.
            phase = (phase + 2 * Math.PI * tones[i / SymbolSamples] / SampleRate) % (2 * Math.PI);
            var ramp = Math.Min(1.0, Math.Min(i, signalSamples - 1 - i) / (double)RampSamples);
            samples[i] = (float)(Amplitude * ramp * Math.Sin(phase));
        }
        return samples;
    }

    // Goertzel algorithm: the energy of a single frequency in the window.
    public static double Power(ReadOnlySpan<float> window, double frequency)
    {
        var coefficient = 2 * Math.Cos(2 * Math.PI * frequency / SampleRate);
        double s1 = 0, s2 = 0;
        foreach (var sample in window)
        {
            var s0 = sample + coefficient * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        return s1 * s1 + s2 * s2 - coefficient * s1 * s2;
    }

    // Share of the window's energy that is this one tone (1.0 for a clean tone), so detection doesn't depend on volume.
    public static double Purity(ReadOnlySpan<float> window, double frequency)
    {
        double energy = 0;
        foreach (var sample in window) energy += sample * sample;
        return energy / window.Length < 1e-8 ? 0 : Power(window, frequency) / (window.Length / 2.0 * energy);
    }

    public static int DetectNibble(ReadOnlySpan<float> window)
    {
        var best = 0;
        var bestPower = double.MinValue;
        for (var nibble = 0; nibble < 16; nibble++)
        {
            var power = Power(window, DataTone(nibble));
            if (power <= bestPower) continue;
            best = nibble;
            bestPower = power;
        }
        return best;
    }
}
