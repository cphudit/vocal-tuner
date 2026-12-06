namespace VocalTuner.Coach;

/// <summary>One pitch candidate of a frame: MIDI note number and how periodic the signal is there (NSDF peak height, 0–1).</summary>
public readonly record struct Cand(double Midi, double Height);

/// <summary>
/// Picks one candidate per frame so the pitch stays continuous (Viterbi over the voiced run). A frame whose most periodic
/// candidate is an octave or harmonic away from its neighbours loses to the candidate that fits them; a real leap, where
/// the new pitch stays, is followed because following it costs one jump while staying costs every frame.
/// </summary>
public static class PitchPath
{
    /// <summary>Cost of a jump, per semitone (capped at <see cref="JumpCap"/> semitones). A frame's own cost is 1 − peak height.</summary>
    public const double PerSemitone = 0.06;
    public const double JumpCap = 12;

    /// <summary>For each frame, the index of the chosen candidate, or -1 where the frame has none. Frames without candidates split the path.</summary>
    public static int[] Choose(Cand[][] frames)
    {
        int n = frames.Length;
        var pick = new int[n];
        Array.Fill(pick, -1);
        for (int a = 0; a < n;)
        {
            if (frames[a].Length == 0) { a++; continue; }
            int b = a; while (b < n && frames[b].Length > 0) b++;
            Run(frames, a, b, pick);
            a = b;
        }
        return pick;
    }

    static void Run(Cand[][] fr, int a, int b, int[] pick)
    {
        int len = b - a;
        var cost = new double[len][];
        var from = new int[len][];
        for (int t = 0; t < len; t++)
        {
            var c = fr[a + t];
            cost[t] = new double[c.Length];
            from[t] = new int[c.Length];
            for (int k = 0; k < c.Length; k++)
            {
                double own = 1 - c[k].Height;
                if (t == 0) { cost[t][k] = own; continue; }
                var prev = fr[a + t - 1];
                double best = double.PositiveInfinity; int arg = 0;
                for (int j = 0; j < prev.Length; j++)
                {
                    double v = cost[t - 1][j] + PerSemitone * Math.Min(Math.Abs(c[k].Midi - prev[j].Midi), JumpCap);
                    if (v < best) { best = v; arg = j; }
                }
                cost[t][k] = best + own; from[t][k] = arg;
            }
        }
        int cur = 0;
        for (int k = 1; k < cost[len - 1].Length; k++) if (cost[len - 1][k] < cost[len - 1][cur]) cur = k;
        for (int t = len - 1; t >= 0; t--) { pick[a + t] = cur; cur = from[t][cur]; }
    }

    const int MaxCands = 4;
    const double OffPickPenalty = 0.05;

    /// <summary>
    /// Pitch per frame of a signal: every plausible pitch of each frame, then the continuous path through them. Frames quieter than
    /// <paramref name="gate"/> (by <paramref name="rms"/>) or not periodic enough (<paramref name="clarity"/>) have none and come back as -1.
    /// Mpm's own pick starts ahead of the other candidates, and a candidate with no energy at its own frequency (a half or a third of
    /// the real pitch) is held back further, so continuity only overrules the plain pick where the plain pick is doubtful.
    /// </summary>
    public static (Cand[][] Cands, int[] Pick) Track(float[] x, int rate, int frame, int hop, int count, double[] rms, double gate, double clarity)
    {
        var cands = new Cand[count][];
        var scored = new Cand[count][];
        Parallel.For(0, count, () => (new Mpm.Workspace(frame), new double[Harmonics.FftSize], new double[Harmonics.FftSize], Sig.Hann(frame)), (i, _, st) =>
        {
            var (ws, re, im, win) = st;
            cands[i] = []; scored[i] = [];
            if (rms[i] < gate) return st;
            Span<Cand> buf = stackalloc Cand[MaxCands];
            int nc = Mpm.Candidates(x.AsSpan(i * hop, frame), rate, 0, clarity, ws, buf, out int pref);
            if (nc == 0) return st;
            cands[i] = buf[..nc].ToArray();
            var mag = Harmonics.Spectrum(x.AsSpan(i * hop, frame), win, re, im);
            scored[i] = cands[i].Select((k, j) => k with
            {
                Height = k.Height - (j == pref ? 0 : OffPickPenalty)
                         - Harmonics.Penalty(Harmonics.FundamentalDb(mag, 440 * Math.Pow(2, (k.Midi - 69) / 12), rate)),
            }).ToArray();
            return st;
        }, _ => { });
        return (cands, Choose(scored));
    }
}
