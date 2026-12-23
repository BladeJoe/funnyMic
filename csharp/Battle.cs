// Distant battlefield behind the voice: rifles, machine guns, explosions and a passing vehicle, all made in code,
// plus far away shouts and screams from the sounds folder (any 16-bit WAV in there joins in).
using System;
using System.Collections.Generic;
using System.IO;

class Battle : Fx {
    class Voice { public double[] Wav; public double Pos, Rate, Gain, Muffle, Low; public int Delay; public bool Far; }

    static double[][] shots, booms, shouts; // made or loaded once, shared by all
    static readonly object gate = new object();

    readonly double level; readonly List<Voice> voices = new List<Voice>(); readonly double[] bus = new double[K.BLOCK];
    readonly Reverb valley = new Reverb(0.87, 0.28); readonly Biquad engineLow = new Biquad("bp", 420, 0.8);
    readonly double people; readonly double[] farBus = new double[K.BLOCK]; readonly Reverb hills = new Reverb(0.92, 0.6); readonly Biquad farHp = new Biquad("hp", 450);
    readonly Queue<int> recent = new Queue<int>(); int nextShout = (int)(K.SR * 1.3);
    int nextGun = K.SR / 2, nextBoom = (int)(K.SR * 2.2), engineWait; double engine, engineTo, crank, rpm = 21;

    public Battle(double level, double people) { this.level = level; this.people = people; lock (gate) if (shots == null) Make(); }

    static void Make() {
        var s = new double[4][]; var b = new double[3][];
        for (int v = 0; v < s.Length; v++) { // a shot: sharp crack, then the heavier thump of the gun
            double[] w = s[v] = new double[K.SR * 3 / 10]; var crack = new Biquad("bp", 1500 + 350 * v, 0.7); var body = new Biquad("bp", 420 + 60 * v, 0.8);
            for (int i = 0; i < w.Length; i++) {
                double t = (double)i / K.SR, n = Rng.N();
                w[i] = crack.Next(n) * Math.Exp(-t / 0.007) * 2.2 + body.Next(n) * (Math.Exp(-t / 0.022) * 2.2 + Math.Exp(-t / 0.09) * 0.18);
            }
        }
        for (int v = 0; v < b.Length; v++) { // an explosion: bang, then a rumble that gets darker and rolls away
            double[] w = b[v] = new double[(int)(K.SR * 2.6)]; double low = 0, low2 = 0, roll = 1, rollTo = 1, length = 0.55 + 0.2 * v;
            for (int i = 0; i < w.Length; i++) {
                double t = (double)i / K.SR, cut = 220 + 1900 * Math.Exp(-t / 0.16), k = 1 - Math.Exp(-K.TAU * cut / K.SR);
                low += (Rng.N() - low) * k; low2 += (low - low2) * k;
                if (i % 2400 == 0) rollTo = 0.45 + 0.9 * Rng.U();
                roll += (rollTo - roll) * 0.0012;
                w[i] = low2 * Math.Min(1, t / 0.004) * (Math.Exp(-t / 0.06) * 2.5 + Math.Exp(-t / length) * roll * 3.2) * Math.Min(1, (w.Length - i) / 4800.0);
            }
        }
        var v2 = new List<double[]>(); string near = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sounds"), dir = Directory.Exists(near) ? near : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "sounds");
        if (Directory.Exists(dir)) foreach (string f in Directory.GetFiles(dir, "*.wav")) try { v2.Add(Samples.Load(f)); } catch (Exception) { } // not a usable WAV: skip it
        shouts = v2.ToArray(); booms = b; shots = s;
    }

    static double Between(double a, double b) { return a + (b - a) * Rng.U(); }
    void Play(double[] wav, int delay, double rate, double gain, double muffle, bool isFar = false) {
        if (voices.Count < 40) voices.Add(new Voice { Wav = wav, Delay = delay, Rate = rate, Gain = gain, Muffle = muffle, Far = isFar });
    }

    void Gunfire() {
        double far = Rng.U(), gain = 1.1 - 0.75 * far, muffle = 0.75 - 0.55 * far, kind = Rng.U(); // farther away: quieter and duller
        double[] gun = shots[(int)(Rng.U() * shots.Length)]; double rate = Between(0.8, 1.15), at = 0; int count; double gap;
        if (kind < 0.5) { count = 3 + (int)(Rng.U() * 4); gap = Between(0.085, 0.105); }        // rifle burst
        else if (kind < 0.78) { count = 8 + (int)(Rng.U() * 10); gap = Between(0.07, 0.09); }    // machine gun
        else { count = 1 + (int)(Rng.U() * 4); gap = 0; }                                        // aimed single shots
        for (int i = 0; i < count; i++) {
            Play(gun, (int)(at * K.SR), rate * Between(0.97, 1.03), gain * Between(0.8, 1.1), muffle);
            at += gap > 0 ? gap * Between(0.96, 1.04) : Between(0.25, 0.7);
        }
        nextGun = (int)(K.SR * (at + (Rng.U() < 0.2 ? Between(3, 5) : Between(0.3, 2.2)))); // sometimes it goes quiet for a moment
    }

    void Shout() {
        int count = Rng.U() < 0.35 ? 2 : 1; double at = 0; // sometimes somebody answers
        for (int i = 0; i < count; i++) {
            int pick; do pick = (int)(Rng.U() * shouts.Length); while (recent.Contains(pick));
            recent.Enqueue(pick); if (recent.Count > Math.Min(6, shouts.Length - 1)) recent.Dequeue(); // don't repeat the last few
            double far = Rng.U(); Play(shouts[pick], (int)(at * K.SR), Between(0.94, 1.08), (0.95 - 0.5 * far) * people, 0.5 - 0.3 * far, true);
            at += shouts[pick].Length / (double)K.SR + Between(0.2, 0.9);
        }
        nextShout = (int)(K.SR * (at + Between(1.5, 6)));
    }

    public override void Run(double[] x, Ctx c) {
        int n = x.Length; Array.Clear(bus, 0, n); Array.Clear(farBus, 0, n);
        if (people > 0 && shouts.Length > 0 && (nextShout -= n) <= 0) Shout();
        if ((nextGun -= n) <= 0) Gunfire();
        if ((nextBoom -= n) <= 0) {
            double far = Rng.U(); Play(booms[(int)(Rng.U() * booms.Length)], 0, Between(0.75, 1.2), 1.5 - 0.9 * far, 0.6 - 0.4 * far);
            nextBoom = (int)(K.SR * Between(5, 12));
        }
        for (int v = voices.Count - 1; v >= 0; v--) {
            Voice a = voices[v]; int i = 0; double[] to = a.Far ? farBus : bus;
            if (a.Delay >= n) { a.Delay -= n; continue; }
            i = a.Delay; a.Delay = 0;
            for (; i < n && a.Pos < a.Wav.Length - 1; i++, a.Pos += a.Rate) {
                int p = (int)a.Pos; double f = a.Pos - p, s = a.Wav[p] * (1 - f) + a.Wav[p + 1] * f;
                a.Low += (s - a.Low) * a.Muffle; to[i] += a.Low * a.Gain;
            }
            if (a.Pos >= a.Wav.Length - 1) voices.RemoveAt(v);
        }
        if ((engineWait -= n) <= 0) { engineWait = (int)(K.SR * Between(3, 8)); engineTo = Rng.U() < 0.4 ? 0 : Between(0.3, 1); rpm = Between(17, 27); } // a vehicle comes and goes
        for (int i = 0; i < n; i++) {
            engine += (engineTo - engine) * 0.00001; crank += rpm / K.SR; if (crank >= 1) crank -= 1;
            double chug = (1 - crank) * (1 - crank);
            bus[i] += engineLow.Next(Rng.N()) * (0.25 + chug) * engine * 0.75;
        }
        for (int i = 0; i < n; i++) farBus[i] = farHp.Next(farBus[i]);
        valley.Run(bus, c); hills.Run(farBus, c);
        for (int i = 0; i < n; i++) x[i] += (bus[i] + farBus[i]) * level;
    }
}
