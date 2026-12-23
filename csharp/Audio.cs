// Windows audio (WASAPI shared mode): mic in -> filter -> headphones and/or virtual cable.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator {
    void EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection c);
    void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice d);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { void GetCount(out uint n); void Item(uint i, out IMMDevice d); }
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice {
    void Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    void OpenPropertyStore(int access, out IPropertyStore s);
}
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore { void GetCount(out uint n); void GetAt(uint i, out PropKey k); void GetValue(ref PropKey k, out PropVariant v); }
[StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Fmt; public int Pid; }
[StructLayout(LayoutKind.Sequential)] struct PropVariant { public short Vt, R1, R2, R3; public IntPtr P, P2; }
[ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient {
    void Initialize(int share, uint flags, long dur, long period, ref WaveFormat f, IntPtr session);
    void GetBufferSize(out uint n); void GetStreamLatency(out long l); void GetCurrentPadding(out uint n);
    void IsFormatSupported(int share, ref WaveFormat f, IntPtr closest); void GetMixFormat(out IntPtr f);
    void GetDevicePeriod(out long d, out long m); void Start(); void Stop(); void Reset(); void SetEventHandle(IntPtr h);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
}
[ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient {
    void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong pos, out ulong qpc);
    void ReleaseBuffer(uint frames); void GetNextPacketSize(out uint n);
}
[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioRenderClient { void GetBuffer(uint frames, out IntPtr data); void ReleaseBuffer(uint frames, uint flags); }
[StructLayout(LayoutKind.Sequential, Pack = 2)]
struct WaveFormat {
    public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra;
    public static WaveFormat Float(int ch) {
        return new WaveFormat { Tag = 3, Channels = (short)ch, Rate = K.SR, Bytes = K.SR * 4 * ch, Align = (short)(4 * ch), Bits = 32 };
    }
}

static class Devices {
    public const string Default = "Windows default", None = "(nobody - off)";
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);
    static IMMDeviceEnumerator Enumerator() { return (IMMDeviceEnumerator)new MMDeviceEnumerator(); }
    static string Name(IMMDevice d) {
        IPropertyStore s; d.OpenPropertyStore(0, out s);
        var k = new PropKey { Fmt = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Pid = 14 };
        PropVariant v; s.GetValue(ref k, out v);
        string n = Marshal.PtrToStringUni(v.P); PropVariantClear(ref v);
        return n ?? "?";
    }
    static List<KeyValuePair<string, IMMDevice>> All(bool mic) {
        var list = new List<KeyValuePair<string, IMMDevice>>(); IMMDeviceCollection c; uint n;
        Enumerator().EnumAudioEndpoints(mic ? 1 : 0, 1, out c); c.GetCount(out n);
        for (uint i = 0; i < n; i++) { IMMDevice d; c.Item(i, out d); list.Add(new KeyValuePair<string, IMMDevice>(Name(d), d)); }
        return list;
    }
    public static List<string> Names(bool mic) { return All(mic).ConvertAll(p => p.Key); }
    public static IMMDevice Find(string name, bool mic) {
        if (name == Default) {
            IMMDevice d;
            try { Enumerator().GetDefaultAudioEndpoint(mic ? 1 : 0, 0, out d); }
            catch (COMException) { throw new Exception("Windows has no " + (mic ? "microphone" : "speaker")); }
            return d;
        }
        foreach (var p in All(mic)) if (p.Key == name) return p.Value;
        throw new Exception("Device not found: " + name);
    }
}

// One open stream. Windows converts to and from our 48 kHz float format.
class WasapiStream : IDisposable {
    const int Cushion = 960, Max = 2400; // 20 ms safety cushion, skip ahead beyond 50 ms
    readonly IAudioClient client; readonly IAudioRenderClient render; public readonly IAudioCaptureClient In;
    public int Gaps; bool started; readonly float[] tmp = new float[(K.BLOCK + Cushion) * 2];

    public WasapiStream(IMMDevice d, bool mic, EventWaitHandle ev) {
        Guid iid = typeof(IAudioClient).GUID; object o;
        d.Activate(ref iid, 23, IntPtr.Zero, out o); client = (IAudioClient)o;
        WaveFormat f = WaveFormat.Float(mic ? 1 : 2);
        client.Initialize(0, 0x88000000u | (mic ? 0x40000u : 0u), 1000000, 0, ref f, IntPtr.Zero); // auto-convert + events
        iid = mic ? typeof(IAudioCaptureClient).GUID : typeof(IAudioRenderClient).GUID;
        client.GetService(ref iid, out o);
        if (mic) { In = (IAudioCaptureClient)o; client.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle()); }
        else render = (IAudioRenderClient)o;
        client.Start();
    }
    public int Padding() { uint p; client.GetCurrentPadding(out p); return (int)p; }
    public void Play(double[] y, double vol) {
        int pad = Padding(), lead = 0;
        if (pad > Max) return; // the two sound devices drifted apart: drop one 10 ms block
        if (pad == 0) { lead = Cushion; if (started) Gaps++; started = true; }
        Array.Clear(tmp, 0, lead * 2);
        for (int i = 0; i < y.Length; i++) tmp[(lead + i) * 2] = tmp[(lead + i) * 2 + 1] = (float)(y[i] * vol);
        IntPtr p; uint n = (uint)(lead + y.Length);
        render.GetBuffer(n, out p); Marshal.Copy(tmp, 0, p, (int)n * 2); render.ReleaseBuffer(n, 0);
    }
    public void Idle() { started = false; }
    public void Dispose() { try { client.Stop(); } catch (Exception) { } Marshal.ReleaseComObject(client); }
}

class Engine {
    public volatile Chain Chain = new Chain(""); public volatile bool Hear; public volatile float Gain = 1, Volume = 1, Level;
    public volatile string Error; public volatile int Blocks, Gaps, Queue;
    public readonly VoiceShift Changer = new VoiceShift(0, 0, 0, 0, -1); public volatile bool ChangeVoice; double changed; readonly double[] other = new double[K.BLOCK]; // your voice before any filter
    public volatile bool RemoveNoise, EvenOut, Previewing; public volatile int HoldKey; // key code: filter only while held, 0 = always
    readonly Denoiser denoiser = new Denoiser(); readonly Leveler leveler = new Leveler(); readonly Limiter limiter = new Limiter(); readonly Biquad rumble = new Biquad("hp", 70); Chain last; double wet = 1; readonly double[] dry = new double[K.BLOCK], fadeOut = new double[K.BLOCK];
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    Thread thread; volatile bool quit;
    public bool Running { get { return thread != null && thread.IsAlive; } }
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristics(string task, ref int idx);

    public void Start(string mic, string mon, string cable) {
        Stop(); Error = null; quit = false; Blocks = Gaps = 0;
        thread = new Thread(() => Loop(mic, mon, cable)); thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.MTA); thread.Start();
    }
    public void Stop() { quit = true; if (thread != null) thread.Join(1000); thread = null; Level = 0; }

    void Loop(string micName, string monName, string cableName) {
        WasapiStream mic = null, mon = null, cab = null; int idx = 0;
        try {
            AvSetMmThreadCharacteristics("Pro Audio", ref idx);
            using (var ev = new AutoResetEvent(false)) {
                mon = new WasapiStream(Devices.Find(monName, false), false, null);
                if (cableName != Devices.None) cab = new WasapiStream(Devices.Find(cableName, false), false, null);
                mic = new WasapiStream(Devices.Find(micName, true), true, ev);
                double[] x = new double[K.BLOCK]; float[] inb = new float[0]; int k = 0;
                while (!quit) {
                    ev.WaitOne(200);
                    for (;;) {
                        uint avail; mic.In.GetNextPacketSize(out avail);
                        if (avail == 0) break;
                        IntPtr p; uint n, flags; ulong a, b; mic.In.GetBuffer(out p, out n, out flags, out a, out b);
                        if (inb.Length < n) inb = new float[n];
                        if ((flags & 2) != 0) Array.Clear(inb, 0, (int)n); else Marshal.Copy(p, inb, 0, (int)n);
                        mic.In.ReleaseBuffer(n);
                        for (int i = 0; i < n; i++) {
                            x[k++] = inb[i] * Gain;
                            if (k < x.Length) continue;
                            k = 0; Process(x, mon, cab);
                        }
                    }
                }
            }
        }
        catch (COMException e) {
            Error = (uint)e.ErrorCode == 0x88890004 ? "An audio device was disconnected." : string.Format("Audio error 0x{0:X8}", e.ErrorCode);
        }
        catch (Exception e) { Error = e.Message; }
        finally { foreach (var s in new[] { mic, mon, cab }) if (s != null) s.Dispose(); Level = 0; }
    }

    void Process(double[] x, WasapiStream mon, WasapiStream cab) {
        for (int i = 0; i < x.Length; i++) x[i] = rumble.Next(x[i]); // desk bumps and breath thumps
        if (RemoveNoise) denoiser.Run(x);
        if (EvenOut) leveler.Run(x);
        double to = ChangeVoice ? 1 : 0;
        if (to + changed > 0) { // also active for Clean and while the hold key is up
            Array.Copy(x, other, x.Length); Changer.Run(other, null);
            for (int i = 0; i < x.Length; i++) { double g = changed + (to - changed) * i / x.Length; x[i] = x[i] * (1 - g) + other[i] * g; }
            changed = to;
        }
        Array.Copy(x, dry, x.Length); Array.Copy(x, fadeOut, x.Length);
        Chain now = Chain; now.Run(x);
        if (last != null && last != now) { last.Run(fadeOut); for (int i = 0; i < x.Length; i++) { double g = (double)i / x.Length; x[i] = x[i] * g + fadeOut[i] * (1 - g); } } // no click when switching
        last = now;
        double want = HoldKey == 0 || (GetAsyncKeyState(HoldKey) & 0x8000) != 0 ? 1 : 0, step = (want - wet) / x.Length;
        if (want != 1 || wet != 1) for (int i = 0; i < x.Length; i++) { double g = wet + step * (i + 1); x[i] = x[i] * g + dry[i] * (1 - g); }
        wet = want; limiter.Run(x);
        double peak = 0; foreach (double v in x) peak = Math.Max(peak, Math.Abs(v));
        Level = (float)Math.Max(Level * 0.9, peak); Blocks++;
        if (Hear && !Previewing) { mon.Play(x, Volume); Gaps = mon.Gaps; Queue = mon.Padding(); } else mon.Idle();
        if (cab != null) cab.Play(x, 1);
    }
}
