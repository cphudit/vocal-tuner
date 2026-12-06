namespace VocalTuner.Coach;

/// <summary>
/// Spectral evidence for a pitch candidate: a real fundamental has energy at its own frequency. An octave or
/// harmonic slip (a candidate at half or a third of the real pitch) has none there, only at every second or third multiple.
/// </summary>
public static class Harmonics
{
    public const int FftSize = 4096;

    /// <summary>Magnitude spectrum of the frame (Hann window, zero-padded to <see cref="FftSize"/>), bins 0..FftSize/2.</summary>
    public static double[] Spectrum(ReadOnlySpan<float> x, double[] window, double[] re, double[] im)
    {
        int n = Math.Min(x.Length, window.Length);
        for (int i = 0; i < FftSize; i++) { re[i] = i < n ? x[i] * window[i] : 0; im[i] = 0; }
        Sig.Fft(re, im);
        var mag = new double[FftSize / 2 + 1];
        for (int k = 0; k < mag.Length; k++) mag[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
        return mag;
    }

    /// <summary>Level of the candidate's fundamental relative to its strongest harmonic (1st to 5th), in dB, 0 or below.</summary>
    public static double FundamentalDb(double[] mag, double hz, int rate)
    {
        double binHz = (double)rate / FftSize;
        double Level(double f)
        {
            int lo = Math.Max(1, (int)Math.Floor(f * 0.97 / binHz)), hi = Math.Min(mag.Length - 1, (int)Math.Ceiling(f * 1.03 / binHz));
            double m = 0;
            for (int k = lo; k <= hi; k++) m = Math.Max(m, mag[k]);
            return m;
        }
        double own = Level(hz), best = own;
        for (int h = 2; h <= 5 && hz * h < rate * 0.45; h++) best = Math.Max(best, Level(hz * h));
        return best <= 0 ? 0 : 20 * Math.Log10(Math.Max(own, 1e-12) / best);
    }

    /// <summary>Extra cost (0–<see cref="MaxPenalty"/>) for a fundamental that sits far below its harmonics: none above −15 dB, full at −30 dB.</summary>
    public static double Penalty(double fundamentalDb) => MaxPenalty * Math.Clamp((-fundamentalDb - 15) / 15, 0, 1);

    public const double MaxPenalty = 0.3;
}
