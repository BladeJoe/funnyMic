// FunnyMic: tray icon, window, hotkeys, settings.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

class MainForm : Form {
#if TEST
    const string Build = " test"; // a test build can run next to the real app
#else
    const string Build = "";
#endif
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly Engine eng = new Engine();
    readonly List<KeyValuePair<string, string>> filters = Filters.Load();
    readonly List<string> order = new List<string>(), favorites = new List<string>(); // order = list as shown, favorites first
    readonly SortedDictionary<string, string> games = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> cfg = new Dictionary<string, string>();
    readonly string cfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
    readonly Button power = new Button(), play = new Button(), use = new Button(), star = new Button(), gamesBtn = new Button(); readonly ListBox list = new ListBox();
    readonly CheckBox hear = new CheckBox(), denoise = new CheckBox(), level = new CheckBox(), hold = new CheckBox(), autostart = new CheckBox();
    readonly TrackBar vPitch = new TrackBar(), vBody = new TrackBar(), vRasp = new TrackBar(), strength = new TrackBar(), boost = new TrackBar(), vol = new TrackBar();
    readonly ComboBox voice = new ComboBox(), holdKey = new ComboBox(), mic = new ComboBox(), mon = new ComboBox(), cab = new ComboBox();
    readonly ProgressBar meter = new ProgressBar(); readonly Label status = new Label(), strengthText = new Label();
    readonly NotifyIcon tray = new NotifyIcon(); readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Icon iconOn = MakeIcon(true), iconOff = MakeIcon(false);
    readonly ToolStripMenuItem miOn, miHear, miFilter;
    bool quitting, hotkeysOk = true, loading = true, wasOn, startHidden; int ticks, retries;
    string current, saved = "", activeGame, beforeGame; // current = the active filter; the list selection is only for browsing
    Preview preview; int previewAt; string problem; Font bold;

    static readonly KeyValuePair<string, int>[] HoldKeys = {
        Key("Mouse 4 (side, back)", 5), Key("Mouse 5 (side, forward)", 6), Key("Middle mouse", 4), Key("Left Alt", 0xA4), Key("Left Ctrl", 0xA2), Key("Left Shift", 0xA0),
        Key("Caps Lock", 0x14), Key("B", 'B'), Key("C", 'C'), Key("G", 'G'), Key("T", 'T'), Key("V", 'V'), Key("X", 'X'), Key("Z", 'Z'),
        Key("F6", 0x75), Key("F7", 0x76), Key("F8", 0x77), Key("F9", 0x78), Key("F10", 0x79) };
    class VoicePreset { public string Name; public int Pitch, Body, Rasp; }
    static readonly VoicePreset[] Voices = {
        Preset("My real voice", 0, 0, 0), Preset("Somebody else", -3, -2, 0), Preset("Deep voice", -4, 3, 0), Preset("Big tough guy", -7, 5, 25), Preset("Old and rough", -1, -1, 45),
        Preset("Teenager", 4, -2, 0), Preset("Woman", 8, -3, 0), Preset("Little kid", 11, -5, 0) };
    static VoicePreset Preset(string name, int pitch, int body, int rasp) { return new VoicePreset { Name = name, Pitch = pitch, Body = body, Rasp = rasp }; }
    static KeyValuePair<string, int> Key(string name, int code) { return new KeyValuePair<string, int>(name, code); }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, int mod, int vk);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    string Get(string k, string d) { string v; return cfg.TryGetValue(k, out v) ? v : d; }

    public MainForm(bool inTray) {
        startHidden = inTray;
        if (File.Exists(cfgPath))
            foreach (string l in File.ReadAllLines(cfgPath)) {
                int i = l.IndexOf('='); if (i < 1) continue;
                string k = l.Substring(0, i), v = l.Substring(i + 1);
                if (k.StartsWith("game.")) games[k.Substring(5)] = v; else cfg[k] = v;
            }
        current = Get("filter", ""); if (!filters.Exists(f => f.Key == current)) current = filters[0].Key;
        foreach (string f in Get("favorites", "").Split('|')) if (filters.Exists(x => x.Key == f)) favorites.Add(f);

        Text = "FunnyMic" + Build; Icon = iconOff; Font = new Font("Segoe UI", 9);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(700, 612); bold = new Font("Segoe UI", 10, FontStyle.Bold);

        power.SetBounds(12, 12, 676, 44); power.Font = new Font("Segoe UI", 14, FontStyle.Bold); power.ForeColor = Color.White;
        power.FlatStyle = FlatStyle.Flat; power.FlatAppearance.BorderSize = 0; power.Click += delegate { Toggle(); };
        list.SetBounds(12, 66, 236, 406); list.IntegralHeight = false; list.Font = new Font("Segoe UI", 10);
        list.DrawMode = DrawMode.OwnerDrawFixed; list.DrawItem += DrawFilter;
        list.SelectedIndexChanged += delegate { if (!loading) { QueuePreview(); Draw(); } };
        list.MouseClick += delegate { QueuePreview(); }; // click again to hear it again
        list.MouseDoubleClick += (s, e) => { if (list.IndexFromPoint(e.Location) >= 0) Use(); };
        list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { Use(); e.Handled = e.SuppressKeyPress = true; } };
        play.SetBounds(12, 478, 115, 28); play.Click += delegate { if (Previewing) StopPreview(); else StartPreview(); Draw(); };
        star.SetBounds(133, 478, 115, 28); star.Click += delegate { string f = Selected; if (!favorites.Remove(f)) favorites.Add(f); FillList(f); Draw(); };
        use.SetBounds(12, 512, 236, 36); use.Font = bold; use.FlatStyle = FlatStyle.Flat; use.FlatAppearance.BorderSize = 0; use.ForeColor = Color.White; use.Click += delegate { Use(); };

        Check(hear, "Hear myself (use headphones)", 66, 420, "hear"); Check(denoise, "Remove background noise", 92, 420, "denoise");
        Check(level, "Even out my volume (same loudness if you whisper or shout)", 118, 420, "level", "1");
        Check(hold, "Filter only while I hold", 144, 170, "hold");
        holdKey.DropDownStyle = ComboBoxStyle.DropDownList; holdKey.SetBounds(438, 143, 250, 24);
        foreach (var k in HoldKeys) holdKey.Items.Add(k.Key);
        holdKey.SelectedItem = Get("holdkey", HoldKeys[0].Key); if (holdKey.SelectedIndex < 0) holdKey.SelectedIndex = 0;
        holdKey.SelectedIndexChanged += delegate { Apply(); }; Controls.Add(holdKey);
        autostart.Checked = ReadAutostart(); autostart.Text = "Start with Windows, hidden in the tray"; autostart.SetBounds(264, 170, 420, 24);
        autostart.CheckedChanged += delegate { WriteAutostart(); }; Controls.Add(autostart);

        AddLabel("My voice", 202); voice.DropDownStyle = ComboBoxStyle.DropDownList; voice.SetBounds(394, 202, 294, 24); Controls.Add(voice);
        foreach (var v in Voices) voice.Items.Add(v.Name); voice.Items.Add("Custom (move the sliders)");
        VoiceSlider(vPitch, "    Pitch", 230, -12, 12, "voicepitch"); VoiceSlider(vBody, "    Body size", 258, -8, 8, "voicebody"); VoiceSlider(vRasp, "    Roughness", 286, 0, 80, "voicerasp");
        voice.SelectedIndexChanged += delegate { // a ready-made voice just moves the sliders
            if (loading || voice.SelectedIndex >= Voices.Length) return;
            var v = Voices[voice.SelectedIndex]; loading = true; vPitch.Value = v.Pitch; vBody.Value = v.Body; vRasp.Value = v.Rasp; loading = false; Apply(); QueuePreview(); Draw();
        };
        Slider(strength, "Filter strength", 318, 150, Get("strength", "100"), 250); strength.ValueChanged += delegate { Rebuild(); Draw(); };
        strengthText.SetBounds(642, 321, 50, 20); Controls.Add(strengthText);
        Slider(boost, "Mic boost", 346, 30, Get("boost", "0"), 296); Slider(vol, "Headphone volume", 374, 100, Get("volume", "80"), 296);
        Combo(mic, "Microphone", 408, true, Devices.Default, Get("mic", Devices.Default));
        Combo(mon, "Headphones", 436, false, Devices.Default, Get("monitor", Devices.Default));
        string c = Get("cable", Devices.None);
        if (c == Devices.None) c = Devices.Names(false).Find(n => n.ToLower().Contains("cable input")) ?? c;
        Combo(cab, "Send voice to", 464, false, Devices.None, c);
        gamesBtn.SetBounds(262, 498, 426, 28); gamesBtn.Click += delegate {
            using (var g = new GamesForm(games, filters.ConvertAll(f => f.Key), Selected)) g.ShowDialog(this);
            activeGame = null; Draw();
        };
        meter.SetBounds(262, 536, 426, 12); status.SetBounds(12, 558, 676, 52);
        Controls.AddRange(new Control[] { power, list, play, star, use, gamesBtn, meter, status });

        miOn = new ToolStripMenuItem("Microphone on", null, delegate { Toggle(); });
        miHear = new ToolStripMenuItem("Hear myself", null, delegate { hear.Checked = !hear.Checked; });
        miFilter = new ToolStripMenuItem("Filter");
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open FunnyMic", null, delegate { Open(); });
        menu.Items.AddRange(new ToolStripItem[] { miOn, miHear, miFilter, new ToolStripSeparator() });
        menu.Items.Add("Quit", null, delegate { quitting = true; Close(); });
        menu.Opening += delegate {
            miOn.Checked = eng.Running; miHear.Checked = hear.Checked;
            foreach (ToolStripMenuItem i in miFilter.DropDownItems) i.Checked = (string)i.Tag == current;
        };
        tray.ContextMenuStrip = menu; tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Open(); };

        string keys = "MHN";
        for (int i = 0; i < 3; i++) hotkeysOk &= RegisterHotKey(Handle, i + 1, 0x4003, keys[i]); // ctrl+alt, no repeat
        FillList(current); loading = false; Apply(); Pick(current); tray.Visible = true;
        if (inTray && Get("on", "0") == "1") { retries = 10; StartAudio(); Draw(); } // sound devices can be late right after login
        timer.Interval = 40; timer.Tick += delegate { Tick(); }; timer.Start();
    }

    protected override void SetVisibleCore(bool value) { // --tray: stay hidden until opened from the tray
        if (startHidden) { startHidden = false; value = false; }
        base.SetVisibleCore(value);
    }

    void Check(CheckBox c, string text, int y, int w, string key, string initial = "0") {
        c.SetBounds(264, y, w, 24); c.Text = text; c.Checked = Get(key, initial) == "1"; c.CheckedChanged += delegate { Apply(); }; Controls.Add(c);
    }
    void AddLabel(string text, int y) { var l = new Label(); l.Text = text; l.SetBounds(262, y + 3, 126, 20); Controls.Add(l); }
    void Slider(TrackBar t, string text, int y, int max, string val, int width) {
        AddLabel(text, y); t.AutoSize = false; t.SetBounds(388, y, width, 28); t.Maximum = max; t.TickStyle = TickStyle.None;
        int v; t.Value = int.TryParse(val, out v) ? Math.Max(0, Math.Min(max, v)) : 0;
        t.ValueChanged += delegate { Apply(); }; Controls.Add(t);
    }
    void VoiceSlider(TrackBar t, string text, int y, int min, int max, string key) {
        AddLabel(text, y); t.AutoSize = false; t.SetBounds(388, y, 250, 28); t.Minimum = min; t.Maximum = max; t.TickStyle = TickStyle.None;
        int v; t.Value = int.TryParse(Get(key, "0"), out v) ? Math.Max(min, Math.Min(max, v)) : 0; Controls.Add(t);
        var l = new Label(); l.SetBounds(642, y + 3, 50, 20); Controls.Add(l); Action show = () => l.Text = t.Value > 0 && min < 0 ? "+" + t.Value : t.Value.ToString(); show();
        t.ValueChanged += delegate { show(); Apply(); };
    }
    VoiceShift SampleVoice() { return eng.ChangeVoice ? new VoiceShift(vPitch.Value, -vBody.Value, vRasp.Value / 100.0, 0, -1) : null; }
    void Combo(ComboBox c, string text, int y, bool isMic, string extra, string val) {
        AddLabel(text, y); c.DropDownStyle = ComboBoxStyle.DropDownList; c.SetBounds(394, y, 294, 24);
        c.Items.Add(extra); foreach (string n in Devices.Names(isMic)) c.Items.Add(n);
        if (!c.Items.Contains(val)) c.Items.Add(val);
        c.SelectedItem = val;
        c.DropDown += delegate { foreach (string n in Devices.Names(isMic)) if (!c.Items.Contains(n)) c.Items.Add(n); };
        c.SelectedIndexChanged += delegate { if (loading) return; if (eng.Running) StartAudio(); Draw(); };
        Controls.Add(c);
    }

    string Selected { get { return list.SelectedIndex < 0 ? current : order[list.SelectedIndex]; } }
    bool Previewing { get { return preview != null && preview.Playing; } }
    void QueuePreview() { if (!loading && !eng.Running) previewAt = ticks + 4; } // never by itself while the mic is on. Waits a moment, so a double-click or arrow keys don't start lots of samples
    void StartPreview() {
        StopPreview(); string name = Selected, file = Samples.Find(name);
        if (file == null) { problem = "The samples folder is missing, so there is nothing to play."; Draw(); return; }
        problem = null; preview = new Preview(file, filters.Find(f => f.Key == name).Value, strength.Value / 100.0, SampleVoice(), mon.Text, vol.Value / 100.0);
        eng.Previewing = true;
    }
    void StopPreview() { previewAt = 0; if (preview != null) preview.Stop(); }
    void Use() { StopPreview(); Pick(Selected); }

    void DrawFilter(object s, DrawItemEventArgs e) {
        e.DrawBackground(); if (e.Index < 0 || e.Index >= order.Count) return;
        string name = order[e.Index]; bool active = name == current, sel = (e.State & DrawItemState.Selected) != 0; var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix;
        if (active) using (var b = new SolidBrush(Color.FromArgb(40, 160, 90))) e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Y, Math.Max(3, e.Bounds.Height / 5), e.Bounds.Height);
        var r = new Rectangle(e.Bounds.X + e.Bounds.Height / 3, e.Bounds.Y, e.Bounds.Width, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, (string)list.Items[e.Index], active ? bold : list.Font, r, sel ? SystemColors.HighlightText : SystemColors.WindowText, flags);
    }

    void FillList(string select) { // favorites first, in the window and in the tray menu
        bool was = loading; loading = true;
        order.Clear(); foreach (var f in filters) if (favorites.Contains(f.Key)) order.Add(f.Key);
        foreach (var f in filters) if (!favorites.Contains(f.Key)) order.Add(f.Key);
        list.BeginUpdate(); list.Items.Clear(); miFilter.DropDownItems.Clear();
        foreach (string n in order) {
            string name = n, shown = favorites.Contains(n) ? "★ " + n : n; list.Items.Add(shown);
            var mi = new ToolStripMenuItem(shown, null, delegate { Pick(name); }); mi.Tag = name; miFilter.DropDownItems.Add(mi);
        }
        list.ItemHeight = TextRenderer.MeasureText("Ag", bold).Height + 2; list.SelectedIndex = order.IndexOf(select); list.EndUpdate(); loading = was;
    }

    static bool ReadAutostart() {
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true)) {
            if (k == null || k.GetValue("FunnyMic") == null) return false;
            k.SetValue("FunnyMic", "\"" + Application.ExecutablePath + "\" --tray"); return true; // keeps working if the folder was moved
        }
    }
    void WriteAutostart() {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            if (autostart.Checked) k.SetValue("FunnyMic", "\"" + Application.ExecutablePath + "\" --tray"); else k.DeleteValue("FunnyMic", false);
    }

    void Open() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    void StartAudio() { Pick(current); eng.Start(mic.Text, mon.Text, cab.Text); }
    void Toggle() { retries = 0; if (eng.Running) eng.Stop(); else { StopPreview(); StartAudio(); } Draw(); }
    void Pick(string name) {
        if (loading) return;
        current = name; Rebuild();
        int i = order.IndexOf(name); if (list.SelectedIndex != i) { loading = true; list.SelectedIndex = i; loading = false; }
        Draw();
    }
    void Rebuild() { if (!loading) eng.Chain = new Chain(filters.Find(f => f.Key == current).Value, strength.Value / 100.0); }
    void Apply() {
        if (loading) return;
        eng.Changer.Set(vPitch.Value, -vBody.Value, vRasp.Value / 100.0); eng.ChangeVoice = vPitch.Value != 0 || vBody.Value != 0 || vRasp.Value != 0; // a bigger body has lower resonances
        int known = Array.FindIndex(Voices, v => v.Pitch == vPitch.Value && v.Body == vBody.Value && v.Rasp == vRasp.Value); loading = true; voice.SelectedIndex = known >= 0 ? known : Voices.Length; loading = false;
        eng.Hear = hear.Checked; eng.RemoveNoise = denoise.Checked; eng.EvenOut = level.Checked; eng.HoldKey = hold.Checked ? HoldKeys[holdKey.SelectedIndex].Value : 0;
        eng.Gain = (float)Math.Pow(10, boost.Value / 20.0); eng.Volume = vol.Value / 100f;
    }
    void Draw() {
        bool on = wasOn = eng.Running;
        power.Text = on ? "ON  -  " + current : "OFF  -  click to turn on";
        power.BackColor = on ? Color.FromArgb(40, 160, 90) : Color.FromArgb(119, 119, 119);
        bool used = Selected == current; list.Invalidate();
        star.Text = favorites.Contains(Selected) ? "\u2605 Unfavorite" : "\u2606 Favorite"; play.Text = Previewing ? "\u25A0 Stop" : "\u25B6 Play sample";
        use.Text = used ? "\u2714 In use" : "Use this filter"; use.BackColor = used ? Color.FromArgb(119, 119, 119) : Color.FromArgb(0, 103, 192);
        gamesBtn.Text = games.Count == 0 ? "Filter per game..." : "Filter per game... (" + games.Count + ")";
        strengthText.Text = strength.Value + "%";
        tray.Icon = Icon = on ? iconOn : iconOff;
        string s = "FunnyMic: " + (on ? current : "OFF"); tray.Text = s.Length > 63 ? s.Substring(0, 63) : s;
        status.Text = (eng.Error ?? problem ?? (cab.Text == Devices.None
                ? "Games can't hear the filter yet: install a virtual cable and pick it in 'Send voice to' (see README)."
                : "In your game or Discord, choose 'CABLE Output' as the microphone."))
            + (hotkeysOk ? "\nCtrl+Alt+M on/off     Ctrl+Alt+H hear myself     Ctrl+Alt+N next filter" : "\nSome hotkeys are used by another app.");
    }

    void Tick() {
        int level = (int)Math.Min(100, eng.Level * 100); if (meter.Value != level) meter.Value = level;
        if (eng.Running != wasOn) Draw();
        ticks++;
        if (previewAt > 0 && ticks >= previewAt) { previewAt = 0; StartPreview(); }
        if (eng.Previewing != Previewing || (Previewing && play.Text[0] != '\u25A0')) { eng.Previewing = Previewing; if (!Previewing && preview != null) problem = preview.Error; Draw(); }
        if (retries > 0 && ticks % 75 == 0) { if (eng.Running) retries = 0; else { retries--; StartAudio(); Draw(); } }
        if (ticks % 25 == 0 && games.Count > 0) CheckGame();
        if (ticks % 125 == 0) Save(); // so nothing is lost if the PC crashes
    }
    void CheckGame() {
        string front = Programs.InFront(), filter;
        if (front != activeGame && games.TryGetValue(front, out filter) && filters.Exists(f => f.Key == filter)) {
            if (beforeGame == null) beforeGame = current;
            activeGame = front; Pick(filter);
        } else if (beforeGame != null && (activeGame == null || !Programs.IsRunning(activeGame))) {
            string back = beforeGame; activeGame = beforeGame = null; Pick(back);
        }
    }

    void Save() {
        var s = new StringBuilder();
        Action<string, object> add = (k, v) => s.Append(k).Append('=').Append(v).Append("\r\n");
        add("filter", beforeGame ?? current); add("on", eng.Running || retries > 0 ? 1 : 0); add("hear", hear.Checked ? 1 : 0); add("denoise", denoise.Checked ? 1 : 0); add("level", level.Checked ? 1 : 0);
        add("hold", hold.Checked ? 1 : 0); add("holdkey", holdKey.Text); add("voicepitch", vPitch.Value); add("voicebody", vBody.Value); add("voicerasp", vRasp.Value); add("strength", strength.Value); add("boost", boost.Value); add("volume", vol.Value);
        add("mic", mic.Text); add("monitor", mon.Text); add("cable", cab.Text); add("favorites", string.Join("|", favorites));
        foreach (var g in games) add("game." + g.Key, g.Value);
        if (s.ToString() == saved) return;
        try { File.WriteAllText(cfgPath, saved = s.ToString()); } catch (Exception) { } // read-only folder: just don't remember settings
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x312) {
            int id = (int)m.WParam;
            if (id == 1) Toggle(); else if (id == 2) hear.Checked = !hear.Checked; else Pick(order[(order.IndexOf(current) + 1) % order.Count]);
        }
        base.WndProc(ref m);
    }
    protected override void OnFormClosing(FormClosingEventArgs e) {
        if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; } // X hides to the tray
        timer.Stop(); Save(); StopPreview(); eng.Stop(); tray.Visible = false;
        base.OnFormClosing(e);
    }

    static Icon MakeIcon(bool on) {
        using (var b = new Bitmap(32, 32)) using (var g = Graphics.FromImage(b)) using (var pen = new Pen(Color.White, 2))
        using (var br = new SolidBrush(on ? Color.FromArgb(40, 190, 90) : Color.Gray)) {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(br, 0, 0, 31, 31);
            g.FillEllipse(Brushes.White, 12, 5, 8, 8); g.FillRectangle(Brushes.White, 12, 9, 8, 6); g.FillEllipse(Brushes.White, 12, 11, 8, 8);
            g.DrawArc(pen, 8.5f, 9, 15, 14, 0, 180); g.DrawLine(pen, 16, 23, 16, 27); g.DrawLine(pen, 11.5f, 27, 20.5f, 27);
            return Icon.FromHandle(b.GetHicon());
        }
    }

    // --livetest log                         : 3 s on the real devices with playback muted
    // --render in.raw outdir log [strength]  : raw mono 48 kHz float64 in, one .raw per filter out
    // --denoise in.raw out.raw               : background noise removal only
    static int Tests(string[] a) {
        if (a[0] == "--livetest") {
            var e = new Engine { Hear = true, Volume = 0, RemoveNoise = true };
            e.Start(Devices.Default, Devices.Default, Devices.None); Thread.Sleep(3000);
            File.WriteAllText(a[1], string.Format("blocks={0} (expect ~300) gaps={1} level={2:0.000} playback queue={3:0}ms error={4}", e.Blocks, e.Gaps, e.Level, e.Queue / 48.0, e.Error ?? "none"));
            e.Stop(); return 0;
        }
        if (a[0] == "--clip") { // the sample of one filter, exactly as the preview plays it: --clip "Army Radio" out.raw
            var all = Filters.Load(); double[] v = Samples.Load(Samples.Find(a[1])), z = new double[K.BLOCK]; var ch = new Chain(all.Find(f => f.Key == a[1]).Value); var li = new Limiter();
            using (var w = new BinaryWriter(File.Create(a[2])))
                for (int i = -10; i < v.Length / K.BLOCK + 100; i++) {
                    Array.Clear(z, 0, z.Length); int p = i * K.BLOCK; if (p >= 0 && p < v.Length) Array.Copy(v, p, z, 0, Math.Min(K.BLOCK, v.Length - p));
                    ch.Run(z); li.Run(z); foreach (double q in z) w.Write(q);
                }
            return 0;
        }
        byte[] raw = File.ReadAllBytes(a[1]), o = new byte[raw.Length]; double[] x = new double[raw.Length / 8], b = new double[K.BLOCK]; Buffer.BlockCopy(raw, 0, x, 0, x.Length * 8);
        Action<Action<double[]>> each = run => { for (int i = 0; i + K.BLOCK <= x.Length; i += K.BLOCK) { Array.Copy(x, i, b, 0, K.BLOCK); run(b); Buffer.BlockCopy(b, 0, o, i * 8, K.BLOCK * 8); } };
        if (a[0] == "--voice") { // --voice in.raw out.raw pitch body rasp
            var vs = new VoiceShift(int.Parse(a[3]), -int.Parse(a[4]), int.Parse(a[5]) / 100.0, 0, -1); each(v => vs.Run(v, null)); File.WriteAllBytes(a[2], o); return 0;
        }
        if (a[0] == "--level") { each(new Leveler().Run); File.WriteAllBytes(a[2], o); return 0; }
        if (a[0] == "--denoise") { each(new Denoiser().Run); File.WriteAllBytes(a[2], o); return 0; }
        bool rawOut = a[0] == "--raw"; double s = a.Length > 4 ? double.Parse(a[4], System.Globalization.CultureInfo.InvariantCulture) : 1; int n = 0;
        using (var log = new StreamWriter(a[3]))
            foreach (var f in Filters.Load()) {
                var c = new Chain(f.Value, s); var lim = new Limiter(); var sw = System.Diagnostics.Stopwatch.StartNew(); each(v => { c.Run(v); if (!rawOut) lim.Run(v); });
                log.WriteLine("{0}\t{1:0.00}", f.Key, sw.Elapsed.TotalSeconds / (x.Length / 48000.0) * 100);
                File.WriteAllBytes(Path.Combine(a[2], (n++) + ".raw"), o);
            }
        return 0;
    }

    [STAThread] static int Main(string[] args) {
        if (args.Length > 1) return Tests(args);
        bool first, inTray = args.Length == 1 && args[0] == "--tray";
        using (new Mutex(true, "FunnyMicCSharp" + Build, out first)) {
            if (!first) { if (!inTray) MessageBox.Show("FunnyMic is already running. Look in the tray.", "FunnyMic"); return 0; }
            try { File.Delete(Application.ExecutablePath + ".old"); } catch (Exception) { } // left behind when the app was updated while running
            SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(inTray)); return 0;
        }
    }
}
