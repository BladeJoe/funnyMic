// FunnyMic effects: 10 ms blocks of mono 48 kHz audio, processed in place.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

static class K { public const int SR = 48000, BLOCK = 480; public const double TAU = 2 * Math.PI; }

static class Rng {
    static uint s = 0x9E3779B9;
    public static double U() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return s / 4294967296.0; }
    public static double N() { return U() * 2 - 1; }
}

// Is the user talking right now? Shared by all effects in a chain.
class Ctx {
    double floor = 0.003; int hang; public bool Voice;
    public void Update(double[] x) {
        double e = 0; foreach (double v in x) e += v * v;
        double level = Math.Sqrt(e / x.Length);
        if (level < floor) floor += (level - floor) * 0.1; else floor = Math.Min(floor * 1.0008 + 1e-7, 0.05);
        if (level > Math.Max(0.006, floor * 3.5)) hang = 35; else if (hang > 0) hang--;
        Voice = hang > 0;
    }
}

abstract class Fx { public abstract void Run(double[] x, Ctx c); }

// Effects that look at one sample at a time.
class Map : Fx {
    Func<double, double> f; public Map(Func<double, double> f) { this.f = f; }
    public override void Run(double[] x, Ctx c) { for (int i = 0; i < x.Length; i++) x[i] = f(x[i]); }
}

struct Phase {
    public double Step, P; public Phase(double f) { Step = f / K.SR; P = 0; }
    public double Next() { P += Step; P -= Math.Floor(P); return P; }
    public double Sin() { return Math.Sin(K.TAU * Next()); }
}

class Biquad {
    double b0, b1, b2, a1, a2, z1, z2;
    public Biquad(string kind, double f, double q = 0.7071, double db = 0) {
        double w = K.TAU * Math.Min(f, K.SR * 0.45) / K.SR, c = Math.Cos(w), al = Math.Sin(w) / (2 * q), a0 = 1 + al;
        a1 = -2 * c; a2 = 1 - al;
        if (kind == "lp") { b0 = b2 = (1 - c) / 2; b1 = 1 - c; }
        else if (kind == "hp") { b0 = b2 = (1 + c) / 2; b1 = -1 - c; }
        else if (kind == "bp") { b0 = al; b1 = 0; b2 = -al; }
        else { double g = Math.Pow(10, db / 40); b0 = 1 + al * g; b1 = -2 * c; b2 = 1 - al * g; a0 = 1 + al / g; a2 = 1 - al / g; }
        b0 /= a0; b1 /= a0; b2 /= a0; a1 /= a0; a2 /= a0;
    }
    public double Next(double x) {
        double y = b0 * x + z1; z1 = b1 * x - a1 * y + z2; z2 = b2 * x - a2 * y;
        if (Math.Abs(z1) < 1e-20) z1 = 0; // denormals are slow
        if (Math.Abs(z2) < 1e-20) z2 = 0;
        return y;
    }
}

class Delay {
    double[] buf = new double[8192]; int w;
    public void Write(double x) { buf[w & 8191] = x; w = (w + 1) & 8191; }
    public double Read(double d) { // d samples behind the newest one
        double pos = w + 8192 - 1 - d; int i = (int)pos; double f = pos - i; // cubic interpolation keeps the highs
        double a = buf[(i - 1) & 8191], b = buf[i & 8191], c = buf[(i + 1) & 8191], e = buf[(i + 2) & 8191];
        return b + 0.5 * f * (c - a + f * (2 * a - 5 * b + 4 * c - e + f * (3 * (b - c) + e - a)));
    }
}

class Crush : Fx { // fewer bits and lower sample rate: deliberate quality loss
    double q, r, p, held;
    public Crush(double bits, double rate) { q = Math.Pow(2, bits - 1); r = Math.Min(rate / K.SR, 1); }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            p += r; if (p >= 1) { p -= 1; held = x[i]; }
            x[i] = Math.Floor(held * q + 0.5) / q;
        }
    }
}

class Shaper : Fx { // distortion calculated at 4x the sample rate, so it does not add false metallic tones
    static readonly double[] h = Design(); readonly Func<double, double> f; readonly double[] up = new double[16], down = new double[64]; int ui, di;
    static double[] Design() {
        double[] w = new double[64]; double sum = 0;
        for (int i = 0; i < 64; i++) { double t = i - 31.5, a = K.TAU * 20000 / 192000; sum += w[i] = Math.Sin(a * t) / t * (0.5 + 0.5 * Math.Cos(Math.PI * t / 32)); }
        for (int i = 0; i < 64; i++) w[i] /= sum;
        return w;
    }
    public Shaper(Func<double, double> f) { this.f = f; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            up[ui = (ui + 15) & 15] = x[i];
            for (int p = 0; p < 4; p++) {
                double v = 0; for (int k = 0; k < 16; k++) v += h[p + 4 * k] * up[(ui + k) & 15];
                down[di = (di + 63) & 63] = f(4 * v);
            }
            double y = 0; for (int k = 0; k < 64; k++) y += h[k] * down[(di + k) & 63];
            x[i] = y;
        }
    }
}

class Comp : Fx { // compressor: evens out loud and quiet parts, the "broadcast" sound
    double thr, slope, makeup, env = 1e-4; public Comp(double thrDb, double ratio, double makeupDb, double m) { thr = thrDb; slope = (1 - 1 / ratio) * m; makeup = makeupDb * m; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            double a = Math.Abs(x[i]); env += (a - env) * (a > env ? 0.01 : 0.0004); if (env < 1e-6) env = 1e-6;
            x[i] *= Math.Pow(10, (makeup - Math.Max(0, 20 * Math.Log10(env) - thr) * slope) / 20);
        }
    }
}

class Chorus : Fx { // also vibrato when mix < 0
    Delay d = new Delay(); Phase ph; double depth, bas, mix;
    public Chorus(double rate, double depthMs, double baseMs, double mix) {
        ph = new Phase(rate); depth = depthMs * K.SR / 1000; bas = baseMs * K.SR / 1000; this.mix = mix;
    }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            d.Write(x[i]); double wet = d.Read(2 + bas + depth * (0.5 + 0.5 * ph.Sin()));
            x[i] = mix < 0 ? wet : (x[i] + wet * mix) / (1 + mix * 0.5);
        }
    }
}

class Lfo : Fx { // x * (a + b * sin)
    Phase ph; double a, b; public Lfo(double f, double a, double b) { ph = new Phase(f); this.a = a; this.b = b; }
    public override void Run(double[] x, Ctx c) { for (int i = 0; i < x.Length; i++) x[i] *= a + b * ph.Sin(); }
}

class Feedback { // feedback comb, or Schroeder allpass
    double[] buf; double fb; bool ap; int i;
    public Feedback(int delay, double fb, bool ap) { buf = new double[Math.Max(1, delay)]; this.fb = fb; this.ap = ap; }
    public double Next(double x) {
        double d = buf[i], v = x + fb * d; if (Math.Abs(v) < 1e-20) v = 0;
        buf[i] = v; if (++i == buf.Length) i = 0;
        return ap ? d - fb * v : d;
    }
}

class Echo : Fx {
    Feedback f; double mix;
    public Echo(double ms, double fb, double mix) { f = new Feedback((int)(ms * K.SR / 1000), fb, false); this.mix = mix; }
    public override void Run(double[] x, Ctx c) { for (int i = 0; i < x.Length; i++) x[i] += f.Next(x[i]) * mix; }
}

class Reverb : Fx { // 8 delay lines feeding each other, with highs fading first like in a real room
    static readonly int[] Len = { 1447, 1693, 1987, 2251, 2593, 2963, 3307, 3739 };
    readonly double[][] buf = new double[8][]; readonly int[] pos = new int[8]; readonly double[] g = new double[8], damp = new double[8], o = new double[8];
    readonly Feedback d1 = new Feedback(142, 0.6, true), d2 = new Feedback(379, 0.6, true), d3 = new Feedback(683, 0.5, true); readonly Biquad hp = new Biquad("hp", 160), lp = new Biquad("lp", 7000); readonly double mix, level;
    public Reverb(double size, double mix) {
        double rt = -0.11 / Math.Log10(Math.Max(0.1, Math.Min(0.97, size))); // seconds until it has faded away
        for (int i = 0; i < 8; i++) { buf[i] = new double[Len[i]]; g[i] = Math.Pow(10, -3 * Len[i] / (rt * K.SR)); }
        this.mix = mix; level = 0.5;
    }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            double inp = d3.Next(d2.Next(d1.Next(lp.Next(hp.Next(x[i]))))), sum = 0, wet = 0;
            for (int k = 0; k < 8; k++) { o[k] = buf[k][pos[k]]; sum += o[k]; wet += (k & 1) == 0 ? o[k] : -o[k]; }
            for (int k = 0; k < 8; k++) {
                double v = (o[k] - sum * 0.25) * g[k] + inp; damp[k] += (v - damp[k]) * 0.6; if (Math.Abs(damp[k]) < 1e-20) damp[k] = 0;
                buf[k][pos[k]] = damp[k]; if (++pos[k] == Len[k]) pos[k] = 0;
            }
            x[i] = x[i] * (1 - mix) + wet * level * mix;
        }
    }
}

class Vocoder : Fx { // voice loudness in 22 bands drives a buzz and/or noise
    const int N = 22; readonly Biquad[][] m = new Biquad[N][], car = new Biquad[N][]; readonly double[] env = new double[N];
    readonly double k = 1 - Math.Exp(-K.TAU * 40 / K.SR), nm, mix; double p1, p2 = 0.4; readonly double s1, s2;
    public Vocoder(double f, double noiseMix, double mix) {
        this.mix = mix; nm = noiseMix; s1 = f / K.SR; s2 = f * 1.006 / K.SR;
        for (int i = 0; i < N; i++) {
            double fr = 110 * Math.Pow(8500 / 110.0, i / (N - 1.0));
            m[i] = new[] { new Biquad("bp", fr, 3.5), new Biquad("bp", fr, 3.5) }; car[i] = new[] { new Biquad("bp", fr, 3.5), new Biquad("bp", fr, 3.5) };
        }
    }
    public static double Saw(ref double p, double s) { // sawtooth with rounded edges, so it has no false tones
        p += s; if (p >= 1) p -= 1;
        double y = 2 * p - 1; if (s <= 0) return 0;
        if (p < s) { double t = p / s; y -= t + t - t * t - 1; } else if (p > 1 - s) { double t = (p - 1) / s; y -= t * t + t + t + 1; }
        return y;
    }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            double ns = Rng.N(), buzz = (Saw(ref p1, s1) + Saw(ref p2, s2)) * 0.6 * (1 - nm) + ns * nm, o = 0;
            for (int b = 0; b < N; b++) {
                env[b] += (Math.Abs(m[b][1].Next(m[b][0].Next(x[i]))) - env[b]) * k;
                double e = b >= 18 ? buzz * 0.4 + ns * 0.5 : buzz; // hiss on top, so "s" and "t" stay clear
                o += car[b][1].Next(car[b][0].Next(e)) * env[b] * ((b & 1) == 0 ? 1 : -1);
            }
            x[i] = x[i] * (1 - mix) + o * 16 * mix;
        }
    }
}

class Stutter : Fx { // laggy connection: repeats the last chunk instead of live audio
    double prob; double[][] last; int k, rep;
    public Stutter(double prob, double ms) {
        this.prob = prob; last = new double[Math.Max(1, (int)Math.Round(ms / 10))][];
        for (int i = 0; i < last.Length; i++) last[i] = new double[K.BLOCK];
    }
    public override void Run(double[] x, Ctx c) {
        if (k == 0) { if (rep > 0) rep--; else if (Rng.U() < prob) rep = 1 + (int)(Rng.U() * 3); }
        if (rep > 0) Array.Copy(last[k], x, x.Length); else Array.Copy(x, last[k], x.Length);
        k = (k + 1) % last.Length;
    }
}

class Dropout : Fx { // random short silences
    double p, ms, g = 1; int left; public Dropout(double rate, double ms) { p = rate / 100; this.ms = ms; }
    public override void Run(double[] x, Ctx c) {
        if (left > 0) left--; else if (Rng.U() < p) left = (int)(ms / 10 * (0.3 + 0.7 * Rng.U()));
        double t = left > 0 ? 0 : 1, s = (t - g) / (x.Length - 1);
        for (int i = 0; i < x.Length; i++) x[i] *= g + s * i;
        g = t;
    }
}

class Crackle : Fx {
    double p, l, z; public Crackle(double rate, double level) { p = rate / K.SR; l = level; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            z *= 0.85; if (Rng.U() < p) z += Rng.N() * l;
            if (Math.Abs(z) < 1e-20) z = 0;
            x[i] += z;
        }
    }
}

class Hum : Fx {
    Phase ph; double l; public Hum(double f, double level) { ph = new Phase(f); l = level; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            double p = K.TAU * ph.Next(); x[i] += (Math.Sin(p) + 0.5 * Math.Sin(2 * p) + 0.3 * Math.Sin(3 * p)) * l;
        }
    }
}

class Siren : Fx {
    Phase slow = new Phase(0.25); double p, l; public Siren(double level) { l = level; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) { p = (p + (900 + 400 * slow.Sin()) / K.SR) % 1; x[i] += Math.Sin(K.TAU * p) * l; }
    }
}

class Rotor : Fx { // helicopter blades
    Phase ph; Biquad lp = new Biquad("lp", 900); double l; public Rotor(double rate, double level) { ph = new Phase(rate); l = level; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) { double e = 1 - ph.Next(); x[i] += lp.Next(Rng.N()) * e * e * e * l; }
    }
}

class Breath : Fx { // slow mask breathing, quieter while you talk
    Phase t = new Phase(1 / 3.4); Biquad hi = new Biquad("bp", 1300, 1.5), lo = new Biquad("bp", 500, 1.5); double l, g = 1;
    public Breath(double level) { l = level; }
    public override void Run(double[] x, Ctx c) {
        g += ((c.Voice ? 0.25 : 1) - g) * 0.05;
        for (int i = 0; i < x.Length; i++) {
            double s = t.Next() * 3.4, n = Rng.N(), a = s < 1 ? Math.Sin(Math.PI * s) : 0;
            double b = Math.Sin(Math.PI * Math.Max(0, Math.Min(1, (s - 1.3) / 1.3)));
            x[i] += (hi.Next(n) * a * a + lo.Next(n) * b * b * 1.3) * l * 4 * g;
        }
    }
}

class Bubbles : Fx { // random rising blips
    double p, l, f, ph; int left, len; public Bubbles(double rate, double level) { p = rate / 100; l = level; }
    public override void Run(double[] x, Ctx c) {
        if (left <= 0 && Rng.U() < p) { len = left = (int)(K.SR * (0.06 + 0.06 * Rng.U())); f = 300 + 600 * Rng.U(); ph = 0; }
        for (int i = 0; i < x.Length && left > 0; i++, left--) {
            double u = (len - left) / (double)len; ph += f * Math.Pow(2, u * 1.2) / K.SR;
            x[i] += Math.Sin(K.TAU * ph) * Math.Sin(Math.PI * u) * l;
        }
    }
}

class Static : Fx { // radio static that never stops: drifting hiss, crackles, interference bursts, a faint whistle and grain on the voice
    readonly double l, whistle, grain; double fade, fadeTo, pop, env, p, hz = 1150, hzTo = 1150, burst; int wait, left, next = K.SR;
    public Static(double level, double whistle, double grain) { l = level; this.whistle = whistle; this.grain = grain; }
    public override void Run(double[] x, Ctx c) {
        for (int i = 0; i < x.Length; i++) {
            if (--wait <= 0) { wait = (int)(K.SR * (0.25 + Rng.U())); fadeTo = Rng.N(); hzTo = 900 + 700 * Rng.U(); } // reception slowly changes
            fade += (fadeTo - fade) * 0.00008; hz += (hzTo - hz) * 0.00001;
            if (--next <= 0) { left = (int)(K.SR * (0.03 + 0.12 * Rng.U())); next = (int)(K.SR * (1.2 + 3.5 * Rng.U())); }
            burst += ((left-- > 0 ? 1 : 0) - burst) * 0.003;
            if (Rng.U() < (7 + 260 * burst) / K.SR) pop += Rng.N() * 7; // crackles, many more during a burst
            pop *= 0.86; if (Math.Abs(pop) < 1e-20) pop = 0;
            double a = Math.Abs(x[i]); env += (a - env) * (a > env ? 0.01 : 0.0006); if (env < 1e-20) env = 0;
            p += hz / K.SR; if (p >= 1) p -= 1;
            double hiss = Rng.N() * (Math.Pow(1.7, fade) + 1.6 * burst);
            x[i] = x[i] * (1 - 0.12 * fade - 0.3 * burst) // weak reception: more hiss and a quieter voice
                 + (hiss + pop + Math.Sin(K.TAU * p) * whistle * (1 + fade)) * l + Rng.N() * env * grain;
        }
    }
}

class Radio : Fx { // push-to-talk: key click and static while talking, then the squelch "kssht" and a beep
    readonly double s, amp, leak; bool open; readonly double[] click, tail, late = new double[2 * K.BLOCK]; double[] fx = new double[0]; int k, li; double fade = 1, pop;
    public Radio(double stat, double tailMs, double beep, double strength) {
        s = stat * strength; amp = strength; leak = 1 - Math.Min(1, strength);
        int n = K.SR * 35 / 1000, t = (int)(K.SR * tailMs / 1000), gap = beep > 0 ? K.SR * 25 / 1000 : 0, m = beep > 0 ? K.SR * 16 / 100 : 0;
        click = new double[n]; tail = new double[t + gap + m];
        for (int i = 0; i < n; i++) { double e = 1 - i / (n - 1.0); click[i] = Rng.N() * e * e * e * 0.4 + Math.Sin(K.TAU * 420 * i / K.SR) * Math.Exp(-i / 180.0) * 0.5; }
        for (int i = 0; i < t; i++) tail[i] = Rng.N() * (0.3 + 0.12 * Math.Exp(-i / 900.0)) * Math.Min(1, (t - i) / 150.0); // ends abruptly, like a real squelch
        for (int i = 0; i < m; i++) tail[t + gap + i] = Math.Sin(K.TAU * beep * i / K.SR) * 0.25 * Math.Min(1, Math.Min(i, m - i) / 150.0);
    }
    public override void Run(double[] x, Ctx c) {
        if (c.Voice != open) { open = c.Voice; k = 0; fx = open ? click : tail; }
        for (int i = 0; i < x.Length; i++, k++) {
            double v = late[li]; late[li] = x[i]; if (++li == late.Length) li = 0; // 20 ms late, so the first sound is never cut off
            fade += (Rng.N() * 0.02 - (fade - 1) * 0.0004); // the signal slowly drifts
            pop *= 0.8; if (Rng.U() < 3.0 / K.SR) pop = Rng.N() * 8;
            v = open ? v + (Rng.N() * Math.Max(0.4, Math.Min(1.8, fade)) + pop) * s : v * leak;
            x[i] = v + (k < fx.Length ? fx[k] * amp : 0);
        }
    }
}

class Band : Fx { // only the tones between two limits, with steep edges like a real radio link
    readonly List<Biquad> f = new List<Biquad>();
    public Band(double lo, double hi) { Add("hp", lo, 3); Add("lp", hi, 8); }
    void Add(string kind, double hz, int n) { for (int k = 0; k < n; k++) f.Add(new Biquad(kind, hz, 0.5 / Math.Cos(Math.PI * (2 * k + 1) / (4 * n)))); } // Butterworth: flat until the edge
    public override void Run(double[] x, Ctx c) { foreach (Biquad b in f) for (int i = 0; i < x.Length; i++) x[i] = b.Next(x[i]); }
}

class Gate : Fx { // silence while you are not talking, without any click or squelch
    readonly double leak; double g; readonly double[] late = new double[2 * K.BLOCK]; int li;
    public Gate(double strength) { leak = g = 1 - Math.Min(1, strength); }
    public override void Run(double[] x, Ctx c) {
        double to = c.Voice ? 1 : leak, k = c.Voice ? 0.01 : 0.0005; // opens in 2 ms, closes in 40 ms
        for (int i = 0; i < x.Length; i++) {
            double v = late[li]; late[li] = x[i]; if (++li == late.Length) li = 0; // 20 ms late, so the first sound is never cut off
            g += (to - g) * k; if (g < 1e-6) g = 0;
            x[i] = v * g;
        }
    }
}

class Chain {
    List<Fx> fx = new List<Fx>(); Ctx ctx = new Ctx();
    public Chain(string spec, double strength = 1) {
        foreach (string part in spec.Split(';')) {
            string[] t = part.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            double[] a = new double[t.Length - 1];
            for (int i = 0; i < a.Length; i++) a[i] = double.Parse(t[i + 1], CultureInfo.InvariantCulture);
            fx.Add(Make(t[0], a, strength));
        }
    }
    static Fx Filter(string kind, double f, double q, double db) { return new Map(new Biquad(kind, f, q, db).Next); }
    // Slides from "no effect" to the value written in filters.txt, in equal musical steps.
    static double Geo(double none, double full, double s) { return s == 1 ? full : none * Math.Pow(full / none, s); }

    // s = strength: 0 is almost your own voice, 1 is the filter as written, up to 1.5 is extra.
    static Fx Make(string n, double[] a, double s) {
        double m = Math.Min(s, 1); // for numbers that must not go past the written value
        switch (n) {
            case "gain": { double g = Math.Pow(10, a[0] * m / 20); return new Map(v => v * g); }
            case "drive": { double d = Math.Max(0.05, a[0] * s), h = Math.Tanh(d); return new Shaper(v => Math.Tanh(v * d) / h); }
            case "clip": { double d = Geo(1, a[0], s), l = Geo(1, 0.7, m); return new Shaper(v => Math.Max(-1, Math.Min(1, v * d)) * l); }
            case "noise": { double l = a[0] * s; return new Map(v => v + Rng.N() * l); }
            case "static": return new Static(a[0] * s, a[1], a[2] * s);
            case "battle": return new Battle(a[0] * s, a.Length > 1 ? a[1] : 1);
            case "hp": return Filter(n, Geo(20, a[0], m), 0.7071, 0);
            case "lp": return Filter(n, Geo(20000, a[0], m), 0.7071, 0);
            case "band": return new Band(Geo(20, a[0], m), Geo(20000, a[1], m));
            case "gate": return new Gate(s);
            case "peak": return Filter(n, a[0], a[2], a[1] * s);
            case "crush": return new Crush(Math.Max(Math.Min(a[0], 4), 16 + (a[0] - 16) * s), Math.Max(Math.Min(a[1], 2500), Geo(K.SR, a[1], s)));
            case "pitch": return new VoiceShift(a[0] * s, (a.Length > 1 ? a[1] : a[0] * 0.5) * s, a.Length > 2 ? a[2] * s : 0, 0, -1);
            case "layer": return new VoiceShift(a[0], a[0] * 0.5, 0, 0, a[1] * s);
            case "mono": return new VoiceShift(0, (a.Length > 1 ? a[1] : 0) * s, 0, a[0], -1);
            case "comp": return new Comp(a[0], a[1], a[2], m);
            case "autotune": return new AutoTune(a[0], a[1], m);
            case "vibrato": return new Chorus(a[0], a[1] * s, 0, -1);
            case "chorus": return new Chorus(a[0], a[1], a[2], a[3] * s);
            case "ring": return new Lfo(a[0], 1 - a[1] * m, 1.4 * a[1] * m);
            case "trem": { double d = Math.Min(1, a[1] * s); return new Lfo(a[0], 1 - d / 2, -d / 2); }
            case "echo": return new Echo(a[0], a[1], a[2] * s);
            case "reverb": return new Reverb(a[0], Math.Min(1, a[1] * s));
            case "vocoder": return new Vocoder(a[0], a[1], m);
            case "stutter": return new Stutter(Math.Min(0.9, a[0] * s), a[1]);
            case "dropout": return new Dropout(a[0] * s, a[1]);
            case "crackle": return new Crackle(a[0], a[1] * s);
            case "hum": return new Hum(a[0], a[1] * s);
            case "siren": return new Siren(a[0] * s);
            case "rotor": return new Rotor(a[0], a[1] * s);
            case "breath": return new Breath(a[0] * s);
            case "bubbles": return new Bubbles(a[0], a[1] * s);
            case "radio": return new Radio(a[0], a[1], a[2], s);
        }
        throw new Exception("unknown effect: " + n);
    }
    public void Run(double[] x) {
        ctx.Update(x);
        foreach (Fx f in fx) f.Run(x, ctx);
    }
}

static class Filters {
    // filters.txt next to the exe, or one folder up, or the copy built into the exe
    public static List<KeyValuePair<string, string>> Load() {
        string dir = AppDomain.CurrentDomain.BaseDirectory, text = null;
        foreach (string p in new[] { Path.Combine(dir, "filters.txt"), Path.Combine(dir, "..", "filters.txt") })
            if (text == null && File.Exists(p)) text = File.ReadAllText(p);
        if (text == null) using (var r = new StreamReader(typeof(Filters).Assembly.GetManifestResourceStream("filters.txt"))) text = r.ReadToEnd();
        var list = new List<KeyValuePair<string, string>>();
        foreach (string raw in text.Split('\n')) {
            string line = raw.Trim(); int eq = line.IndexOf('=');
            if (line.StartsWith("#") || eq < 1) continue;
            string spec = line.Substring(eq + 1).Trim();
            try { new Chain(spec); } catch (Exception) { continue; } // skip lines with mistakes
            list.Add(new KeyValuePair<string, string>(line.Substring(0, eq).Trim(), spec));
        }
        if (list.Count == 0) list.Add(new KeyValuePair<string, string>("Clean (no filter)", ""));
        return list;
    }
}
