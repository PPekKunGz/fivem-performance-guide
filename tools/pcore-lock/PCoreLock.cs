// PCoreLock - tray app that keeps FiveM's game process on the P-cores of an Intel hybrid CPU.
//
// * Single small .exe, no installer, no admin rights. Lives in the notification area; click the icon for the window.
// * Detects P-cores itself (GetLogicalProcessorInformationEx EfficiencyClass) - no hard-coded mask.
// * Does not poll in the background: Windows (WMI) tells it when a process starts. The window refreshes once a
//   second ONLY while it is open; closing it goes back to zero work.
//
// Build:  build.cmd  (uses the C# compiler that ships with Windows, .NET Framework 4.x = C# 5, so keep the syntax old-school)
// Options:  --pattern <regex>   process name to manage (default: FiveM game process)
//           --mask <hex>        affinity mask to use instead of the detected P-core mask, e.g. 0xFFFF
//           --lock-now          lock matching processes once at start
//           --minimized         start hidden in the tray (used by "start with Windows")
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("PCoreLock")]
[assembly: AssemblyDescription("Keeps the FiveM game process on the P-cores of an Intel hybrid CPU")]
[assembly: AssemblyProduct("FiveM Performance Guide")]
[assembly: AssemblyCompany("PPekKunGzDev")]
[assembly: AssemblyCopyright("dev @PPekKunGzDev")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]

namespace PCoreLock
{
    static class Program
    {
        public const string Version = "0.2.0";
        public const string DefaultPattern = @"^FiveM(_b\d+)?_GTAProcess$";
        public const string ShowEventName = @"Local\PCoreLock-ShowWindow";

        [STAThread]
        static void Main(string[] args)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] != "--wait-pid") continue;
                try { Process.GetProcessById(int.Parse(args[i + 1], CultureInfo.InvariantCulture)).WaitForExit(10000); } catch { }
            }
            bool created;
            using (Mutex single = new Mutex(true, @"Local\PCoreLock-SingleInstance", out created))
            {
                if (!created)
                {
                    // already running: ask that instance to show its window, then quit silently
                    try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp(args));
            }
        }
    }

    // ------------------------------------------------------------ settings + log
    class Settings
    {
        public bool AutoLock = true;
        public bool Notify = true;
        public string Pattern = Program.DefaultPattern;
        public long MaskOverride = 0;
        public string NetScope = "machine";     // "machine" = whole PC, "game" = only FiveM processes (needs Administrator)

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCoreLock"); }
        }
        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i <= 0) continue;
                        string k = line.Substring(0, i).Trim().ToLowerInvariant(), v = line.Substring(i + 1).Trim();
                        if (k == "autolock") s.AutoLock = v != "0";
                        else if (k == "notify") s.Notify = v != "0";
                        else if (k == "netscope") s.NetScope = v == "game" ? "game" : "machine";
                        else if (k == "pattern" && v.Length > 0) s.Pattern = v;
                        else if (k == "mask" && v.Length > 0) s.MaskOverride = ParseMask(v);
                    }
                }
            }
            catch (Exception ex) { Log.Write("settings load failed: " + ex.Message); }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                List<string> l = new List<string>();
                l.Add("autolock=" + (AutoLock ? "1" : "0"));
                l.Add("notify=" + (Notify ? "1" : "0"));
                l.Add("netscope=" + NetScope);
                l.Add("pattern=" + Pattern);
                if (MaskOverride != 0) l.Add("mask=0x" + MaskOverride.ToString("X"));
                File.WriteAllLines(FilePath, l.ToArray(), Encoding.UTF8);
            }
            catch (Exception ex) { Log.Write("settings save failed: " + ex.Message); }
        }

        public static long ParseMask(string v)
        {
            try
            {
                v = v.Trim();
                if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.ToInt64(v.Substring(2), 16);
                return Convert.ToInt64(v);
            }
            catch { return 0; }
        }
    }

    static class Log
    {
        static readonly object gate = new object();
        public static string LogPath { get { return Path.Combine(Settings.Dir, "pcorelock.log"); } }

        public static void Write(string msg)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Settings.Dir);
                    FileInfo fi = new FileInfo(LogPath);
                    if (fi.Exists && fi.Length > 200 * 1024)
                    {
                        string[] all = File.ReadAllLines(LogPath);
                        int keep = Math.Min(200, all.Length);
                        string[] tail = new string[keep];
                        Array.Copy(all, all.Length - keep, tail, 0, keep);
                        File.WriteAllLines(LogPath, tail);
                    }
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static string[] Tail(int n)
        {
            try
            {
                lock (gate)
                {
                    if (!File.Exists(LogPath)) return new string[0];
                    List<string> lines = new List<string>();
                    using (FileStream fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        string line;
                        while ((line = sr.ReadLine()) != null) lines.Add(line);
                    }
                    int from = Math.Max(0, lines.Count - n);
                    return lines.GetRange(from, lines.Count - from).ToArray();
                }
            }
            catch { return new string[0]; }
        }
    }

    // ------------------------------------------------------------ CPU topology
    class CpuTopology
    {
        public bool Hybrid;
        public long PMask;      // logical processors that belong to the fastest efficiency class
        public long AllMask;    // every logical processor in processor group 0
        public int PCount, TotalCount;
        public string Name = "CPU";

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int returnedLength);

        public static CpuTopology Detect()
        {
            CpuTopology t = new CpuTopology();
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k != null) t.Name = Convert.ToString(k.GetValue("ProcessorNameString")).Trim();
                }
            }
            catch { }
            int len = 0;
            GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref len);          // 0 = RelationProcessorCore
            if (len <= 0) return t;
            IntPtr buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return t;
                List<byte> eff = new List<byte>();
                List<long> mask = new List<long>();
                int off = 0;
                while (off < len)
                {
                    int size = Marshal.ReadInt32(buf, off + 4);
                    if (size <= 0) break;
                    byte ec = Marshal.ReadByte(buf, off + 9);            // PROCESSOR_RELATIONSHIP.EfficiencyClass
                    ushort groups = (ushort)Marshal.ReadInt16(buf, off + 30);
                    long m = Marshal.ReadInt64(buf, off + 32);           // GROUP_AFFINITY.Mask (x64 layout)
                    ushort grp = (ushort)Marshal.ReadInt16(buf, off + 40);
                    if (groups >= 1 && grp == 0) { eff.Add(ec); mask.Add(m); }
                    off += size;
                }
                if (eff.Count == 0) return t;
                byte max = 0, min = 255;
                foreach (byte e in eff) { if (e > max) max = e; if (e < min) min = e; }
                for (int i = 0; i < eff.Count; i++)
                {
                    t.AllMask |= mask[i];
                    if (eff[i] == max) t.PMask |= mask[i];
                }
                t.Hybrid = max != min;
                t.TotalCount = BitCount(t.AllMask);
                t.PCount = BitCount(t.PMask);
            }
            finally { Marshal.FreeHGlobal(buf); }
            return t;
        }

        public static int BitCount(long v)
        {
            int c = 0; ulong u = (ulong)v;
            while (u != 0) { c += (int)(u & 1); u >>= 1; }
            return c;
        }
    }

    class GameState
    {
        public bool Supported;   // CPU has P/E cores (or a mask override is set)
        public bool Running;
        public bool Locked;
        public int Pid;
        public string Name = "";
        public long Mask;
        public long UptimeSec = -1;
    }

    // ------------------------------------------------------------ theme + text helpers
    static class Theme
    {
        public static readonly Color Page = Color.FromArgb(11, 13, 20);
        public static readonly Color Card = Color.FromArgb(17, 20, 28);
        public static readonly Color Raised = Color.FromArgb(26, 30, 40);
        public static readonly Color Raised2 = Color.FromArgb(34, 39, 52);
        public static readonly Color Line = Color.FromArgb(38, 43, 56);
        public static readonly Color T1 = Color.FromArgb(238, 240, 245);
        public static readonly Color T2 = Color.FromArgb(163, 169, 184);
        public static readonly Color T3 = Color.FromArgb(122, 130, 150);
        public static readonly Color Accent = Color.FromArgb(51, 140, 237);
        public static readonly Color Before = Color.FromArgb(231, 102, 36);
        public static readonly Color Good = Color.FromArgb(76, 195, 138);
        public static readonly Color Bad = Color.FromArgb(229, 72, 77);

        // Text font. If .ttf files are embedded in the exe (see build.cmd) they are loaded privately and drawn with GDI+;
        // otherwise the Windows Thai UI font is used (drawn with GDI so it stays crisp with ClearType).
        public static PrivateFontCollection Private;
        public static string Family = "Leelawadee UI";
        public static string MonoFamily = "Cascadia Mono";

        public static void Init()
        {
            try
            {
                Assembly a = Assembly.GetExecutingAssembly();
                PrivateFontCollection pc = new PrivateFontCollection();
                bool any = false;
                foreach (string n in a.GetManifestResourceNames())
                {
                    if (!n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                    using (Stream s = a.GetManifestResourceStream(n))
                    {
                        byte[] b = new byte[s.Length];
                        int read = 0; while (read < b.Length) { int r = s.Read(b, read, b.Length - read); if (r <= 0) break; read += r; }
                        IntPtr p = Marshal.AllocCoTaskMem(b.Length);       // must stay allocated while the collection lives
                        Marshal.Copy(b, 0, p, b.Length);
                        pc.AddMemoryFont(p, b.Length);
                        any = true;
                    }
                }
                if (any && pc.Families.Length > 0) { Private = pc; Family = pc.Families[0].Name; }
            }
            catch (Exception ex) { Log.Write("embedded font load failed: " + ex.Message); }
            try
            {
                using (InstalledFontCollection ic = new InstalledFontCollection())
                {
                    bool has = false;
                    foreach (FontFamily f in ic.Families) if (f.Name == "Cascadia Mono") { has = true; break; }
                    if (!has) MonoFamily = "Consolas";
                }
            }
            catch { }
        }

        public static Font Ui(float pt, bool bold)
        {
            FontStyle st = bold ? FontStyle.Bold : FontStyle.Regular;
            if (Private != null)
            {
                try { return new Font(Private.Families[0], pt, st, GraphicsUnit.Point); } catch { }
            }
            return new Font(Family, pt, st, GraphicsUnit.Point);
        }
        public static Font Mono(float pt) { return new Font(MonoFamily, pt, FontStyle.Regular, GraphicsUnit.Point); }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
    }

    static class Gfx
    {
        // align: 0 left, 1 center, 2 right
        public static void Text(Graphics g, string s, Font f, Color c, Rectangle r, int align, bool vcenter, bool ellipsis, bool wrap)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (Theme.Private != null)
            {
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip))
                using (SolidBrush b = new SolidBrush(c))
                {
                    sf.Alignment = align == 1 ? StringAlignment.Center : (align == 2 ? StringAlignment.Far : StringAlignment.Near);
                    sf.LineAlignment = vcenter ? StringAlignment.Center : StringAlignment.Near;
                    sf.Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None;
                    if (!wrap) sf.FormatFlags |= StringFormatFlags.NoWrap;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    g.DrawString(s, f, b, r, sf);
                }
                return;
            }
            TextFormatFlags fl = TextFormatFlags.NoPadding;
            if (align == 1) fl |= TextFormatFlags.HorizontalCenter; else if (align == 2) fl |= TextFormatFlags.Right;
            if (vcenter) fl |= TextFormatFlags.VerticalCenter;
            if (ellipsis) fl |= TextFormatFlags.EndEllipsis;
            fl |= wrap ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, s, f, r, c, fl);
        }

        public static Size Measure(Graphics g, string s, Font f)
        {
            if (string.IsNullOrEmpty(s)) return new Size(0, 0);
            if (Theme.Private != null)
            {
                SizeF z = g.MeasureString(s, f, 10000, StringFormat.GenericTypographic);
                return new Size((int)Math.Ceiling(z.Width), (int)Math.Ceiling(z.Height));
            }
            return TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
        }

        public static void FillRound(Graphics g, Color c, Rectangle r, int radius)
        {
            using (GraphicsPath p = Theme.Round(r, radius)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }
        public static void StrokeRound(Graphics g, Color c, Rectangle r, int radius, float w)
        {
            using (GraphicsPath p = Theme.Round(r, radius)) using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
        }
    }

    // ------------------------------------------------------------ custom controls (everything is drawn by us so type and spacing stay consistent)
    class CardPanel : Panel
    {
        public int Radius = 14;
        public CardPanel() { DoubleBuffered = true; BackColor = Theme.Card; SetStyle(ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Gfx.FillRound(g, Theme.Card, r, Radius);
            Gfx.StrokeRound(g, Theme.Line, r, Radius, 1f);
        }
    }

    class TextLabel : Control
    {
        public int Align;            // 0 left, 1 center, 2 right
        public bool Wrap = false, Ellipsis = true, VCenter;
        public TextLabel() { DoubleBuffered = true; SetStyle(ControlStyles.SupportsTransparentBackColor, true); BackColor = Color.Transparent; }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Parent != null) { e.Graphics.Clear(Parent.BackColor); }
            Gfx.Text(e.Graphics, Text, Font, ForeColor, new Rectangle(0, 0, Width, Height), Align, VCenter, Ellipsis, Wrap);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    class Btn : Control
    {
        public bool Primary, Selected;
        bool hover, down;
        public Btn() { DoubleBuffered = true; Cursor = Cursors.Hand; SetStyle(ControlStyles.Selectable, true); SetStyle(ControlStyles.StandardDoubleClick, false); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; } base.OnKeyDown(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Enter || k == Keys.Space || base.IsInputKey(k); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Math.Max(8, Height / 3);
            Color bg, fg, border;
            if (Primary) { bg = down ? Color.FromArgb(200, 204, 214) : (hover ? Color.FromArgb(222, 226, 235) : Theme.T1); fg = Theme.Page; border = bg; }
            else { bg = down ? Theme.Raised : (hover ? Theme.Raised2 : Theme.Raised); fg = Theme.T1; border = hover ? Theme.T3 : Theme.Line; if (Selected) { bg = Theme.Raised2; border = Theme.Accent; } }
            if (!Enabled) { bg = Theme.Mix(bg, Theme.Card, 0.6f); fg = Theme.Mix(fg, Theme.Card, 0.55f); border = Theme.Mix(border, Theme.Card, 0.6f); }
            Gfx.FillRound(g, bg, r, radius);
            if (!Primary || !Enabled) Gfx.StrokeRound(g, border, r, radius, 1f);
            if (Focused && Enabled) Gfx.StrokeRound(g, Theme.Accent, new Rectangle(2, 2, Width - 5, Height - 5), radius - 1, 1.5f);
            Gfx.Text(g, Text, Font, fg, new Rectangle(8, 0, Width - 16, Height), 1, true, true, false);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    class Toggle : Control
    {
        bool isOn; float pos;      // pos 0..1 animates the knob
        System.Windows.Forms.Timer anim;
        public event EventHandler CheckedChanged;
        public Toggle() { DoubleBuffered = true; Cursor = Cursors.Hand; SetStyle(ControlStyles.Selectable, true); SetStyle(ControlStyles.StandardDoubleClick, false); }
        public bool Checked
        {
            get { return isOn; }
            set { if (isOn == value) return; isOn = value; Animate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
        }
        // set without raising the event and without animation (used when syncing from settings)
        public void SetSilently(bool v) { isOn = v; pos = v ? 1f : 0f; Invalidate(); }
        void Animate()
        {
            if (anim == null) { anim = new System.Windows.Forms.Timer(); anim.Interval = 15; anim.Tick += delegate { float target = isOn ? 1f : 0f; pos += (target - pos) * 0.35f; if (Math.Abs(target - pos) < 0.02f) { pos = target; anim.Stop(); } Invalidate(); }; }
            anim.Start();
        }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Space) { Checked = !Checked; e.Handled = true; } base.OnKeyDown(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool d) { if (d && anim != null) anim.Dispose(); base.Dispose(d); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color track = Theme.Mix(Theme.Raised2, Theme.Accent, pos);
            Gfx.FillRound(g, track, r, Height / 2);
            if (pos < 0.99f) Gfx.StrokeRound(g, Theme.Mix(Theme.Line, Theme.Accent, pos), r, Height / 2, 1f);
            int pad = Math.Max(3, Height / 7), d = Height - pad * 2 - 1;
            int x = pad + (int)((Width - 1 - pad * 2 - d) * pos);
            using (SolidBrush b = new SolidBrush(Theme.Mix(Theme.T2, Color.White, pos))) g.FillEllipse(b, x, pad, d, d);
            if (Focused) Gfx.StrokeRound(g, Theme.Accent, new Rectangle(-1, -1, Width + 1, Height + 1), Height / 2, 1.5f);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    class StatusDot : Control
    {
        public Color Fill = Theme.T3;
        public StatusDot() { DoubleBuffered = true; SetStyle(ControlStyles.SupportsTransparentBackColor, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Math.Min(Width, Height);
            using (SolidBrush ring = new SolidBrush(Color.FromArgb(46, Fill))) g.FillEllipse(ring, 0, 0, d - 1, d - 1);
            int inset = d / 4;
            using (SolidBrush b = new SolidBrush(Fill)) g.FillEllipse(b, inset, inset, d - 1 - inset * 2, d - 1 - inset * 2);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }


    class LogoMark : Control
    {
        public LogoMark() { DoubleBuffered = true; SetStyle(ControlStyles.SupportsTransparentBackColor, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int gap = Math.Max(2, Width / 9), s = (Width - gap) / 2, r = Math.Max(3, s / 4);
            Color[] c = new Color[] { Theme.Before, Theme.Accent, Theme.T3, Theme.Accent };
            for (int i = 0; i < 4; i++)
                Gfx.FillRound(g, c[i], new Rectangle((i % 2) * (s + gap), (i / 2) * (s + gap), s, s), r);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    // one number with a label, a sub line and an optional thin usage bar (no animation; it just shows the latest sample)
    class StatTile : Control
    {
        public string Label = "", Value = "—", Sub = "";
        public float Pct = -1;           // 0..100, -1 = no bar
        public float UiScale = 1f;
        Font fl, fv, fs;
        public StatTile() { DoubleBuffered = true; fl = Theme.Ui(8.5f, false); fv = Theme.Mono(14f); fs = Theme.Ui(8.5f, false); }
        int S(int v) { return (int)Math.Round(v * UiScale); }
        public void Set(string value, string sub, float pct)
        {
            if (value == Value && sub == Sub && pct == Pct) return;
            Value = value; Sub = sub; Pct = pct; Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Gfx.FillRound(g, Theme.Mix(Theme.Card, Theme.Raised, 0.7f), r, S(12));
            Gfx.StrokeRound(g, Theme.Line, r, S(12), 1f);
            int px = S(14);
            Gfx.Text(g, Label, fl, Theme.T3, new Rectangle(px, S(12), Width - px * 2, S(16)), 0, true, true, false);
            Gfx.Text(g, Value, fv, Theme.T1, new Rectangle(px, S(32), Width - px * 2, S(30)), 0, true, false, false);
            Gfx.Text(g, Sub, fs, Theme.T3, new Rectangle(px, S(64), Width - px * 2, S(16)), 0, true, true, false);
            if (Pct >= 0)
            {
                Rectangle track = new Rectangle(px, Height - S(16), Width - px * 2, S(4));
                Gfx.FillRound(g, Theme.Raised2, track, S(2));
                int w = (int)(track.Width * Math.Max(0f, Math.Min(100f, Pct)) / 100f);
                if (w > 0) Gfx.FillRound(g, Pct >= 90 ? Theme.Before : Theme.Accent, new Rectangle(track.X, track.Y, Math.Max(w, S(4)), track.Height), S(2));
            }
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    // ------------------------------------------------------------ per-process network bytes (ETW, needs Administrator)
    // Windows does not expose "how much network did this process use" to normal users, so this opens a real-time ETW session on the
    // Microsoft-Windows-Kernel-Network provider (TCP + UDP, IPv4 + IPv6) and adds up the payload sizes per process id.
    class NetMonitor : IDisposable
    {
        const string SessionName = "PCoreLockNet";
        static readonly Guid Provider = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");   // Microsoft-Windows-Kernel-Network

        delegate void EventRecordCallback(IntPtr eventRecord);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint StartTraceW(out ulong handle, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern uint ControlTraceW(ulong handle, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll")] static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong anyKw, ulong allKw, uint timeout, IntPtr enableParams);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")] static extern uint CloseTrace(ulong handle);

        public string Error = "";
        public long Events, Matched;
        readonly Dictionary<int, long> rx = new Dictionary<int, long>(), tx = new Dictionary<int, long>();
        readonly object gate = new object();
        EventRecordCallback callback;
        ulong session, trace = ulong.MaxValue;
        Thread worker;
        IntPtr props, logfile, nameMem;
        volatile bool stopping;

        public static bool IsAdmin()
        {
            try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }

        public NetMonitor()
        {
            try { Start(); }
            catch (Exception ex) { Error = ex.Message; Cleanup(); }
        }

        IntPtr MakeProps()
        {
            int size = 120 + 128 * 2;
            IntPtr p = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i += 4) Marshal.WriteInt32(p, i, 0);
            Marshal.WriteInt32(p, 0, size);                 // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                   // Wnode.ClientContext = QPC timestamps
            Marshal.WriteInt32(p, 44, 0x00020000);          // Wnode.Flags = WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);                  // BufferSize (KB)
            Marshal.WriteInt32(p, 52, 2);                   // MinimumBuffers
            Marshal.WriteInt32(p, 56, 8);                   // MaximumBuffers
            Marshal.WriteInt32(p, 64, 0x00000100);          // LogFileMode = EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);                   // FlushTimer (s)
            Marshal.WriteInt32(p, 116, 120);                // LoggerNameOffset
            byte[] nm = Encoding.Unicode.GetBytes(SessionName + "\0");
            Marshal.Copy(nm, 0, new IntPtr(p.ToInt64() + 120), nm.Length);
            return p;
        }

        void Start()
        {
            // a crashed earlier run may have left the session behind
            IntPtr stale = MakeProps();
            ControlTraceW(0, SessionName, stale, 1);
            Marshal.FreeHGlobal(stale);

            props = MakeProps();
            uint r = StartTraceW(out session, SessionName, props);
            if (r != 0) throw new Exception("StartTrace error " + r + (r == 5 ? " (ต้องใช้สิทธิ์ Administrator)" : ""));
            Guid g = Provider;
            r = EnableTraceEx2(session, ref g, 1, 5, 0xFFFFFFFFFFFFFFFFUL, 0, 0, IntPtr.Zero);
            if (r != 0) throw new Exception("EnableTrace error " + r);

            // EVENT_TRACE_LOGFILEW (x64 layout): LoggerName @8, ProcessTraceMode @28, EventRecordCallback @424
            callback = new EventRecordCallback(OnEvent);
            nameMem = Marshal.StringToHGlobalUni(SessionName);
            logfile = Marshal.AllocHGlobal(512);
            for (int i = 0; i < 512; i += 4) Marshal.WriteInt32(logfile, i, 0);
            Marshal.WriteIntPtr(logfile, 8, nameMem);
            Marshal.WriteInt32(logfile, 28, 0x00000100 | 0x10000000);   // REAL_TIME | EVENT_RECORD
            Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback));
            trace = OpenTraceW(logfile);
            if (trace == ulong.MaxValue) throw new Exception("OpenTrace failed");
            worker = new Thread(delegate() { try { uint pr = ProcessTrace(new ulong[] { trace }, 1, IntPtr.Zero, IntPtr.Zero); if (!stopping) Log.Write("ETW ProcessTrace returned " + pr); } catch (Exception ex) { Log.Write("ETW worker: " + ex.Message); } });
            worker.IsBackground = true;
            worker.Start();
        }

        void OnEvent(IntPtr rec)
        {
            try
            {
                Events++;
                int pid = Marshal.ReadInt32(rec, 12);                          // EVENT_HEADER.ProcessId (the process doing the I/O)
                int id = (ushort)Marshal.ReadInt16(rec, 40);                   // EVENT_DESCRIPTOR.Id
                int len = (ushort)Marshal.ReadInt16(rec, 86);                  // UserDataLength
                if (len < 8) return;
                IntPtr data = Marshal.ReadIntPtr(rec, 96);                     // UserData: PID, size, ...
                bool send = id == 10 || id == 26 || id == 42 || id == 58, recv = id == 11 || id == 27 || id == 43 || id == 59;
                if (!send && !recv) return;
                int owner = Marshal.ReadInt32(data, 0);
                long size = (uint)Marshal.ReadInt32(data, 4);
                if (owner <= 0) owner = pid;
                Matched++;
                lock (gate)
                {
                    Dictionary<int, long> d = send ? tx : rx;
                    long cur; d.TryGetValue(owner, out cur); d[owner] = cur + size;
                }
            }
            catch { }
        }

        // totals for the given pids (cumulative since the session started)
        public void Totals(ICollection<int> pids, out long rxTotal, out long txTotal)
        {
            rxTotal = 0; txTotal = 0;
            lock (gate)
            {
                foreach (int p in pids) { long v; if (rx.TryGetValue(p, out v)) rxTotal += v; if (tx.TryGetValue(p, out v)) txTotal += v; }
            }
        }

        void Cleanup()
        {
            try
            {
                if (session != 0)
                {
                    IntPtr stop = MakeProps();
                    ControlTraceW(session, SessionName, stop, 1);
                    Marshal.FreeHGlobal(stop);
                    session = 0;
                }
                if (trace != ulong.MaxValue) { CloseTrace(trace); trace = ulong.MaxValue; }
            }
            catch { }
        }

        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            Cleanup();
            if (worker != null) worker.Join(1500);
            if (props != IntPtr.Zero) { Marshal.FreeHGlobal(props); props = IntPtr.Zero; }
            // logfile/nameMem/callback are intentionally kept alive: ProcessTrace may still touch them while it winds down
        }
    }

    // ------------------------------------------------------------ speed test (Cloudflare's public test endpoints)
    class SpeedTest
    {
        public volatile bool Busy;
        public volatile string Status = "";
        public double Down = -1, Up = -1, PingMs = -1;
        public DateTime Finished = DateTime.MinValue;
        const string Base = "https://speed.cloudflare.com/";
        long bytes;

        public void Start()
        {
            if (Busy) return;
            Busy = true; Status = "กำลังวัด ping…";
            Thread t = new Thread(Run); t.IsBackground = true; t.Start();
        }

        HttpWebRequest Req(string url, string method)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method; r.UserAgent = "PCoreLock/" + Program.Version; r.Timeout = 12000; r.ReadWriteTimeout = 12000;
            r.Proxy = null; r.AllowAutoRedirect = false;
            return r;
        }

        void Run()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;     // TLS 1.2
                ServicePointManager.DefaultConnectionLimit = 16;
                Down = -1; Up = -1; PingMs = -1;
                // ping: time to the first byte of an empty download (best of 5)
                double best = double.MaxValue;
                for (int i = 0; i < 5; i++)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    using (HttpWebResponse resp = (HttpWebResponse)Req(Base + "__down?bytes=0", "GET").GetResponse()) { }
                    sw.Stop(); if (i > 0 && sw.Elapsed.TotalMilliseconds < best) best = sw.Elapsed.TotalMilliseconds;     // first one pays the TLS handshake
                }
                PingMs = best;

                Status = "กำลังวัดดาวน์โหลด…";
                Down = Measure(false, 4, 6.0, 200L * 1024 * 1024);
                Status = "กำลังวัดอัปโหลด…";
                Up = Measure(true, 3, 5.0, 60L * 1024 * 1024);
                Status = "";
                Finished = DateTime.Now;
            }
            catch (Exception ex) { Status = "วัดไม่สำเร็จ: " + ex.Message; }
            finally { Busy = false; }
        }

        double Measure(bool upload, int threads, double seconds, long capBytes)
        {
            bytes = 0;
            Stopwatch total = Stopwatch.StartNew();
            List<Thread> list = new List<Thread>();
            for (int i = 0; i < threads; i++)
            {
                Thread t = new Thread(delegate()
                {
                    byte[] buf = new byte[64 * 1024];
                    byte[] body = upload ? new byte[4 * 1024 * 1024] : null;
                    if (upload) new Random().NextBytes(body);
                    while (total.Elapsed.TotalSeconds < seconds && Interlocked.Read(ref bytes) < capBytes)
                    {
                        try
                        {
                            if (!upload)
                            {
                                using (HttpWebResponse resp = (HttpWebResponse)Req(Base + "__down?bytes=25000000", "GET").GetResponse())
                                using (Stream s = resp.GetResponseStream())
                                {
                                    int n;
                                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                                    {
                                        Interlocked.Add(ref bytes, n);
                                        if (total.Elapsed.TotalSeconds >= seconds || Interlocked.Read(ref bytes) >= capBytes) break;
                                    }
                                }
                            }
                            else
                            {
                                HttpWebRequest r = Req(Base + "__up", "POST");
                                r.ContentType = "application/octet-stream"; r.ContentLength = body.Length; r.AllowWriteStreamBuffering = false;
                                using (Stream s = r.GetRequestStream())
                                {
                                    for (int off = 0; off < body.Length; off += buf.Length)
                                    {
                                        int n = Math.Min(buf.Length, body.Length - off);
                                        s.Write(body, off, n);
                                        Interlocked.Add(ref bytes, n);
                                        if (total.Elapsed.TotalSeconds >= seconds + 2) break;
                                    }
                                }
                                using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) { }
                            }
                        }
                        catch { Thread.Sleep(100); }
                    }
                });
                t.IsBackground = true; t.Start(); list.Add(t);
            }
            foreach (Thread t in list) t.Join(15000);
            total.Stop();
            double secs = Math.Max(0.5, Math.Min(total.Elapsed.TotalSeconds, seconds + 2));
            return Interlocked.Read(ref bytes) * 8.0 / 1e6 / secs;
        }
    }

    // ------------------------------------------------------------ system readings (only created while the window is open and not minimized)
    class SysStats : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        [StructLayout(LayoutKind.Sequential)] struct NvUtil { public uint gpu, memory; }
        [StructLayout(LayoutKind.Sequential)] struct NvMem { public ulong total, free, used; }
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr dev);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out NvUtil u);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out NvMem m);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint temp);

        public double CpuPct = -1, PCorePct = -1;
        public double RamPct = -1, RamUsedGb, RamTotalGb;
        public int GpuPct = -1, GpuTemp = -1;
        public double VramUsedGb = -1, VramTotalGb;
        public double DownMbps = -1, UpMbps;       // whole machine (real network adapters)

        readonly CpuTopology topo;
        PerformanceCounter cpu;
        PerformanceCounter[] perThread;
        IntPtr gpu; bool nvml;
        List<PerformanceCounter> gpuCounters;
        long lastRx, lastTx; DateTime lastNet = DateTime.MinValue;

        public SysStats(CpuTopology topo)
        {
            this.topo = topo;
            try { cpu = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); cpu.NextValue(); } catch { cpu = null; }
            if (topo.Hybrid)
            {
                try
                {
                    perThread = new PerformanceCounter[64];
                    for (int i = 0; i < 64; i++)
                    {
                        if ((topo.PMask & (1L << i)) == 0) continue;
                        PerformanceCounter pc = new PerformanceCounter("Processor Information", "% Processor Utility", "0," + i, true);
                        pc.NextValue(); perThread[i] = pc;
                    }
                }
                catch { perThread = null; }
            }
            try { if (nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out gpu) == 0) nvml = true; } catch { nvml = false; }
            if (!nvml) InitGpuCounters();
            long rx, tx; ReadNet(out rx, out tx); lastRx = rx; lastTx = tx; lastNet = DateTime.UtcNow;
        }

        void InitGpuCounters()
        {
            try
            {
                gpuCounters = new List<PerformanceCounter>();
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                foreach (string inst in cat.GetInstanceNames())
                {
                    if (inst.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (gpuCounters.Count >= 120) break;
                    PerformanceCounter pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                    pc.NextValue();
                    gpuCounters.Add(pc);
                }
            }
            catch { gpuCounters = null; }
        }

        static bool IsRealAdapter(NetworkInterface n)
        {
            if (n.OperationalStatus != OperationalStatus.Up) return false;
            if (n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return false;
            string d = (n.Description + " " + n.Name).ToLowerInvariant();
            string[] skip = new string[] { "virtual", "vpn", "hyper-v", "vethernet", "tailscale", "tap-", "vmware", "radmin", "bluetooth", "loopback", "wsl" };
            foreach (string s in skip) if (d.Contains(s)) return false;
            try { if (n.GetIPProperties().GatewayAddresses.Count == 0) return false; } catch { return false; }
            return true;
        }

        static void ReadNet(out long rx, out long tx)
        {
            rx = 0; tx = 0;
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!IsRealAdapter(n)) continue;
                    IPv4InterfaceStatistics st = n.GetIPv4Statistics();
                    rx += st.BytesReceived; tx += st.BytesSent;
                }
            }
            catch { }
        }

        public void Sample()
        {
            try { if (cpu != null) CpuPct = Math.Min(100.0, Math.Max(0.0, cpu.NextValue())); } catch { }
            try
            {
                if (perThread != null)
                {
                    double sum = 0; int n = 0;
                    foreach (PerformanceCounter pc in perThread) { if (pc == null) continue; sum += Math.Min(100.0, pc.NextValue()); n++; }
                    if (n > 0) PCorePct = sum / n;
                }
            }
            catch { }
            try
            {
                MEMORYSTATUSEX m = new MEMORYSTATUSEX(); m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref m))
                {
                    RamTotalGb = m.ullTotalPhys / 1073741824.0; RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
                    RamPct = RamUsedGb / RamTotalGb * 100.0;
                }
            }
            catch { }
            try
            {
                if (nvml)
                {
                    NvUtil u; NvMem mem; uint t;
                    if (nvmlDeviceGetUtilizationRates(gpu, out u) == 0) GpuPct = (int)u.gpu;
                    if (nvmlDeviceGetMemoryInfo(gpu, out mem) == 0) { VramUsedGb = mem.used / 1073741824.0; VramTotalGb = mem.total / 1073741824.0; }
                    if (nvmlDeviceGetTemperature(gpu, 0, out t) == 0) GpuTemp = (int)t;
                }
                else if (gpuCounters != null && gpuCounters.Count > 0)
                {
                    double sum = 0; foreach (PerformanceCounter pc in gpuCounters) { try { sum += pc.NextValue(); } catch { } }
                    GpuPct = (int)Math.Min(100, Math.Round(sum));
                }
            }
            catch { }
            DateTime now = DateTime.UtcNow; long rx, tx; ReadNet(out rx, out tx);
            double dt = (now - lastNet).TotalSeconds;
            if (dt > 0.2)
            {
                DownMbps = Math.Max(0, (rx - lastRx) * 8.0 / 1e6 / dt); UpMbps = Math.Max(0, (tx - lastTx) * 8.0 / 1e6 / dt);
                lastRx = rx; lastTx = tx; lastNet = now;
            }
        }

        public void Dispose()
        {
            if (cpu != null) { cpu.Dispose(); cpu = null; }
            if (perThread != null) { foreach (PerformanceCounter pc in perThread) if (pc != null) pc.Dispose(); perThread = null; }
            if (gpuCounters != null) { foreach (PerformanceCounter pc in gpuCounters) pc.Dispose(); gpuCounters = null; }
            if (nvml) { try { nvmlShutdown(); } catch { } nvml = false; }
        }
    }

    // ------------------------------------------------------------ main window
    class MainForm : Form
    {
        readonly TrayApp app;
        readonly float scale;
        public bool ForceClose;
        TextLabel lblSub, lblState, lblDetail, lblLast, lblSpeed;
        StatusDot dot;
        Btn btnToggle, btnLaunch, btnScopeMachine, btnScopeGame, btnSpeed, btnAdmin;
        Toggle tgAuto, tgNotify, tgStartup;
        StatTile tCpu, tPcore, tRam, tGpu, tNet;
        CardPanel sys;
        System.Windows.Forms.Timer timer;
        SysStats stats;
        NetMonitor netMon;
        SpeedTest speed = new SpeedTest();
        readonly Dictionary<int, long> lastGameRx = new Dictionary<int, long>(), lastGameTx = new Dictionary<int, long>();
        DateTime lastGameT = DateTime.MinValue;
        double gameDown = -1, gameUp = -1;
        bool syncing, active, lastShowP;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        int S(int v) { return (int)Math.Round(v * scale); }
        static int Rgb(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        public MainForm(TrayApp app)
        {
            this.app = app;
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = "PCoreLock";
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Page;
            ForeColor = Theme.T1;
            Font = Theme.Ui(10f, false);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(S(760), S(612));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---- header
            LogoMark logo = new LogoMark { Left = S(28), Top = S(24), Width = S(34), Height = S(34) };
            TextLabel title = L("PCoreLock", 21f, true, Theme.T1, 74, 18, 300, 34);
            lblSub = L("", 9f, false, Theme.T3, 76, 54, 640, 20);
            Controls.AddRange(new Control[] { logo, title, lblSub });

            // ---- status card
            CardPanel hero = new CardPanel { Left = S(28), Top = S(88), Width = S(704), Height = S(124) };
            dot = new StatusDot { Left = S(26), Top = S(30), Width = S(20), Height = S(20) };
            lblState = L("", 17f, true, Theme.T1, 58, 22, 390, 34);
            lblDetail = L("", 9f, false, Theme.T2, 58, 62, 390, 20);
            lblDetail.Font = Theme.Mono(9f);
            btnToggle = new Btn { Left = S(704 - 26 - 214), Top = S(20), Width = S(214), Height = S(46), Primary = true, Font = Theme.Ui(10.5f, true), Text = "ล็อก P-core ตอนนี้" };
            btnLaunch = new Btn { Left = S(704 - 26 - 214), Top = S(74), Width = S(214), Height = S(34), Font = Theme.Ui(10f, false), Text = "เปิด FiveM" };
            btnToggle.Click += delegate { app.ToggleNow(); RefreshAll(); };
            btnLaunch.Click += delegate { app.LaunchFiveM(); };
            hero.Controls.AddRange(new Control[] { dot, lblState, lblDetail, btnToggle, btnLaunch });
            Controls.Add(hero);

            // ---- system card: tiles + a toolbar for the network scope and the speed test
            sys = new CardPanel { Left = S(28), Top = S(228), Width = S(704), Height = S(240) };
            TextLabel st = L("ระบบ", 11.5f, true, Theme.T1, 26, 16, 200, 24);
            TextLabel sh = L("อัปเดตทุก 1 วินาที เฉพาะตอนเปิดหน้าต่าง (พับหรือปิดแล้วหยุด)", 8.5f, false, Theme.T3, 704 - 26 - 400, 18, 400, 20);
            sh.Align = 2;
            sys.Controls.AddRange(new Control[] { st, sh });
            tCpu = NewTile("CPU รวม"); tPcore = NewTile("CPU P-core"); tRam = NewTile("RAM"); tGpu = NewTile("GPU"); tNet = NewTile("เน็ต");
            Controls.Add(sys);

            btnScopeMachine = new Btn { Left = S(26), Top = S(176), Width = S(104), Height = S(34), Font = Theme.Ui(9f, false), Text = "ทั้งเครื่อง" };
            btnScopeGame = new Btn { Left = S(26 + 104 + 6), Top = S(176), Width = S(104), Height = S(34), Font = Theme.Ui(9f, false), Text = "เฉพาะเกม" };
            btnSpeed = new Btn { Left = S(26 + 214 + 16), Top = S(176), Width = S(150), Height = S(34), Font = Theme.Ui(9f, false), Text = "ทดสอบความเร็ว" };
            btnAdmin = new Btn { Left = S(26 + 214 + 16), Top = S(176), Width = S(190), Height = S(34), Font = Theme.Ui(9f, false), Text = "เปิดแบบ Administrator", Visible = false };
            lblSpeed = L("", 9f, false, Theme.T2, 26 + 214 + 16 + 150 + 14, 176, 704 - 26 - (26 + 214 + 16 + 150 + 14), 34);
            btnScopeMachine.Click += delegate { SetScope("machine"); };
            btnScopeGame.Click += delegate { SetScope("game"); };
            btnSpeed.Click += delegate { speed.Start(); RefreshAll(); };
            btnAdmin.Click += delegate { app.RelaunchAsAdmin(); };
            sys.Controls.AddRange(new Control[] { btnScopeMachine, btnScopeGame, btnSpeed, btnAdmin, lblSpeed });

            // ---- settings strip
            CardPanel set = new CardPanel { Left = S(28), Top = S(484), Width = S(704), Height = S(64) };
            tgAuto = AddSetting(set, 0, "ล็อกอัตโนมัติ");
            tgNotify = AddSetting(set, 1, "แจ้งเตือน");
            tgStartup = AddSetting(set, 2, "เปิดพร้อม Windows");
            tgAuto.CheckedChanged += delegate { if (!syncing) app.SetAuto(tgAuto.Checked); };
            tgNotify.CheckedChanged += delegate { if (!syncing) app.SetNotify(tgNotify.Checked); };
            tgStartup.CheckedChanged += delegate { if (!syncing) app.SetStartupEnabled(tgStartup.Checked); };
            Controls.Add(set);

            // ---- footer: last event on the left, credit on the right
            lblLast = L("", 8.5f, false, Theme.T3, 30, 564, 420, 22);
            TextLabel credit = L("dev @PPekKunGzDev · v" + Program.Version, 8.5f, false, Theme.T3, 760 - 28 - 260, 564, 260, 22);
            credit.Font = Theme.Mono(8.5f); credit.Align = 2;
            Controls.AddRange(new Control[] { lblLast, credit });

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { Tick(); };
        }

        StatTile NewTile(string label)
        {
            StatTile t = new StatTile { Top = S(56), Height = S(100), UiScale = scale, Label = label };
            sys.Controls.Add(t);
            return t;
        }

        TextLabel L(string text, float pt, bool bold, Color c, int x, int y, int w, int h)
        {
            TextLabel l = new TextLabel();
            l.Text = text; l.Font = Theme.Ui(pt, bold); l.ForeColor = c;
            l.Left = S(x); l.Top = S(y); l.Width = S(w); l.Height = S(h); l.VCenter = true;
            return l;
        }

        Toggle AddSetting(CardPanel card, int col, string label)
        {
            int w = (704 - 48 - 2 * 24) / 3, x = 24 + col * (w + 24);
            Toggle t = new Toggle { Left = S(x), Top = S(20), Width = S(44), Height = S(24) };
            card.Controls.Add(t);
            card.Controls.Add(L(label, 10f, false, Theme.T1, x + 56, 20, w - 56, 24));
            return t;
        }

        // lay the visible tiles out evenly across the card
        void LayoutTiles(bool showP)
        {
            List<StatTile> v = new List<StatTile>();
            v.Add(tCpu); if (showP) v.Add(tPcore); v.Add(tRam); v.Add(tGpu); v.Add(tNet);
            tPcore.Visible = showP;
            int gap = 10, total = 704 - 52, w = (total - gap * (v.Count - 1)) / v.Count;
            for (int i = 0; i < v.Count; i++) { v[i].Left = S(26 + i * (w + gap)); v[i].Width = S(w); v[i].Invalidate(); }
        }

        void SetScope(string scope)
        {
            if (app.Cfg.NetScope == scope) return;
            app.SetNetScope(scope);
            lastGameRx.Clear(); lastGameTx.Clear(); gameDown = gameUp = -1; lastGameT = DateTime.MinValue;
            EnsureNetMonitor();
            RefreshAll();
        }

        void EnsureNetMonitor()
        {
            bool need = active && app.Cfg.NetScope == "game" && NetMonitor.IsAdmin();
            if (need && netMon == null) { netMon = new NetMonitor(); Log.Write(netMon.Error.Length > 0 ? "network monitor failed: " + netMon.Error : "network monitor (ETW) started"); }
            if (!need && netMon != null) { netMon.Dispose(); netMon = null; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int v = 1; DwmSetWindowAttribute(Handle, 20, ref v, 4);          // dark title bar
                int cap = Rgb(Theme.Page); DwmSetWindowAttribute(Handle, 35, ref cap, 4);   // caption colour (Windows 11)
                int txt = Rgb(Theme.T1); DwmSetWindowAttribute(Handle, 36, ref txt, 4);
                int brd = Rgb(Theme.Line); DwmSetWindowAttribute(Handle, 34, ref brd, 4);
            }
            catch { }
        }

        // the 1-second updates run only while the window is shown AND not minimized
        void Resume()
        {
            if (active) return;
            active = true;
            stats = new SysStats(app.Cpu);
            EnsureNetMonitor();
            RefreshAll(); timer.Start();
        }

        void Pause()
        {
            if (!active) return;
            active = false;
            timer.Stop();
            if (stats != null) { stats.Dispose(); stats = null; }
            if (netMon != null) { netMon.Dispose(); netMon = null; }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && WindowState != FormWindowState.Minimized) Resume(); else Pause();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!Visible) return;
            if (WindowState == FormWindowState.Minimized) Pause(); else Resume();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!ForceClose && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None)) { e.Cancel = true; Hide(); return; }
            Pause();
            base.OnFormClosing(e);
        }

        void Tick()
        {
            if (stats != null) stats.Sample();
            RefreshAll();
        }

        static string Pct0(double v) { return v < 0 ? "—" : Math.Round(v).ToString(CultureInfo.InvariantCulture) + "%"; }
        static string Mb(double v) { return v >= 100 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.0", CultureInfo.InvariantCulture); }

        static string Pretty(string raw)
        {
            if (raw == null || raw.Length < 21) return "";
            string t = raw.Substring(11, 8), m = raw.Substring(20);
            if (m.StartsWith("started v")) m = "เริ่มทำงาน " + m.Substring(8, Math.Max(0, m.IndexOf(';') - 8));
            else if (m.StartsWith("locked")) m = "ล็อกให้ใช้ P-core";
            else if (m.StartsWith("unlocked")) m = "ปลดล็อก (ใช้ทุกคอร์)";
            else if (m.StartsWith("game started")) m = "เกมเริ่มทำงาน";
            else if (m.StartsWith("auto-lock")) m = "ล็อกอัตโนมัติ " + (m.EndsWith("on") ? "เปิด" : "ปิด");
            else if (m == "exit") m = "ปิดโปรแกรม";
            else if (m.Contains("failed")) m = "ผิดพลาด: " + m;
            return t + " · " + m;
        }

        // bytes the game processes (everything named FiveM*) moved over the network, as Mbps
        void SampleGameNet()
        {
            gameDown = gameUp = -1;
            if (netMon == null) return;
            List<int> pids = new List<int>();
            foreach (Process p in Process.GetProcesses())
            {
                try { if (p.ProcessName.StartsWith(app.NetProcPrefix, StringComparison.OrdinalIgnoreCase)) pids.Add(p.Id); } catch { }
                p.Dispose();
            }
            if (app.DebugNet) Log.Write(string.Format(CultureInfo.InvariantCulture, "debug-net: events {0}, matched {1}, pids for '{2}*' = {3}", netMon.Events, netMon.Matched, app.NetProcPrefix, pids.Count));
            DateTime now = DateTime.UtcNow;
            double rxd = 0, txd = 0;
            foreach (int pid in pids)
            {
                long r, t; netMon.Totals(new int[] { pid }, out r, out t);
                long lr, lt;
                if (lastGameRx.TryGetValue(pid, out lr)) rxd += Math.Max(0, r - lr);
                if (lastGameTx.TryGetValue(pid, out lt)) txd += Math.Max(0, t - lt);
                lastGameRx[pid] = r; lastGameTx[pid] = t;
            }
            double dt = (now - lastGameT).TotalSeconds;
            lastGameT = now;
            if (dt > 0.2 && dt < 10 && pids.Count > 0) { gameDown = rxd * 8.0 / 1e6 / dt; gameUp = txd * 8.0 / 1e6 / dt; if (app.DebugNet && (gameDown > 0.5 || gameUp > 0.5)) Log.Write(string.Format(CultureInfo.InvariantCulture, "net[{0}*] down {1:0.0} up {2:0.0} Mbps, {3} process(es)", app.NetProcPrefix, gameDown, gameUp, pids.Count)); }
            else if (pids.Count == 0) { gameDown = 0; gameUp = 0; }
        }

        public void RefreshAll()
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            GameState s = app.QueryState();
            CpuTopology cpu = app.Cpu;
            lblSub.Text = cpu.Name + (cpu.Hybrid ? string.Format(" · P-core {0} จาก {1} threads · mask 0x{2:X}", cpu.PCount, cpu.TotalCount, app.TargetMask) : " · ไม่ใช่ CPU แบบ P-core/E-core");
            if (!s.Supported)
            {
                dot.Fill = Theme.T3; lblState.Text = "ไม่มีอะไรให้ล็อก";
                lblDetail.Text = "CPU นี้ไม่ได้แยก P-core กับ E-core";
                btnToggle.Enabled = false;
            }
            else if (!s.Running)
            {
                dot.Fill = Theme.T3; lblState.Text = "ยังไม่ได้เปิดเกม";
                lblDetail.Text = app.Cfg.AutoLock ? "จะล็อกให้เองตอนเกมเริ่ม" : "ล็อกอัตโนมัติปิดอยู่ กดล็อกเองหลังเปิดเกม";
                btnToggle.Enabled = false;
                btnToggle.Text = "ล็อก P-core ตอนนี้";
            }
            else
            {
                dot.Fill = s.Locked ? Theme.Good : Theme.Before;
                lblState.Text = s.Locked ? "ล็อกแล้ว · เกมใช้ P-core เท่านั้น" : "เกมกำลังใช้ทุกคอร์";
                string up = "";
                if (s.UptimeSec >= 0) up = string.Format(" · เปิดมา {0}:{1:00}:{2:00}", s.UptimeSec / 3600, (s.UptimeSec / 60) % 60, s.UptimeSec % 60);
                lblDetail.Text = string.Format("{0} · pid {1}{2}", s.Name, s.Pid, up);
                btnToggle.Enabled = true;
                btnToggle.Text = s.Locked ? "ปลดล็อก (ใช้ทุกคอร์)" : "ล็อก P-core ตอนนี้";
            }
            dot.Invalidate();
            btnLaunch.Enabled = app.CanLaunch() && !s.Running;          // greyed out while the game is already open
            btnLaunch.Text = s.Running ? "เกมเปิดอยู่แล้ว" : "เปิด FiveM";

            // ---- system tiles
            bool showP = s.Running && s.Locked && cpu.Hybrid;
            if (showP != lastShowP || !tCpu.Visible) { LayoutTiles(showP); lastShowP = showP; }
            if (stats != null)
            {
                tCpu.Set(Pct0(stats.CpuPct), cpu.TotalCount + " threads", (float)stats.CpuPct);
                if (showP) tPcore.Set(Pct0(stats.PCorePct), cpu.PCount + " threads", (float)stats.PCorePct);
                tRam.Set(Pct0(stats.RamPct), stats.RamPct < 0 ? "" : string.Format("{0:0.0} / {1:0} GB", stats.RamUsedGb, stats.RamTotalGb), (float)stats.RamPct);
                string gsub = stats.VramUsedGb < 0 ? "" : string.Format("{0:0.0}/{1:0} GB{2}", stats.VramUsedGb, stats.VramTotalGb, stats.GpuTemp >= 0 ? " · " + stats.GpuTemp + "°C" : "");
                tGpu.Set(stats.GpuPct < 0 ? "—" : stats.GpuPct + "%", gsub, stats.GpuPct);

                bool gameScope = app.Cfg.NetScope == "game";
                tNet.Label = gameScope ? "เน็ต · เกม" : "เน็ต · ทั้งเครื่อง";
                if (!gameScope)
                {
                    if (stats.DownMbps < 0) tNet.Set("—", "", -1);
                    else tNet.Set("↓ " + Mb(stats.DownMbps), "↑ " + Mb(stats.UpMbps) + " Mbps", -1);
                }
                else if (!NetMonitor.IsAdmin()) tNet.Set("—", "ต้องเปิดแบบ Admin", -1);
                else if (netMon == null || netMon.Error.Length > 0) tNet.Set("—", netMon == null ? "" : netMon.Error, -1);
                else { SampleGameNet(); if (gameDown < 0) tNet.Set("—", "รอข้อมูล…", -1); else tNet.Set("↓ " + Mb(gameDown), "↑ " + Mb(gameUp) + " Mbps", -1); }
            }

            // ---- network scope + speed test controls
            bool game = app.Cfg.NetScope == "game";
            btnScopeMachine.Selected = !game; btnScopeGame.Selected = game;
            btnScopeMachine.Invalidate(); btnScopeGame.Invalidate();
            bool needAdmin = game && !NetMonitor.IsAdmin();
            btnAdmin.Visible = needAdmin; btnSpeed.Visible = !needAdmin; lblSpeed.Visible = !needAdmin;
            btnSpeed.Enabled = !speed.Busy;
            btnSpeed.Text = speed.Busy ? "กำลังวัด…" : "ทดสอบความเร็ว";
            if (speed.Busy) lblSpeed.Text = speed.Status;
            else if (speed.Status.Length > 0) lblSpeed.Text = speed.Status;
            else if (speed.Down >= 0)
                lblSpeed.Text = string.Format("↓ {0} · ↑ {1} Mbps · ping {2:0} ms  ({3:HH:mm})", Mb(speed.Down), Mb(speed.Up), speed.PingMs, speed.Finished);
            else lblSpeed.Text = "วัดกับ Cloudflare · ใช้ข้อมูล ~100–250 MB";

            syncing = true;
            tgAuto.SetSilently(app.Cfg.AutoLock); tgNotify.SetSilently(app.Cfg.Notify); tgStartup.SetSilently(TrayApp.IsStartupEnabled());
            syncing = false;

            string[] last = Log.Tail(1);
            lblLast.Text = last.Length > 0 ? "ล่าสุด " + Pretty(last[0]) : "";
        }
    }

    // ------------------------------------------------------------ tray app
    class TrayApp : ApplicationContext
    {
        readonly Settings cfg;
        readonly CpuTopology cpu;
        readonly Regex rx;
        readonly long targetMask;
        readonly Control sync;
        readonly NotifyIcon ni;
        readonly ContextMenuStrip menu;
        ToolStripMenuItem miOpen, miStatus, miToggle, miAuto, miNotify, miStartup, miLaunch;
        ManagementEventWatcher watcher;
        System.Windows.Forms.Timer fallbackTimer;
        readonly HashSet<int> seen = new HashSet<int>();
        Icon iconIdle, iconLocked;
        bool lastLocked;
        MainForm form;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public bool DebugNet;
        public string NetProcPrefix = "FiveM";      // processes whose name starts with this count as "the game" for the network tile
        public Settings Cfg { get { return cfg; } }
        public CpuTopology Cpu { get { return cpu; } }
        public long TargetMask { get { return targetMask; } }

        public TrayApp(string[] args)
        {
            Theme.Init();
            cfg = Settings.Load();
            bool lockNow = false, minimized = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pattern" && i + 1 < args.Length) cfg.Pattern = args[++i];
                else if (args[i] == "--mask" && i + 1 < args.Length) cfg.MaskOverride = Settings.ParseMask(args[++i]);
                else if (args[i] == "--lock-now") lockNow = true;
                else if (args[i] == "--minimized") minimized = true;
                else if (args[i] == "--net-game") cfg.NetScope = "game";
                else if (args[i] == "--debug-net") DebugNet = true;
                else if (args[i] == "--net-proc" && i + 1 < args.Length) NetProcPrefix = args[++i];
            }
            try { rx = new Regex(cfg.Pattern, RegexOptions.IgnoreCase); }
            catch { rx = new Regex(Program.DefaultPattern, RegexOptions.IgnoreCase); cfg.Pattern = Program.DefaultPattern; }

            cpu = CpuTopology.Detect();
            targetMask = cfg.MaskOverride != 0 ? cfg.MaskOverride : cpu.PMask;

            sync = new Control();
            sync.CreateControl();
            IntPtr h = sync.Handle;   // force handle creation so BeginInvoke works from WMI threads

            iconIdle = MakeIcon(false);
            iconLocked = MakeIcon(true);

            Font f = new Font("Leelawadee UI", 9.5f);
            menu = new ContextMenuStrip();
            menu.Font = f;
            menu.ShowImageMargin = false;
            miOpen = new ToolStripMenuItem("เปิดหน้าต่าง");
            miOpen.Font = new Font(f, FontStyle.Bold);
            miOpen.Click += delegate { ShowWindow(); };
            miStatus = new ToolStripMenuItem("...") { Enabled = false };
            miToggle = new ToolStripMenuItem("ล็อก P-core ตอนนี้");
            miToggle.Click += delegate { ToggleNow(); };
            miAuto = new ToolStripMenuItem("ล็อกอัตโนมัติเมื่อเปิดเกม") { CheckOnClick = true, Checked = cfg.AutoLock };
            miAuto.Click += delegate { SetAuto(miAuto.Checked); };
            miNotify = new ToolStripMenuItem("แจ้งเตือนเมื่อล็อก") { CheckOnClick = true, Checked = cfg.Notify };
            miNotify.Click += delegate { SetNotify(miNotify.Checked); };
            miStartup = new ToolStripMenuItem("เปิดพร้อม Windows") { CheckOnClick = true, Checked = IsStartupEnabled() };
            miStartup.Click += delegate { SetStartupEnabled(miStartup.Checked); };
            miLaunch = new ToolStripMenuItem("เปิด FiveM");
            miLaunch.Click += delegate { LaunchFiveM(); };
            ToolStripMenuItem miLog = new ToolStripMenuItem("เปิดโฟลเดอร์ log");
            miLog.Click += delegate { OpenLogFolder(); };
            ToolStripMenuItem miAbout = new ToolStripMenuItem("เกี่ยวกับ PCoreLock");
            miAbout.Click += delegate { ShowAbout(); };
            ToolStripMenuItem miExit = new ToolStripMenuItem("ออก");
            miExit.Click += delegate { ExitApp(); };
            menu.Items.AddRange(new ToolStripItem[] { miOpen, new ToolStripSeparator(), miStatus, miToggle, new ToolStripSeparator(), miAuto, miNotify, miStartup,
                new ToolStripSeparator(), miLaunch, miLog, miAbout, new ToolStripSeparator(), miExit });
            menu.Opening += delegate { RefreshStatus(); };

            ni = new NotifyIcon();
            ni.Icon = iconIdle;
            ni.Text = "PCoreLock";
            ni.ContextMenuStrip = menu;
            ni.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (form != null && form.Visible && form.ContainsFocus) form.Hide(); else ShowWindow();
            };
            ni.Visible = true;

            Log.Write(string.Format("started v{0}; hybrid={1} P={2}/{3} threads mask=0x{4:X} pattern={5}", Program.Version, cpu.Hybrid, cpu.PCount, cpu.TotalCount, targetMask, cfg.Pattern));

            StartShowListener();
            StartWatching();
            if (lockNow || cfg.AutoLock) LockAll(false);
            RefreshStatus();
            if (!minimized) ShowWindow();
        }

        // ---- a second launch signals this event; we answer by showing the window
        void StartShowListener()
        {
            try
            {
                EventWaitHandle evt = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
                Thread th = new Thread(delegate()
                {
                    while (true)
                    {
                        evt.WaitOne();
                        Log.Write("window requested by a second launch");
                        try { sync.BeginInvoke((MethodInvoker)delegate { ShowWindow(); }); } catch (Exception ex) { Log.Write("show request failed: " + ex.Message); return; }
                    }
                });
                th.IsBackground = true;
                th.Start();
            }
            catch (Exception ex) { Log.Write("show listener failed: " + ex.Message); }
        }

        // ---- window
        public void ShowWindow()
        {
            if (form == null || form.IsDisposed) form = new MainForm(this);
            if (!form.Visible) form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
            form.RefreshAll();
        }

        // ---- watching for the game (event driven; WMI does the waiting)
        void StartWatching()
        {
            try
            {
                watcher = new ManagementEventWatcher(new WqlEventQuery("__InstanceCreationEvent", TimeSpan.FromSeconds(2), "TargetInstance ISA 'Win32_Process'"));
                watcher.EventArrived += OnProcessCreated;
                watcher.Start();
            }
            catch (Exception ex)
            {
                // WMI unavailable: fall back to a slow check
                Log.Write("WMI watcher failed (" + ex.Message + "); using 5 s fallback timer");
                fallbackTimer = new System.Windows.Forms.Timer();
                fallbackTimer.Interval = 5000;
                fallbackTimer.Tick += delegate { if (cfg.AutoLock) LockAll(false); };
                fallbackTimer.Start();
            }
        }

        void OnProcessCreated(object sender, EventArrivedEventArgs e)
        {
            try
            {
                ManagementBaseObject t = (ManagementBaseObject)e.NewEvent["TargetInstance"];
                string name = Convert.ToString(t["Name"]);
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                if (!rx.IsMatch(name)) return;
                int pid = Convert.ToInt32(t["ProcessId"]);
                sync.BeginInvoke((MethodInvoker)delegate { OnGameStarted(pid, name); });
            }
            catch (Exception ex) { Log.Write("event handler: " + ex.Message); }
        }

        void OnGameStarted(int pid, string name)
        {
            Log.Write("game started: " + name + " pid " + pid);
            RefreshStatus();
            if (!cfg.AutoLock) return;
            // lock shortly after start, then verify once more a few seconds later in case something resets it
            System.Windows.Forms.Timer first = new System.Windows.Forms.Timer();
            first.Interval = 700;
            first.Tick += delegate
            {
                first.Stop(); first.Dispose();
                ApplyTo(pid, true);
                System.Windows.Forms.Timer second = new System.Windows.Forms.Timer();
                second.Interval = 6000;
                second.Tick += delegate { second.Stop(); second.Dispose(); ApplyTo(pid, false); };
                second.Start();
            };
            first.Start();
        }

        // ---- locking
        List<Process> FindGames()
        {
            List<Process> r = new List<Process>();
            foreach (Process p in Process.GetProcesses())
            {
                bool ok = false;
                try { ok = rx.IsMatch(p.ProcessName); } catch { }
                if (ok) r.Add(p); else p.Dispose();
            }
            return r;
        }

        static long GetMask(Process p)
        {
            try { return p.ProcessorAffinity.ToInt64(); } catch { return -1; }
        }

        public GameState QueryState()
        {
            GameState s = new GameState();
            s.Supported = cpu.Hybrid || cfg.MaskOverride != 0;
            List<Process> games = FindGames();
            if (games.Count > 0)
            {
                s.Running = true; s.Pid = games[0].Id; s.Name = games[0].ProcessName;
                s.Mask = GetMask(games[0]);
                s.Locked = s.Mask == targetMask;
                try { s.UptimeSec = (long)(DateTime.Now - games[0].StartTime).TotalSeconds; } catch { }
            }
            foreach (Process p in games) p.Dispose();
            return s;
        }

        bool ApplyTo(int pid, bool announce)
        {
            if (!cpu.Hybrid && cfg.MaskOverride == 0) return false;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    long before = GetMask(p);
                    if (before == targetMask) return true;
                    p.ProcessorAffinity = new IntPtr(targetMask);
                    Log.Write(string.Format("locked {0} pid {1}: 0x{2:X} -> 0x{3:X}", p.ProcessName, pid, before, targetMask));
                    if (announce && cfg.Notify) Balloon("ล็อก FiveM ให้ใช้ P-core แล้ว", string.Format("{0} (pid {1}) · {2} threads", p.ProcessName, pid, CpuTopology.BitCount(targetMask)));
                    RefreshStatus();
                    return true;
                }
            }
            catch (Win32Exception ex)
            {
                Log.Write("lock failed pid " + pid + ": " + ex.Message);
                Balloon("ล็อกไม่สำเร็จ", "เกมน่าจะรันด้วยสิทธิ์ Administrator ลองเปิด PCoreLock แบบ Run as administrator");
            }
            catch (Exception ex) { Log.Write("lock failed pid " + pid + ": " + ex.Message); }
            return false;
        }

        void LockAll(bool announce)
        {
            foreach (Process p in FindGames()) { int pid = p.Id; p.Dispose(); ApplyTo(pid, announce || !seen.Contains(pid)); seen.Add(pid); }
            RefreshStatus();
        }

        void UnlockAll()
        {
            foreach (Process p in FindGames())
            {
                try { long before = GetMask(p); p.ProcessorAffinity = new IntPtr(cpu.AllMask); Log.Write(string.Format("unlocked {0} pid {1}: 0x{2:X} -> 0x{3:X}", p.ProcessName, p.Id, before, cpu.AllMask)); }
                catch (Exception ex) { Log.Write("unlock failed: " + ex.Message); }
                p.Dispose();
            }
            RefreshStatus();
        }

        public void ToggleNow()
        {
            GameState s = QueryState();
            if (!s.Running) { Balloon("ยังไม่เจอเกม", "เปิด FiveM ก่อน หรือเปิด \"ล็อกอัตโนมัติ\" ไว้ ระบบจะล็อกให้เองตอนเกมเริ่ม"); return; }
            if (s.Locked) { UnlockAll(); Balloon("ปลดล็อกแล้ว", "เกมกลับไปใช้ทุกคอร์"); }
            else { LockAll(true); }
        }

        // ---- settings used by both the menu and the window
        public void SetAuto(bool on)
        {
            cfg.AutoLock = on; cfg.Save(); miAuto.Checked = on;
            Log.Write("auto-lock " + (on ? "on" : "off"));
            if (on) LockAll(false);
            RefreshStatus();
        }

        public void SetNotify(bool on) { cfg.Notify = on; cfg.Save(); miNotify.Checked = on; }

        public void SetNetScope(string scope) { cfg.NetScope = scope == "game" ? "game" : "machine"; cfg.Save(); Log.Write("network scope: " + cfg.NetScope); }

        // per-game network numbers need an elevated ETW session; start a new copy through the UAC prompt, then close this one
        public void RelaunchAsAdmin()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--wait-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
                psi.UseShellExecute = true; psi.Verb = "runas";
                Process.Start(psi);
                Log.Write("relaunching as administrator");
                ExitApp();
            }
            catch (Exception ex) { Log.Write("admin relaunch cancelled: " + ex.Message); }
        }

        public void SetStartupEnabled(bool on)
        {
            SetStartup(on); miStartup.Checked = IsStartupEnabled();
        }

        // ---- UI state
        public void RefreshStatus()
        {
            GameState s = QueryState();
            string text;
            if (!s.Supported)
            {
                text = "CPU นี้ไม่มี P-core/E-core แยกกัน ไม่มีอะไรให้ล็อก";
                miToggle.Enabled = false; miAuto.Enabled = false;
            }
            else if (!s.Running)
            {
                text = "เกม: ยังไม่ได้เปิด" + (cfg.AutoLock ? " (รอล็อกอัตโนมัติ)" : "");
                miToggle.Enabled = false;
            }
            else
            {
                text = string.Format("เกมเปิดอยู่ (pid {0}) · {1}", s.Pid, s.Locked ? "ใช้ P-core เท่านั้น" : (s.Mask == cpu.AllMask ? "ใช้ทุกคอร์" : string.Format("mask 0x{0:X}", s.Mask)));
                miToggle.Enabled = true;
            }
            miToggle.Text = s.Locked ? "ปลดล็อก (ใช้ทุกคอร์)" : "ล็อก P-core ตอนนี้";
            miStatus.Text = text;
            miLaunch.Enabled = CanLaunch();
            miAuto.Checked = cfg.AutoLock; miNotify.Checked = cfg.Notify;
            ni.Text = s.Locked ? "PCoreLock · P-core ล็อกอยู่" : "PCoreLock";
            if (s.Locked != lastLocked || ni.Icon == null) { ni.Icon = s.Locked ? iconLocked : iconIdle; lastLocked = s.Locked; }
            if (form != null && !form.IsDisposed && form.Visible) form.RefreshAll();
        }

        void Balloon(string title, string text)
        {
            if (ni == null) return;
            ni.BalloonTipTitle = title; ni.BalloonTipText = text; ni.BalloonTipIcon = ToolTipIcon.Info;
            ni.ShowBalloonTip(2500);
        }

        static string FiveMExe()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.exe");
        }

        public bool CanLaunch() { return File.Exists(FiveMExe()); }

        public void LaunchFiveM()
        {
            try { Process.Start(FiveMExe()); Log.Write("launched FiveM"); }
            catch (Exception ex) { MessageBox.Show("เปิด FiveM ไม่ได้: " + ex.Message, "PCoreLock"); }
        }

        public void OpenLogFolder()
        {
            try { Directory.CreateDirectory(Settings.Dir); Process.Start("explorer.exe", "\"" + Settings.Dir + "\""); } catch { }
        }

        void ShowAbout()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("PCoreLock " + Program.Version);
            sb.AppendLine("ล็อกโปรเซสเกม FiveM ให้ใช้เฉพาะ P-core ของ CPU Intel รุ่น hybrid");
            sb.AppendLine();
            sb.AppendLine(cpu.Hybrid
                ? string.Format("CPU: P-core {0} threads จากทั้งหมด {1} (mask 0x{2:X})", cpu.PCount, cpu.TotalCount, cpu.PMask)
                : "CPU: ไม่ใช่แบบ hybrid");
            if (cfg.MaskOverride != 0) sb.AppendLine(string.Format("ใช้ mask ที่กำหนดเอง 0x{0:X}", cfg.MaskOverride));
            sb.AppendLine("โปรเซสที่จัดการ: " + cfg.Pattern);
            sb.AppendLine();
            sb.AppendLine("ไม่มีการเช็คเบื้องหลังตลอดเวลา Windows แจ้งเมื่อมีโปรเซสใหม่เริ่มทำงาน");
            sb.AppendLine("หน้าต่างอัปเดตทุก 1 วินาทีเฉพาะตอนเปิดอยู่ (ปิดหน้าต่างแล้วไม่มีอะไรทำงาน)");
            sb.AppendLine("ปิดโปรแกรมแล้ว เกมที่ถูกล็อกจะยังล็อกต่อจนกว่าจะปิดเกม");
            sb.AppendLine();
            sb.AppendLine("ไฟล์ตั้งค่าและ log: " + Settings.Dir);
            sb.AppendLine();
            sb.AppendLine("dev @PPekKunGzDev");
            MessageBox.Show(sb.ToString(), "เกี่ยวกับ PCoreLock", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---- start with Windows (opt-in, current user only)
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static bool IsStartupEnabled()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) { return k != null && k.GetValue("PCoreLock") != null; } }
            catch { return false; }
        }
        static void SetStartup(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (on) k.SetValue("PCoreLock", "\"" + Application.ExecutablePath + "\" --minimized");
                    else k.DeleteValue("PCoreLock", false);
                }
                Log.Write("start with Windows " + (on ? "on" : "off"));
            }
            catch (Exception ex) { Log.Write("startup toggle failed: " + ex.Message); }
        }

        // ---- icon: four squares like the logo of the guide; blue/orange when locked, grey when idle
        static Icon MakeIcon(bool locked)
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    Color tl = locked ? Color.FromArgb(231, 102, 36) : Color.FromArgb(120, 128, 146);
                    Color tr = locked ? Color.FromArgb(51, 140, 237) : Color.FromArgb(150, 158, 176);
                    Color bl = locked ? Color.FromArgb(120, 128, 146) : Color.FromArgb(96, 104, 122);
                    Color br = locked ? Color.FromArgb(51, 140, 237) : Color.FromArgb(150, 158, 176);
                    FillRound(g, tl, 2, 2); FillRound(g, tr, 17, 2); FillRound(g, bl, 2, 17); FillRound(g, br, 17, 17);
                }
                IntPtr h = b.GetHicon();
                Icon ic = (Icon)Icon.FromHandle(h).Clone();
                DestroyIcon(h);
                return ic;
            }
        }
        static void FillRound(Graphics g, Color c, int x, int y)
        {
            using (GraphicsPath p = new GraphicsPath())
            using (SolidBrush br = new SolidBrush(c))
            {
                int s = 13, r = 4;
                p.AddArc(x, y, r, r, 180, 90); p.AddArc(x + s - r, y, r, r, 270, 90);
                p.AddArc(x + s - r, y + s - r, r, r, 0, 90); p.AddArc(x, y + s - r, r, r, 90, 90);
                p.CloseFigure();
                g.FillPath(br, p);
            }
        }

        public void ExitApp()
        {
            Log.Write("exit");
            try { if (watcher != null) { watcher.Stop(); watcher.Dispose(); } } catch { }
            if (fallbackTimer != null) fallbackTimer.Stop();
            if (form != null && !form.IsDisposed) { form.ForceClose = true; form.Close(); }
            ni.Visible = false;
            ni.Dispose();
            ExitThread();
        }
    }
}
