// "Filter per game": the rules window, and finding out which program is in front.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Programs {
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

    // Only reads the program's name; it never opens or touches the game itself.
    public static string InFront() {
        try { int pid; GetWindowThreadProcessId(GetForegroundWindow(), out pid); using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
        catch (Exception) { return ""; } // it closed in the meantime
    }
    public static bool IsRunning(string name) {
        Process[] all = Process.GetProcessesByName(name); foreach (var p in all) p.Dispose();
        return all.Length > 0;
    }
    public static List<string> WithWindows() {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) using (p) {
            try { if (p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "" && p.ProcessName != "FunnyMic") names.Add(p.ProcessName); }
            catch (Exception) { } // closed or protected
        }
        return new List<string>(names);
    }
}

class GamesForm : Form {
    readonly ListBox list = new ListBox(); readonly ComboBox game = new ComboBox(), filter = new ComboBox(); readonly SortedDictionary<string, string> rules;

    public GamesForm(SortedDictionary<string, string> rules, List<string> filters, string current) {
        this.rules = rules; Text = "Filter per game"; Font = new Font("Segoe UI", 9); ClientSize = new Size(400, 336);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false; StartPosition = FormStartPosition.CenterParent;
        var help = new Label(); help.Text = "When one of these programs comes to the front, its filter is picked. When it closes, your previous filter comes back."; help.SetBounds(12, 10, 376, 36);
        list.SetBounds(12, 50, 376, 150); list.IntegralHeight = false;
        var l1 = new Label(); l1.Text = "Game (open it first)"; l1.SetBounds(12, 213, 125, 20);
        game.SetBounds(140, 210, 248, 24); game.DropDown += delegate { game.Items.Clear(); game.Items.AddRange(Programs.WithWindows().ToArray()); };
        var l2 = new Label(); l2.Text = "Filter"; l2.SetBounds(12, 243, 125, 20);
        filter.SetBounds(140, 240, 248, 24); filter.DropDownStyle = ComboBoxStyle.DropDownList; filter.Items.AddRange(filters.ToArray()); filter.SelectedItem = current;
        var add = new Button(); add.Text = "Add"; add.SetBounds(140, 274, 80, 28); add.Click += delegate { Add(); };
        var del = new Button(); del.Text = "Remove selected"; del.SetBounds(226, 274, 162, 28);
        del.Click += delegate { if (list.SelectedItem != null) { rules.Remove(((string)list.SelectedItem).Split('\t')[0].Trim()); Fill(); } };
        Controls.AddRange(new Control[] { help, list, l1, game, l2, filter, add, del }); Fill();
    }
    void Add() {
        string g = game.Text.Trim(); if (g.ToLower().EndsWith(".exe")) g = g.Substring(0, g.Length - 4);
        if (g == "" || g.Contains("=") || filter.SelectedItem == null) return;
        rules[g] = (string)filter.SelectedItem; game.Text = ""; Fill();
    }
    void Fill() { list.Items.Clear(); foreach (var r in rules) list.Items.Add(r.Key + "\t →  " + r.Value); }
}
