// Plays a filter's sample: a clean voice clip sent through the real filter, so you hear exactly what the filter does.
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

static class Samples {
    static string Folder() {
        string dir = AppDomain.CurrentDomain.BaseDirectory, near = Path.Combine(dir, "samples");
        return Directory.Exists(near) ? near : Path.Combine(dir, "..", "samples");
    }
    // "Army Radio" -> samples\Army_Radio.wav. Your own filters use samples\_default.wav.
    public static string Find(string filter) {
        string own = Path.Combine(Folder(), Regex.Replace(filter, @"[^\w-]+", "_") + ".wav"), any = Path.Combine(Folder(), "_default.wav");
        return File.Exists(own) ? own : File.Exists(any) ? any : null;
    }

    // Reads a 16-bit WAV of any rate as 48 kHz mono.
    public static double[] Load(string path) {
        using (var r = new BinaryReader(File.OpenRead(path))) {
            if (new string(r.ReadChars(4)) != "RIFF") throw new Exception("not a WAV file");
            r.ReadInt32(); r.ReadChars(4); int ch = 1, rate = K.SR, bits = 16;
            while (true) {
                string id = new string(r.ReadChars(4)); int len = r.ReadInt32();
                if (id == "fmt ") { r.ReadInt16(); ch = r.ReadInt16(); rate = r.ReadInt32(); r.ReadInt32(); r.ReadInt16(); bits = r.ReadInt16(); r.ReadBytes(len - 16); }
                else if (id == "data") {
                    if (bits != 16) throw new Exception("the WAV file must be 16-bit");
                    len = (int)Math.Min(len, r.BaseStream.Length - r.BaseStream.Position);
                    byte[] raw = r.ReadBytes(len); double[] x = new double[len / 2 / ch];
                    for (int i = 0; i < x.Length; i++) { for (int c = 0; c < ch; c++) x[i] += BitConverter.ToInt16(raw, 2 * (i * ch + c)); x[i] /= 32768.0 * ch; }
                    return rate == K.SR ? x : Resample(x, rate);
                } else r.ReadBytes(len + (len & 1));
            }
        }
    }
    static double[] Resample(double[] x, int rate) { // windowed sinc, 32 points
        double[] y = new double[(int)((long)x.Length * K.SR / rate)]; double cut = Math.Min(1, (double)K.SR / rate);
        for (int i = 0; i < y.Length; i++) {
            double pos = (double)i * rate / K.SR, sum = 0; int c = (int)pos;
            for (int k = Math.Max(0, c - 15); k <= Math.Min(x.Length - 1, c + 16); k++) {
                double t = pos - k, w = 1 - t * t / 272; if (w <= 0) continue;
                sum += x[k] * w * w * (Math.Abs(t) < 1e-9 ? cut : Math.Sin(Math.PI * cut * t) / (Math.PI * t));
            }
            y[i] = sum;
        }
        return y;
    }
}

class Preview {
    volatile bool stop; public volatile bool Playing = true; public volatile string Error;

    public Preview(string file, string spec, double strength, VoiceShift voice, string device, double volume) {
        var t = new Thread(() => Run(file, spec, strength, voice, device, volume)); t.IsBackground = true; t.SetApartmentState(ApartmentState.MTA); t.Start();
    }
    public void Stop() { stop = true; }

    void Run(string file, string spec, double strength, VoiceShift voice, string device, double volume) {
        WasapiStream o = null;
        try {
            double[] clip = Samples.Load(file), x = new double[K.BLOCK]; var chain = new Chain(spec, strength); var limiter = new Limiter();
            o = new WasapiStream(Devices.Find(device, false), false, null);
            const int lead = 10, tail = 130; // blocks of 10 ms: let the filter settle first, and let echoes ring out
            int blocks = clip.Length / K.BLOCK + 1, left = lead + blocks + tail; double g = 1;
            for (int b = 0; left > 0; b++, left--) {
                Array.Clear(x, 0, x.Length); int from = (b - lead) * K.BLOCK;
                if (from >= 0 && from < clip.Length) Array.Copy(clip, from, x, 0, Math.Min(K.BLOCK, clip.Length - from));
                if (voice != null) voice.Run(x, null);
                chain.Run(x); limiter.Run(x);
                double to = stop ? 0 : Math.Min(1, left / 40.0); // fade out the end, or quickly when stopped
                for (int i = 0; i < x.Length; i++) x[i] *= g + (to - g) * i / x.Length;
                g = to;
                while (o.Padding() > 1440) Thread.Sleep(3);
                o.Play(x, volume);
                if (stop) break;
            }
            for (int i = 0; i < 100 && o.Padding() > 0; i++) Thread.Sleep(3);
        } catch (Exception e) { Error = "Can't play the sample: " + e.Message; }
        finally { if (o != null) o.Dispose(); Playing = false; }
    }
}
