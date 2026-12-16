// PCoreLock - tray app that keeps FiveM's game process on the P-cores of an Intel hybrid CPU.
//
// * Single small .exe, no installer, no admin rights. Lives in the notification area; click the icon for the window.
// * Detects P-cores itself (GetLogicalProcessorInformationEx EfficiencyClass) - no hard-coded mask.
// * Does not poll in the background: Windows (WMI) tells it when a process starts. The window refreshes once a
//   second ONLY while it is open; closing it goes back to zero work. The only background job is the update check
//   (a small timer; one request to GitHub every 12 h, off with the "อัปเดตอัตโนมัติ" switch).
//
// Build:  build.cmd  (uses the C# compiler that ships with Windows, .NET Framework 4.x = C# 5, so keep the syntax old-school)
// Options:  --pattern <regex>   process name to manage (default: FiveM game process)
//           --mask <hex>        affinity mask to use instead of the detected P-core mask, e.g. 0xFFFF
//           --lock-now          lock matching processes once at start
//           --minimized         start hidden in the tray (used by "start with Windows")
//           --checks            open the window on the "pre-game check" page
// Updates:  checks the latest GitHub release of this repo every 12 h (switch "อัปเดตอัตโนมัติ"), installs it only after the
//           SHA-256 GitHub reports for the asset matches the download, and only while the game is closed (or when asked).
// Testing:  --dev                     separate instance, settings and log (%APPDATA%\PCoreLock-dev); never touches "start with Windows"
//           --pretend-version x.y.z   act as if this version were running (to test updates against an older release)
//           --update-dry-run          check + download + verify, then delete the download and exit (nothing replaced)
//           --update-now [--no-restart]  check + download + verify + replace this exe, then start it (or not) and exit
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
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("PCoreLock")]
[assembly: AssemblyDescription("Keeps the FiveM game process on the P-cores of an Intel hybrid CPU")]
[assembly: AssemblyProduct("FiveM Performance Guide")]
[assembly: AssemblyCompany("PPekKunGzDev")]
[assembly: AssemblyCopyright("dev @PPekKunGzDev")]
[assembly: AssemblyVersion("0.4.0.0")]
[assembly: AssemblyFileVersion("0.4.0.0")]

namespace PCoreLock
{
    static class Program
    {
        public const string Version = "0.4.0";
        public const string DefaultPattern = @"^FiveM(_b\d+)?_GTAProcess$";
        public static bool Dev;                    // --dev: separate instance, settings and log, for testing
        public static Version PretendVersion;      // --pretend-version: act as if this version were running
        public static string PluginsOverride;      // --plugins-dir (with --dev only): use a copy of FiveM's plugins folder
        public static string CitizenOverride;      // --citizen-ini (with --dev only): use a copy of CitizenFX.ini
        public static bool Classic;                // --classic: the old WinForms window instead of the WPF one
        public static string ShowEventName { get { return Dev ? @"Local\PCoreLock-Dev-ShowWindow" : @"Local\PCoreLock-ShowWindow"; } }
        public static Version Current { get { return PretendVersion != null ? PretendVersion : new Version(Version); } }

        [STAThread]
        static void Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--dev") Dev = true;
                else if (args[i] == "--pretend-version" && i + 1 < args.Length) { try { PretendVersion = new Version(args[++i]); } catch { } }
                else if (args[i] == "--plugins-dir" && i + 1 < args.Length) PluginsOverride = args[++i];
                else if (args[i] == "--citizen-ini" && i + 1 < args.Length) CitizenOverride = args[++i];
                else if (args[i] == "--classic") Classic = true;
            }
            // test hooks (dev only, on copies): install ReShade / write the FiveM acknowledgement line without the window, then exit
            int ir = Array.IndexOf(args, "--install-reshade");
            if (Dev && ir >= 0)
            {
                int ls = Array.IndexOf(args, "--reshade-setup");
                try { Log.Write("install-reshade test: " + ReShadeSetup.Install(ls >= 0 && ls + 1 < args.Length ? args[ls + 1] : null)); }
                catch (Exception ex) { Log.Write("install-reshade test failed: " + ex.Message); }
                return;
            }
            if (Dev && Array.IndexOf(args, "--ack-dialog") >= 0)
            {
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Theme.Init();
                Application.Run(new AckDialog());
                return;
            }
            int ak = Array.IndexOf(args, "--apply-ack");
            if (Dev && ak >= 0 && ak + 1 < args.Length)
            {
                string err = FiveMAck.Apply(args[ak + 1]);
                Log.Write("apply-ack test: " + (err.Length == 0 ? "ok" : err));
                return;
            }
            // test hook (dev only): switch the ReShade preset by name without the window, then exit
            int sp = Array.IndexOf(args, "--set-preset");
            if (Dev && sp >= 0 && sp + 1 < args.Length)
            {
                string want = args[sp + 1], err = "not found";
                foreach (Preflight.PresetFile p in Preflight.ListPresets()) if (p.Name.Equals(want, StringComparison.OrdinalIgnoreCase)) { err = Preflight.SetPreset(p); break; }
                Log.Write("set-preset " + want + ": " + (err.Length == 0 ? "ok" : err));
                return;
            }
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] != "--wait-pid") continue;
                try { Process.GetProcessById(int.Parse(args[i + 1], CultureInfo.InvariantCulture)).WaitForExit(10000); } catch { }
            }
            // update test modes: no tray, no window, result goes to the log
            if (Array.IndexOf(args, "--update-dry-run") >= 0 || Array.IndexOf(args, "--update-now") >= 0) { Environment.ExitCode = Updater.RunCli(args); return; }
            // the elevated helper started by the "เคลียร์แรม" button (through the UAC prompt)
            if (Array.IndexOf(args, "--clear-ram") >= 0) { Environment.ExitCode = RamCleaner.RunElevated(args); return; }
            // writes the app icon (.ico) and an optional preview sheet, used when the logo changes
            int ei = Array.IndexOf(args, "--export-icon");
            if (ei >= 0 && ei + 1 < args.Length)
            {
                int pi = Array.IndexOf(args, "--preview");
                Logo.ExportIco(args[ei + 1]);
                if (pi >= 0 && pi + 1 < args.Length) Logo.ExportPreview(args[pi + 1]);
                return;
            }
            bool created;
            using (Mutex single = new Mutex(true, Dev ? @"Local\PCoreLock-Dev-SingleInstance" : @"Local\PCoreLock-SingleInstance", out created))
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
        public bool AutoUpdate = true;           // check GitHub releases every 12 h and install while the game is closed
        public DateTime LastUpdateCheck = DateTime.MinValue;   // UTC, last successful check
        public string NotifiedVersion = "";      // release tag we already showed an "update available" balloon for
        public int LaunchPure = 0;               // "เปิด FiveM" with FiveM's pure mode: 0 normal, 1 = -pure_1, 2 = -pure_2
        public int RefreshSec = 3;               // how often the window redraws its numbers (1-30 s); nothing runs while it is closed
        public string Server = "";               // address to join when the game is opened from the app ("" = just open FiveM)
        public List<string> Servers = new List<string>();   // saved servers: "name|address|pure"
        public List<string> Stars = new List<string>();     // starred ReShade presets (file names)
        public bool Seeded;                      // the example server was added once (not again after the user removes it)

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Program.Dev ? "PCoreLock-dev" : "PCoreLock"); }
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
                        else if (k == "autoupdate") s.AutoUpdate = v != "0";
                        else if (k == "lastcheck") { DateTime t; if (DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) s.LastUpdateCheck = t.ToUniversalTime(); }
                        else if (k == "notified") s.NotifiedVersion = v;
                        else if (k == "launchpure") { int n; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) s.LaunchPure = Math.Max(0, Math.Min(2, n)); }
                        else if (k == "refresh") { int n; if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) s.RefreshSec = Math.Max(1, Math.Min(30, n)); }
                        else if (k == "server") s.Server = v;
                        else if (k == "saved") { if (v.Split('|').Length >= 3) s.Servers.Add(v); }
                        else if (k == "seeded") s.Seeded = v == "1";
                        else if (k == "star" && v.Length > 0) { if (!s.Stars.Contains(v)) s.Stars.Add(v); }
                    }
                }
            }
            catch (Exception ex) { Log.Write("settings load failed: " + ex.Message); }
            if (!s.Seeded)
            {
                // the server this app was tested on, as a ready-made example (name|address|pure|cfx code); remove it from the list to drop it
                if (s.Servers.Count == 0) s.Servers.Add("HOPE COMMUNITY|play.hopetown.in.th|2|roal7g");
                s.Seeded = true;
            }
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
                l.Add("autoupdate=" + (AutoUpdate ? "1" : "0"));
                if (LastUpdateCheck != DateTime.MinValue) l.Add("lastcheck=" + LastUpdateCheck.ToString("o", CultureInfo.InvariantCulture));
                if (NotifiedVersion.Length > 0) l.Add("notified=" + NotifiedVersion);
                l.Add("launchpure=" + LaunchPure.ToString(CultureInfo.InvariantCulture));
                l.Add("refresh=" + RefreshSec.ToString(CultureInfo.InvariantCulture));
                if (Server.Length > 0) l.Add("server=" + Server);
                foreach (string sv in Servers) l.Add("saved=" + sv);
                foreach (string st in Stars) l.Add("star=" + st);
                if (Seeded) l.Add("seeded=1");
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
                if (any && pc.Families.Length > 0)
                {
                    Private = pc; Family = pc.Families[0].Name;
                    foreach (FontFamily f in pc.Families) if (f.Name.IndexOf("Thai", StringComparison.OrdinalIgnoreCase) >= 0) { Family = f.Name; break; }
                }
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
            Logo.Draw(g, new RectangleF(0, 0, Width, Height), true);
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

    // ------------------------------------------------------------ pre-game check ("เช็กก่อนเล่น")
    // Only things that were measured to matter on the test machine, and only reads: nothing here changes game settings.
    enum CheckLevel { Ok, Warn, Info }

    class CheckItem
    {
        public string Title, Detail = "", Action = "", ActionText = "";
        public CheckLevel Level = CheckLevel.Info;
        public CheckItem(string title) { Title = title; }
        public CheckItem Set(CheckLevel level, string detail) { Level = level; Detail = detail; return this; }
        public CheckItem Button(string action, string text) { Action = action; ActionText = text; return this; }
    }

    static class Preflight
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        // effect names (substring match) that are usually expensive; a hint only, not measured per effect
        static readonly string[] HeavyFx = new string[] { "RadiantGI", "RTGI", "MXAO", "SSR", "DOF", "DepthOfField", "MagicBloom", "PortraitBlur" };

        public static string FiveMSettingsFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"CitizenFX\gta5_settings.xml"); } }
        public static string ReShadeIni
        {
            get
            {
                if (Program.Dev && Program.PluginsOverride != null) return Path.Combine(Program.PluginsOverride, "ReShade.ini");   // tests on a copy
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.app\plugins\ReShade.ini");
            }
        }

        // -1 unknown, 0 fullscreen, 1 windowed, 2 windowed borderless (GTA V's <Windowed value="..."/>)
        public static int ScreenMode()
        {
            try
            {
                string f = FiveMSettingsFile;
                if (!File.Exists(f)) return -1;
                Match m = Regex.Match(File.ReadAllText(f), "<Windowed\\s+value=\"(\\d+)\"");
                if (m.Success) return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            catch { }
            return -1;
        }

        public class ReShadeInfo { public bool Installed; public string Preset = ""; public int Count = -1; public List<string> Heavy = new List<string>(); }

        public static ReShadeInfo ReadReShade()
        {
            ReShadeInfo r = new ReShadeInfo();
            try
            {
                string ini = ReShadeIni;
                if (!File.Exists(ini)) return r;
                r.Installed = true;
                string preset = null;
                foreach (string line in File.ReadAllLines(ini))
                {
                    if (line.StartsWith("PresetPath=", StringComparison.OrdinalIgnoreCase)) { preset = line.Substring(11).Trim(); break; }
                }
                if (string.IsNullOrEmpty(preset)) return r;
                string full = Path.IsPathRooted(preset) ? preset : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ini), preset));
                r.Preset = Path.GetFileNameWithoutExtension(full);
                if (!File.Exists(full)) return r;
                foreach (string line in File.ReadAllLines(full))
                {
                    if (!line.StartsWith("Techniques=", StringComparison.OrdinalIgnoreCase)) continue;
                    string[] parts = line.Substring(11).Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    r.Count = parts.Length;
                    foreach (string p in parts)
                    {
                        string name = p.Split('@')[0].Trim();
                        foreach (string h in HeavyFx)
                            if (name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) { if (!r.Heavy.Contains(name)) r.Heavy.Add(name); break; }
                    }
                    break;
                }
            }
            catch { }
            return r;
        }

        // ---- ReShade preset choice: PresetPath= in ReShade.ini decides which preset loads when the game starts
        public class PresetFile { public string Name = "", Full = "", Rel = ""; public int Count; }

        public static string PluginsDir { get { return Path.GetDirectoryName(ReShadeIni); } }

        static int CountTechniques(string file)
        {
            try
            {
                foreach (string line in File.ReadAllLines(file))
                {
                    if (!line.StartsWith("Techniques=", StringComparison.OrdinalIgnoreCase)) continue;
                    return line.Substring(11).Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Length;
                }
            }
            catch { }
            return -1;
        }

        // preset files = .ini files under the plugins folder (other than ReShade.ini) that have a Techniques= line
        public static List<PresetFile> ListPresets()
        {
            List<PresetFile> l = new List<PresetFile>();
            try
            {
                string root = PluginsDir;
                if (!Directory.Exists(root) || !File.Exists(ReShadeIni)) return l;
                foreach (string f in Directory.GetFiles(root, "*.ini", SearchOption.AllDirectories))
                {
                    if (Path.GetFileName(f).Equals("ReShade.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    int n = CountTechniques(f);
                    if (n < 0) continue;
                    PresetFile p = new PresetFile();
                    p.Name = Path.GetFileNameWithoutExtension(f); p.Full = f; p.Count = n;
                    p.Rel = "." + f.Substring(root.TrimEnd('\\').Length);
                    l.Add(p);
                }
                l.Sort(delegate(PresetFile a, PresetFile b) { return string.Compare(a.Rel, b.Rel, StringComparison.OrdinalIgnoreCase); });
            }
            catch { }
            return l;
        }

        // full path of the preset ReShade.ini points to, or "" when none
        public static string CurrentPresetPath()
        {
            try
            {
                foreach (string line in File.ReadAllLines(ReShadeIni))
                {
                    if (!line.StartsWith("PresetPath=", StringComparison.OrdinalIgnoreCase)) continue;
                    string v = line.Substring(11).Trim();
                    if (v.Length == 0) return "";
                    return Path.IsPathRooted(v) ? v : Path.GetFullPath(Path.Combine(PluginsDir, v));
                }
            }
            catch { }
            return "";
        }

        // points ReShade.ini at another preset (a copy of ReShade.ini goes to %APPDATA%\PCoreLock\backup first);
        // returns "" on success or the reason it did not change anything
        public static string SetPreset(PresetFile p)
        {
            try
            {
                string ini = ReShadeIni;
                byte[] raw = File.ReadAllBytes(ini);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                List<string> lines = new List<string>(text.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None));
                int at = -1, general = -1;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Trim().Equals("[GENERAL]", StringComparison.OrdinalIgnoreCase)) general = i;
                    if (lines[i].StartsWith("PresetPath=", StringComparison.OrdinalIgnoreCase)) { at = i; break; }
                }
                string entry = "PresetPath=" + p.Rel;
                if (at >= 0) { if (lines[at] == entry) return ""; lines[at] = entry; }
                else if (general >= 0) lines.Insert(general + 1, entry);
                else { lines.Insert(0, entry); lines.Insert(0, "[GENERAL]"); }

                string bdir = Path.Combine(Settings.Dir, "backup");
                Directory.CreateDirectory(bdir);
                File.Copy(ini, Path.Combine(bdir, "ReShade-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".ini"), false);
                string[] old = Directory.GetFiles(bdir, "ReShade-*.ini");
                Array.Sort(old);
                for (int i = 0; i < old.Length - 10; i++) { try { File.Delete(old[i]); } catch { } }      // keep the newest 10

                File.WriteAllText(ini, string.Join(nl, lines.ToArray()), new UTF8Encoding(bom));
                Log.Write("reshade preset: " + p.Name + " (" + p.Rel + ")");
                return "";
            }
            catch (Exception ex) { Log.Write("reshade preset change failed: " + ex.Message); return ex.Message; }
        }

        // 0 none, 1 GTA V itself is running, 2 a GTA5.exe that already exited is still listed (seen after the GTA V benchmark;
        // Epic then refuses to start the game and the memory is not given back until Windows restarts)
        public static int Gta5State()
        {
            int st = 0;
            Process[] ps = new Process[0];
            try { ps = Process.GetProcessesByName("GTA5"); } catch { }
            foreach (Process p in ps)
            {
                try { if (p.HasExited) { if (st == 0) st = 2; } else st = 1; }
                catch { st = 1; }
                finally { p.Dispose(); }
            }
            return st;
        }

        public static bool ObsRunning()
        {
            foreach (string n in new string[] { "obs64", "obs32", "obs" })
            {
                Process[] ps = new Process[0];
                try { ps = Process.GetProcessesByName(n); } catch { }
                bool any = ps.Length > 0;
                foreach (Process p in ps) p.Dispose();
                if (any) return true;
            }
            return false;
        }

        public static bool Memory(out double availGb, out double totalGb)
        {
            availGb = totalGb = 0;
            try
            {
                MEMORYSTATUSEX m = new MEMORYSTATUSEX(); m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (!GlobalMemoryStatusEx(ref m)) return false;
                availGb = m.ullAvailPhys / 1073741824.0; totalGb = m.ullTotalPhys / 1073741824.0;
                return true;
            }
            catch { return false; }
        }

        // the short list for the tray balloon a few seconds after the game starts (no sampling needed)
        public static List<string> GameStartWarnings()
        {
            List<string> w = new List<string>();
            int sm = ScreenMode();
            if (sm == 2) w.Add("โหมดจอเป็น Borderless"); else if (sm == 1) w.Add("โหมดจอเป็น Windowed");
            ReShadeInfo rs = ReadReShade();
            if (rs.Heavy.Count > 0) w.Add("ReShade มี " + string.Join(", ", rs.Heavy.ToArray()));
            if (ObsRunning()) w.Add("OBS เปิดอยู่");
            double a, t;
            if (Memory(out a, out t) && a < 4) w.Add(string.Format(CultureInfo.InvariantCulture, "RAM ว่างแค่ {0:0.0} GB", a));
            return w;
        }
    }

    // CPU used by other programs between two samples, as % of the whole CPU (the same scale Task Manager uses)
    class ProcCpu
    {
        static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Idle", "System", "Registry", "Memory Compression", "Secure System", "dwm", "csrss", "smss", "wininit", "services", "lsass", "audiodg", "PCoreLock" };
        Dictionary<int, double> last = new Dictionary<int, double>();
        DateTime lastT = DateTime.MinValue;
        public bool Ready;
        public List<KeyValuePair<string, double>> Top = new List<KeyValuePair<string, double>>();

        public void Sample()
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - lastT).TotalMilliseconds;
            bool have = lastT != DateTime.MinValue && dt > 500;
            int cores = Math.Max(1, Environment.ProcessorCount);
            Dictionary<int, double> cur = new Dictionary<int, double>();
            Dictionary<string, double> byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName;
                    if (Skip.Contains(n) || n.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase)) continue;
                    double ms = p.TotalProcessorTime.TotalMilliseconds;
                    cur[p.Id] = ms;
                    double prev;
                    if (have && last.TryGetValue(p.Id, out prev))
                    {
                        double pct = Math.Max(0, ms - prev) / dt / cores * 100.0, acc;
                        byName.TryGetValue(n, out acc); byName[n] = acc + pct;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            if (have)
            {
                List<KeyValuePair<string, double>> l = new List<KeyValuePair<string, double>>(byName);
                l.Sort(delegate(KeyValuePair<string, double> a, KeyValuePair<string, double> b) { return b.Value.CompareTo(a.Value); });
                Top = l; Ready = true;
            }
            last = cur; lastT = now;
        }
    }

    // one line of the check list: dot, title, detail, and an optional button on the right
    class CheckRow : Control
    {
        public readonly Btn Action;
        public string ActionKey = "";
        public bool First;
        readonly float scale;
        string title = "", detail = "";
        Color dot = Theme.T3;
        readonly Font ft, fd;
        public CheckRow(float scale)
        {
            this.scale = scale;
            DoubleBuffered = true; BackColor = Theme.Card;
            ft = Theme.Ui(9.5f, true); fd = Theme.Ui(9f, false);
            Action = new Btn { Font = Theme.Ui(8.5f, false), Visible = false };
            Controls.Add(Action);
        }
        int S(int v) { return (int)Math.Round(v * scale); }
        public void Set(Color c, string t, string d, string actionText, string actionKey)
        {
            ActionKey = actionKey;
            bool show = !string.IsNullOrEmpty(actionText);
            if (show && Action.Text != actionText) Action.Text = actionText;
            if (Action.Visible != show) { Action.Visible = show; Invalidate(); }
            if (c == dot && t == title && d == detail) return;
            dot = c; title = t; detail = d; Invalidate();
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            int w = S(132), h = Math.Min(Height - S(6), S(26));
            Action.SetBounds(Width - w, (Height - h) / 2, w, h);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!First) using (Pen p = new Pen(Theme.Mix(Theme.Card, Theme.Line, 0.8f))) g.DrawLine(p, 0, 0, Width, 0);
            int d = S(12), y = (Height - d) / 2, ins = Math.Max(2, d / 4);
            using (SolidBrush ring = new SolidBrush(Color.FromArgb(46, dot))) g.FillEllipse(ring, 0, y, d, d);
            using (SolidBrush b = new SolidBrush(dot)) g.FillEllipse(b, ins, y + ins, d - ins * 2, d - ins * 2);
            Gfx.Text(g, title, ft, Theme.T1, new Rectangle(S(22), 0, S(150), Height), 0, true, true, false);
            int x = S(180), right = Action.Visible ? Action.Left - S(10) : Width;
            Gfx.Text(g, detail, fd, Theme.T2, new Rectangle(x, 0, Math.Max(0, right - x), Height), 0, true, true, false);
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
    }

    // ------------------------------------------------------------ updates from this repo's GitHub releases
    // The release asset must be PCoreLock.exe with a SHA-256 digest from the GitHub API. The download must match that digest,
    // its size, and carry this program's version info for the release's version, or nothing is replaced.
    static class Updater
    {
        public const string Repo = "PPekKunGz/fivem-performance-guide";
        const string Asset = "PCoreLock.exe";

        public class Release { public Version Version; public string Tag = "", Url = "", Sha256 = "", Page = ""; public long Size; }

        public static volatile bool Busy;
        public static volatile string Status = "";
        public static string Error = "";
        public static Release Found;
        public static DateTime LastCheck = DateTime.MinValue;    // UTC, this run

        static HttpWebRequest Req(string url)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;    // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "PCoreLock/" + Program.Version; r.Timeout = 20000; r.ReadWriteTimeout = 30000;
            return r;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        public static Version ParseVersion(string tag)
        {
            Match m = Regex.Match(tag ?? "", @"(\d+)(\.\d+){0,3}");
            if (!m.Success) return null;
            string v = m.Value; if (v.IndexOf('.') < 0) v += ".0";
            try { return new Version(v); } catch { return null; }
        }

        // returns the newer release, or null when this one is the latest; throws with a readable message on failure
        public static Release Check()
        {
            HttpWebRequest r = Req("https://api.github.com/repos/" + Repo + "/releases/latest");
            r.Accept = "application/vnd.github+json";
            string json;
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
            Dictionary<string, object> o = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (o == null) throw new Exception("อ่านคำตอบจาก GitHub ไม่ได้");
            Release rel = new Release();
            rel.Tag = Str(o, "tag_name"); rel.Page = Str(o, "html_url");
            rel.Version = ParseVersion(rel.Tag);
            if (rel.Version == null) throw new Exception("อ่านเลขเวอร์ชันไม่ได้: " + rel.Tag);
            object assets;
            if (o.TryGetValue("assets", out assets) && assets is object[])
            {
                foreach (object a in (object[])assets)
                {
                    Dictionary<string, object> d = a as Dictionary<string, object>;
                    if (d == null || Str(d, "name") != Asset) continue;
                    rel.Url = Str(d, "browser_download_url"); rel.Sha256 = Str(d, "digest");
                    long size; if (long.TryParse(Str(d, "size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) rel.Size = size;
                }
            }
            if (rel.Version <= Program.Current) return null;
            if (rel.Url.Length == 0) throw new Exception(rel.Tag + " ไม่มีไฟล์ " + Asset);
            if (!rel.Sha256.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) throw new Exception(rel.Tag + " ไม่มีค่า SHA-256 ให้ตรวจ จึงไม่อัปเดตให้");
            rel.Sha256 = rel.Sha256.Substring(7).Trim().ToLowerInvariant();
            return rel;
        }

        // downloads next to this exe (same folder, so the swap is a rename) and verifies it; returns the file path
        public static string Download(Release rel)
        {
            string dir = Path.GetDirectoryName(Application.ExecutablePath), tmp = Path.Combine(dir, Asset + ".download");
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)Req(rel.Url).GetResponse())
                {
                    string host = resp.ResponseUri.Host.ToLowerInvariant();
                    if (host != "github.com" && !host.EndsWith(".githubusercontent.com")) throw new Exception("ไฟล์ถูกส่งต่อไปที่ " + host + " ซึ่งไม่ใช่ GitHub");
                    using (Stream s = resp.GetResponseStream())
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buf = new byte[81920]; int n; long total = 0;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            total += n; if (total > 64L * 1024 * 1024) throw new Exception("ไฟล์ใหญ่ผิดปกติ");
                            fs.Write(buf, 0, n);
                        }
                    }
                }
                Verify(tmp, rel);
                return tmp;
            }
            catch (UnauthorizedAccessException) { TryDelete(tmp); throw new Exception("เขียนไฟล์ในโฟลเดอร์ของโปรแกรมไม่ได้ (" + dir + ") ย้าย PCoreLock.exe ไปไว้โฟลเดอร์ที่เขียนได้ หรือโหลดเองจากหน้า releases"); }
            catch { TryDelete(tmp); throw; }
        }

        static void Verify(string file, Release rel)
        {
            long len = new FileInfo(file).Length;
            if (rel.Size > 0 && len != rel.Size) throw new Exception(string.Format(CultureInfo.InvariantCulture, "ขนาดไฟล์ไม่ตรง ({0} กับ {1} bytes)", len, rel.Size));
            string hash;
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(file)) hash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            if (hash != rel.Sha256) throw new Exception("SHA-256 ของไฟล์ไม่ตรงกับที่ GitHub แจ้ง");
            FileVersionInfo vi = FileVersionInfo.GetVersionInfo(file);
            if (vi.CompanyName != "PPekKunGzDev" || vi.ProductName != "FiveM Performance Guide") throw new Exception("ไฟล์ที่ได้ไม่ใช่ PCoreLock");
            Version fv = ParseVersion(vi.FileVersion);
            if (fv == null || fv.Major != rel.Version.Major || fv.Minor != rel.Version.Minor || Math.Max(0, fv.Build) != Math.Max(0, rel.Version.Build))
                throw new Exception("เลขเวอร์ชันในไฟล์ (" + vi.FileVersion + ") ไม่ตรงกับ " + rel.Tag);
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

        // swaps the running exe for the verified download (Windows allows renaming a running exe) and, unless startArgs is null,
        // starts the new copy; the caller exits right after
        public static void Install(string downloaded, string startArgs)
        {
            string exe = Application.ExecutablePath, old = exe + ".old";
            TryDelete(old);
            if (File.Exists(old)) old = exe + "." + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".old";
            File.Move(exe, old);
            try { File.Move(downloaded, exe); }
            catch { try { File.Move(old, exe); } catch { } throw; }
            Log.Write("installed update into " + exe + " (previous copy kept as " + Path.GetFileName(old) + " until the next start)");
            if (startArgs == null) return;
            ProcessStartInfo psi = new ProcessStartInfo(exe, "--wait-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + " --updated " + Program.Version + startArgs);
            psi.UseShellExecute = true;
            Process.Start(psi);
        }

        // leftovers of an earlier update (called after --wait-pid, so the old process has exited)
        public static void CleanupOld()
        {
            try
            {
                string exe = Application.ExecutablePath, dir = Path.GetDirectoryName(exe);
                foreach (string f in Directory.GetFiles(dir, Path.GetFileName(exe) + "*.old")) TryDelete(f);
                TryDelete(Path.Combine(dir, Asset + ".download"));
            }
            catch { }
        }

        public static int RunCli(string[] args)
        {
            bool dry = Array.IndexOf(args, "--update-dry-run") >= 0, noRestart = Array.IndexOf(args, "--no-restart") >= 0;
            try
            {
                Log.Write("update test (" + (dry ? "dry run" : "install") + "), acting as v" + Program.Current);
                Release rel = Check();
                if (rel == null) { Log.Write("update test: already the latest release"); return 0; }
                Log.Write("update test: found " + rel.Tag + " " + rel.Url + " sha256 " + rel.Sha256 + " size " + rel.Size);
                string f = Download(rel);
                Log.Write("update test: downloaded and verified " + new FileInfo(f).Length + " bytes");
                if (dry) { TryDelete(f); Log.Write("update test: dry run, download deleted, nothing replaced"); return 0; }
                Install(f, noRestart ? null : (Program.Dev ? " --dev" : ""));
                return 0;
            }
            catch (Exception ex) { Log.Write("update test failed: " + ex.Message); return 1; }
        }
    }

    // ------------------------------------------------------------ "เคลียร์แรม" (asked for by the user; needs Administrator, so it runs as a
    // separate copy of this exe through the UAC prompt). Before the game starts it trims the working sets of the user's other programs
    // and empties Windows' standby list, then reports free RAM before and after. Windows already hands standby memory out on demand,
    // so with plenty of free RAM this usually changes nothing for the game; it can help when RAM is nearly full.
    static class RamCleaner
    {
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr hProcess);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int infoClass, ref int info, int length);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string system, string name, out long luid);
        [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TOKEN_PRIVILEGES { public int Count; public long Luid; public int Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, int len, IntPtr prev, IntPtr retLen);

        const uint PROCESS_SET_QUOTA = 0x0100, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        const int SystemMemoryListInformation = 80, MemoryPurgeStandbyList = 4;
        // never trimmed: Windows itself, the desktop compositor and audio (trimming them can hitch the screen or sound), Defender, FiveM*
        static readonly HashSet<string> Keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "dwm", "audiodg", "fontdrvhost", "MsMpEng", "PCoreLock" };

        public static volatile bool Busy;
        public static string Status = "";
        public static DateTime When = DateTime.MinValue;

        static bool Enable(string name)
        {
            IntPtr tok;
            if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out tok)) return false;      // ADJUST_PRIVILEGES | QUERY
            try
            {
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES(); tp.Count = 1; tp.Attributes = 2;     // SE_PRIVILEGE_ENABLED
                if (!LookupPrivilegeValue(null, name, out tp.Luid)) return false;
                return AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(tok); }
        }

        // runs in the elevated copy; writes "ok;before;after;trimmed;failed;status" (or "game" / "error;msg") to --result <file>
        public static int RunElevated(string[] args)
        {
            int ri = Array.IndexOf(args, "--result");
            string resultFile = ri >= 0 && ri + 1 < args.Length ? args[ri + 1] : null;
            string res;
            try
            {
                bool game = false;
                foreach (Process p in Process.GetProcesses())
                {
                    try { if (Regex.IsMatch(p.ProcessName, Program.DefaultPattern, RegexOptions.IgnoreCase)) game = true; } catch { }
                    p.Dispose();
                }
                if (game) res = "game";
                else
                {
                    double before, after, total;
                    Preflight.Memory(out before, out total);
                    Enable("SeProfileSingleProcessPrivilege"); Enable("SeIncreaseQuotaPrivilege");
                    int session = Process.GetCurrentProcess().SessionId, self = Process.GetCurrentProcess().Id, trimmed = 0, failed = 0;
                    foreach (Process p in Process.GetProcesses())
                    {
                        try
                        {
                            string n = p.ProcessName;
                            if (p.SessionId != session || p.Id == self || Keep.Contains(n) || n.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase)) continue;
                            IntPtr h = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                            if (h == IntPtr.Zero) { failed++; continue; }
                            if (EmptyWorkingSet(h)) trimmed++; else failed++;
                            CloseHandle(h);
                        }
                        catch { failed++; }
                        finally { p.Dispose(); }
                    }
                    int cmd = MemoryPurgeStandbyList;
                    int st = NtSetSystemInformation(SystemMemoryListInformation, ref cmd, 4);
                    Thread.Sleep(700);
                    Preflight.Memory(out after, out total);
                    res = string.Format(CultureInfo.InvariantCulture, "ok;{0:0.00};{1:0.00};{2};{3};{4:X}", before, after, trimmed, failed, st);
                }
            }
            catch (Exception ex) { res = "error;" + ex.Message.Replace(';', ','); }
            Log.Write("clear RAM: " + res);
            try { if (resultFile != null) File.WriteAllText(resultFile, res, Encoding.UTF8); } catch { }
            return 0;
        }

        // turns the helper's result line into the text shown in the window and the balloon
        public static string Describe(string res)
        {
            string[] f = (res ?? "").Split(';');
            if (f.Length >= 6 && f[0] == "ok")
            {
                double b, a;
                double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out b);
                double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out a);
                string s = string.Format(CultureInfo.InvariantCulture, "เคลียร์แล้ว · RAM ว่าง {0:0.0} → {1:0.0} GB ({2}{3:0.0} GB) · ล้าง {4} โปรแกรม", b, a, a >= b ? "+" : "", a - b, f[3]);
                if (f[5] != "0") s += " · ล้าง standby ไม่สำเร็จ (0x" + f[5] + ")";
                return s;
            }
            if (f[0] == "game") return "ไม่ได้เคลียร์ เพราะเกมเปิดอยู่ (เคลียร์ได้เฉพาะก่อนเล่น)";
            if (f[0] == "error" && f.Length > 1) return "เคลียร์ไม่สำเร็จ: " + f[1];
            return "ไม่ได้ผลจากตัวเคลียร์แรม";
        }
    }

    // ------------------------------------------------------------ the logo: a padlock whose body is the guide's 2 x 2 core grid
    // (top-left orange = the P-cores the game is locked to). Locked: shackle closed, full colour. Not locked: shackle open, grey.
    static class Logo
    {
        // a CPU chip seen from above: pins round a dark tile, a 2x2 core grid inside;
        // locked = three blue P-cores and one grey E-core, idle = all grey
        static readonly Color Tile = Color.FromArgb(43, 43, 43), Pins = Color.FromArgb(112, 112, 112), Die = Color.FromArgb(28, 28, 28),
            Rim = Color.FromArgb(240, 240, 240), PCore = Color.FromArgb(76, 154, 255), ECore = Color.FromArgb(69, 69, 69), Idle = Color.FromArgb(120, 124, 130);

        public static void Draw(Graphics g, RectangleF box, bool locked)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = Math.Min(box.Width, box.Height), x0 = box.X + (box.Width - s) / 2f, y0 = box.Y + (box.Height - s) / 2f;
            float u = s / 64f;
            using (GraphicsPath t = RoundF(x0, y0, s, s, 14 * u)) using (SolidBrush b = new SolidBrush(Tile)) g.FillPath(b, t);
            if (s >= 24)
            {
                using (Pen pin = new Pen(Pins, Math.Max(1f, 2.5f * u)))
                {
                    pin.StartCap = pin.EndCap = LineCap.Round;
                    foreach (float c in new float[] { 24, 32, 40 })
                    {
                        g.DrawLine(pin, x0 + c * u, y0 + 8 * u, x0 + c * u, y0 + 13 * u); g.DrawLine(pin, x0 + c * u, y0 + 51 * u, x0 + c * u, y0 + 56 * u);
                        g.DrawLine(pin, x0 + 8 * u, y0 + c * u, x0 + 13 * u, y0 + c * u); g.DrawLine(pin, x0 + 51 * u, y0 + c * u, x0 + 56 * u, y0 + c * u);
                    }
                }
            }
            float m = s >= 24 ? 14 : 6, w = 64 - 2 * m;
            using (GraphicsPath d = RoundF(x0 + m * u, y0 + m * u, w * u, w * u, 7 * u))
            {
                using (SolidBrush b = new SolidBrush(Die)) g.FillPath(b, d);
                using (Pen rim = new Pen(Rim, Math.Max(1f, 2.5f * u))) g.DrawPath(rim, d);
            }
            float gap = w * 0.11f, cell = (w - 2 * (w * 0.17f) - gap) / 2f, ins = w * 0.17f;
            for (int i = 0; i < 4; i++)
            {
                float cx = x0 + (m + ins + (i % 2) * (cell + gap)) * u, cy = y0 + (m + ins + (i / 2) * (cell + gap)) * u;
                Color c = i == 3 ? ECore : (locked ? PCore : Idle);
                using (GraphicsPath p = RoundF(cx, cy, cell * u, cell * u, Math.Max(1f, 2.5f * u))) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
            }
        }

        static GraphicsPath RoundF(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            float dd = Math.Min(r * 2f, Math.Min(w, h));
            p.AddArc(x, y, dd, dd, 180, 90); p.AddArc(x + w - dd, y, dd, dd, 270, 90);
            p.AddArc(x + w - dd, y + h - dd, dd, dd, 0, 90); p.AddArc(x, y + h - dd, dd, dd, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Bitmap Render(int size, bool locked)
        {
            Bitmap b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); Draw(g, new RectangleF(0, 0, size, size), locked); }
            return b;
        }

        public static Icon MakeIcon(int size, bool locked)
        {
            using (Bitmap b = Render(size, locked))
            {
                IntPtr h = b.GetHicon();
                Icon ic = (Icon)Icon.FromHandle(h).Clone();
                DestroyIcon(h);
                return ic;
            }
        }
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        // multi-size .ico: 32-bit DIB entries up to 64 px, PNG entries for 128 and 256
        public static void ExportIco(string path)
        {
            int[] sizes = new int[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            List<byte[]> data = new List<byte[]>();
            foreach (int sz in sizes) using (Bitmap b = Render(sz, true)) data.Add(sz >= 128 ? Png(b) : Dib(b));
            using (FileStream fs = new FileStream(path, FileMode.Create))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(data[i].Length); w.Write(offset);
                    offset += data[i].Length;
                }
                foreach (byte[] d in data) w.Write(d);
            }
        }

        static byte[] Png(Bitmap b) { using (MemoryStream ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); } }

        static byte[] Dib(Bitmap b)
        {
            int w = b.Width, h = b.Height, maskRow = ((w + 31) / 32) * 4;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((short)1); bw.Write((short)32); bw.Write(0);
                bw.Write(w * h * 4 + maskRow * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                for (int y = h - 1; y >= 0; y--)
                    for (int x = 0; x < w; x++) { Color c = b.GetPixel(x, y); bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A); }
                for (int y = h - 1; y >= 0; y--)
                {
                    byte[] row = new byte[maskRow];
                    for (int x = 0; x < w; x++) if (b.GetPixel(x, y).A < 128) row[x / 8] |= (byte)(0x80 >> (x % 8));
                    bw.Write(row);
                }
                return ms.ToArray();
            }
        }

        // a sheet with the sizes on dark and light backgrounds, locked and not locked (to check the logo by eye)
        public static void ExportPreview(string path)
        {
            int[] sizes = new int[] { 16, 24, 32, 48, 64, 128 };
            using (Bitmap sheet = new Bitmap(600, 600))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Theme.Page);
                using (SolidBrush light = new SolidBrush(Color.FromArgb(243, 244, 247))) g.FillRectangle(light, 0, 300, 600, 300);
                for (int row = 0; row < 4; row++)
                {
                    bool locked = row % 2 == 0;
                    int x = 24, y = (row < 2 ? 12 : 312) + (row % 2) * 140;
                    foreach (int sz in sizes)
                    {
                        using (Bitmap b = Render(sz, locked)) g.DrawImageUnscaled(b, x, y + (128 - sz) / 2);
                        x += Math.Max(sz, 32) + 28;
                    }
                }
                sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }

    // ------------------------------------------------------------ installing ReShade for FiveM (asked for by the user)
    // Downloads the official setup from reshade.me without running it: the DLLs sit in a ZIP inside the signed setup, so the
    // setup's Authenticode signature (ReShade's own certificate, pinned below) covers them. Shaders come from crosire/reshade-shaders.
    // Nothing is overwritten: it only installs when FiveM's plugins folder has no dxgi.dll / d3d11.dll yet, and the DLL is copied last.
    static class ReShadeSetup
    {
        public const string Version = "6.8.0";
        public const string SetupUrl = "https://reshade.me/downloads/ReShade_Setup_6.8.0.exe";     // standard build (no add-on support), like the tested PC
        public const string ShadersUrl = "https://github.com/crosire/reshade-shaders/archive/refs/heads/slim.zip";
        // the certificate ReShade signs its setup and DLLs with (self-signed, so Windows does not trust its root); seen on the
        // ReShade 6.8.0 DLL already installed on the test PC and on the 6.8.0 setup downloaded from reshade.me
        const string SignerThumbprint = "589690208A5E52FB96980C4A6698F50ACD47C49F";

        public static volatile bool Busy;
        public static volatile string Status = "";
        public static string Result = "";
        public static DateTime When = DateTime.MinValue;

        public static bool DllPresent()
        {
            string d = Preflight.PluginsDir;
            return File.Exists(Path.Combine(d, "dxgi.dll")) || File.Exists(Path.Combine(d, "d3d11.dll"));
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WINTRUST_FILE_INFO { public int cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }
        [StructLayout(LayoutKind.Sequential)]
        struct WINTRUST_DATA
        {
            public int cbStruct; public IntPtr pPolicyCallbackData, pSIPClientData; public int dwUIChoice, fdwRevocationChecks, dwUnionChoice;
            public IntPtr pFile; public int dwStateAction; public IntPtr hWVTStateData, pwszURLReference; public int dwProvFlags, dwUIContext; public IntPtr pSignatureSettings;
        }
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

        // the file's signature must be intact (a changed byte gives TRUST_E_BAD_DIGEST) and made with ReShade's certificate;
        // allowUnsigned: a file with no signature at all is accepted (returns false) - used for the DLL taken out of the signed setup,
        // whose bytes the setup's signature already covers
        public static bool VerifySigned(string file, bool allowUnsigned)
        {
            Guid action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");          // WINTRUST_ACTION_GENERIC_VERIFY_V2
            WINTRUST_FILE_INFO fi = new WINTRUST_FILE_INFO(); fi.cbStruct = Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)); fi.pcwszFilePath = file;
            IntPtr pfi = Marshal.AllocHGlobal(fi.cbStruct);
            int r;
            try
            {
                Marshal.StructureToPtr(fi, pfi, false);
                WINTRUST_DATA wd = new WINTRUST_DATA();
                wd.cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA)); wd.dwUIChoice = 2; wd.fdwRevocationChecks = 0; wd.dwUnionChoice = 1;
                wd.pFile = pfi; wd.dwStateAction = 1; wd.dwProvFlags = 0x10 | 0x1000;     // no revocation check, no network
                r = WinVerifyTrust(IntPtr.Zero, ref action, ref wd);
                wd.dwStateAction = 2; WinVerifyTrust(IntPtr.Zero, ref action, ref wd);   // release the state
            }
            finally { Marshal.DestroyStructure(pfi, typeof(WINTRUST_FILE_INFO)); Marshal.FreeHGlobal(pfi); }
            uint u = (uint)r;
            if (u == 0x800B0100 && allowUnsigned) return false;                          // TRUST_E_NOSIGNATURE
            if (u != 0 && u != 0x800B0109 && u != 0x800B010A)                           // OK, or only "root not trusted" / "chain"
                throw new Exception(string.Format("ลายเซ็นของ {0} ไม่ผ่าน (0x{1:X8})", Path.GetFileName(file), u));
            string tp;
            try { tp = new System.Security.Cryptography.X509Certificates.X509Certificate2(System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(file)).Thumbprint; }
            catch { throw new Exception(Path.GetFileName(file) + " ไม่มีลายเซ็น"); }
            if (!string.Equals(tp, SignerThumbprint, StringComparison.OrdinalIgnoreCase)) throw new Exception(Path.GetFileName(file) + " ไม่ได้เซ็นด้วยใบรับรองของ ReShade");
            return true;
        }

        static void Download(string url, string to, string[] hosts, long cap)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "Mozilla/5.0 (PCoreLock/" + Program.Version + ")"; r.Timeout = 30000; r.ReadWriteTimeout = 60000;
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse())
            {
                string host = resp.ResponseUri.Host.ToLowerInvariant();
                if (Array.IndexOf(hosts, host) < 0) throw new Exception("ไฟล์ถูกส่งต่อไปที่ " + host + " ซึ่งไม่ใช่แหล่งที่ตั้งไว้");
                using (Stream s = resp.GetResponseStream())
                using (FileStream fs = new FileStream(to, FileMode.Create, FileAccess.Write))
                {
                    byte[] buf = new byte[81920]; int n; long total = 0;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) { total += n; if (total > cap) throw new Exception("ไฟล์ใหญ่ผิดปกติ"); fs.Write(buf, 0, n); }
                }
            }
        }

        // ReShade64.dll from the ZIP inside the setup (its offsets count from where the ZIP starts)
        static byte[] ExtractDll(string setup)
        {
            byte[] b = File.ReadAllBytes(setup);
            int eocd = -1;
            for (int i = b.Length - 22; i >= Math.Max(0, b.Length - 70000); i--)
                if (b[i] == 0x50 && b[i + 1] == 0x4B && b[i + 2] == 5 && b[i + 3] == 6) { eocd = i; break; }
            if (eocd < 0) throw new Exception("ไม่พบไฟล์ ReShade ข้างในตัวติดตั้ง");
            long cdSize = BitConverter.ToUInt32(b, eocd + 12), cdOff = BitConverter.ToUInt32(b, eocd + 16), start = eocd - cdSize - cdOff;
            if (start < 0 || start >= eocd) throw new Exception("โครงสร้างไฟล์ในตัวติดตั้งไม่ตรงที่คาด");
            using (MemoryStream ms = new MemoryStream(b, (int)start, b.Length - (int)start))
            using (System.IO.Compression.ZipArchive z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
            {
                foreach (System.IO.Compression.ZipArchiveEntry e in z.Entries)
                {
                    if (!e.Name.Equals("ReShade64.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    using (Stream s = e.Open()) using (MemoryStream o = new MemoryStream()) { s.CopyTo(o); return o.ToArray(); }
                }
            }
            throw new Exception("ไม่พบ ReShade64.dll ในตัวติดตั้ง");
        }

        // copies <root>/Shaders/** and <root>/Textures/** from the shader ZIP into plugins\reshade-shaders (keeps files that already exist)
        static int ExtractShaders(string zip, string target)
        {
            int n = 0;
            string full = Path.GetFullPath(target).TrimEnd('\\') + "\\";
            using (System.IO.Compression.ZipArchive z = System.IO.Compression.ZipFile.OpenRead(zip))
            {
                foreach (System.IO.Compression.ZipArchiveEntry e in z.Entries)
                {
                    string p = e.FullName.Replace('/', '\\');
                    int cut = p.IndexOf('\\');
                    if (cut < 0) continue;
                    string rest = p.Substring(cut + 1);
                    if (!(rest.StartsWith("Shaders\\", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("Textures\\", StringComparison.OrdinalIgnoreCase)) || e.Name.Length == 0) continue;
                    string dest = Path.GetFullPath(Path.Combine(full, rest));
                    if (!dest.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;      // no paths outside the target
                    if (File.Exists(dest)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (Stream s = e.Open()) using (FileStream fs = File.Create(dest)) s.CopyTo(fs);
                    n++;
                }
            }
            return n;
        }

        const string IniTemplate =
            "[GENERAL]\r\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\r\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\r\nPresetPath=.\\ReShadePreset.ini\r\nPerformanceMode=1\r\n" +
            "PreprocessorDefinitions=RESHADE_DEPTH_LINEARIZATION_FAR_PLANE=1000.0,RESHADE_DEPTH_INPUT_IS_UPSIDE_DOWN=0,RESHADE_DEPTH_INPUT_IS_REVERSED=1,RESHADE_DEPTH_INPUT_IS_LOGARITHMIC=0\r\n\r\n" +
            "[INPUT]\r\nKeyEffects=35,0,0,0\r\nKeyOverlay=36,0,0,0\r\n";

        // the whole install; throws with a readable message; localSetup (tests) skips the setup download but not the checks
        public static string Install(string localSetup)
        {
            string plugins = Preflight.PluginsDir;
            if (DllPresent()) throw new Exception("มี ReShade (dxgi.dll หรือ d3d11.dll) ในโฟลเดอร์ plugins อยู่แล้ว จึงไม่ติดตั้งทับ");
            Directory.CreateDirectory(plugins);
            string work = Path.Combine(Path.GetTempPath(), "PCoreLock-reshade-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string setup = localSetup;
                if (setup == null)
                {
                    Status = "กำลังดาวน์โหลด ReShade " + Version + " จาก reshade.me…";
                    setup = Path.Combine(work, "ReShade_Setup.exe");
                    Download(SetupUrl, setup, new string[] { "reshade.me", "www.reshade.me" }, 32L * 1024 * 1024);
                }
                Status = "กำลังตรวจลายเซ็นของ ReShade…";
                VerifySigned(setup, false);
                string dll = Path.Combine(work, "ReShade64.dll");
                File.WriteAllBytes(dll, ExtractDll(setup));
                VerifySigned(dll, true);
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(dll);
                if (vi.ProductName == null || !vi.ProductName.StartsWith("ReShade")) throw new Exception("ไฟล์ที่ได้ไม่ใช่ ReShade");

                Status = "กำลังดาวน์โหลดชุด shader มาตรฐาน (crosire/reshade-shaders)…";
                string zip = Path.Combine(work, "shaders.zip");
                Download(ShadersUrl, zip, new string[] { "github.com", "codeload.github.com" }, 200L * 1024 * 1024);
                Status = "กำลังวางไฟล์…";
                int shaders = ExtractShaders(zip, Path.Combine(plugins, "reshade-shaders"));
                string ini = Path.Combine(plugins, "ReShade.ini");
                if (!File.Exists(ini)) File.WriteAllText(ini, IniTemplate, new UTF8Encoding(false));
                string preset = Path.Combine(plugins, "ReShadePreset.ini");
                if (!File.Exists(preset)) File.WriteAllText(preset, "", new UTF8Encoding(false));
                File.Copy(dll, Path.Combine(plugins, "dxgi.dll"));                       // last, so a failure above leaves ReShade off
                string done = string.Format(CultureInfo.InvariantCulture, "ติดตั้ง ReShade {0} แล้ว ({1} ไฟล์ shader)", vi.FileVersion, shaders);
                Log.Write("reshade installed: " + vi.FileVersion + ", " + shaders + " shader files, into " + plugins);
                return done;
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }
    }

    // ------------------------------------------------------------ FiveM's acknowledgement line for ReShade 5+ (CitizenFX.ini [Addons])
    // FiveM prints the line with a per-user ID in the F8 console; it cannot be worked out here, so the user copies it from F8.
    static class FiveMAck
    {
        static readonly Regex LineRx = new Regex(@"ReShade5=ID:[0-9A-Fa-f]{8} acknowledged that ReShade 5\.x has a bug that will lead to game crashes");

        public static string CitizenIni
        {
            get
            {
                if (Program.Dev && Program.CitizenOverride != null) return Program.CitizenOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.app\CitizenFX.ini");
            }
        }

        public static string FromText(string s) { Match m = LineRx.Match(s ?? ""); return m.Success ? m.Value : ""; }

        // the ReShade5= line already in CitizenFX.ini, or ""
        public static string Current()
        {
            try { foreach (string l in File.ReadAllLines(CitizenIni)) if (l.TrimStart().StartsWith("ReShade5=", StringComparison.OrdinalIgnoreCase)) return l.Trim(); }
            catch { }
            return "";
        }

        public static bool FiveMRunning()
        {
            foreach (Process p in Process.GetProcesses())
            {
                bool hit = false;
                try { hit = p.ProcessName.StartsWith("FiveM", StringComparison.OrdinalIgnoreCase); } catch { }
                p.Dispose();
                if (hit) return true;
            }
            return false;
        }

        // the guides only mention the F8 console; FiveM's own logs are searched too in case the line was written there
        public static string FindInLogs()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.app\logs");
                if (!Directory.Exists(dir)) return "";
                FileInfo[] logs = new DirectoryInfo(dir).GetFiles("CitizenFX_log_*.log");
                Array.Sort(logs, delegate(FileInfo a, FileInfo b) { return b.LastWriteTime.CompareTo(a.LastWriteTime); });
                for (int i = 0; i < logs.Length && i < 5; i++)
                {
                    using (FileStream fs = new FileStream(logs[i].FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(fs))
                    {
                        string hit = FromText(sr.ReadToEnd());
                        if (hit.Length > 0) return hit;
                    }
                }
            }
            catch { }
            return "";
        }

        // puts the line under [Addons] (replaces an older ReShade5= line, adds the section if missing); backs the file up first
        public static string Apply(string line)
        {
            if (FromText(line) != line || line.Length == 0) return "รูปแบบบรรทัดไม่ตรง";
            if (FiveMRunning()) return "FiveM ยังเปิดอยู่ ปิด FiveM ก่อน";
            try
            {
                string ini = CitizenIni;
                if (!File.Exists(ini)) return "ไม่พบ CitizenFX.ini (ยังไม่เคยเปิด FiveM บนเครื่องนี้?)";
                byte[] raw = File.ReadAllBytes(ini);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                List<string> lines = new List<string>(text.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None));
                int addons = -1, existing = -1;
                for (int i = 0; i < lines.Count; i++)
                {
                    string t = lines[i].Trim();
                    if (t.Equals("[Addons]", StringComparison.OrdinalIgnoreCase)) addons = i;
                    if (t.StartsWith("ReShade5=", StringComparison.OrdinalIgnoreCase)) existing = i;
                }
                if (existing >= 0) { if (lines[existing].Trim() == line) return ""; lines[existing] = line; }
                else if (addons >= 0) lines.Insert(addons + 1, line);
                else
                {
                    while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
                    lines.Add("[Addons]"); lines.Add(line); lines.Add("");
                }
                string bdir = Path.Combine(Settings.Dir, "backup");
                Directory.CreateDirectory(bdir);
                File.Copy(ini, Path.Combine(bdir, "CitizenFX-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".ini"), false);
                string[] old = Directory.GetFiles(bdir, "CitizenFX-*.ini"); Array.Sort(old);
                for (int i = 0; i < old.Length - 10; i++) { try { File.Delete(old[i]); } catch { } }
                File.WriteAllText(ini, string.Join(nl, lines.ToArray()), new UTF8Encoding(bom));
                Log.Write("fivem reshade acknowledgement " + (existing >= 0 ? "replaced" : "added") + " in " + ini);
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }
    }

    // the small window that takes the line copied from F8 and writes it after the user confirms
    class AckDialog : Form
    {
        readonly float scale;
        readonly TextBox box;
        readonly TextLabel status;
        readonly Btn ok;
        int S(int v) { return (int)Math.Round(v * scale); }

        TextLabel L(string text, float pt, bool bold, Color c, int x, int y, int w, int h, bool wrap)
        {
            TextLabel l = new TextLabel();
            l.Text = text; l.Font = Theme.Ui(pt, bold); l.ForeColor = c; l.Wrap = wrap; l.Ellipsis = !wrap;
            l.Left = S(x); l.Top = S(y); l.Width = S(w); l.Height = S(h);
            return l;
        }

        public AckDialog()
        {
            using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
            Text = "ให้ FiveM โหลด ReShade"; AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; BackColor = Theme.Page; ForeColor = Theme.T1; Font = Theme.Ui(9.5f, false);
            ClientSize = new Size(S(640), S(356));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Controls.Add(L("ใส่บรรทัดยืนยัน ReShade ของ FiveM", 13f, true, Theme.T1, 24, 16, 592, 30, false));
            Controls.Add(L("1. เปิด FiveM แล้วกด F8   2. เอาติ๊ก Auto Scroll ออก แล้วเลื่อนขึ้นไปบนสุด\n3. ลากคลุมบรรทัดที่ขึ้นต้นด้วย ReShade5=ID: แล้วกด Ctrl+C\n4. ปิด FiveM แล้วกด \"วางจากคลิปบอร์ด\"", 9.5f, false, Theme.T2, 24, 54, 592, 74, true));
            box = new TextBox { Left = S(24), Top = S(140), Width = S(592), BackColor = Theme.Raised, ForeColor = Theme.T1, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Mono(9f) };
            Controls.Add(box);
            status = L("", 9f, false, Theme.T3, 24, 176, 592, 44, true);
            Controls.Add(status);
            Controls.Add(L("บรรทัดนี้คือการยอมรับคำเตือนของ FiveM ว่า ReShade 5 ขึ้นไปอาจทำให้เกมแครช โปรแกรมจะสำรอง CitizenFX.ini ไว้ก่อนแก้ (ที่ " + Path.Combine(Settings.Dir, "backup") + ")", 8.5f, false, Theme.T3, 24, 226, 592, 56, true));
            Btn paste = new Btn { Left = S(24), Top = S(298), Width = S(160), Height = S(36), Font = Theme.Ui(9.5f, false), Text = "วางจากคลิปบอร์ด" };
            Btn cancel = new Btn { Left = S(640 - 24 - 200 - 10 - 110), Top = S(298), Width = S(110), Height = S(36), Font = Theme.Ui(9.5f, false), Text = "ยกเลิก" };
            ok = new Btn { Left = S(640 - 24 - 200), Top = S(298), Width = S(200), Height = S(36), Font = Theme.Ui(9.5f, true), Text = "เพิ่มใน CitizenFX.ini", Primary = true };
            Controls.AddRange(new Control[] { paste, cancel, ok });
            paste.Click += delegate { try { if (Clipboard.ContainsText()) box.Text = Clipboard.GetText(); } catch { } Check(); };
            cancel.Click += delegate { Close(); };
            ok.Click += delegate
            {
                string err = FiveMAck.Apply(FiveMAck.FromText(box.Text));
                if (err.Length == 0) { DialogResult = DialogResult.OK; Close(); }
                else status.Text = "เพิ่มไม่สำเร็จ: " + err;
            };
            box.TextChanged += delegate { Check(); };
            // pre-fill from FiveM's logs or the clipboard when they already hold the line
            string found = FiveMAck.FindInLogs();
            if (found.Length == 0) { try { if (Clipboard.ContainsText()) found = FiveMAck.FromText(Clipboard.GetText()); } catch { } }
            box.Text = found;
            Check();
        }

        void Check()
        {
            string line = FiveMAck.FromText(box.Text);
            bool running = FiveMAck.FiveMRunning();
            string cur = FiveMAck.Current();
            ok.Enabled = line.Length > 0 && !running;
            if (box.Text.Trim().Length == 0) status.Text = cur.Length > 0 ? "ตอนนี้ใน CitizenFX.ini มีบรรทัดยืนยันอยู่แล้ว ถ้า ReShade ไม่ขึ้น ให้เอาบรรทัดใหม่จาก F8 มาวางแทน" : "ยังไม่มีข้อความ";
            else if (line.Length == 0) status.Text = "รูปแบบไม่ตรง ต้องเป็น ReShade5=ID:xxxxxxxx acknowledged that ReShade 5.x has a bug that will lead to game crashes";
            else if (running) status.Text = "เจอบรรทัดแล้ว · ปิด FiveM ก่อน แล้วกดเพิ่ม";
            else status.Text = (cur.Length > 0 ? "จะแทนบรรทัดเดิมด้วย: " : "จะเพิ่มใต้ [Addons]: ") + line;
            status.ForeColor = line.Length > 0 && !running ? Theme.Good : Theme.T3;
            status.Invalidate(); ok.Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int v = 1; DwmSetWindowAttribute(Handle, 20, ref v, 4); } catch { }
        }
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
    }

    // dark colours for the small drop-down menus inside the window (the tray menu keeps the Windows look)
    class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Raised; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.Raised2; } }
        public override Color MenuItemSelected { get { return Theme.Raised2; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.Raised2; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.Raised2; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Raised; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Raised; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Raised; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Raised; } }
        public override Color CheckBackground { get { return Theme.Raised2; } }
        public override Color CheckSelectedBackground { get { return Theme.Raised2; } }
        public static ContextMenuStrip Menu(Font f)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new ToolStripProfessionalRenderer(new DarkColors());
            m.Font = f; m.ForeColor = Theme.T1; m.BackColor = Theme.Raised;
            return m;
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
        Btn btnToggle, btnLaunch, btnScopeMachine, btnScopeGame, btnSpeed, btnAdmin, btnPageMain, btnPageCheck;
        Btn[] btnPure;
        Btn btnPreset;
        Toggle tgAuto, tgNotify, tgStartup, tgUpdate;
        StatTile tCpu, tPcore, tRam, tGpu, tNet;
        CardPanel sys, setCard, checkCard;
        CheckRow[] rows;
        System.Windows.Forms.Timer timer;
        SysStats stats;
        NetMonitor netMon;
        ProcCpu procCpu;
        SpeedTest speed = new SpeedTest();
        readonly Dictionary<int, long> lastGameRx = new Dictionary<int, long>(), lastGameTx = new Dictionary<int, long>();
        DateTime lastGameT = DateTime.MinValue, nextCheck = DateTime.MinValue;
        double gameDown = -1, gameUp = -1;
        bool syncing, active, lastShowP;
        int page, warnCount = -1;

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
            ClientSize = new Size(S(760), S(688));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---- header: title on the left, page switch on the right
            LogoMark logo = new LogoMark { Left = S(28), Top = S(24), Width = S(34), Height = S(34) };
            TextLabel title = L("PCoreLock", 21f, true, Theme.T1, 74, 18, 300, 34);
            lblSub = L("", 9f, false, Theme.T3, 76, 54, 404, 20);
            btnPageMain = new Btn { Left = S(490), Top = S(26), Width = S(104), Height = S(32), Font = Theme.Ui(9f, false), Text = "ภาพรวม" };
            btnPageCheck = new Btn { Left = S(600), Top = S(26), Width = S(132), Height = S(32), Font = Theme.Ui(9f, false), Text = "เช็กก่อนเล่น" };
            btnPageMain.Click += delegate { ShowPage(0); };
            btnPageCheck.Click += delegate { ShowPage(1); };
            Controls.AddRange(new Control[] { logo, title, lblSub, btnPageMain, btnPageCheck });

            // ---- status card
            CardPanel hero = new CardPanel { Left = S(28), Top = S(88), Width = S(704), Height = S(160) };
            dot = new StatusDot { Left = S(26), Top = S(30), Width = S(20), Height = S(20) };
            lblState = L("", 17f, true, Theme.T1, 58, 22, 390, 34);
            lblDetail = L("", 9f, false, Theme.T2, 58, 62, 390, 20);
            lblDetail.Font = Theme.Mono(9f);
            btnToggle = new Btn { Left = S(704 - 26 - 214), Top = S(20), Width = S(214), Height = S(46), Primary = true, Font = Theme.Ui(10.5f, true), Text = "ล็อก P-core ตอนนี้" };
            btnLaunch = new Btn { Left = S(704 - 26 - 214), Top = S(74), Width = S(214), Height = S(34), Font = Theme.Ui(10f, false), Text = "เปิด FiveM" };
            btnToggle.Click += delegate { app.ToggleNow(); RefreshAll(); };
            btnLaunch.Click += delegate { app.LaunchFiveM(); };
            hero.Controls.AddRange(new Control[] { dot, lblState, lblDetail, btnToggle, btnLaunch });
            // how "เปิด FiveM" starts the game: normal, or FiveM's pure mode 1 / 2 for servers that require it (sv_pureLevel)
            TextLabel lblMode = L("เปิด FiveM แบบ", 8.5f, false, Theme.T3, 58, 88, 92, 26);
            hero.Controls.Add(lblMode);
            string[] modes = new string[] { "ปกติ", "Pure 1", "Pure 2" };
            btnPure = new Btn[3];
            for (int i = 0; i < 3; i++)
            {
                int level = i;
                Btn b = new Btn { Left = S(154 + i * 70), Top = S(88), Width = S(64), Height = S(26), Font = Theme.Ui(8.5f, false), Text = modes[i] };
                b.Click += delegate { app.SetLaunchPure(level); RefreshAll(); };
                hero.Controls.Add(b);
                btnPure[i] = b;
            }
            // which ReShade preset loads when the game starts (PresetPath= in ReShade.ini; changeable while the game is closed)
            TextLabel lblRs = L("ReShade ตอนเปิด", 8.5f, false, Theme.T3, 58, 122, 92, 26);
            btnPreset = new Btn { Left = S(154), Top = S(122), Width = S(294), Height = S(26), Font = Theme.Ui(8.5f, false), Text = "…" };
            btnPreset.Click += delegate { if (!ReShadeSetup.DllPresent()) app.InstallReShade(); else ShowPresetMenu(); };
            hero.Controls.AddRange(new Control[] { lblRs, btnPreset });
            Controls.Add(hero);

            // ---- system card: tiles + a toolbar for the network scope and the speed test
            sys = new CardPanel { Left = S(28), Top = S(264), Width = S(704), Height = S(240) };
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

            // ---- settings: 2 x 2 switches
            setCard = new CardPanel { Left = S(28), Top = S(520), Width = S(704), Height = S(104) };
            tgAuto = AddSetting(setCard, 0, 0, "ล็อกอัตโนมัติ");
            tgNotify = AddSetting(setCard, 1, 0, "แจ้งเตือน");
            tgStartup = AddSetting(setCard, 0, 1, "เปิดพร้อม Windows");
            tgUpdate = AddSetting(setCard, 1, 1, "อัปเดตอัตโนมัติจาก GitHub");
            tgAuto.CheckedChanged += delegate { if (!syncing) app.SetAuto(tgAuto.Checked); };
            tgNotify.CheckedChanged += delegate { if (!syncing) app.SetNotify(tgNotify.Checked); };
            tgStartup.CheckedChanged += delegate { if (!syncing) app.SetStartupEnabled(tgStartup.Checked); };
            tgUpdate.CheckedChanged += delegate { if (!syncing) { app.SetAutoUpdate(tgUpdate.Checked); RunChecks(); } };
            Controls.Add(setCard);

            // ---- pre-game check page (same place as the system card + settings; one page shows at a time)
            checkCard = new CardPanel { Left = S(28), Top = S(264), Width = S(704), Height = S(360), Visible = false };
            TextLabel ct = L("เช็กก่อนเล่น", 11.5f, true, Theme.T1, 26, 16, 200, 24);
            TextLabel chint = L("เช็กทุก 5 วินาทีตอนเปิดหน้าต่าง · แค่เตือน ไม่แก้ค่าตั้งเกมให้", 8.5f, false, Theme.T3, 704 - 26 - 420, 18, 420, 20);
            chint.Align = 2;
            checkCard.Controls.AddRange(new Control[] { ct, chint });
            string[] titles = new string[] { "ล็อก P-core", "เปิดพร้อม Windows", "โหมดจอ FiveM", "ReShade", "โปรแกรมเบื้องหลัง", "RAM / VRAM", "GTA V ค้าง", "OBS", "เวอร์ชัน PCoreLock" };
            rows = new CheckRow[titles.Length];
            for (int i = 0; i < titles.Length; i++)
            {
                CheckRow r = new CheckRow(scale) { Left = S(26), Top = S(52 + i * 32), Width = S(652), Height = S(32), First = i == 0 };
                r.Set(Theme.T3, titles[i], "…", "", "");
                r.Action.Click += delegate { DoAction(r.ActionKey); };
                checkCard.Controls.Add(r);
                rows[i] = r;
            }
            Controls.Add(checkCard);

            // ---- footer: last event on the left, credit on the right
            lblLast = L("", 8.5f, false, Theme.T3, 30, 640, 420, 22);
            TextLabel credit = L("dev @PPekKunGzDev · v" + Program.Version + (Program.Dev ? " · dev" : ""), 8.5f, false, Theme.T3, 760 - 28 - 260, 640, 260, 22);
            credit.Font = Theme.Mono(8.5f); credit.Align = 2;
            Controls.AddRange(new Control[] { lblLast, credit });

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { Tick(); };
            LayoutTiles(false);          // lay the tiles out once up front; RefreshAll only redoes it when the P-core tile appears or goes
            ShowPage(0);
        }

        // drop-down with the preset files found under the plugins folder; picking one rewrites PresetPath= in ReShade.ini
        void ShowPresetMenu()
        {
            if (app.QueryState().Running) return;
            List<Preflight.PresetFile> list = Preflight.ListPresets();
            string cur = Preflight.CurrentPresetPath();
            ContextMenuStrip m = DarkColors.Menu(Theme.Ui(9.5f, false));
            if (list.Count == 0) m.Items.Add(new ToolStripMenuItem("ไม่พบไฟล์พรีเซ็ต") { Enabled = false });
            Dictionary<string, int> seenNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Preflight.PresetFile p in list) { int c; seenNames.TryGetValue(p.Name, out c); seenNames[p.Name] = c + 1; }
            foreach (Preflight.PresetFile p in list)
            {
                Preflight.PresetFile pick = p;
                string folder = Path.GetFileName(Path.GetDirectoryName(p.Full));
                if (string.Equals(Path.GetDirectoryName(p.Full), Preflight.PluginsDir, StringComparison.OrdinalIgnoreCase)) folder = "plugins";
                string label = string.Format("{0}  ·  {1} เอฟเฟกต์", p.Name, p.Count) + (seenNames[p.Name] > 1 ? "  ·  โฟลเดอร์ " + folder : "");
                ToolStripMenuItem it = new ToolStripMenuItem(label);
                it.Checked = string.Equals(p.Full, cur, StringComparison.OrdinalIgnoreCase);
                it.ForeColor = Theme.T1; it.ToolTipText = p.Rel;
                it.Click += delegate
                {
                    string err = Preflight.SetPreset(pick);
                    if (err.Length > 0) MessageBox.Show("เปลี่ยนพรีเซ็ตไม่ได้: " + err, "PCoreLock");
                    RefreshAll(); RunChecks();
                };
                m.Items.Add(it);
            }
            m.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem open = new ToolStripMenuItem("เปิดโฟลเดอร์พรีเซ็ต");
            open.ForeColor = Theme.T2;
            open.Click += delegate { try { Process.Start("explorer.exe", "\"" + Preflight.PluginsDir + "\""); } catch { } };
            m.Items.Add(open);
            m.Closed += delegate { BeginInvoke((MethodInvoker)delegate { m.Dispose(); }); };
            m.Show(btnPreset, new Point(0, btnPreset.Height + S(4)));
        }

        public void ShowPage(int p)
        {
            page = p == 1 ? 1 : 0;
            sys.Visible = page == 0; setCard.Visible = page == 0; checkCard.Visible = page == 1;
            btnPageMain.Selected = page == 0; btnPageCheck.Selected = page == 1;
            btnPageMain.Invalidate(); btnPageCheck.Invalidate();
            if (page == 1) RunChecks();
        }

        // something the checks depend on changed outside the window (update state, settings)
        public void ChecksChanged() { if (active) RunChecks(); }

        void DoAction(string key)
        {
            if (key == "lock") app.LockNow();
            else if (key == "auto") app.SetAuto(true);
            else if (key == "startup") app.SetStartupEnabled(true);
            else if (key == "update") app.UpdateNow(true);
            else if (key == "checkupdate") app.CheckForUpdate(true);
            else if (key == "clearram") app.ClearRam();
            else if (key == "installrs") app.InstallReShade();
            else if (key == "ack") app.ShowAckDialog();
            RefreshAll(); RunChecks();
        }

        static Color LevelColor(CheckLevel l) { return l == CheckLevel.Ok ? Theme.Good : (l == CheckLevel.Warn ? Theme.Before : Theme.T3); }

        void RunChecks()
        {
            if (!active || rows == null) return;
            if (procCpu == null) procCpu = new ProcCpu();
            procCpu.Sample();
            GameState s = app.QueryState();
            List<CheckItem> items = new List<CheckItem>();

            CheckItem lk = new CheckItem("ล็อก P-core");
            if (!s.Supported) lk.Set(CheckLevel.Info, "CPU นี้ไม่ได้แยก P-core/E-core ไม่ต้องล็อก");
            else if (s.Running && s.Locked) lk.Set(CheckLevel.Ok, string.Format("ล็อกอยู่ · {0} pid {1}", s.Name, s.Pid));
            else if (s.Running) lk.Set(CheckLevel.Warn, string.Format("เกมใช้ทุกคอร์อยู่ (mask 0x{0:X})", s.Mask)).Button("lock", "ล็อกเลย");
            else if (app.Cfg.AutoLock) lk.Set(CheckLevel.Ok, "เกมยังไม่เปิด · จะล็อกให้เองตอนเกมเริ่ม");
            else lk.Set(CheckLevel.Warn, "ล็อกอัตโนมัติปิดอยู่ ต้องกดล็อกเองทุกครั้ง").Button("auto", "เปิดล็อกอัตโนมัติ");
            items.Add(lk);

            CheckItem su = new CheckItem("เปิดพร้อม Windows");
            if (TrayApp.IsStartupEnabled()) su.Set(CheckLevel.Ok, "เปิดอยู่ ไม่ต้องจำเปิดโปรแกรมเอง");
            else su.Set(CheckLevel.Warn, "ปิดอยู่ ถ้าลืมเปิด PCoreLock เกมจะไม่ถูกล็อก").Button("startup", "เปิด");
            items.Add(su);

            CheckItem sc = new CheckItem("โหมดจอ FiveM");
            int sm = Preflight.ScreenMode();
            if (sm == 0) sc.Set(CheckLevel.Ok, "Fullscreen");
            else if (sm == 2) sc.Set(CheckLevel.Warn, "Borderless · ตั้ง Fullscreen ในเกม (Graphics > Screen Type) จะหน่วงน้อยกว่า");
            else if (sm == 1) sc.Set(CheckLevel.Warn, "Windowed · ตั้ง Fullscreen ในเกม (Graphics > Screen Type) จะหน่วงน้อยกว่า");
            else sc.Set(CheckLevel.Info, "ไม่พบไฟล์ตั้งค่าของ FiveM");
            items.Add(sc);

            CheckItem rs = new CheckItem("ReShade");
            Preflight.ReShadeInfo ri = Preflight.ReadReShade();
            bool rsRecent = ReShadeSetup.Result.Length > 0 && (DateTime.Now - ReShadeSetup.When).TotalMinutes < 5;
            if (ReShadeSetup.Busy) rs.Set(CheckLevel.Info, ReShadeSetup.Status);
            else if (!ReShadeSetup.DllPresent())
            {
                rs.Set(rsRecent ? CheckLevel.Warn : CheckLevel.Ok, rsRecent ? ReShadeSetup.Result : "ไม่ได้ติดตั้ง");
                if (!s.Running) rs.Button("installrs", "ติดตั้ง ReShade");
            }
            else if (FiveMAck.Current().Length == 0) rs.Set(CheckLevel.Warn, (rsRecent ? ReShadeSetup.Result + " · " : "") + "FiveM จะยังไม่โหลด ReShade จนกว่าจะใส่บรรทัดยืนยันจาก F8").Button("ack", "ใส่บรรทัดยืนยัน");
            else if (!ri.Installed) rs.Set(CheckLevel.Ok, "ไม่ได้ติดตั้ง");
            else if (ri.Count < 0) rs.Set(CheckLevel.Info, ri.Preset.Length == 0 ? "ไม่ได้เลือกพรีเซ็ต" : ri.Preset + " · อ่านพรีเซ็ตไม่ได้");
            else if (ri.Heavy.Count > 0) rs.Set(CheckLevel.Warn, string.Format("{0} · {1} เอฟเฟกต์ · มีตัวที่มักกินเครื่อง: {2}", ri.Preset, ri.Count, string.Join(", ", ri.Heavy.ToArray())));
            else rs.Set(CheckLevel.Ok, string.Format("{0} · {1} เอฟเฟกต์", ri.Preset, ri.Count));
            items.Add(rs);

            CheckItem bg = new CheckItem("โปรแกรมเบื้องหลัง");
            if (!procCpu.Ready) bg.Set(CheckLevel.Info, "กำลังวัด…");
            else if (procCpu.Top.Count == 0 || procCpu.Top[0].Value < 0.05) bg.Set(CheckLevel.Ok, "ไม่มีตัวไหนใช้ CPU");
            else if (procCpu.Top[0].Value >= 5)
            {
                List<string> hogs = new List<string>();
                foreach (KeyValuePair<string, double> kv in procCpu.Top) { if (hogs.Count >= 3 || kv.Value < 2) break; hogs.Add(string.Format(CultureInfo.InvariantCulture, "{0} {1:0.0}%", kv.Key, kv.Value)); }
                bg.Set(CheckLevel.Warn, string.Join(" · ", hogs.ToArray()) + " ของ CPU ทั้งเครื่อง");
            }
            else bg.Set(CheckLevel.Ok, string.Format(CultureInfo.InvariantCulture, "ไม่มีตัวไหนเกิน 5% · สูงสุด {0} {1:0.0}%", procCpu.Top[0].Key, procCpu.Top[0].Value));
            items.Add(bg);

            CheckItem mem = new CheckItem("RAM / VRAM");
            double avail, total; bool okRam = Preflight.Memory(out avail, out total);
            bool ramLow = okRam && avail < 4, vramLow = false;
            string ram = okRam ? string.Format(CultureInfo.InvariantCulture, "RAM ว่าง {0:0.0} / {1:0} GB", avail, total) : "RAM อ่านไม่ได้";
            string vram = "VRAM อ่านไม่ได้ (อ่านได้เฉพาะการ์ด NVIDIA)";
            if (stats != null && stats.VramUsedGb >= 0 && stats.VramTotalGb > 0)
            {
                double free = stats.VramTotalGb - stats.VramUsedGb;
                vram = string.Format(CultureInfo.InvariantCulture, "VRAM ว่าง {0:0.0} / {1:0} GB", free, stats.VramTotalGb);
                vramLow = free < 0.8 || free / stats.VramTotalGb < 0.1;
            }
            bool recentClear = RamCleaner.Status.Length > 0 && (DateTime.Now - RamCleaner.When).TotalMinutes < 3;
            if (RamCleaner.Busy) mem.Set(CheckLevel.Info, "กำลังเคลียร์แรม… (ถ้าหน้าต่าง UAC ขึ้นมา ให้กด Yes)");
            else mem.Set(ramLow || vramLow ? CheckLevel.Warn : CheckLevel.Ok, recentClear ? RamCleaner.Status : ram + " · " + vram);
            if (!s.Running && !RamCleaner.Busy) mem.Button("clearram", "เคลียร์แรม (UAC)");
            items.Add(mem);

            CheckItem g5 = new CheckItem("GTA V ค้าง");
            int gs = Preflight.Gta5State();
            if (gs == 2) g5.Set(CheckLevel.Warn, "ปิดไปแล้วแต่ยังค้างในระบบ · ถ้า Epic/Rockstar เปิดเกมไม่ขึ้น ให้รีสตาร์ท Windows");
            else if (gs == 1) g5.Set(CheckLevel.Info, "GTA V (ไม่ใช่ FiveM) เปิดอยู่");
            else g5.Set(CheckLevel.Ok, "ไม่มี");
            items.Add(g5);

            CheckItem ob = new CheckItem("OBS");
            if (Preflight.ObsRunning()) ob.Set(CheckLevel.Warn, "เปิดอยู่ · ถ้าไม่ได้สตรีมหรืออัด ปิดได้");
            else ob.Set(CheckLevel.Ok, "ไม่ได้เปิด");
            items.Add(ob);

            CheckItem up = new CheckItem("เวอร์ชัน PCoreLock");
            Updater.Release found = Updater.Found;
            if (Updater.Busy) up.Set(CheckLevel.Info, Updater.Status);
            else if (Updater.Error.Length > 0) up.Set(CheckLevel.Info, Updater.Error).Button(found != null ? "update" : "checkupdate", "ลองอีกครั้ง");
            else if (found != null) up.Set(CheckLevel.Warn, string.Format("มี {0} ใหม่ · ตอนนี้ v{1}", found.Tag, Program.Version)).Button("update", "อัปเดตเลย");
            else if (Updater.LastCheck != DateTime.MinValue) up.Set(CheckLevel.Ok, string.Format("v{0} ล่าสุดแล้ว · เช็กเมื่อ {1:HH:mm}", Program.Version, Updater.LastCheck.ToLocalTime()));
            else up.Set(CheckLevel.Info, "v" + Program.Version + (app.Cfg.AutoUpdate ? " · จะเช็กเองทุก 12 ชั่วโมง" : " · ปิดเช็กอัตโนมัติอยู่")).Button("checkupdate", "เช็กตอนนี้");
            items.Add(up);

            int warns = 0;
            for (int i = 0; i < rows.Length && i < items.Count; i++)
            {
                CheckItem it = items[i];
                rows[i].Set(LevelColor(it.Level), it.Title, it.Detail, it.ActionText, it.Action);
                if (it.Level == CheckLevel.Warn) warns++;
            }
            if (warns != warnCount) { warnCount = warns; btnPageCheck.Text = warns > 0 ? "เช็กก่อนเล่น · " + warns : "เช็กก่อนเล่น"; }
            nextCheck = DateTime.UtcNow.AddSeconds(procCpu.Ready ? 5 : 2);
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

        Toggle AddSetting(CardPanel card, int col, int row, string label)
        {
            int w = (704 - 48 - 24) / 2, x = 24 + col * (w + 24), y = 20 + row * 40;
            Toggle t = new Toggle { Left = S(x), Top = S(y), Width = S(44), Height = S(24) };
            card.Controls.Add(t);
            card.Controls.Add(L(label, 10f, false, Theme.T1, x + 56, y, w - 56, 24));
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
            procCpu = new ProcCpu();
            EnsureNetMonitor();
            RefreshAll(); RunChecks(); timer.Start();
        }

        void Pause()
        {
            if (!active) return;
            active = false;
            timer.Stop();
            if (stats != null) { stats.Dispose(); stats = null; }
            if (netMon != null) { netMon.Dispose(); netMon = null; }
            procCpu = null;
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
            if (DateTime.UtcNow >= nextCheck) RunChecks();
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
            else if (m.StartsWith("update check: up to date")) m = "เช็กอัปเดต: ล่าสุดแล้ว";
            else if (m.StartsWith("update check: found")) m = "พบเวอร์ชันใหม่ " + m.Substring(20);
            else if (m.StartsWith("installed update")) m = "ติดตั้งอัปเดตแล้ว";
            else if (m.StartsWith("updated from")) m = "อัปเดตเสร็จ " + m.Substring(8);
            else if (m.StartsWith("launched FiveM")) m = "เปิด FiveM" + m.Substring(14);
            else if (m.StartsWith("clear RAM: ok")) m = "เคลียร์แรมแล้ว";
            else if (m.StartsWith("launch mode")) m = "โหมดเปิด FiveM: " + m.Substring(13);
            else if (m.StartsWith("reshade preset: ")) m = "ReShade: " + m.Substring(16);
            else if (m.StartsWith("reshade installed")) m = "ติดตั้ง ReShade แล้ว";
            else if (m.StartsWith("fivem reshade acknowledgement")) m = "ใส่บรรทัดยืนยัน ReShade ใน CitizenFX.ini แล้ว";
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
            int pure = app.Cfg.LaunchPure;
            btnLaunch.Text = s.Running ? "เกมเปิดอยู่แล้ว" : (pure > 0 ? "เปิด FiveM · Pure " + pure : "เปิด FiveM");
            for (int i = 0; i < btnPure.Length; i++) { if (btnPure[i].Selected != (pure == i)) { btnPure[i].Selected = pure == i; btnPure[i].Invalidate(); } }
            bool rsDll = ReShadeSetup.DllPresent(), rsIni = File.Exists(Preflight.ReShadeIni);
            string curPreset = rsIni ? Preflight.CurrentPresetPath() : "";
            string pname = curPreset.Length > 0 ? Path.GetFileNameWithoutExtension(curPreset) : "ยังไม่ได้เลือกพรีเซ็ต";
            string ptext;
            if (ReShadeSetup.Busy) ptext = ReShadeSetup.Status;
            else if (!rsDll) ptext = s.Running ? "ยังไม่มี ReShade · ติดตั้งได้ตอนเกมปิด" : "ยังไม่มี ReShade · กดเพื่อติดตั้ง";
            else ptext = s.Running ? pname + " · เปลี่ยนได้ตอนเกมปิด" : pname + "  ▾";
            if (btnPreset.Text != ptext) btnPreset.Text = ptext;
            bool pOn = !s.Running && !ReShadeSetup.Busy && (!rsDll || rsIni);
            if (btnPreset.Enabled != pOn) btnPreset.Enabled = pOn;

            // ---- system tiles
            bool showP = s.Running && s.Locked && cpu.Hybrid;
            if (showP != lastShowP) { LayoutTiles(showP); lastShowP = showP; }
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
            tgUpdate.SetSilently(app.Cfg.AutoUpdate);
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
        ToolStripMenuItem miOpen, miChecks, miStatus, miToggle, miAuto, miNotify, miStartup, miLaunch, miUpdate, miClearRam, miAck;
        ManagementEventWatcher watcher;
        System.Windows.Forms.Timer fallbackTimer, updateTimer;
        readonly HashSet<int> seen = new HashSet<int>();
        Icon iconIdle, iconLocked;
        bool lastLocked;
        MainForm form;
        ShellWindow shell;               // the WPF window (default); form is only used with --classic
        int balloonPage = -1;            // window page a click on the current balloon opens (-1 = none)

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
            bool lockNow = false, minimized = false, openChecks = false;
            string updatedFrom = "";
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pattern" && i + 1 < args.Length) cfg.Pattern = args[++i];
                else if (args[i] == "--mask" && i + 1 < args.Length) cfg.MaskOverride = Settings.ParseMask(args[++i]);
                else if (args[i] == "--lock-now") lockNow = true;
                else if (args[i] == "--minimized") minimized = true;
                else if (args[i] == "--checks") openChecks = true;
                else if (args[i] == "--updated" && i + 1 < args.Length) updatedFrom = args[++i];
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
            miChecks = new ToolStripMenuItem("เช็กก่อนเล่น");
            miChecks.Click += delegate { ShowWindow(1); };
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
            miClearRam = new ToolStripMenuItem("เคลียร์แรม (ขอ UAC)");
            miClearRam.Click += delegate { ClearRam(); };
            miAck = new ToolStripMenuItem("ใส่บรรทัดยืนยัน ReShade ของ FiveM…");
            miAck.Click += delegate { ShowAckDialog(); };
            ToolStripMenuItem miLog = new ToolStripMenuItem("เปิดโฟลเดอร์ log");
            miLog.Click += delegate { OpenLogFolder(); };
            miUpdate = new ToolStripMenuItem("เช็กอัปเดต");
            miUpdate.Click += delegate { CheckForUpdate(true); ShowWindow(1); };
            ToolStripMenuItem miAbout = new ToolStripMenuItem("เกี่ยวกับ PCoreLock");
            miAbout.Click += delegate { ShowAbout(); };
            ToolStripMenuItem miExit = new ToolStripMenuItem("ออก");
            miExit.Click += delegate { ExitApp(); };
            menu.Items.AddRange(new ToolStripItem[] { miOpen, miChecks, new ToolStripSeparator(), miStatus, miToggle, new ToolStripSeparator(), miAuto, miNotify, miStartup,
                new ToolStripSeparator(), miLaunch, miClearRam, miAck, miLog, miUpdate, miAbout, new ToolStripSeparator(), miExit });
            menu.Opening += delegate { RefreshStatus(); };

            ni = new NotifyIcon();
            ni.Icon = iconIdle;
            ni.Text = "PCoreLock";
            ni.ContextMenuStrip = menu;
            ni.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (shell != null) { if (shell.IsActiveAndVisible) shell.HideToTray(); else ShowWindow(); return; }
                if (form != null && form.Visible && form.ContainsFocus) form.Hide(); else ShowWindow();
            };
            ni.BalloonTipClicked += delegate { int p = balloonPage; balloonPage = -1; if (p >= 0) ShowWindow(p); };
            ni.Visible = true;

            Log.Write(string.Format("started v{0}{6}; hybrid={1} P={2}/{3} threads mask=0x{4:X} pattern={5}", Program.Version, cpu.Hybrid, cpu.PCount, cpu.TotalCount, targetMask, cfg.Pattern, Program.Dev ? " (dev)" : ""));

            StartShowListener();
            StartWatching();
            if (lockNow || cfg.AutoLock) LockAll(false);
            RefreshStatus();
            Updater.CleanupOld();
            if (updatedFrom.Length > 0)
            {
                Log.Write("updated from v" + updatedFrom + " to v" + Program.Version);
                if (cfg.Notify) Balloon("อัปเดต PCoreLock แล้ว", "v" + updatedFrom + " → v" + Program.Version);
            }
            StartUpdateTimer();
            if (!minimized) ShowWindow(openChecks ? 1 : 0);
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
            if (!Program.Classic)
            {
                try
                {
                    if (shell == null) shell = new ShellWindow(this);
                    shell.ShowAndActivate(-1);
                    return;
                }
                catch (Exception ex) { Log.Write("WPF window failed, using the classic one: " + ex); shell = null; Program.Classic = true; }
            }
            if (form == null || form.IsDisposed) form = new MainForm(this);
            if (!form.Visible) form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
            form.BringToFront();
            form.RefreshAll();
        }

        public void ShowWindow(int page)
        {
            ShowWindow();
            if (shell != null) { shell.ShowAndActivate(page); return; }
            form.ShowPage(page);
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
            // a few seconds after the lock balloon: tell about anything on the pre-game check list that looks off
            System.Windows.Forms.Timer chk = new System.Windows.Forms.Timer();
            chk.Interval = 9000;
            chk.Tick += delegate { chk.Stop(); chk.Dispose(); GameStartCheck(); };
            chk.Start();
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

        public void LockNow() { LockAll(true); }

        void GameStartCheck()
        {
            if (!cfg.Notify) return;
            List<string> w = Preflight.GameStartWarnings();
            if (w.Count == 0) return;
            Log.Write("pre-game check: " + string.Join(" | ", w.ToArray()));
            BalloonTo(1, "เช็กก่อนเล่น: ควรดู " + w.Count + " ข้อ", string.Join(" · ", w.ToArray()));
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
            if (Program.Dev) { Log.Write("dev instance: start with Windows left unchanged"); return; }
            SetStartup(on); miStartup.Checked = IsStartupEnabled();
        }

        // ---- updates (GitHub releases of this repo)
        public void SetAutoUpdate(bool on)
        {
            cfg.AutoUpdate = on; cfg.Save();
            Log.Write("auto update " + (on ? "on" : "off"));
            if (on && (DateTime.UtcNow - cfg.LastUpdateCheck).TotalHours >= 12) CheckForUpdate(false);
        }

        // first check 30 s after start, then every 10 minutes see whether a check is due or a found update can be installed
        void StartUpdateTimer()
        {
            updateTimer = new System.Windows.Forms.Timer();
            updateTimer.Interval = 30000;
            updateTimer.Tick += delegate { updateTimer.Interval = 600000; UpdateTick(); };
            updateTimer.Start();
        }

        void UpdateTick()
        {
            if (Updater.Busy || !cfg.AutoUpdate) return;
            if (Program.Dev && Program.PretendVersion == null) return;      // a dev build only updates when asked to pretend
            if (Updater.Found != null) return;      // already found and announced; the user downloads it from the release page
            if ((DateTime.UtcNow - cfg.LastUpdateCheck).TotalHours >= 12) CheckForUpdate(false);
        }

        public void CheckForUpdate(bool manual)
        {
            if (Updater.Busy) return;
            Updater.Busy = true; Updater.Status = "กำลังเช็กเวอร์ชันใหม่…"; Updater.Error = "";
            FormChecksChanged();
            Thread t = new Thread(delegate()
            {
                Updater.Release rel = null; string err = "";
                try { rel = Updater.Check(); } catch (Exception ex) { err = ex.Message; }
                try { sync.BeginInvoke((MethodInvoker)delegate { AfterCheck(rel, err, manual); }); } catch { }
            });
            t.IsBackground = true; t.Start();
        }

        void AfterCheck(Updater.Release rel, string err, bool manual)
        {
            Updater.Busy = false; Updater.Status = ""; Updater.LastCheck = DateTime.UtcNow;
            Updater.Error = err.Length > 0 ? "เช็กอัปเดตไม่ได้: " + err : "";
            Updater.Found = rel;
            if (err.Length == 0) { cfg.LastUpdateCheck = DateTime.UtcNow; cfg.Save(); }
            Log.Write(err.Length > 0 ? "update check failed: " + err : (rel == null ? "update check: up to date (v" + Program.Current + ")" : "update check: found " + rel.Tag));
            if (rel != null && !manual)
            {
                if (cfg.Notify && cfg.NotifiedVersion != rel.Tag)
                {
                    BalloonTo(0, "มี PCoreLock " + rel.Tag + " ใหม่", "กดเพื่อเปิดหน้าต่าง แล้วไปหน้าดาวน์โหลดบน GitHub");
                    cfg.NotifiedVersion = rel.Tag; cfg.Save();
                }
            }
            FormChecksChanged();
        }

        public void UpdateNow(bool manual)
        {
            Updater.Release rel = Updater.Found;
            if (rel == null || Updater.Busy) return;
            Updater.Busy = true; Updater.Status = "กำลังดาวน์โหลด " + rel.Tag + " และตรวจ SHA-256…"; Updater.Error = "";
            Log.Write("updating to " + rel.Tag + (manual ? " (asked)" : " (automatic)"));
            FormChecksChanged();
            Thread t = new Thread(delegate()
            {
                string file = null, err = "";
                try { file = Updater.Download(rel); } catch (Exception ex) { err = ex.Message; }
                try { sync.BeginInvoke((MethodInvoker)delegate { AfterDownload(rel, file, err); }); } catch { }
            });
            t.IsBackground = true; t.Start();
        }

        void AfterDownload(Updater.Release rel, string file, string err)
        {
            if (err.Length == 0)
            {
                try
                {
                    bool visible = form != null && !form.IsDisposed && form.Visible;
                    Updater.Install(file, (visible ? "" : " --minimized") + (Program.Dev ? " --dev" : ""));
                    Log.Write("restarting into " + rel.Tag);
                    ExitApp();
                    return;
                }
                catch (Exception ex) { err = "ติดตั้งไม่สำเร็จ: " + ex.Message; }
            }
            Updater.Busy = false; Updater.Status = "";
            Updater.Error = err.StartsWith("ติดตั้ง") ? err : "อัปเดตไม่สำเร็จ: " + err;
            Log.Write("update failed: " + err);
            FormChecksChanged();
        }

        void FormChecksChanged()
        {
            if (shell != null) shell.ChecksChanged();
            if (form != null && !form.IsDisposed && form.Visible) form.ChecksChanged();
        }

        // new versions are not installed by the app: it opens the release page and the user downloads the new exe
        public void OpenReleasePage()
        {
            string url = Updater.Found != null && Updater.Found.Page.Length > 0 ? Updater.Found.Page : "https://github.com/" + Updater.Repo + "/releases";
            OpenUrl(url);
        }

        public static void OpenUrl(string url)
        {
            if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return;     // only links to the repo
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open link failed: " + ex.Message); }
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
            miLaunch.Enabled = CanLaunch() && !s.Running;
            miLaunch.Text = cfg.LaunchPure > 0 ? "เปิด FiveM (Pure " + cfg.LaunchPure + ")" : "เปิด FiveM";
            miClearRam.Enabled = !s.Running && !RamCleaner.Busy;
            miAuto.Checked = cfg.AutoLock; miNotify.Checked = cfg.Notify;
            ni.Text = s.Locked ? "PCoreLock · P-core ล็อกอยู่" : "PCoreLock";
            if (s.Locked != lastLocked || ni.Icon == null) { ni.Icon = s.Locked ? iconLocked : iconIdle; lastLocked = s.Locked; }
            if (form != null && !form.IsDisposed && form.Visible) form.RefreshAll();
            if (shell != null) shell.StatusChanged();
        }

        void Balloon(string title, string text) { BalloonTo(-1, title, text); }

        // page >= 0: clicking the balloon opens the window on that page
        void BalloonTo(int page, string title, string text)
        {
            if (ni == null) return;
            balloonPage = page;
            ni.BalloonTipTitle = title; ni.BalloonTipText = text; ni.BalloonTipIcon = ToolTipIcon.Info;
            ni.ShowBalloonTip(page >= 0 ? 5000 : 2500);
        }

        static string FiveMExe()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.exe");
        }

        public bool CanLaunch() { return File.Exists(FiveMExe()); }

        // pure mode = the same switch a desktop shortcut like "FiveM.exe -pure_2" uses, for servers that require it
        public void LaunchFiveM()
        {
            string args = cfg.LaunchPure == 1 ? "-pure_1" : (cfg.LaunchPure == 2 ? "-pure_2" : "");
            string srv = CleanServer(cfg.Server);
            if (srv.Length > 0) args = (args + " fivem://connect/" + srv).Trim();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(FiveMExe(), args);
                psi.UseShellExecute = true;
                Process.Start(psi);
                Log.Write("launched FiveM" + (args.Length > 0 ? " " + args : ""));
            }
            catch (Exception ex) { MessageBox.Show("เปิด FiveM ไม่ได้: " + ex.Message, "PCoreLock"); }
        }

        // a server address the user typed: ip[:port], a host name or cfx.re/join/xxxx; anything else is dropped
        public static string CleanServer(string v)
        {
            v = (v ?? "").Trim();
            if (v.StartsWith("connect ", StringComparison.OrdinalIgnoreCase)) v = v.Substring(8).Trim();     // F8 "connect host" pasted as is
            if (v.StartsWith("fivem://connect/", StringComparison.OrdinalIgnoreCase)) v = v.Substring(16);
            if (v.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) v = v.Substring(8);
            return Regex.IsMatch(v, @"^[A-Za-z0-9.\-]+(:\d{1,5})?(/join/[A-Za-z0-9]+)?$") ? v : "";
        }

        public void SetServer(string addr)
        {
            cfg.Server = CleanServer(addr); cfg.Save();
        }

        public void SetLaunchPure(int level)
        {
            cfg.LaunchPure = Math.Max(0, Math.Min(2, level)); cfg.Save();
            Log.Write("launch mode: " + (cfg.LaunchPure == 0 ? "normal" : "pure " + cfg.LaunchPure));
            RefreshStatus();
        }

        // ---- "เคลียร์แรม": start a copy of this exe through the UAC prompt, wait for it, show what it did
        public void ClearRam()
        {
            if (RamCleaner.Busy) return;
            if (QueryState().Running) { Balloon("ยังไม่ได้เคลียร์แรม", "ปิดเกมก่อน เคลียร์ได้เฉพาะก่อนเล่น"); return; }
            string result = Path.Combine(Path.GetTempPath(), "PCoreLock-clear-" + Guid.NewGuid().ToString("N") + ".txt");
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--clear-ram --result \"" + result + "\"" + (Program.Dev ? " --dev" : ""));
            psi.UseShellExecute = true; psi.Verb = "runas";
            Process helper;
            try { helper = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                RamCleaner.Status = ex.NativeErrorCode == 1223 ? "ยกเลิกแล้ว (ไม่ได้กด Yes ที่ UAC)" : "เปิดตัวเคลียร์แรมไม่ได้: " + ex.Message;
                RamCleaner.When = DateTime.Now;
                Log.Write("clear RAM not started: " + ex.Message);
                FormChecksChanged();
                return;
            }
            RamCleaner.Busy = true; RamCleaner.Status = "";
            RefreshStatus(); FormChecksChanged();
            Thread t = new Thread(delegate()
            {
                try { if (helper != null) helper.WaitForExit(120000); } catch { }
                string res = "";
                try { if (File.Exists(result)) { res = File.ReadAllText(result, Encoding.UTF8).Trim(); File.Delete(result); } } catch { }
                try { sync.BeginInvoke((MethodInvoker)delegate { AfterClear(res); }); } catch { }
            });
            t.IsBackground = true; t.Start();
        }

        // ---- ReShade: install it when FiveM's plugins folder has none (asks first), and write FiveM's acknowledgement line
        public void InstallReShade()
        {
            if (ReShadeSetup.Busy || ReShadeSetup.DllPresent()) return;
            if (FiveMAck.FiveMRunning()) { Balloon("ยังไม่ได้ติดตั้ง ReShade", "ปิด FiveM ก่อน แล้วกดติดตั้งอีกครั้ง"); return; }
            string msg = "จะติดตั้ง ReShade " + ReShadeSetup.Version + " ให้ FiveM:\n\n" +
                "• ดาวน์โหลดตัวติดตั้งจาก reshade.me (~4 MB) แต่ไม่เปิดตัวติดตั้ง ดึงเฉพาะไฟล์ ReShade ออกมา และตรวจลายเซ็นของ ReShade ก่อน\n" +
                "• ดาวน์โหลดชุด shader มาตรฐานจาก GitHub (crosire/reshade-shaders)\n" +
                "• วางไฟล์ใน " + Preflight.PluginsDir + " (ไม่ต้องใช้สิทธิ์ Admin)\n\n" +
                "หลังติดตั้ง ต้องเปิด FiveM หนึ่งครั้งเพื่อเอาบรรทัดยืนยันจาก F8 มาใส่ใน CitizenFX.ini\nบางเซิร์ฟไม่อนุญาตให้ใช้ ReShade ดูกฎของเซิร์ฟก่อน\n\nติดตั้งเลยไหม?";
            if (MessageBox.Show(msg, "ติดตั้ง ReShade", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            ReShadeSetup.Busy = true; ReShadeSetup.Status = "กำลังเริ่มติดตั้ง ReShade…"; ReShadeSetup.Result = "";
            FormChecksChanged();
            Thread t = new Thread(delegate()
            {
                string res;
                try { res = ReShadeSetup.Install(null); }
                catch (Exception ex) { res = "ติดตั้งไม่สำเร็จ: " + ex.Message; Log.Write("reshade install failed: " + ex.Message); }
                try { sync.BeginInvoke((MethodInvoker)delegate { AfterReShadeInstall(res); }); } catch { }
            });
            t.IsBackground = true; t.Start();
        }

        void AfterReShadeInstall(string res)
        {
            ReShadeSetup.Busy = false; ReShadeSetup.Status = ""; ReShadeSetup.Result = res; ReShadeSetup.When = DateTime.Now;
            bool ok = ReShadeSetup.DllPresent();
            if (cfg.Notify) Balloon(ok ? "ติดตั้ง ReShade แล้ว" : "ติดตั้ง ReShade ไม่สำเร็จ", ok ? "เปิด FiveM แล้วกด F8 คัดลอกบรรทัด ReShade5=ID:… จากนั้นกด \"ใส่บรรทัดยืนยัน\" ในหน้าเช็กก่อนเล่น" : res);
            RefreshStatus(); FormChecksChanged();
        }

        public void ShowAckDialog()
        {
            using (AckDialog d = new AckDialog())
            {
                if (form != null && !form.IsDisposed && form.Visible) d.ShowDialog(form); else d.ShowDialog();
            }
            RefreshStatus(); FormChecksChanged();
        }

        void AfterClear(string res)
        {
            RamCleaner.Busy = false; RamCleaner.When = DateTime.Now;
            RamCleaner.Status = RamCleaner.Describe(res);
            if (cfg.Notify) Balloon("เคลียร์แรม", RamCleaner.Status);
            RefreshStatus(); FormChecksChanged();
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
            sb.AppendLine("อัปเดต: เช็กกับ GitHub releases ของ " + Updater.Repo + " ทุก 12 ชั่วโมง (" + (cfg.AutoUpdate ? "เปิดอยู่" : "ปิดอยู่") + ")");
            sb.AppendLine("ติดตั้งเฉพาะไฟล์ที่ SHA-256 ตรงกับที่ GitHub แจ้ง และเฉพาะตอนเกมปิดอยู่ (หรือเมื่อกดเอง)");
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

        // ---- tray icon: the padlock logo at the tray's own size; closed and in colour when locked, open and grey when not
        static Icon MakeIcon(bool locked)
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            return Logo.MakeIcon(size, locked);
        }

        public void ExitApp()
        {
            Log.Write("exit");
            try { if (watcher != null) { watcher.Stop(); watcher.Dispose(); } } catch { }
            if (fallbackTimer != null) fallbackTimer.Stop();
            if (updateTimer != null) updateTimer.Stop();
            if (form != null && !form.IsDisposed) { form.ForceClose = true; form.Close(); }
            if (shell != null) { try { shell.CloseForExit(); } catch { } }
            ni.Visible = false;
            ni.Dispose();
            ExitThread();
        }
    }
}
