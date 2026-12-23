// The smarter voice tools: pitch tracking, voice shifting, auto-tune, noise removal and volume levelling.
using System;

// Finds the pitch of a voice, 100 times per second (normalised autocorrelation at 12 kHz).
class PitchTracker {
    const int Hist = 768, Win = 384, MaxLag = 172;
    readonly double[] h = new double[Hist], nsdf = new double[MaxLag + 1]; bool voiced;

    // Adds a 10 ms block. Returns the pitch in Hz, or 0 for silence, noise and sounds like "s".
    public double Next(double[] x) {
        int n = x.Length / 4; Array.Copy(h, n, h, 0, Hist - n);
        for (int i = 0; i < n; i++) h[Hist - n + i] = (x[4 * i] + x[4 * i + 1] + x[4 * i + 2] + x[4 * i + 3]) / 4;
        double f = Detect(); voiced = f > 0; return f;
    }
    double Detect() {
        int s = Hist - Win; double e1 = 0; for (int i = s; i < Hist; i++) e1 += h[i] * h[i];
        if (e1 / Win < 1.6e-5) return 0;
        double e2 = e1, best = 0;
        for (int lag = 1; lag <= MaxLag; lag++) {
            e2 += h[s - lag] * h[s - lag] - h[Hist - lag] * h[Hist - lag];
            double r = 0; for (int i = s; i < Hist; i++) r += h[i] * h[i - lag];
            nsdf[lag] = 2 * r / (e1 + e2 + 1e-12);
        }
        int k = 1; while (k < MaxLag && nsdf[k] > 0) k++; // skip the hump around lag 0
        int from = Math.Max(k, 20); for (int i = from; i < MaxLag; i++) best = Math.Max(best, nsdf[i]);
        if (best < (voiced ? 0.55 : 0.7)) return 0;
        for (int i = from + 1; i < MaxLag; i++) {
            double a = nsdf[i - 1], b = nsdf[i], c = nsdf[i + 1];
            if (b > best * 0.88 && b >= a && b >= c) { double d = a - 2 * b + c; return 12000 / (i + (d < 0 ? 0.5 * (a - c) / d : 0)); }
        }
        return 0;
    }
}

// Changes pitch and throat size (formants) separately. It cuts the voice into single vocal cord pulses
// and lays them out again closer together or further apart (PSOLA), so there is no warble.
class VoiceShift : Fx {
    const int Size = 16384, Mask = Size - 1; const double Unvoiced = 240;
    readonly double[] inp = new double[Size], low = new double[Size], sum = new double[Size], marks = new double[64]; readonly bool[] markVoiced = new bool[64];
    readonly PitchTracker tracker = new PitchTracker(); readonly Biquad lp = new Biquad("lp", 900);
    readonly double fixedHz, mix; double ratio, size, growl, period = Unvoiced, skew, next = Size, lastMark = Size; long n = Size; int markCount; bool odd;

    // semis: pitch. formant: throat size in semitones. growl 0-1: rough, monster-like. fixedHz > 0: one flat robot pitch. mix < 0: replace the voice.
    public VoiceShift(double semis, double formant, double growl, double fixedHz, double mix) {
        Set(semis, formant, growl); this.fixedHz = fixedHz; this.mix = mix;
    }
    public void Set(double semis, double formant, double growl) { // can change while talking
        ratio = Math.Pow(2, semis / 12); size = Math.Pow(2, Math.Max(-9, Math.Min(9, formant)) / 12); this.growl = Math.Min(0.9, growl);
    }

    double At(double pos) { // smooth (cubic) interpolation
        long i = (long)pos; double f = pos - i, a = inp[(i - 1) & Mask], b = inp[i & Mask], c = inp[(i + 1) & Mask], d = inp[(i + 2) & Mask];
        return b + 0.5 * f * (c - a + f * (2 * a - 5 * b + 4 * c - d + f * (3 * (b - c) + d - a)));
    }

    void FindMarks(bool voiced) { // one mark per vocal cord pulse
        double sign = skew < 0 ? -1 : 1;
        while (true) {
            double p = voiced ? period : Unvoiced, m = lastMark + p; bool was = markCount > 0 && markVoiced[(markCount - 1) & 63];
            if (m + p * 0.75 > n) return;
            if (voiced) {
                double from = was ? 0.85 : 0.5, to = was ? 1.15 : 1.5, best = -1e9, bestAt = m, top = 1e-9; int half = (int)(p / 2);
                for (double q = from * p; q <= to * p; q += 2) top = Math.Max(top, sign * low[(long)(lastMark + q) & Mask]);
                for (double q = from * p; q <= to * p; q += 2) {
                    long c = (long)(lastMark + q), o = (long)lastMark; double score = 0.25 * sign * low[c & Mask] / top;
                    if (was) { // looks like the previous pulse
                        double xy = 0, xx = 1e-12, yy = 1e-12;
                        for (int j = -half; j < half; j += 5) { double u = low[(c + j) & Mask], v = low[(o + j) & Mask]; xy += u * v; xx += u * u; yy += v * v; }
                        score += xy / Math.Sqrt(xx * yy);
                    }
                    if (score > best) { best = score; bestAt = lastMark + q; }
                }
                m = bestAt;
            }
            lastMark = m; marks[markCount & 63] = m; markVoiced[markCount & 63] = voiced; markCount++;
        }
    }

    public override void Run(double[] x, Ctx ctx) {
        for (int i = 0; i < x.Length; i++) {
            double l = lp.Next(x[i]); inp[n & Mask] = x[i]; low[n & Mask] = l; n++;
            skew += (l * l * l - skew) * 0.0002;
        }
        double hz = tracker.Next(x); if (hz > 0) period = K.SR / hz;
        FindMarks(hz > 0);
        long start = n - x.Length;
        while (true) {
            if (markCount == 0) { next = n; break; }
            // newest pulse whose full grain has already arrived
            int k = markCount - 1, oldest = Math.Max(0, markCount - 60); double p, half, space;
            while (true) {
                bool v = markVoiced[k & 63]; p = v ? period : Unvoiced;
                space = v ? (fixedHz > 0 ? K.SR / fixedHz : p / ratio) : Unvoiced * (0.8 + 0.4 * Rng.U());
                half = Math.Max(p / size, 0.6 * space);
                if (k <= oldest || marks[k & 63] <= next - half * (1 + size)) break;
                k--;
            }
            if (next - half >= n) break;
            if (next + half > start) {
                double centre = marks[k & 63], g = Math.Sqrt(size * space / p); bool v = markVoiced[k & 63];
                if (v) { odd = !odd; if (odd) g *= 1 - growl; else g *= 1 + growl * 0.3; }
                for (long t = Math.Max(start, (long)Math.Ceiling(next - half)); t < next + half; t++) {
                    double u = t - next, w = Math.Cos(Math.PI * 0.5 * u / half);
                    sum[t & Mask] += At(centre + u * size) * w * w * g;
                }
            }
            next += space;
        }
        for (int i = 0; i < x.Length; i++) {
            long t = start + i; double y = sum[t & Mask]; sum[t & Mask] = 0;
            x[i] = mix < 0 ? y : (x[i] + y * mix) / (1 + mix * 0.5);
        }
    }
}

// Pulls the voice onto the nearest note of a scale.
class AutoTune : Fx {
    static readonly int[][] Scales = { new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, new[] { 0, 2, 4, 5, 7, 9, 11 }, new[] { 0, 2, 3, 5, 7, 8, 10 } };
    const int Fade = 192; const double Low = 80;
    readonly Delay line = new Delay(); readonly PitchTracker tracker = new PitchTracker();
    readonly int key; readonly int[] scale; readonly double amount;
    double target = 1, ratio = 1, period = 400, head = 200, old; int fade, last = -1;

    public AutoTune(double key, double scale, double amount) {
        this.key = (int)key; this.scale = Scales[Math.Max(0, Math.Min(2, (int)scale))]; this.amount = amount;
    }

    public override void Run(double[] x, Ctx c) {
        double f = tracker.Next(x);
        if (f > 0) {
            double note = 69 + 12 * Math.Log(f / 440, 2), bestD = 99; int pick = 0;
            for (int m = (int)note - 3; m <= note + 4; m++) {
                if (Array.IndexOf(scale, ((m - key) % 12 + 12) % 12) < 0) continue;
                double d = Math.Abs(note - m) - (m == last ? 0.3 : 0); // prefer the current note, so it does not flutter
                if (d < bestD) { bestD = d; pick = m; }
            }
            last = pick; target = Math.Pow(2, (pick - note) / 12 * amount); period = K.SR / f;
        } else { target = 1; last = -1; }
        for (int i = 0; i < x.Length; i++) {
            line.Write(x[i]); ratio += (target - ratio) * 0.004; head += 1 - ratio;
            if (fade == 0) { // jump by exactly one wave period, so the splice is inaudible
                if (head < Low) { old = head; head += period; fade = Fade; }
                else if (head > Low + 1.5 * period) { old = head; head -= period; fade = Fade; }
            }
            double y = line.Read(head);
            if (fade > 0) { old += 1 - ratio; double g = fade-- / (double)Fade; y = y * (1 - g) + line.Read(old) * g; }
            x[i] = y;
        }
    }
}

// Keeps the voice at one loudness, so filters react the same to a quiet or a loud mic. Only adjusts while you talk.
class Leveler {
    const double Target = 0.145; // lands at about -18 dB, the level all filters are tuned for
    readonly Ctx ctx = new Ctx(); double power, peak, gain = 1; int heard;
    public void Run(double[] x) {
        ctx.Update(x);
        double e = 0; foreach (double v in x) e += v * v;
        e /= x.Length; peak = Math.Max(e, peak * 0.995);
        if (ctx.Voice && e > peak * 0.05) { // real speech, not the gaps between words
            heard++; power += (e - power) * Math.Max(1.0 / heard, e > power ? 0.02 : 0.008);
        }
        double want = heard < 5 ? gain : Math.Max(0.25, Math.Min(5.6, Target / Math.Sqrt(power + 1e-9))), from = gain;
        gain += (want - gain) * 0.1;
        for (int i = 0; i < x.Length; i++) x[i] *= from + (gain - from) * i / x.Length;
    }
}

// Final safety: turns peaks down just before they arrive instead of squashing them, so loud parts stay clean.
class Limiter {
    const int Ahead = 96; const double Max = 0.89;
    readonly double[] delay = new double[Ahead], need = new double[Ahead], smooth = new double[Ahead]; double hold = 1, total = Ahead; int i;
    public Limiter() { for (int k = 0; k < Ahead; k++) need[k] = smooth[k] = 1; }
    public void Run(double[] x) {
        for (int s = 0; s < x.Length; s++) {
            double a = Math.Abs(x[s]), m = 1; need[i] = a > Max ? Max / a : 1;
            for (int k = 0; k < Ahead; k++) if (need[k] < m) m = need[k];
            hold = Math.Min(m, hold + (1 - hold) * 0.0004);
            total += hold - smooth[i]; smooth[i] = hold;
            double y = delay[i]; delay[i] = x[s]; if (++i == Ahead) { i = 0; total = 0; foreach (double v in smooth) total += v; }
            x[s] = Math.Max(-1, Math.Min(1, y * total / Ahead));
        }
    }
}

// Learns the steady background (fan, hum, hiss) and subtracts it, then ducks whatever is left between words.
class Denoiser {
    const int N = 1024, H = K.BLOCK, W = 2 * H, Bins = N / 2 + 1, Subs = 8, SubLen = 40; // looks back 3.2 s
    readonly double[] win = new double[W], prev = new double[H], tail = new double[H], re = new double[N], im = new double[N];
    readonly double[] slow = new double[Bins], fast = new double[Bins], gain = new double[Bins], raw = new double[Bins], noise = new double[Bins];
    readonly double[][] mins = new double[Subs][]; int frame, sub, loud, hang; double gate = 0.1;

    public Denoiser() {
        for (int i = 0; i < W; i++) win[i] = Math.Sin(Math.PI * (i + 0.5) / W);
        for (int s = 0; s < Subs; s++) { mins[s] = new double[Bins]; for (int k = 0; k < Bins; k++) mins[s][k] = 1e9; }
    }

    public void Run(double[] x) {
        Array.Clear(re, 0, N); Array.Clear(im, 0, N);
        for (int i = 0; i < H; i++) { re[i] = prev[i] * win[i]; re[H + i] = x[i] * win[H + i]; }
        Array.Copy(x, prev, H); Fft(re, im);

        if (frame > 0 && frame % SubLen == 0) { sub = (sub + 1) % Subs; for (int k = 0; k < Bins; k++) mins[sub][k] = 1e9; }
        double lowS = 0, lowN = 0;
        for (int k = 0; k < Bins; k++) {
            double p = re[k] * re[k] + im[k] * im[k];
            slow[k] = frame == 0 ? p : slow[k] * 0.8 + p * 0.2; fast[k] = frame == 0 ? p : fast[k] * 0.4 + p * 0.6;
            if (slow[k] < mins[sub][k]) mins[sub][k] = slow[k];
            double m = 1e9; for (int s = 0; s < Subs; s++) m = Math.Min(m, mins[s][k]);
            noise[k] = m * 2 + 1e-9;
            raw[k] = Math.Max(0.05, 1 - 1.5 * noise[k] / (fast[k] + 1e-12));
            if (k >= 3 && k <= 21) { lowS += fast[k]; lowN += noise[k]; } // 140-1000 Hz: voice, hardly any key clicks
        }
        frame++;
        loud = lowS > lowN * 5 ? loud + 1 : 0;
        if (loud >= 2) hang = 30; else if (hang > 0) hang--;
        double want = hang > 0 ? 1 : 0.08; gate += (want - gate) * (want > gate ? 0.7 : 0.12);
        for (int k = 0; k < Bins; k++) {
            double g = (raw[Math.Max(0, k - 1)] + raw[k] + raw[Math.Min(Bins - 1, k + 1)]) / 3;
            gain[k] += (g - gain[k]) * (g > gain[k] ? 0.8 : 0.4); // quick to open, slower to close: less "underwater" sound
            double a = gain[k] * gate; re[k] *= a; im[k] *= a;
            if (k > 0 && k < N / 2) { re[N - k] = re[k]; im[N - k] = -im[k]; }
        }
        for (int i = 0; i < N; i++) im[i] = -im[i]; // inverse FFT by conjugation
        Fft(re, im);
        for (int i = 0; i < H; i++) { x[i] = tail[i] + re[i] / N * win[i]; tail[i] = re[H + i] / N * win[H + i]; }
    }

    static void Fft(double[] re, double[] im) {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++) {
            int bit = n >> 1; for (; (j & bit) != 0; bit >>= 1) j ^= bit; j ^= bit;
            if (i < j) { double t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; }
        }
        for (int len = 2; len <= n; len <<= 1) {
            double a = -K.TAU / len, wr = Math.Cos(a), wi = Math.Sin(a);
            for (int i = 0; i < n; i += len) {
                double cr = 1, ci = 0;
                for (int k = i; k < i + len / 2; k++) {
                    int m = k + len / 2; double tr = re[m] * cr - im[m] * ci, ti = re[m] * ci + im[m] * cr;
                    re[m] = re[k] - tr; im[m] = im[k] - ti; re[k] += tr; im[k] += ti;
                    double t = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = t;
                }
            }
        }
    }
}
