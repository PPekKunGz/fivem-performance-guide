// PCoreLock - tray app that keeps FiveM's game process on the P-cores of an Intel hybrid CPU.
//
// * Single small .exe, no installer, no admin rights, runs in the notification area.
// * Detects P-cores itself (GetLogicalProcessorInformationEx EfficiencyClass) - no hard-coded mask.
// * Does not poll: Windows (WMI) tells it when a process starts; the menu refreshes only when you open it.
//
// Build:  build.cmd  (uses the C# compiler that ships with Windows, .NET Framework 4.x = C# 5, so keep the syntax old-school)
// Options:  --pattern <regex>   process name to manage (default: FiveM game process)
//           --mask <hex>        affinity mask to use instead of the detected P-core mask, e.g. 0xFFFF
//           --lock-now          lock matching processes once, then keep running in the tray
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Management;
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
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

namespace PCoreLock
{
    static class Program
    {
        public const string Version = "0.1.0";
        public const string DefaultPattern = @"^FiveM(_b\d+)?_GTAProcess$";

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (Mutex single = new Mutex(true, @"Local\PCoreLock-SingleInstance", out created))
            {
                if (!created)
                {
                    MessageBox.Show("PCoreLock ทำงานอยู่แล้วในถาดระบบ\nดูที่ลูกศร ^ ข้างนาฬิกา แล้วคลิกขวาที่ไอคอน", "PCoreLock",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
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
        public static string Path_ { get { return Path.Combine(Settings.Dir, "pcorelock.log"); } }
        public static void Write(string msg)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Settings.Dir);
                    FileInfo fi = new FileInfo(Path_);
                    if (fi.Exists && fi.Length > 200 * 1024)
                    {
                        string[] all = File.ReadAllLines(Path_);
                        int keep = Math.Min(200, all.Length);
                        string[] tail = new string[keep];
                        Array.Copy(all, all.Length - keep, tail, 0, keep);
                        File.WriteAllLines(Path_, tail);
                    }
                    File.AppendAllText(Path_, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------ CPU topology
    class CpuTopology
    {
        public bool Hybrid;
        public long PMask;      // logical processors that belong to the fastest efficiency class
        public long AllMask;    // every logical processor in processor group 0
        public int PCount, TotalCount;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref int returnedLength);

        public static CpuTopology Detect()
        {
            CpuTopology t = new CpuTopology();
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
        ToolStripMenuItem miStatus, miToggle, miAuto, miNotify, miStartup, miLaunch;
        ManagementEventWatcher watcher;
        System.Windows.Forms.Timer fallbackTimer;
        readonly HashSet<int> seen = new HashSet<int>();
        Icon iconIdle, iconLocked;
        bool lastLocked;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public TrayApp(string[] args)
        {
            cfg = Settings.Load();
            bool lockNow = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pattern" && i + 1 < args.Length) cfg.Pattern = args[++i];
                else if (args[i] == "--mask" && i + 1 < args.Length) cfg.MaskOverride = Settings.ParseMask(args[++i]);
                else if (args[i] == "--lock-now") lockNow = true;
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
            miStatus = new ToolStripMenuItem("...") { Enabled = false };
            miToggle = new ToolStripMenuItem("ล็อก P-core ตอนนี้");
            miToggle.Click += delegate { ToggleNow(); };
            miAuto = new ToolStripMenuItem("ล็อกอัตโนมัติเมื่อเปิดเกม") { CheckOnClick = true, Checked = cfg.AutoLock };
            miAuto.Click += delegate { cfg.AutoLock = miAuto.Checked; cfg.Save(); Log.Write("auto-lock " + (cfg.AutoLock ? "on" : "off")); if (cfg.AutoLock) LockAll(false); };
            miNotify = new ToolStripMenuItem("แจ้งเตือนเมื่อล็อก") { CheckOnClick = true, Checked = cfg.Notify };
            miNotify.Click += delegate { cfg.Notify = miNotify.Checked; cfg.Save(); };
            miStartup = new ToolStripMenuItem("เปิดพร้อม Windows") { CheckOnClick = true, Checked = IsStartupEnabled() };
            miStartup.Click += delegate { SetStartup(miStartup.Checked); };
            miLaunch = new ToolStripMenuItem("เปิด FiveM");
            miLaunch.Click += delegate { LaunchFiveM(); };
            ToolStripMenuItem miLog = new ToolStripMenuItem("เปิดโฟลเดอร์ log");
            miLog.Click += delegate { OpenLogFolder(); };
            ToolStripMenuItem miAbout = new ToolStripMenuItem("เกี่ยวกับ PCoreLock");
            miAbout.Click += delegate { ShowAbout(); };
            ToolStripMenuItem miExit = new ToolStripMenuItem("ออก");
            miExit.Click += delegate { ExitApp(); };
            menu.Items.AddRange(new ToolStripItem[] { miStatus, miToggle, new ToolStripSeparator(), miAuto, miNotify, miStartup,
                new ToolStripSeparator(), miLaunch, miLog, miAbout, new ToolStripSeparator(), miExit });
            menu.Opening += delegate { RefreshStatus(); };

            ni = new NotifyIcon();
            ni.Icon = iconIdle;
            ni.Text = "PCoreLock";
            ni.ContextMenuStrip = menu;
            ni.DoubleClick += delegate { ToggleNow(); };
            ni.Visible = true;

            Log.Write(string.Format("started v{0}; hybrid={1} P={2}/{3} threads mask=0x{4:X} pattern={5}", Program.Version, cpu.Hybrid, cpu.PCount, cpu.TotalCount, targetMask, cfg.Pattern));

            StartWatching();
            if (lockNow || cfg.AutoLock) LockAll(false);
            RefreshStatus();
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
                // WMI unavailable: fall back to a slow check (only runs while nothing is locked yet)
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
            catch (System.ComponentModel.Win32Exception ex)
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

        void ToggleNow()
        {
            List<Process> games = FindGames();
            if (games.Count == 0) { Balloon("ยังไม่เจอเกม", "เปิด FiveM ก่อน หรือเปิด \"ล็อกอัตโนมัติ\" ไว้ ระบบจะล็อกให้เองตอนเกมเริ่ม"); return; }
            bool locked = GetMask(games[0]) == targetMask;
            foreach (Process p in games) p.Dispose();
            if (locked) { UnlockAll(); Balloon("ปลดล็อกแล้ว", "เกมกลับไปใช้ทุกคอร์"); }
            else { LockAll(true); }
        }

        // ---- UI state
        public void RefreshStatus()
        {
            List<Process> games = FindGames();
            bool locked = false;
            string text;
            if (!cpu.Hybrid && cfg.MaskOverride == 0)
            {
                text = "CPU นี้ไม่มี P-core/E-core แยกกัน ไม่มีอะไรให้ล็อก";
                miToggle.Enabled = false; miAuto.Enabled = false;
            }
            else if (games.Count == 0)
            {
                text = "เกม: ยังไม่ได้เปิด" + (cfg.AutoLock ? " (รอล็อกอัตโนมัติ)" : "");
                miToggle.Enabled = false;
            }
            else
            {
                long m = GetMask(games[0]);
                locked = m == targetMask;
                text = string.Format("เกมเปิดอยู่ (pid {0}) · {1}", games[0].Id, locked ? "ใช้ P-core เท่านั้น" : (m == cpu.AllMask ? "ใช้ทุกคอร์" : string.Format("mask 0x{0:X}", m)));
                miToggle.Enabled = true;
            }
            foreach (Process p in games) p.Dispose();
            miToggle.Text = locked ? "ปลดล็อก (ใช้ทุกคอร์)" : "ล็อก P-core ตอนนี้";
            miStatus.Text = text;
            miLaunch.Enabled = File.Exists(FiveMExe());
            ni.Text = locked ? "PCoreLock · P-core ล็อกอยู่" : "PCoreLock";
            if (locked != lastLocked || ni.Icon == null) { ni.Icon = locked ? iconLocked : iconIdle; lastLocked = locked; }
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

        void LaunchFiveM()
        {
            try { Process.Start(FiveMExe()); Log.Write("launched FiveM"); }
            catch (Exception ex) { MessageBox.Show("เปิด FiveM ไม่ได้: " + ex.Message, "PCoreLock"); }
        }

        void OpenLogFolder()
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
            sb.AppendLine("ปิดโปรแกรมแล้ว เกมที่ถูกล็อกจะยังล็อกต่อจนกว่าจะปิดเกม");
            sb.AppendLine();
            sb.AppendLine("ไฟล์ตั้งค่าและ log: " + Settings.Dir);
            MessageBox.Show(sb.ToString(), "เกี่ยวกับ PCoreLock", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---- start with Windows (opt-in, current user only)
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static bool IsStartupEnabled()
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
                    if (on) k.SetValue("PCoreLock", "\"" + Application.ExecutablePath + "\"");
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

        void ExitApp()
        {
            Log.Write("exit");
            try { if (watcher != null) { watcher.Stop(); watcher.Dispose(); } } catch { }
            if (fallbackTimer != null) fallbackTimer.Stop();
            ni.Visible = false;
            ni.Dispose();
            ExitThread();
        }
    }
}
