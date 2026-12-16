// PCoreLock WPF window (v0.4). The tray app, locking, ReShade and update logic stay in PCoreLock.cs;
// this file only draws the 1280x720 window and calls into TrayApp. Built by build.cmd together with PCoreLock.cs
// (C# 5: no string interpolation, no ?. operator). Styles live in ui\Theme.xaml, embedded as a resource.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Shapes = System.Windows.Shapes;

namespace PCoreLock
{
    // ------------------------------------------------------------ pre-game check list (shared by the window pages)
    static class Checks
    {
        public static List<CheckItem> Build(TrayApp app, ProcCpu procCpu, SysStats stats)
        {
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
            if (procCpu == null || !procCpu.Ready) bg.Set(CheckLevel.Info, "กำลังวัด…");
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
            if (!s.Running && !RamCleaner.Busy) mem.Button("clearram", "เคลียร์แรม…");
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
            else if (Updater.Error.Length > 0) up.Set(CheckLevel.Info, Updater.Error).Button("checkupdate", "ลองอีกครั้ง");
            else if (found != null) up.Set(CheckLevel.Warn, string.Format("มี {0} ใหม่ · ตอนนี้ v{1}", found.Tag, Program.Version)).Button("openrelease", "ไปหน้าดาวน์โหลด");
            else if (Updater.LastCheck != DateTime.MinValue) up.Set(CheckLevel.Ok, string.Format("v{0} ล่าสุดแล้ว · เช็กเมื่อ {1:HH:mm}", Program.Version, Updater.LastCheck.ToLocalTime()));
            else up.Set(CheckLevel.Info, "v" + Program.Version + (app.Cfg.AutoUpdate ? " · เช็กเองทุก 12 ชั่วโมง" : " · ปิดการแจ้งเวอร์ชันใหม่อยู่")).Button("checkupdate", "เช็กตอนนี้");
            items.Add(up);
            return items;
        }
    }

    // ------------------------------------------------------------ ReShade preset with an estimated weight
    class PresetView
    {
        public Preflight.PresetFile File;
        public List<string> Effects = new List<string>();
        public List<string> Heavy = new List<string>();
        public int Level;      // 1 light, 2 medium, 3 heavy (estimated from the effect names in the file; nothing measured yet)

        static readonly string[] HeavyFx = new string[] { "RadiantGI", "RTGI", "MXAO", "SSR", "DOF", "DepthOfField", "MagicBloom", "PortraitBlur" };

        public static List<PresetView> Load()
        {
            List<PresetView> l = new List<PresetView>();
            foreach (Preflight.PresetFile p in Preflight.ListPresets())
            {
                PresetView v = new PresetView(); v.File = p;
                try
                {
                    foreach (string line in System.IO.File.ReadAllLines(p.Full))
                    {
                        if (!line.StartsWith("Techniques=", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (string part in line.Substring(11).Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            string name = part.Split('@')[0].Trim();
                            if (name.Length == 0 || v.Effects.Contains(name)) continue;
                            v.Effects.Add(name);
                            foreach (string h in HeavyFx) if (name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) { v.Heavy.Add(name); break; }
                        }
                        break;
                    }
                }
                catch { }
                v.Level = v.Heavy.Count > 0 ? 3 : (v.Effects.Count >= 6 ? 2 : 1);
                l.Add(v);
            }
            return l;
        }
    }

    // ------------------------------------------------------------ the window
    class ShellWindow
    {
        readonly TrayApp app;
        readonly Window w;
        readonly ResourceDictionary R;
        bool exiting;

        // pages
        readonly Grid host = new Grid();
        readonly Dictionary<string, FrameworkElement> pages = new Dictionary<string, FrameworkElement>();
        readonly Dictionary<string, RadioButton> navs = new Dictionary<string, RadioButton>();
        string page = "home";
        Grid overlay; Border toast; DispatcherTimer toastTimer;

        // live parts
        DispatcherTimer tick;
        SysStats stats; ProcCpu procCpu;
        PerformanceCounter[] cores; PerformanceCounter rapl; bool raplTried;
        readonly List<double[]> hist = new List<double[]>();      // [time s, cpu %, gpu %]
        double maxW;
        DateTime nextChecks = DateTime.MinValue;
        int warnCount = -1;

        TextBlock tbStatus, tbSub, tbLive, tbLockTitle, tbLockDesc, tbBig, tbBigNote, tbCpuAll, tbEcore, tbUptime, tbMask, tbIntervalHdr, tbInterval;
        TextBlock tbW, tbWNote, tbGpu, tbGpuNote, tbRam, tbRamNote, tbVram, tbVramNote, badge;
        Border lockCard, lockIcon, liveDot, statusDot, updBanner, mW, mGpu, mRam, mVram, splitP, splitE, splitIdle;
        TextBlock splitPt, splitEt, splitIt;
        ToggleButton swLock; Border lockPill, lockPillDot, srvLogo; TextBlock lockPillText, swLabel;
        Canvas chart; UniformGrid coreBars;
        RadioButton[] pureSeg = new RadioButton[3];
        TextBox tbServer;
        Button btnLaunch, btnReShade, btnInterval, btnServers;
        TextBlock rsName, rsMeta; Border rsDot;
        StackPanel checksList, homeChecks, rsPageList, settingsBody;
        TextBlock tbUpdBanner;
        Popup popInterval, popServers, popReShade;
        readonly Dictionary<string, bool> groupOpen = new Dictionary<string, bool>();
        string gpuName = "";

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public ShellWindow(TrayApp app)
        {
            this.app = app;
            R = LoadTheme();
            w = new Window();
            w.Resources = R;
            w.Title = "PCoreLock";
            w.Width = 1280; w.Height = 720;
            w.ResizeMode = ResizeMode.CanMinimize;
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.Background = Br("Bg");
            w.Foreground = Br("T1");
            w.FontFamily = UiFonts();
            w.FontSize = 13;
            w.UseLayoutRounding = true;
            w.SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            WindowChrome chrome = new WindowChrome();
            chrome.CaptionHeight = 40; chrome.ResizeBorderThickness = new Thickness(0); chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
            chrome.CornerRadius = new CornerRadius(0); chrome.UseAeroCaptionButtons = false;
            WindowChrome.SetWindowChrome(w, chrome);
            try
            {
                using (System.Drawing.Icon ic = Logo.MakeIcon(32, true))
                    w.Icon = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }
            w.SourceInitialized += delegate
            {
                try { IntPtr h = new WindowInteropHelper(w).Handle; int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); int dark = 1; DwmSetWindowAttribute(h, 20, ref dark, 4); } catch { }
            };
            w.Closing += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                if (exiting) return;
                e.Cancel = true; HideToTray();
            };
            w.IsVisibleChanged += delegate { if (w.IsVisible) StartTick(); else StopTick(); };
            try { System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(w); } catch { }
            w.PreviewKeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) { if (overlay.Visibility == Visibility.Visible) CloseModal(); ClosePopups(); }
            };

            Build();
            if (Program.Dev)
            {
                string[] a = Environment.GetCommandLineArgs();
                int i = Array.IndexOf(a, "--page");
                if (i >= 0 && i + 1 < a.Length) { string pg = a[i + 1]; w.Loaded += delegate { w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate { if (pg == "home-bottom") { Go("home"); ((ScrollViewer)pages["home"]).ScrollToEnd(); } else Go(pg); });  if (Array.IndexOf(a, "--menu") >= 0) w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate { if (pg == "home") OpenReShadeMenu(); }); if (Array.IndexOf(a, "--ram") >= 0) w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate { AskClearRam(); }); if (Array.IndexOf(a, "--servers") >= 0) w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate { OpenServers(); }); }; }
            }
            ThreadPool.QueueUserWorkItem(delegate { string n = ReadGpuName(); try { w.Dispatcher.BeginInvoke((Action)delegate { gpuName = n; RefreshSidebar(); }); } catch { } });
        }

        // IBM Plex Sans Thai + JetBrains Mono (OFL, embedded in the exe): copied once to %APPDATA%\PCoreLock\fonts so WPF can load them;
        // falls back to Leelawadee UI / Consolas when that fails
        FontFamily UiFonts()
        {
            try
            {
                string dir = Path.Combine(Settings.Dir, "fonts");
                Assembly a = Assembly.GetExecutingAssembly();
                bool any = false;
                foreach (string n in a.GetManifestResourceNames())
                {
                    if (!n.StartsWith("PCoreLock.fonts.", StringComparison.Ordinal) || !n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                    string f = Path.Combine(dir, n.Substring(16));
                    using (Stream s = a.GetManifestResourceStream(n))
                    {
                        if (!File.Exists(f) || new FileInfo(f).Length != s.Length)
                        {
                            Directory.CreateDirectory(dir);
                            using (FileStream o = File.Create(f)) s.CopyTo(o);
                        }
                    }
                    any = true;
                }
                if (any)
                {
                    Uri baseUri = new Uri(dir.TrimEnd('\\') + "\\");
                    R["Mono"] = new FontFamily(baseUri, "./#JetBrains Mono, Consolas");
                    return new FontFamily(baseUri, "./#IBM Plex Sans Thai, Leelawadee UI");
                }
            }
            catch (Exception ex) { Log.Write("font setup failed: " + ex.Message); }
            return new FontFamily("Leelawadee UI, Segoe UI");
        }

        static ResourceDictionary LoadTheme()
        {
            using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("PCoreLock.ui.Theme.xaml"))
                return (ResourceDictionary)XamlReader.Load(st);
        }

        // ---------------------------------------------------------------- called by TrayApp
        public bool IsActiveAndVisible { get { return w.IsVisible && w.IsActive; } }

        public void ShowAndActivate(int pageIndex)
        {
            if (pageIndex == 1) Go("checks"); else if (pageIndex == 0 && !w.IsVisible) Go("home");
            if (!w.IsVisible) w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            RefreshAll();
        }

        public void HideToTray() { ClosePopups(); w.Hide(); }

        public void CloseForExit() { exiting = true; StopTick(); w.Close(); if (stats != null) stats.Dispose(); DisposeCores(); }

        public void StatusChanged() { if (w.IsVisible) RefreshStatus(); }

        public void ChecksChanged() { if (w.IsVisible) { nextChecks = DateTime.MinValue; RefreshChecks(true); RefreshUpdate(); } }

        // ---------------------------------------------------------------- small builders
        Brush Br(string key) { return (Brush)R[key]; }
        Style St(string key) { return (Style)R[key]; }

        static SolidColorBrush Hex(string h)
        {
            SolidColorBrush b = (SolidColorBrush)new BrushConverter().ConvertFromString(h); b.Freeze(); return b;
        }

        TextBlock T(string text, double size, string fg)
        {
            TextBlock t = new TextBlock(); t.Text = text; t.FontSize = size; t.Foreground = Br(fg); t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }
        TextBlock TM(string text, double size, string fg) { TextBlock t = T(text, size, fg); t.FontWeight = FontWeights.Medium; return t; }
        TextBlock Mono(string text, double size, string fg) { TextBlock t = T(text, size, fg); t.FontFamily = (FontFamily)R["Mono"]; return t; }
        TextBlock Wrap(string text, double size, string fg) { TextBlock t = T(text, size, fg); t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; t.LineHeight = size * 1.6; return t; }

        static T2 M<T2>(T2 e, double l, double t, double r, double b) where T2 : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

        Border Card(UIElement child, double pad)
        {
            Border b = new Border(); b.Background = Br("S1"); b.BorderBrush = Br("Line"); b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(16); b.Padding = new Thickness(pad + 2, pad, pad + 2, pad); b.Child = child;
            return b;
        }

        Button Btn(string text, string style, Action click)
        {
            Button b = new Button(); b.Style = St(style); b.Content = text;
            b.Click += delegate { click(); };
            return b;
        }

        StackPanel V(params UIElement[] kids) { StackPanel p = new StackPanel(); foreach (UIElement k in kids) if (k != null) p.Children.Add(k); return p; }
        StackPanel H(params UIElement[] kids) { StackPanel p = V(kids); p.Orientation = Orientation.Horizontal; return p; }

        Grid Cols(string spec, params UIElement[] kids)
        {
            Grid g = new Grid();
            string[] parts = spec.Split(',');
            foreach (string p in parts)
            {
                ColumnDefinition c = new ColumnDefinition();
                if (p == "a") c.Width = GridLength.Auto;
                else if (p.EndsWith("*")) c.Width = new GridLength(p.Length == 1 ? 1 : double.Parse(p.TrimEnd('*'), CultureInfo.InvariantCulture), GridUnitType.Star);
                else c.Width = new GridLength(double.Parse(p, CultureInfo.InvariantCulture));
                g.ColumnDefinitions.Add(c);
            }
            for (int i = 0; i < kids.Length; i++) { if (kids[i] == null) continue; Grid.SetColumn(kids[i], i); g.Children.Add(kids[i]); }
            return g;
        }

        // stroke icon drawn on a 24-unit grid
        FrameworkElement Icon(string data, double size, Brush stroke, bool bindForeground)
        {
            Shapes.Path p = new Shapes.Path();
            p.Data = Geometry.Parse(data); p.StrokeThickness = 1.6; p.StrokeLineJoin = PenLineJoin.Round;
            p.StrokeStartLineCap = PenLineCap.Round; p.StrokeEndLineCap = PenLineCap.Round;
            if (bindForeground) p.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1) });
            else p.Stroke = stroke;
            Canvas c = new Canvas(); c.Width = 24; c.Height = 24; c.Children.Add(p);
            Viewbox v = new Viewbox(); v.Width = size; v.Height = size; v.Child = c;
            return v;
        }

        const string IcoHome = "M4,4 H11 V11 H4 Z M13,4 H20 V11 H13 Z M4,13 H11 V20 H4 Z M13,13 H20 V20 H13 Z";
        const string IcoCheck = "M5,12 L9,16 L19,6";
        const string IcoHist = "M4,19 L4,9 M10,19 L10,5 M16,19 L16,12 M2,20 L22,20";
        const string IcoRs = "M12,4 A8,8 0 1 1 11.99,4 Z M12,8 L12,12 L15,14";
        const string IcoRam = "M5,7 H19 V17 H5 Z M9,7 V5 M15,7 V5 M9,19 V17 M15,19 V17";
        const string IcoSet = "M12,9 A3,3 0 1 1 11.99,9 Z M12,3 V6 M12,18 V21 M3,12 H6 M18,12 H21 M5.6,5.6 L7.7,7.7 M16.3,16.3 L18.4,18.4 M5.6,18.4 L7.7,16.3 M16.3,7.7 L18.4,5.6";
        const string IcoShield = "M12,2.5 L19.5,5.2 V10.8 C19.5,15.3 16.4,19.2 12,20.6 C7.6,19.2 4.5,15.3 4.5,10.8 V5.2 Z";
        const string IcoLock = "M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.5,8 V11";
        const string IcoUnlock = "M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.2,6.6";
        const string IcoChev = "M6,9 L12,15 L18,9";
        const string IcoFolder = "M3,7 H10 L12,9 H21 V19 H3 Z";
        const string IcoTrash = "M4,7 H20 M9,7 V4 H15 V7 M6,7 L7,20 H17 L18,7";
        const string IcoStar = "M12,3.5 L14.6,8.8 L20.5,9.7 L16.2,13.8 L17.2,19.6 L12,16.9 L6.8,19.6 L7.8,13.8 L3.5,9.7 L9.4,8.8 Z";

        Image LogoImage(int px, double size)
        {
            Image im = new Image(); im.Width = size; im.Height = size;
            try
            {
                using (System.Drawing.Bitmap b = Logo.Render(px, true))
                {
                    IntPtr h = b.GetHbitmap();
                    try { im.Source = Imaging.CreateBitmapSourceFromHBitmap(h, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
                    finally { DeleteObject(h); }
                }
            }
            catch { }
            RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
            return im;
        }
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);

        Border Dot(string brush, double size)
        {
            Border d = new Border(); d.Width = size; d.Height = size; d.CornerRadius = new CornerRadius(size / 2); d.Background = Br(brush); d.VerticalAlignment = VerticalAlignment.Center;
            return d;
        }

        Border Tag(string text, string fg, string bg)
        {
            Border b = new Border(); b.CornerRadius = new CornerRadius(6); b.Padding = new Thickness(7, 1, 7, 2); b.Background = Br(bg);
            b.Child = T(text, 11, fg); b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }

        Border Meter(string color)
        {
            Border track = new Border(); track.Height = 4; track.CornerRadius = new CornerRadius(2); track.Background = Br("S3"); track.Margin = new Thickness(0, 14, 0, 0);
            Border fill = new Border(); fill.Height = 4; fill.CornerRadius = new CornerRadius(2); fill.Background = Br(color); fill.HorizontalAlignment = HorizontalAlignment.Left; fill.Width = 0;
            track.Child = fill;
            return track;
        }

        void SetMeter(Border track, double frac)
        {
            Border fill = (Border)track.Child;
            double full = track.ActualWidth > 0 ? track.ActualWidth : 200;
            Animate(fill, FrameworkElement.WidthProperty, Math.Max(0, Math.Min(1, frac)) * full, 0.5);
        }

        static void Animate(UIElement e, DependencyProperty p, double to, double sec)
        {
            DoubleAnimation a = new DoubleAnimation(to, TimeSpan.FromSeconds(sec));
            a.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.BeginAnimation(p, a);
        }

        // ---------------------------------------------------------------- layout
        void Build()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Children.Add(TitleBar());

            Grid body = Cols("220,*", Sidebar(), host);
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            pages["home"] = PageHome();
            pages["checks"] = PageChecks();
            pages["history"] = PageHistory();
            pages["reshade"] = PageReShade();
            pages["settings"] = PageSettings();
            foreach (FrameworkElement p in pages.Values) { p.Visibility = Visibility.Collapsed; host.Children.Add(p); }
            pages["home"].Visibility = Visibility.Visible;

            overlay = new Grid(); overlay.Background = Hex("#A60A0A0A"); overlay.Visibility = Visibility.Collapsed; Grid.SetRow(overlay, 1);
            overlay.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { if (e.OriginalSource == overlay) CloseModal(); };
            root.Children.Add(overlay);

            toast = new Border(); toast.Background = Hex("#2E2E2E"); toast.BorderBrush = Br("Line2"); toast.BorderThickness = new Thickness(1);
            toast.CornerRadius = new CornerRadius(10); toast.Padding = new Thickness(14, 8, 14, 9); toast.HorizontalAlignment = HorizontalAlignment.Center;
            toast.VerticalAlignment = VerticalAlignment.Bottom; toast.Margin = new Thickness(220, 0, 0, 22); toast.Opacity = 0; toast.IsHitTestVisible = false;
            toast.Child = T("", 12, "T1");
            Grid.SetRow(toast, 1); root.Children.Add(toast);

            w.Content = root;
        }

        UIElement TitleBar()
        {
            Border bar = new Border(); bar.Background = Br("Title"); bar.BorderBrush = Br("Line"); bar.BorderThickness = new Thickness(0, 0, 0, 1);
            statusDot = Dot("T3", 6); tbStatus = T("", 11, "T2");
            StackPanel left = H(M(LogoImage(32, 16), 14, 0, 8, 0), M(TM("PCoreLock", 12, "T1"), 0, 0, 8, 0), Mono("v" + Program.Version, 11, "T3"),
                M(statusDot, 18, 0, 6, 0), tbStatus);
            left.VerticalAlignment = VerticalAlignment.Center;

            Button min = WinButton("M2,6 H10", "ย่อลงแถบงาน", "WinBtn", delegate { w.WindowState = WindowState.Minimized; });
            Button tray = WinButton("M3,4.5 L6,7.5 L9,4.5", "ซ่อนไปที่ถาดระบบ (แอปยังทำงานอยู่)", "WinBtn", delegate { HideToTray(); });
            Button close = WinButton("M3,3 L9,9 M9,3 L3,9", "ปิด", "WinClose", delegate { AskClose(); });
            StackPanel right = H(min, tray, close); right.HorizontalAlignment = HorizontalAlignment.Right;
            bar.Child = Cols("*,a", left, right);
            return bar;
        }

        Button WinButton(string data, string tip, string style, Action click)
        {
            Shapes.Path p = new Shapes.Path(); p.Data = Geometry.Parse(data); p.StrokeThickness = 1.3; p.Width = 12; p.Height = 12;
            p.StrokeStartLineCap = PenLineCap.Round; p.StrokeEndLineCap = PenLineCap.Round;
            p.SetBinding(Shapes.Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) });
            Button b = new Button(); b.Style = St(style); b.Content = p; b.ToolTip = tip;
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.Click += delegate { click(); };
            return b;
        }

        TextBlock sysName, sysSub;
        UIElement Sidebar()
        {
            Border side = new Border(); side.Background = Br("Side"); side.BorderBrush = Br("Line"); side.BorderThickness = new Thickness(0, 0, 1, 0);
            DockPanel d = new DockPanel(); d.Margin = new Thickness(14, 22, 14, 16); d.LastChildFill = false;

            StackPanel brand = H(M(LogoImage(72, 36), 8, 0, 12, 0), V(TM("PCoreLock", 15, "T1"), T("FiveM · Intel hybrid", 11, "T3")));
            brand.Margin = new Thickness(0, 0, 0, 24);
            DockPanel.SetDock(brand, Dock.Top); d.Children.Add(brand);

            StackPanel nav = V(
                NavItem("home", "ภาพรวม", IcoHome, null),
                NavItem("checks", "เช็กก่อนเล่น", IcoCheck, null),
                NavItem("history", "ประวัติการเล่น", IcoHist, null),
                M(T("เครื่องมือ", 11, "T3"), 10, 16, 0, 6),
                NavItem("reshade", "ReShade", IcoRs, null),
                NavItem("clearram", "เคลียร์แรม", IcoRam, "ram"),
                NavItem("settings", "ตั้งค่า", IcoSet, null));
            DockPanel.SetDock(nav, Dock.Top); d.Children.Add(nav);

            sysName = TM(new CpuTopologyName().Get(app), 13, "T1"); sysSub = T("", 12, "T2");
            Button credit = new Button(); credit.Style = St("Flat"); credit.Padding = new Thickness(0, 6, 0, 0); credit.HorizontalContentAlignment = HorizontalAlignment.Left;
            credit.Content = H(GitHubMark(13), M(T("Built by @PPekKunGzDev", 12, "T3"), 8, 0, 0, 0));
            credit.ToolTip = "github.com/" + Updater.Repo;
            credit.Click += delegate { TrayApp.OpenUrl("https://github.com/" + Updater.Repo); };
            Border line = new Border(); line.Height = 1; line.Background = Br("Line"); line.Margin = new Thickness(0, 10, 0, 4);
            Border sys = new Border(); sys.Background = Br("S1"); sys.CornerRadius = new CornerRadius(12); sys.Padding = new Thickness(14, 12, 14, 8);
            sys.Child = V(sysName, sysSub, Mono("v" + Program.Version, 12, "T2"), line, credit);
            DockPanel.SetDock(sys, Dock.Bottom); d.Children.Add(sys);

            side.Child = d;
            return side;
        }

        class CpuTopologyName { public string Get(TrayApp a) { string n = a.Cpu.Name; n = n.Replace("(R)", "").Replace("(TM)", "").Replace("Intel Core ", "").Replace("13th Gen ", "").Replace("14th Gen ", "").Replace("12th Gen ", "").Trim(); return n.Length > 24 ? n.Substring(0, 24) : n; } }

        FrameworkElement GitHubMark(double size)
        {
            Shapes.Path p = new Shapes.Path();
            p.Data = Geometry.Parse("M8,0 A8,8 0 0 0 5.47,15.59 C5.87,15.66 6.02,15.42 6.02,15.21 V13.88 C3.79,14.36 3.32,12.81 3.32,12.81 C2.96,11.89 2.43,11.64 2.43,11.64 C1.7,11.14 2.48,11.15 2.48,11.15 C3.28,11.21 3.71,11.98 3.71,11.98 C4.43,13.2 5.59,12.85 6.05,12.65 C6.12,12.13 6.33,11.78 6.55,11.58 C4.77,11.38 2.9,10.69 2.9,7.63 C2.9,6.76 3.21,6.04 3.73,5.48 C3.65,5.28 3.37,4.46 3.81,3.36 C3.81,3.36 4.48,3.15 6.01,4.18 A7.6,7.6 0 0 1 10.01,4.18 C11.54,3.15 12.21,3.36 12.21,3.36 C12.65,4.46 12.37,5.28 12.29,5.48 C12.81,6.04 13.12,6.76 13.12,7.63 C13.12,10.7 11.25,11.38 9.47,11.58 C9.76,11.83 10.01,12.31 10.01,13.06 V15.26 C10.01,15.47 10.16,15.72 10.56,15.64 A8,8 0 0 0 8,0 Z");
            p.Fill = Br("T3"); p.Stretch = Stretch.Uniform; p.Width = size; p.Height = size;
            return p;
        }

        RadioButton NavItem(string key, string text, string icon, string extra)
        {
            RadioButton r = new RadioButton(); r.Style = St("Nav");
            UIElement right = null;
            if (key == "checks") { badge = Mono("", 11, "Warn"); Border bb = new Border(); bb.Background = Br("WarnSoft"); bb.CornerRadius = new CornerRadius(6); bb.Padding = new Thickness(6, 0, 6, 1); bb.Child = badge; bb.Visibility = Visibility.Collapsed; bb.Tag = "badge"; right = bb; }
            if (extra == "ram") { FrameworkElement sh = Icon(IcoShield, 15, Br("Warn"), false); sh.ToolTip = "ต้องขออนุญาต (UAC) ทุกครั้ง"; right = sh; }
            Grid g = Cols("a,*,a", Icon(icon, 18, null, true), M(T(text, 13, "T1"), 12, 0, 0, 0), right);
            ((TextBlock)g.Children[1]).SetBinding(TextBlock.ForegroundProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(RadioButton), 1) });
            r.Content = g;
            if (key == "clearram")
            {
                r.GroupName = "tool";
                r.Checked += delegate { r.IsChecked = false; AskClearRam(); };
            }
            else
            {
                r.Checked += delegate { Go(key); };
                navs[key] = r;
            }
            if (key == "home") r.IsChecked = true;
            return r;
        }

        void Go(string key)
        {
            if (!pages.ContainsKey(key)) return;
            ClosePopups();
            if (navs.ContainsKey(key) && navs[key].IsChecked != true) navs[key].IsChecked = true;
            if (page == key && pages[key].Visibility == Visibility.Visible) return;
            foreach (KeyValuePair<string, FrameworkElement> kv in pages) kv.Value.Visibility = kv.Key == key ? Visibility.Visible : Visibility.Collapsed;
            page = key;
            FrameworkElement p = pages[key];
            ScrollViewer sv = p as ScrollViewer; if (sv != null) sv.ScrollToTop();
            p.Opacity = 0; Animate(p, UIElement.OpacityProperty, 1, 0.22);
            TranslateTransform tt = new TranslateTransform(0, 6); p.RenderTransform = tt;
            DoubleAnimation a = new DoubleAnimation(0, TimeSpan.FromSeconds(0.25)); a.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.YProperty, a);
            if (key == "checks") { nextChecks = DateTime.MinValue; RefreshChecks(true); }
            if (key == "reshade") RefreshReShadePage();
            if (key == "settings") BuildSettings();
        }

        ScrollViewer PageScroll(UIElement content)
        {
            ScrollViewer sv = new ScrollViewer(); sv.Style = St("Scroll");
            FrameworkElement fe = (FrameworkElement)content; fe.Margin = new Thickness(28, 24, 22, 28);
            sv.Content = content;
            return sv;
        }

        UIElement PageHeader(string title, UIElement sub, UIElement right)
        {
            // title and subtitle in one TextBlock so they share a baseline (the subtitle text stays live through a binding)
            TextBlock l = new TextBlock(); l.VerticalAlignment = VerticalAlignment.Center; l.TextTrimming = TextTrimming.CharacterEllipsis;
            l.Inlines.Add(new System.Windows.Documents.Run(title) { FontSize = 22, FontWeight = FontWeights.Medium, Foreground = Br("T1") });
            TextBlock st = sub as TextBlock;
            if (st != null)
            {
                System.Windows.Documents.Run r = new System.Windows.Documents.Run() { FontSize = 13, Foreground = Br("T3") };
                r.SetBinding(System.Windows.Documents.Run.TextProperty, new Binding("Text") { Source = st });
                l.Inlines.Add(new System.Windows.Documents.Run("    ") { FontSize = 13 });
                l.Inlines.Add(r);
            }
            return Cols("*,a", l, right);
        }

        // ---------------------------------------------------------------- overview page
        FrameworkElement PageHome()
        {
            StackPanel p = new StackPanel();

            tbSub = T("", 13, "T3"); tbSub.VerticalAlignment = VerticalAlignment.Bottom; tbSub.Margin = new Thickness(0, 0, 0, 3);
            tbInterval = TM("3 วินาที", 13, "T1");
            btnInterval = new Button(); btnInterval.Style = St("BtnSm"); btnInterval.Height = 34;
            btnInterval.Content = H(T("อัปเดตทุก", 13, "T3"), M(tbInterval, 8, 0, 8, 0), Icon(IcoChev, 13, Br("T3"), false));
            btnInterval.Click += delegate { OpenInterval(); };
            liveDot = Dot("T3", 6); tbLive = Mono("", 12, "T2");
            Border live = new Border(); live.Background = Br("S1"); live.BorderBrush = Br("Line"); live.BorderThickness = new Thickness(1); live.CornerRadius = new CornerRadius(10);
            live.Padding = new Thickness(12, 0, 12, 0); live.Height = 34; live.Margin = new Thickness(10, 0, 0, 0);
            live.Child = H(M(liveDot, 0, 0, 8, 0), tbLive);
            live.ToolTip = "เวลาตั้งแต่โปรเซสเกม FiveM (FiveM_..._GTAProcess) เริ่มทำงาน ไม่นับตอนอยู่หน้าเมนูของ FiveM"; ((StackPanel)live.Child).VerticalAlignment = VerticalAlignment.Center;

            // lock card
            lockIcon = new Border(); lockIcon.Width = 24; lockIcon.Height = 24; lockIcon.CornerRadius = new CornerRadius(7); lockIcon.Background = Br("S2");
            tbLockTitle = TM("ล็อกคอร์", 13, "T1");
            lockPill = new Border(); lockPill.CornerRadius = new CornerRadius(7); lockPill.Padding = new Thickness(8, 2, 9, 3); lockPill.VerticalAlignment = VerticalAlignment.Center;
            lockPillDot = Dot("Good", 6); lockPillText = T("", 12, "T1");
            lockPill.Child = H(M(lockPillDot, 0, 0, 6, 0), lockPillText);
            tbLockDesc = T("", 12.5, "T3"); tbLockDesc.VerticalAlignment = VerticalAlignment.Center;
            FrameworkElement info = InfoBubble();
            swLock = new ToggleButton(); swLock.Style = St("Switch"); swLock.VerticalAlignment = VerticalAlignment.Center; swLock.LayoutTransform = new ScaleTransform(0.85, 0.85);
            swLock.ToolTip = "เปิด: ล็อก P-core ให้ FiveM ทุกครั้งที่เกมเปิด · ปิด: Windows จัดคอร์เอง";
            swLock.Click += delegate { OnLockSwitch(swLock.IsChecked == true); };
            swLabel = T("", 12.5, "T2"); swLabel.VerticalAlignment = VerticalAlignment.Center; swLabel.Margin = new Thickness(0, 0, 10, 0);
            // compact lock control in the header, right after the play-time pill; the long explanation lives in the ? tooltip
            lockCard = new Border(); lockCard.CornerRadius = new CornerRadius(10); lockCard.BorderThickness = new Thickness(1); lockCard.Padding = new Thickness(6, 0, 8, 0);
            lockCard.Height = 34; lockCard.Margin = new Thickness(10, 0, 0, 0);
            Grid lc = Cols("a,a,a,a,a,a", M(lockIcon, 0, 0, 8, 0), tbLockTitle, M(lockPill, 8, 0, 0, 0), M(info, 6, 0, 10, 0), swLabel, swLock);
            swLabel.Margin = new Thickness(0, 0, 6, 0);
            foreach (UIElement c in lc.Children) ((FrameworkElement)c).VerticalAlignment = VerticalAlignment.Center;
            lockCard.Child = lc;
            lockCard.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Text") { Source = tbLockDesc });
            p.Children.Add(PageHeader("ภาพรวม", tbSub, H(btnInterval, live, lockCard)));

            // update banner
            tbUpdBanner = TM("", 13, "T1");
            updBanner = new Border(); updBanner.CornerRadius = new CornerRadius(14); updBanner.Background = Br("AccSoft"); updBanner.BorderBrush = Hex("#404C9AFF"); updBanner.BorderThickness = new Thickness(1);
            updBanner.Padding = new Thickness(16, 10, 12, 10); updBanner.Margin = new Thickness(0, 12, 0, 0); updBanner.Visibility = Visibility.Collapsed;
            updBanner.Child = Cols("a,*,a,a", tbUpdBanner, M(T("ดาวน์โหลดตัวใหม่แล้วเปิดใช้แทนตัวเดิม การตั้งค่าเดิมยังอยู่", 13, "T2"), 12, 0, 12, 0),
                Btn("ไปหน้าดาวน์โหลด", "BtnPriSm", delegate { app.OpenReleasePage(); }), M(Btn("ไว้ทีหลัง", "BtnSm", delegate { updBanner.Visibility = Visibility.Collapsed; }), 8, 0, 0, 0));
            ((FrameworkElement)((Grid)updBanner.Child).Children[0]).VerticalAlignment = VerticalAlignment.Center;
            ((FrameworkElement)((Grid)updBanner.Child).Children[1]).VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(updBanner);

            // hero: core load + launch
            Grid hero = Cols("*,16,360", HeroCard(), null, LaunchCard());
            hero.Margin = new Thickness(0, 20, 0, 0);
            p.Children.Add(hero);

            // stats
            Grid statsRow = Cols("*,16,*,16,*,16,*",
                StatCard("ไฟ CPU", out tbW, out tbWNote, out mW, "Acc"), null,
                StatCard("GPU", out tbGpu, out tbGpuNote, out mGpu, "T2"), null,
                StatCard("RAM ว่าง", out tbRam, out tbRamNote, out mRam, "T2"), null,
                StatCard("VRAM", out tbVram, out tbVramNote, out mVram, "Warn"));
            statsRow.Margin = new Thickness(0, 16, 0, 0);
            p.Children.Add(statsRow);

            // charts
            chart = new Canvas(); chart.Height = 150; chart.ClipToBounds = true; chart.Margin = new Thickness(0, 14, 0, 0);
            chart.SizeChanged += delegate { DrawChart(); };
            StackPanel legend = H(LegendItem("Acc", "CPU"), M(LegendItem("T2", "GPU"), 14, 0, 0, 0)); legend.HorizontalAlignment = HorizontalAlignment.Right;
            UIElement left = Card(V(Cols("*,a", T("CPU · GPU · 2 นาทีล่าสุด", 13, "T2"), legend), chart,
                Cols("*,*,*", Mono("-2:00", 11, "T3"), Center(Mono("-1:00", 11, "T3")), Right(Mono("ตอนนี้", 11, "T3")))), 18);
            coreBars = new UniformGrid(); coreBars.Rows = 1; coreBars.Height = 150; coreBars.Margin = new Thickness(0, 14, 0, 0);
            int n = Math.Max(1, Math.Min(64, app.Cpu.TotalCount));
            for (int i = 0; i < n; i++)
            {
                bool isP = (app.Cpu.PMask & (1L << i)) != 0;
                Border b = new Border(); b.CornerRadius = new CornerRadius(3); b.Margin = new Thickness(1.5, 0, 1.5, 0); b.VerticalAlignment = VerticalAlignment.Bottom;
                b.Height = 4; b.Background = isP ? Br("Acc") : Hex("#5B6068"); b.ToolTip = (isP ? "P-core" : "E-core") + " · เธรด " + i;
                coreBars.Children.Add(b);
            }
            StackPanel cl = H(LegendItem("Acc", "P"), M(LegendItem("T3", "E"), 12, 0, 0, 0)); cl.HorizontalAlignment = HorizontalAlignment.Right;
            UIElement right = Card(V(Cols("*,a", T("โหลดรายเธรด", 13, "T2"), cl), coreBars,
                Cols("*,a", Mono("P0", 11, "T3"), Mono(app.Cpu.Hybrid ? "E" + (app.Cpu.TotalCount - app.Cpu.PCount - 1) : "T" + (n - 1), 11, "T3"))), 18);
            Grid charts = Cols("*,16,360", left, null, right); charts.Margin = new Thickness(0, 16, 0, 0);
            p.Children.Add(charts);

            // recent play (empty until session history ships) + short check list
            StackPanel empty = V(T("การเล่นล่าสุด", 13, "T2"),
                M(Wrap("ยังไม่มีประวัติ · การบันทึกรอบเล่น (เวลา นานแค่ไหน FPS) จะมาพร้อมการวัด FPS ในเวอร์ชันถัดไป ข้อมูลจะเก็บไว้ในเครื่องนี้เท่านั้น", 13, "T3"), 0, 12, 0, 4));
            Border histCard = (Border)Card(empty, 18); histCard.Margin = new Thickness(0, 16, 0, 0);
            p.Children.Add(histCard);

            homeChecks = new StackPanel();
            Border hc = (Border)Card(V(Cols("*,a", T("เช็กก่อนเล่น", 13, "T2"), LinkBtn("ดูทั้งหมด", delegate { Go("checks"); })), homeChecks), 18);
            hc.Margin = new Thickness(0, 16, 0, 0);
            p.Children.Add(hc);
            return PageScroll(p);
        }

        static FrameworkElement Center(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }
        static FrameworkElement Right(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Right; return e; }

        Button LinkBtn(string text, Action a)
        {
            Button b = new Button(); b.Style = St("Flat"); b.Padding = new Thickness(8, 3, 8, 3); b.Content = T(text, 12, "Acc");
            b.Click += delegate { a(); };
            return b;
        }

        FrameworkElement LegendItem(string color, string text)
        {
            Border sw = new Border(); sw.Width = 10; sw.Height = 3; sw.CornerRadius = new CornerRadius(2); sw.Background = Br(color); sw.VerticalAlignment = VerticalAlignment.Center;
            return H(M(sw, 0, 0, 6, 0), T(text, 12, "T3"));
        }

        FrameworkElement InfoBubble()
        {
            Border q = new Border(); q.Width = 18; q.Height = 18; q.CornerRadius = new CornerRadius(9); q.Background = Br("S3"); q.Cursor = Cursors.Help;
            TextBlock qt = T("?", 11, "T2"); qt.HorizontalAlignment = HorizontalAlignment.Center; qt.VerticalAlignment = VerticalAlignment.Center; q.Child = qt;
            q.VerticalAlignment = VerticalAlignment.Center;
            StackPanel tip = V(TM("ล็อกคอร์คืออะไร", 13, "T1"),
                M(Wrap("CPU Intel รุ่น 12 ขึ้นไปมีคอร์ 2 แบบ P-core คือคอร์แรง ส่วน E-core คือคอร์ประหยัดไฟที่ช้ากว่า บางครั้ง Windows ย้ายเกมไปอยู่บน E-core ทำให้ FPS ตกหรือกระตุก", 12.5, "T2"), 0, 6, 0, 0),
                M(Wrap("PCoreLock ตั้งให้ FiveM ใช้ P-core อย่างเดียว (ตั้ง CPU affinity แบบเดียวกับใน Task Manager) โปรแกรมอื่นยังอยู่ที่เดิม", 12.5, "T2"), 0, 8, 0, 0),
                M(Wrap("ปิดเมื่อไหร่ ทุกอย่างกลับเป็นแบบที่ Windows จัดเอง ไม่มีอะไรเสียหาย", 12.5, "T2"), 0, 8, 0, 0));
            tip.Width = 340;
            ToolTip tt = new ToolTip(); tt.Content = tip; tt.Placement = PlacementMode.Bottom; tt.HorizontalOffset = -8; tt.VerticalOffset = 8;
            q.ToolTip = tt; ToolTipService.SetInitialShowDelay(q, 150); ToolTipService.SetShowDuration(q, 60000);
            return q;
        }

        UIElement HeroCard()
        {
            tbIntervalHdr = T("", 13, "T3");
            tbBig = Mono("—", 64, "T1"); tbBig.FontWeight = FontWeights.Medium;
            TextBlock unit = T("% P-core", 20, "T3"); unit.VerticalAlignment = VerticalAlignment.Bottom; unit.Margin = new Thickness(8, 0, 0, 10);
            tbCpuAll = Mono("—", 15, "T1"); tbEcore = Mono("—", 15, "T1"); tbUptime = Mono("—", 15, "T1"); tbMask = Mono("—", 15, "T1");
            Grid meta = Cols("a,28,a,28,a,28,a", MetaItem("CPU ทั้งเครื่อง", tbCpuAll), null, MetaItem("E-core", tbEcore), null, MetaItem("เธรดที่เกมใช้", tbUptime), null, MetaItem("affinity เกม", tbMask));
            meta.Margin = new Thickness(0, 14, 0, 0);

            splitP = SplitPart("Acc", out splitPt, "#111111"); splitE = SplitPart("T2", out splitEt, "#111111"); splitIdle = SplitPart("S2", out splitIt, "#A8A8A8");
            splitE.Background = Hex("#C8CCD3");
            splitIdle.Width = double.NaN; splitIdle.Margin = new Thickness(0);
            splitIdle.Background = new VisualBrush(StripeTile()) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 6, 38), ViewportUnits = BrushMappingMode.Absolute };
            DockPanel split = new DockPanel(); split.LastChildFill = true; split.Height = 38; split.Margin = new Thickness(0, 20, 0, 0);
            DockPanel.SetDock(splitP, Dock.Left); DockPanel.SetDock(splitE, Dock.Left);
            split.Children.Add(splitP); split.Children.Add(splitE); split.Children.Add(splitIdle);
            split.SizeChanged += delegate { lastSplitW = split.ActualWidth; };

            tbBigNote = Wrap("ตัวเลข FPS จะมาในเวอร์ชันถัดไป ต้องขออนุญาต Windows ก่อน 1 ครั้ง ตอนนี้แสดงโหลดของ CPU ที่วัดได้โดยไม่ต้องใช้สิทธิ์แอดมิน", 12, "T3");
            tbBigNote.Margin = new Thickness(0, 14, 0, 0);
            TextBlock splitHdr = T("สัดส่วนของ CPU ทั้งเครื่อง", 12, "T3"); splitHdr.Margin = new Thickness(0, 18, 0, 0);
            split.Margin = new Thickness(0, 8, 0, 0);
            return Card(V(Cols("*,a", T("โหลด P-core ตอนนี้ (เฉลี่ยทุกเธรด P)", 13, "T2"), tbIntervalHdr), H(tbBig, unit), meta, splitHdr, split, tbBigNote), 20);
        }
        double lastSplitW;

        static Visual StripeTile()
        {
            Grid g = new Grid(); g.Width = 6; g.Height = 38; g.Background = Hex("#232323");
            Border b = new Border(); b.Width = 2; b.HorizontalAlignment = HorizontalAlignment.Left; b.Background = Hex("#353535"); g.Children.Add(b);
            return g;
        }

        Border SplitPart(string bg, out TextBlock label, string fg)
        {
            Border b = new Border(); b.CornerRadius = new CornerRadius(10); b.Background = Br(bg); b.Margin = new Thickness(0, 0, 4, 0); b.Width = 60; b.ClipToBounds = true;
            label = T("", 12.5, "T1"); label.Foreground = Hex(fg); label.FontWeight = FontWeights.Medium; label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(12, 0, 8, 0);
            b.Child = label;
            return b;
        }

        UIElement MetaItem(string label, TextBlock value) { return V(T(label, 12, "T3"), M(value, 0, 2, 0, 0)); }

        UIElement LaunchCard()
        {
            StackPanel p = new StackPanel();
            p.Children.Add(T("เปิดเกม", 13, "T2"));
            p.Children.Add(M(T("โหมดเซิร์ฟ", 12, "T3"), 0, 14, 0, 0));
            Border seg = new Border(); seg.Background = Br("S2"); seg.CornerRadius = new CornerRadius(10); seg.Padding = new Thickness(3); seg.Margin = new Thickness(0, 8, 0, 0);
            UniformGrid ug = new UniformGrid(); ug.Rows = 1;
            string[] names = new string[] { "ปกติ", "Pure 1", "Pure 2" };
            for (int i = 0; i < 3; i++)
            {
                int lvl = i;
                RadioButton r = new RadioButton(); r.Style = St("Seg"); r.GroupName = "pure"; r.Height = 32; r.Content = names[i]; r.FontSize = 13;
                r.Checked += delegate { if (app.Cfg.LaunchPure != lvl) app.SetLaunchPure(lvl); RefreshLaunch(); };
                r.ToolTip = i == 0 ? "เปิด FiveM ปกติ" : "เปิดด้วย -pure_" + i + " สำหรับเซิร์ฟที่บังคับ (ดูจาก shortcut ของเซิร์ฟ)";
                pureSeg[i] = r; ug.Children.Add(r);
            }
            seg.Child = ug; p.Children.Add(seg);

            p.Children.Add(M(T("เซิร์ฟ (IP:port หรือ cfx.re/join/xxxx) · เว้นว่าง = เปิดแค่ FiveM", 12, "T3"), 0, 14, 0, 0));
            tbServer = new TextBox(); tbServer.Style = St("Input"); tbServer.Tag = "เช่น 0.0.0.0:30120"; tbServer.FontFamily = (FontFamily)R["Mono"];
            tbServer.Text = app.Cfg.Server;
            tbServer.TextChanged += delegate { RefreshLaunch(); };
            tbServer.LostKeyboardFocus += delegate { app.SetServer(tbServer.Text); };
            btnServers = new Button(); btnServers.Style = St("BtnSm"); btnServers.Width = 38; btnServers.Height = 38; btnServers.Padding = new Thickness(0);
            btnServers.Content = Icon(IcoChev, 14, Br("T2"), false); btnServers.ToolTip = "เซิร์ฟที่บันทึกไว้";
            btnServers.Click += delegate { OpenServers(); };
            srvLogo = new Border(); srvLogo.Width = 38; srvLogo.Height = 38; srvLogo.Margin = new Thickness(0, 0, 6, 0); srvLogo.Visibility = Visibility.Collapsed;
            p.Children.Add(M(Cols("a,*,6,a", srvLogo, tbServer, null, btnServers), 0, 8, 0, 0));

            p.Children.Add(M(T("ReShade ตอนเปิดเกม", 12, "T3"), 0, 14, 0, 0));
            rsDot = new Border(); rsDot.Width = 8; rsDot.Height = 8; rsDot.CornerRadius = new CornerRadius(2); rsDot.Background = Br("Good"); rsDot.VerticalAlignment = VerticalAlignment.Center;
            rsName = TM("", 13, "T1"); rsMeta = T("", 12, "T3");
            btnReShade = new Button(); btnReShade.Style = St("BtnSm"); btnReShade.Height = 38; btnReShade.HorizontalContentAlignment = HorizontalAlignment.Stretch; btnReShade.Margin = new Thickness(0, 8, 0, 0);
            Grid rsg = Cols("a,*,a,a", M(rsDot, 0, 0, 10, 0), rsName, M(rsMeta, 8, 0, 8, 0), Icon(IcoChev, 13, Br("T3"), false));
            btnReShade.Content = rsg; btnReShade.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btnReShade.Click += delegate { if (!ReShadeSetup.DllPresent()) app.InstallReShade(); else OpenReShadeMenu(); };
            p.Children.Add(btnReShade);

            btnLaunch = Btn("เปิด FiveM", "BtnPri", delegate { app.SetServer(tbServer.Text); app.LaunchFiveM(); Toast("กำลังเปิด FiveM…"); });
            btnLaunch.Height = 44; btnLaunch.Margin = new Thickness(0, 20, 0, 0);
            p.Children.Add(btnLaunch);
            return Card(p, 20);
        }

        UIElement StatCard(string label, out TextBlock value, out TextBlock note, out Border meter, string color)
        {
            value = Mono("—", 26, "T1"); value.FontWeight = FontWeights.Medium; value.Margin = new Thickness(0, 6, 0, 0);
            note = T("", 12, "T3"); note.Margin = new Thickness(0, 2, 0, 0);
            meter = Meter(color);
            return Card(V(T(label, 13, "T2"), value, note, meter), 18);
        }

        // ---------------------------------------------------------------- other pages
        FrameworkElement PageChecks()
        {
            checksList = new StackPanel();
            StackPanel p = V(PageHeader("เช็กก่อนเล่น", T("เช็กเฉพาะเรื่องที่วัดแล้วว่ามีผล ไม่แก้ค่าเกมให้เอง", 13, "T3"), Btn("เช็กใหม่", "BtnSm", delegate { nextChecks = DateTime.MinValue; RefreshChecks(true); Toast("เช็กใหม่แล้ว"); })),
                M(Card(checksList, 8), 0, 20, 0, 0));
            return PageScroll(p);
        }

        FrameworkElement PageHistory()
        {
            StackPanel what = V(TM("จะเก็บอะไรบ้าง (เมื่อเปิดใช้)", 14, "T1"),
                M(Wrap("• เวลาเริ่มและเวลาจบของแต่ละรอบ นานแค่ไหน เซิร์ฟและโหมด Pure ที่ใช้ พรีเซ็ต ReShade\n• ล็อกคอร์อยู่กี่ % ของรอบ ไฟ CPU และโหลด GPU เฉลี่ย\n• FPS เฉลี่ย, 1% low และจำนวนครั้งที่กระตุก (ต้องอนุญาตการวัด FPS ก่อน)\n• ทุกอย่างเก็บในเครื่องนี้ที่ " + Settings.Dir + " เท่านั้น ไม่ส่งไปไหน", 13, "T2"), 0, 10, 0, 0));
            StackPanel p = V(PageHeader("ประวัติการเล่น", T("ยังไม่มีในเวอร์ชันนี้", 13, "T3"), null),
                M(Card(V(TM("ยังไม่มีประวัติ", 15, "T1"), M(Wrap("การบันทึกรอบเล่นกำลังทำอยู่ จะมาพร้อมการวัด FPS ในเวอร์ชันถัดไป", 13, "T3"), 0, 6, 0, 0)), 22), 0, 20, 0, 0),
                M(Card(what, 22), 0, 16, 0, 0));
            return PageScroll(p);
        }

        FrameworkElement PageReShade()
        {
            rsPageList = new StackPanel();
            StackPanel p = V(PageHeader("ReShade", T("เลือกพรีเซ็ตที่จะใช้ตอนเปิดเกม", 13, "T3"), null), M(rsPageList, 0, 20, 0, 0));
            return PageScroll(p);
        }

        void RefreshReShadePage()
        {
            rsPageList.Children.Clear();
            bool dll = ReShadeSetup.DllPresent();
            string ack = FiveMAck.Current();
            StackPanel st = V(TM("สถานะ", 14, "T1"),
                M(KV("ไฟล์ ReShade", dll ? "พบ · " + Path.Combine(Preflight.PluginsDir, "dxgi.dll") : "ยังไม่ได้ติดตั้ง", dll ? "Good" : "T3"), 0, 10, 0, 0),
                KV("บรรทัดยืนยันใน CitizenFX.ini", ack.Length > 0 ? "มีแล้ว" : "ยังไม่มี (FiveM จะไม่โหลด ReShade)", ack.Length > 0 ? "Good" : "Warn"),
                KV("โฟลเดอร์ plugins", Preflight.PluginsDir, "T2"));
            WrapPanel acts = new WrapPanel(); acts.Margin = new Thickness(0, 12, 0, 0);
            if (!dll) acts.Children.Add(M(Btn("ติดตั้ง ReShade…", "BtnPriSm", delegate { app.InstallReShade(); }), 0, 0, 8, 0));
            if (dll && ack.Length == 0) acts.Children.Add(M(Btn("ใส่บรรทัดยืนยัน…", "BtnPriSm", delegate { app.ShowAckDialog(); RefreshReShadePage(); }), 0, 0, 8, 0));
            acts.Children.Add(Btn("เปิดโฟลเดอร์", "BtnSm", delegate { OpenFolder(Preflight.PluginsDir); }));
            st.Children.Add(acts);
            rsPageList.Children.Add(Card(st, 20));
            if (!dll) return;
            StackPanel list = V(Cols("*,a", TM("พรีเซ็ต", 14, "T1"), T("ความหนักประเมินจากรายชื่อเอฟเฟกต์ในไฟล์ · ผลวัดจริงจะมาพร้อมการวัด FPS", 12, "T3")));
            BuildPresetGroups(list, false);
            rsPageList.Children.Add(M(Card(list, 16), 0, 16, 0, 0));
        }

        FrameworkElement KV(string k, string v, string color)
        {
            TextBlock vt = T(v, 12.5, color); vt.TextWrapping = TextWrapping.Wrap;
            Grid g = Cols("220,*", T(k, 12.5, "T3"), vt); g.Margin = new Thickness(0, 6, 0, 0);
            return g;
        }

        // ---------------------------------------------------------------- settings page (rebuilt each time it opens, so it shows the current state)
        FrameworkElement PageSettings()
        {
            settingsBody = new StackPanel();
            return PageScroll(V(PageHeader("ตั้งค่า", T("เปลี่ยนแล้วมีผลทันที", 13, "T3"), null), settingsBody));
        }

        TextBlock Group(string t) { TextBlock g = T(t, 12, "T3"); g.Margin = new Thickness(0, 26, 0, 10); return g; }

        Border Row(string title, UIElement titleExtra, string desc, UIElement right)
        {
            StackPanel t = H(TM(title, 13.5, "T1")); if (titleExtra != null) t.Children.Add(M((FrameworkElement)titleExtra, 8, 0, 0, 0));
            StackPanel l = V(t); if (desc != null) l.Children.Add(M(Wrap(desc, 12, "T3"), 0, 4, 0, 0));
            l.VerticalAlignment = VerticalAlignment.Center;
            Border b = Card(Cols("*,a", l, right == null ? null : M((FrameworkElement)right, 16, 0, 0, 0)), 14);
            b.Margin = new Thickness(0, 0, 0, 8);
            if (right != null) ((FrameworkElement)right).VerticalAlignment = VerticalAlignment.Center;
            return b;
        }

        ToggleButton Switch(bool on, Action<bool> changed)
        {
            ToggleButton s = new ToggleButton(); s.Style = St("Switch"); s.IsChecked = on;
            s.Click += delegate { changed(s.IsChecked == true); };
            return s;
        }

        void BuildSettings()
        {
            settingsBody.Children.Clear();
            Settings c = app.Cfg;

            // your data first: people should read this before anything else
            settingsBody.Children.Add(Group("ข้อมูลของคุณ"));
            StackPanel pv = V(
                Cols("a,*", M(Icon("M3,5 H21 V17 H3 Z M8,21 H16 M12,17 V21", 22, Br("Good"), false), 0, 2, 14, 0),
                    V(TM("ทุกอย่างเก็บไว้ในเครื่องนี้เท่านั้น", 15, "T1"),
                      M(Wrap("PCoreLock ไม่ส่ง log การตั้งค่า หรือข้อมูลใดๆ ไปหาคนทำโปรแกรม เซิร์ฟเวอร์ หรือบริษัทไหน ไม่มีระบบเก็บสถิติการใช้งาน (telemetry) ไม่มีโฆษณา ไม่ต้องมีบัญชี", 13, "T2"), 0, 4, 0, 0))),
                M(Cols("*,12,*",
                    Box(V(TM("เก็บอะไรไว้ในเครื่อง", 12.5, "T1"), M(Wrap("• log ของแอป: ล็อกหรือปลดล็อกเมื่อไหร่ และ error ที่เจอ\n• การตั้งค่า และรายการเซิร์ฟที่บันทึกไว้\n• สำเนา ReShade.ini ก่อนเปลี่ยนพรีเซ็ต (10 ไฟล์ล่าสุด)\n• ฟอนต์ของแอป (IBM Plex Sans Thai, JetBrains Mono) และโลโก้เซิร์ฟที่บันทึกไว้", 12, "T2"), 0, 6, 0, 0))), null,
                    Box(V(TM("แอปต่อเน็ตเฉพาะตอนนี้", 12.5, "T1"), M(Wrap("• เช็กเวอร์ชันใหม่จาก GitHub (api.github.com) ทุก 12 ชั่วโมง ส่งไปแค่คำถามว่าเวอร์ชันล่าสุดคืออะไร ปิดได้ที่ \"แจ้งเมื่อมีเวอร์ชันใหม่\"\n• โลโก้ของเซิร์ฟที่บันทึกไว้: โหลดจากรายชื่อเซิร์ฟของ FiveM (cfx-services.net) ครั้งเดียวแล้วเก็บไว้ในเครื่อง\n• ตอนคุณกดติดตั้ง ReShade: โหลดจาก reshade.me และ github.com", 12, "T2"), 0, 6, 0, 0)))), 0, 16, 0, 0),
                M(Cols("*,a", Path1(Settings.Dir), H(Btn("เปิดโฟลเดอร์", "BtnSm", delegate { OpenFolder(Settings.Dir); }), M(DangerLink("ลบ log…", delegate { AskDeleteLogs(); }), 8, 0, 0, 0))), 0, 14, 0, 0),
                M(Wrap("ถ้าจะส่ง log ให้คนอื่นช่วยดู ต้องเปิดโฟลเดอร์แล้วส่งไฟล์เอง แอปไม่ส่งให้อัตโนมัติ", 12, "T3"), 0, 10, 0, 0));
            settingsBody.Children.Add(Card(pv, 18));

            settingsBody.Children.Add(Group("สิทธิ์ที่แอปใช้"));
            settingsBody.Children.Add(Row("เคลียร์แรม", Tag("ถามทุกครั้ง", "Warn", "WarnSoft"), "ใช้ UAC ทุกครั้งที่กด · ตัวช่วยใช้สิทธิ์แอดมินแค่ช่วงที่เคลียร์ ไม่กี่วินาทีแล้วปิดตัวเอง", Btn("รายละเอียด", "BtnSm", delegate { AskClearRam(); })));
            settingsBody.Children.Add(Row("วัด FPS และเวลาต่อเฟรม", Tag("ยังไม่มีในเวอร์ชันนี้", "T2", "S2"), "เมื่อมา จะขออนุญาต 1 ครั้งพร้อมอธิบายว่าเปลี่ยนอะไร และถอนได้", null));
            settingsBody.Children.Add(Row("ส่วนที่เหลือทั้งหมด", Tag("ไม่ใช้สิทธิ์แอดมิน", "Good", "GoodSoft"), "ล็อกคอร์, ReShade, เปิดพร้อม Windows, เช็กเวอร์ชัน · ทำงานด้วยสิทธิ์ผู้ใช้ปกติ", null));

            settingsBody.Children.Add(Group("การทำงาน"));
            settingsBody.Children.Add(Row("ล็อกอัตโนมัติ", null, "ล็อก P-core ให้ FiveM ทุกครั้งที่เกมเปิด", Switch(c.AutoLock, delegate(bool on) { app.SetAuto(on); RefreshStatus(); })));
            settingsBody.Children.Add(Row("แจ้งเตือน", null, "บอกเมื่อล็อกแล้ว หรือเช็กก่อนเล่นเจอเรื่องที่ควรดู", Switch(c.Notify, delegate(bool on) { app.SetNotify(on); })));
            ToggleButton stSw = Switch(TrayApp.IsStartupEnabled(), delegate(bool on) { app.SetStartupEnabled(on); });
            if (Program.Dev) { stSw.IsEnabled = false; stSw.ToolTip = "ตัว dev ไม่แตะการเปิดพร้อม Windows"; }
            settingsBody.Children.Add(Row("เปิดพร้อม Windows", null, "ซ่อนอยู่ในถาดระบบ ไม่ขอ UAC ตอนเปิดเครื่อง", stSw));

            settingsBody.Children.Add(Group("ตำแหน่งไฟล์ (หาเจออัตโนมัติ)"));
            string fivem = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"FiveM\FiveM.app");
            bool hasFivem = Directory.Exists(fivem);
            settingsBody.Children.Add(Row("โฟลเดอร์ FiveM", Tag(hasFivem ? "พบ" : "ไม่พบ", hasFivem ? "Good" : "Warn", hasFivem ? "GoodSoft" : "WarnSoft"), fivem, Btn("เปิดโฟลเดอร์", "BtnSm", delegate { OpenFolder(fivem); })));
            bool dll = ReShadeSetup.DllPresent();
            List<PresetView> ps = dll ? PresetView.Load() : new List<PresetView>();
            settingsBody.Children.Add(Row("ReShade", Tag(dll ? "พบ" : "ยังไม่ได้ติดตั้ง", dll ? "Good" : "T2", dll ? "GoodSoft" : "S2"),
                Preflight.PluginsDir + "\\dxgi.dll · ReShade.ini" + (dll ? " · พรีเซ็ต " + ps.Count + " ไฟล์ · บรรทัดยืนยันใน CitizenFX.ini " + (FiveMAck.Current().Length > 0 ? "มีแล้ว" : "ยังไม่มี") : ""),
                Btn("ไปหน้า ReShade", "BtnSm", delegate { Go("reshade"); })));

            settingsBody.Children.Add(Group("เวอร์ชัน"));
            Updater.Release f = Updater.Found;
            settingsBody.Children.Add(Row("PCoreLock v" + Program.Version, f != null ? Tag("มี " + f.Tag + " ใหม่", "Acc", "AccSoft") : (Updater.LastCheck != DateTime.MinValue ? Tag("ล่าสุด", "Good", "GoodSoft") : null),
                "ไม่ต้องติดตั้ง ใช้ไฟล์ .exe ได้เลย · ถ้ามีเวอร์ชันใหม่ แอปจะแจ้งแล้วพาไปหน้าดาวน์โหลดบน GitHub · การตั้งค่าอยู่ใน %APPDATA% จึงไม่หายเมื่อเปลี่ยนไฟล์",
                f != null ? Btn("ไปหน้าดาวน์โหลด", "BtnPriSm", delegate { app.OpenReleasePage(); }) : Btn("เช็กตอนนี้", "BtnSm", delegate { app.CheckForUpdate(true); Toast("กำลังเช็กเวอร์ชันใหม่…"); })));
            settingsBody.Children.Add(Row("แจ้งเมื่อมีเวอร์ชันใหม่", null, "เช็กจาก GitHub ทุก 12 ชั่วโมง · ปิดแล้วแอปไม่ต่อเน็ตเลย (ยกเว้นตอนกดติดตั้ง ReShade)", Switch(c.AutoUpdate, delegate(bool on) { app.SetAutoUpdate(on); })));
            settingsBody.Children.Add(IntegrityFold());
            settingsBody.Children.Add(AdminFold());

            settingsBody.Children.Add(Group("เกี่ยวกับ"));
            settingsBody.Children.Add(Row("PCoreLock", Mono("v" + Program.Version, 12, "T3"),
                "ตัวช่วยรีด FPS ให้ FiveM บน CPU Intel ที่มี P-core กับ E-core · ส่วนหนึ่งของ FiveM Performance Guide · Built by PPekKunGzDev · ใช้ฟรี โอเพนซอร์ส",
                H(Btn("GitHub", "BtnSm", delegate { TrayApp.OpenUrl("https://github.com/" + Updater.Repo); }), M(Btn("แจ้งปัญหา", "BtnSm", delegate { TrayApp.OpenUrl("https://github.com/" + Updater.Repo + "/issues"); }), 8, 0, 0, 0))));
        }

        Border Box(UIElement child) { Border b = new Border(); b.Background = Br("S2"); b.CornerRadius = new CornerRadius(10); b.Padding = new Thickness(14, 12, 14, 12); b.Child = child; return b; }

        UIElement Path1(string text)
        {
            Border b = new Border(); b.Background = Br("S2"); b.CornerRadius = new CornerRadius(6); b.Padding = new Thickness(8, 4, 8, 4); b.HorizontalAlignment = HorizontalAlignment.Left; b.VerticalAlignment = VerticalAlignment.Center;
            b.Child = Mono(text, 12, "T2");
            return b;
        }

        Button DangerLink(string text, Action a)
        {
            Button b = new Button(); b.Style = St("BtnSm"); b.Content = T(text, 12, "Bad"); b.Click += delegate { a(); };
            return b;
        }

        Expander Fold(string title, UIElement extra, string hint, UIElement body)
        {
            Expander e = new Expander(); e.Style = St("Fold"); e.Padding = new Thickness(18, 14, 16, 14);
            StackPanel h = H(TM(title, 13.5, "T1")); if (extra != null) h.Children.Add(M((FrameworkElement)extra, 8, 0, 0, 0));
            e.Header = Cols("*,a", h, T(hint, 12, "T3"));
            FrameworkElement fb = (FrameworkElement)body; fb.Margin = new Thickness(20, 0, 20, 18);
            e.Content = body;
            Border wrap = new Border(); wrap.Background = Br("S1"); wrap.BorderBrush = Br("Line"); wrap.BorderThickness = new Thickness(1); wrap.CornerRadius = new CornerRadius(16); wrap.Child = e;
            wrap.Margin = new Thickness(0, 0, 0, 8);
            Expander dummy = e; return WrapExpander(wrap, dummy);
        }
        // Expander lives inside a card border; return the expander so callers can add it, but keep the border as its visual parent
        Expander WrapExpander(Border wrap, Expander e) { wraps[e] = wrap; return e; }
        readonly Dictionary<Expander, Border> wraps = new Dictionary<Expander, Border>();

        UIElement IntegrityFold()
        {
            TextBlock sha = Mono("กำลังคำนวณ…", 11.5, "T1"); sha.TextWrapping = TextWrapping.Wrap; sha.TextTrimming = TextTrimming.None;
            string exe = System.Windows.Forms.Application.ExecutablePath;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string h = "อ่านไฟล์ไม่ได้";
                try { using (SHA256 alg = SHA256.Create()) using (FileStream fs = File.OpenRead(exe)) h = BitConverter.ToString(alg.ComputeHash(fs)).Replace("-", ""); } catch { }
                try { w.Dispatcher.BeginInvoke((Action)delegate { sha.Text = h; }); } catch { }
            });
            Button copy = Btn("คัดลอก", "BtnSm", delegate { try { Clipboard.SetText(sha.Text); Toast("คัดลอก SHA-256 แล้ว"); } catch { } });
            StackPanel b = V(
                Cols("200,*,a", T("SHA-256 ของไฟล์ที่เปิดอยู่", 12, "T3"), Box(sha), M(copy, 10, 0, 0, 0)),
                M(Cols("200,*", T("ที่อยู่ไฟล์", 12, "T3"), Mono(exe, 11.5, "T2")), 0, 10, 0, 0),
                M(Cols("200,*", T("ลายเซ็นดิจิทัล", 12, "T3"), Wrap("ยังไม่มี (ไม่ได้ซื้อใบรับรอง code signing) Windows จึงอาจขึ้นว่า \"ไม่รู้จักผู้เผยแพร่\" ให้ใช้ SHA-256 เช็กแทน", 12, "Warn")), 0, 10, 0, 0),
                M(WarnBox("สำคัญ: ถ้ามีคนเอาโค้ดไปแก้แล้ว build เอง เขาแก้ค่าที่หน้านี้แสดงได้ด้วย ค่าในแอปจึงใช้ดูคร่าวๆ เท่านั้น ให้เช็กเองจากนอกแอปตามขั้นตอนด้านล่าง"), 0, 14, 0, 0),
                M(TM("วิธีเช็กเองว่าไฟล์เป็นของแท้", 13, "T1"), 0, 16, 0, 0),
                M(Wrap("1. โหลดจาก github.com/" + Updater.Repo + "/releases ที่เดียว ไม่โหลดจากลิงก์ที่คนอื่นส่งมา\n2. เปิด PowerShell ในโฟลเดอร์ที่มีไฟล์ แล้วพิมพ์คำสั่งด้านล่าง\n3. เอาค่า Hash ที่ได้ไปเทียบกับค่า sha256 ข้างไฟล์ PCoreLock.exe ในหน้า release ต้องตรงกันทุกตัวอักษร\n4. ถ้าต่างแม้แต่ตัวเดียว แปลว่าไฟล์ถูกแก้หรือไม่ใช่ของแท้ อย่าเปิดใช้ แล้วลบทิ้ง", 12.5, "T2"), 0, 8, 0, 0),
                M(Box(Mono("Get-FileHash .\\PCoreLock.exe -Algorithm SHA256", 12, "T1")), 0, 10, 0, 0),
                M(Btn("เปิดหน้า releases", "BtnSm", delegate { TrayApp.OpenUrl("https://github.com/" + Updater.Repo + "/releases"); }), 0, 12, 0, 0));
            ((FrameworkElement)b.Children[b.Children.Count - 1]).HorizontalAlignment = HorizontalAlignment.Left;
            Expander e = Fold("ไฟล์นี้เป็นของแท้ไหม", null, "SHA-256 · วิธีเช็ก", b);
            return wraps[e];
        }

        Border WarnBox(string text)
        {
            Border b = new Border(); b.Background = Br("WarnSoft"); b.BorderBrush = Hex("#33F2D36B"); b.BorderThickness = new Thickness(1); b.CornerRadius = new CornerRadius(10); b.Padding = new Thickness(12, 10, 12, 10);
            b.Child = Wrap(text, 12, "T2");
            return b;
        }

        static string AdminText()
        {
            return "PCoreLock เป็นโปรแกรมจัดคอร์ CPU ให้ FiveM บนเครื่องที่ใช้ Intel รุ่นที่มี P-core กับ E-core (Gen 12 ขึ้นไป)\n" +
                "- ทำแค่ตั้ง CPU affinity ให้โปรเซสเกมใช้ P-core ซึ่งทำเองได้ใน Task Manager\n" +
                "- ไม่ฉีดโค้ดเข้าเกม ไม่อ่านหรือแก้หน่วยความจำของเกม ไม่แก้ไฟล์เกมหรือไฟล์ของเซิร์ฟ\n" +
                "- ไม่ยุ่งกับ network ของเกม\n" +
                "- ReShade: เลือกพรีเซ็ต (แก้บรรทัด PresetPath ใน ReShade.ini) ติดตั้ง ReShade และใส่บรรทัดยืนยันใน CitizenFX.ini เมื่อผู้เล่นกดเอง ส่วนตัว ReShade เป็นของที่ FiveM รองรับอยู่แล้ว\n" +
                "- log และการตั้งค่าเก็บในเครื่องผู้เล่นเท่านั้น ไม่ส่งไปหาคนทำโปรแกรมหรือที่ไหน ไม่มี telemetry\n" +
                "- ต่อเน็ตแค่เช็กเวอร์ชันใหม่จาก GitHub (ปิดได้), โหลดโลโก้ของเซิร์ฟที่บันทึกไว้จากรายชื่อเซิร์ฟของ FiveM และตอนผู้เล่นกดติดตั้ง ReShade\n" +
                "- โค้ดเปิดทั้งหมด: https://github.com/" + Updater.Repo;
        }

        UIElement AdminFold()
        {
            TextBlock t = Wrap(AdminText(), 12.5, "T1");
            StackPanel b = V(T("ส่งข้อความนี้ให้แอดมินได้เลย หรือให้ลิงก์ GitHub ไปตรวจโค้ดเอง", 13, "T2"), M(Box(t), 0, 10, 0, 0),
                M(H(Btn("คัดลอกข้อความ", "BtnSm", delegate { try { Clipboard.SetText(AdminText()); Toast("คัดลอกข้อความแล้ว"); } catch { } }),
                    M(Btn("เปิด GitHub repo", "BtnSm", delegate { TrayApp.OpenUrl("https://github.com/" + Updater.Repo); }), 8, 0, 0, 0)), 0, 12, 0, 0));
            Expander e = Fold("ถ้าแอดมินเซิร์ฟถามว่าโปรแกรมนี้คืออะไร", null, "ข้อความสำเร็จรูป · ลิงก์ GitHub", b);
            return wraps[e];
        }

        // ---------------------------------------------------------------- popups
        Popup MakePopup(UIElement target, PlacementMode place, double width, UIElement content)
        {
            Popup pop = new Popup(); pop.PlacementTarget = target; pop.Placement = place; pop.StaysOpen = false; pop.AllowsTransparency = true;
            pop.PopupAnimation = PopupAnimation.Fade; pop.VerticalOffset = place == PlacementMode.Top ? -8 : 8;
            Border b = new Border(); b.Background = Br("Pop"); b.BorderBrush = Br("Line2"); b.BorderThickness = new Thickness(1); b.CornerRadius = new CornerRadius(14);
            b.Padding = new Thickness(6); b.Width = width; b.Margin = new Thickness(0, 0, 14, 14);
            b.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.5, Color = Colors.Black };
            b.Child = content; b.Resources.MergedDictionaries.Add(R);
            pop.Child = b;
            return pop;
        }

        void ClosePopups()
        {
            foreach (Popup p in new Popup[] { popInterval, popServers, popReShade }) if (p != null) p.IsOpen = false;
        }

        Button MenuRow(UIElement content, Action click)
        {
            Button b = new Button(); b.Style = St("Flat"); b.Padding = new Thickness(10, 8, 10, 8); b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.Content = content;
            b.Click += delegate { click(); };
            return b;
        }

        FrameworkElement Tick(bool on) { FrameworkElement t = Icon(IcoCheck, 14, Br("Acc"), false); t.Opacity = on ? 1 : 0; return t; }

        void OpenInterval()
        {
            StackPanel s = V(M(T("ความถี่อัปเดตหน้าจอ", 11, "T3"), 10, 6, 0, 6));
            int[] opts = new int[] { 1, 2, 3, 5, 10, 15, 30 };
            string[] desc = new string[] { "ลื่นสุด ใช้ CPU มากขึ้น", "", "ค่าเริ่มต้น", "", "", "", "ประหยัดสุด" };
            for (int i = 0; i < opts.Length; i++)
            {
                int n = opts[i];
                if (i == 3) s.Children.Add(Sep());
                s.Children.Add(MenuRow(Cols("a,*,a", M(Tick(app.Cfg.RefreshSec == n), 0, 0, 10, 0), Mono(n + " วินาที", 13, "T1"), T(desc[i], 11, "T3")),
                    delegate { app.Cfg.RefreshSec = n; app.Cfg.Save(); popInterval.IsOpen = false; ApplyInterval(); Toast("อัปเดตทุก " + n + " วินาที"); }));
            }
            s.Children.Add(Sep());
            s.Children.Add(M(Wrap("ตอนปิดหรือพับหน้าต่าง แอปไม่วาดหน้าจอและไม่อ่านค่าเหล่านี้เลย", 11, "T3"), 10, 4, 10, 6));
            popInterval = MakePopup(btnInterval, PlacementMode.Bottom, 240, s);
            popInterval.HorizontalOffset = btnInterval.ActualWidth - 240 + 14;
            popInterval.IsOpen = true;
        }

        Border Sep() { Border b = new Border(); b.Height = 1; b.Background = Br("Line"); b.Margin = new Thickness(4, 6, 4, 6); return b; }

        void OpenServers()
        {
            StackPanel s = V(M(T("เซิร์ฟที่บันทึกไว้", 11, "T3"), 10, 6, 0, 6));
            List<string> list = app.Cfg.Servers;
            if (list.Count == 0) s.Children.Add(M(T("ยังไม่มี · พิมพ์ที่อยู่แล้วกด \"บันทึกเซิร์ฟนี้\"", 12, "T3"), 10, 2, 10, 8));
            foreach (string entry in list.ToArray())
            {
                string[] f = entry.Split('|'); if (f.Length < 3) continue;
                string code = f.Length > 3 ? f[3] : "";
                string addr = f[1]; int pure = 0; int.TryParse(f[2], out pure);
                string saved = entry;
                Button del = new Button(); del.Style = St("Flat"); del.Padding = new Thickness(6, 4, 6, 4); del.Content = T("✕", 11, "T3"); del.ToolTip = "เอาออกจากรายการ";
                del.Click += delegate(object o, RoutedEventArgs e) { e.Handled = true; app.Cfg.Servers.Remove(saved); app.Cfg.Save(); popServers.IsOpen = false; OpenServers(); };
                StackPanel txt = V(H(T(f[0], 13, "T1"), M(Tag(pure == 0 ? "ปกติ" : "Pure " + pure, "T2", "S2"), 8, 0, 0, 0)), M(Mono(addr, 11, "T3"), 0, 2, 0, 0));
                txt.VerticalAlignment = VerticalAlignment.Center;
                s.Children.Add(MenuRow(Cols("a,*,a", M(ServerLogo(code, f[0], 34), 0, 0, 10, 0), txt, del), delegate
                {
                    tbServer.Text = addr; app.SetServer(addr); app.SetLaunchPure(pure); SyncPure(); popServers.IsOpen = false; Toast("เลือก " + f[0]);
                }));
            }
            s.Children.Add(Sep());
            s.Children.Add(MenuRow(T("+ บันทึกเซิร์ฟนี้", 13, "Acc"), delegate
            {
                string a = TrayApp.CleanServer(tbServer.Text);
                if (a.Length == 0) { Toast("พิมพ์ที่อยู่เซิร์ฟให้ถูกก่อน เช่น 0.0.0.0:30120"); return; }
                string e = a + "|" + a + "|" + app.Cfg.LaunchPure;
                app.Cfg.Servers.RemoveAll(delegate(string x) { return x.Split('|').Length >= 3 && x.Split('|')[1] == a; });
                app.Cfg.Servers.Insert(0, e); app.Cfg.Save(); popServers.IsOpen = false; Toast("บันทึกแล้ว พร้อมโหมด " + (app.Cfg.LaunchPure == 0 ? "ปกติ" : "Pure " + app.Cfg.LaunchPure));
            }));
            popServers = MakePopup(btnServers, PlacementMode.Bottom, 320, s);
            popServers.HorizontalOffset = btnServers.ActualWidth - 320 + 14;
            popServers.IsOpen = true;
        }

        // ---- server logos: fetched once from FiveM's own server list (cfx-services.net) for saved servers that have a cfx code, cached in %APPDATA%
        static readonly System.Text.RegularExpressions.Regex CodeRx = new System.Text.RegularExpressions.Regex("^[a-z0-9]{4,8}$");
        static string IconFile(string code) { return Path.Combine(Settings.Dir, "icons", code + ".png"); }
        readonly HashSet<string> fetching = new HashSet<string>();

        FrameworkElement ServerLogo(string code, string name, double size)
        {
            Border b = new Border(); b.Width = size; b.Height = size; b.CornerRadius = new CornerRadius(size * 0.26); b.Background = Br("S3"); b.ClipToBounds = true;
            string f = code.Length > 0 && CodeRx.IsMatch(code) ? IconFile(code) : "";
            if (f.Length > 0 && File.Exists(f))
            {
                try
                {
                    BitmapImage bi = new BitmapImage(); bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.UriSource = new Uri(f); bi.DecodePixelWidth = 96; bi.EndInit(); bi.Freeze();
                    b.Background = new ImageBrush(bi) { Stretch = Stretch.UniformToFill };
                    return b;
                }
                catch { }
            }
            TextBlock t = TM(name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "?", size * 0.42, "T2"); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center;
            b.Child = t;
            if (f.Length > 0) FetchIcon(code);
            return b;
        }

        void FetchIcon(string code)
        {
            if (fetching.Contains(code)) return;
            fetching.Add(code);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;
                    string json;
                    using (System.Net.WebClient wc = new System.Net.WebClient())
                    {
                        wc.Headers["User-Agent"] = "PCoreLock/" + Program.Version;
                        json = wc.DownloadString("https://frontend.cfx-services.net/api/servers/single/" + code);
                    }
                    System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(json, "\"icon_url\"\\s*:\\s*\"(https://cfx-server-metadata\\.cfx-services\\.net/images/[A-Za-z0-9\\-]+)\"");
                    if (m.Success)
                    {
                        System.Net.HttpWebRequest r = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(m.Groups[1].Value);
                        r.UserAgent = "PCoreLock/" + Program.Version; r.Timeout = 15000;
                        using (System.Net.WebResponse resp = r.GetResponse())
                        using (Stream st = resp.GetResponseStream())
                        using (MemoryStream ms = new MemoryStream())
                        {
                            byte[] buf = new byte[16384]; int n;
                            while ((n = st.Read(buf, 0, buf.Length)) > 0) { ms.Write(buf, 0, n); if (ms.Length > 1024 * 1024) throw new Exception("icon too big"); }
                            BitmapDecoder.Create(new MemoryStream(ms.ToArray()), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);    // must be a real image
                            Directory.CreateDirectory(Path.Combine(Settings.Dir, "icons"));
                            File.WriteAllBytes(IconFile(code), ms.ToArray());
                            ok = true;
                        }
                    }
                    Log.Write("server logo " + code + (ok ? " saved" : " not listed"));
                }
                catch (Exception ex) { Log.Write("server logo " + code + " failed: " + ex.Message); }
                try { w.Dispatcher.BeginInvoke((Action)delegate { if (ok) { UpdateServerLogo(); if (popServers != null && popServers.IsOpen) { popServers.IsOpen = false; OpenServers(); } } }); } catch { }
            });
        }

        void UpdateServerLogo()
        {
            if (srvLogo == null) return;
            string a = TrayApp.CleanServer(tbServer.Text);
            foreach (string e in app.Cfg.Servers)
            {
                string[] f = e.Split('|');
                if (f.Length < 3 || !string.Equals(f[1], a, StringComparison.OrdinalIgnoreCase)) continue;
                srvLogo.Child = ServerLogo(f.Length > 3 ? f[3] : "", f[0], 38);
                srvLogo.ToolTip = f[0];
                srvLogo.Visibility = Visibility.Visible;
                return;
            }
            srvLogo.Visibility = Visibility.Collapsed;
        }

        // ---- ReShade preset menu: grouped by estimated weight, starred first, groups closed by default
        void OpenReShadeMenu()
        {
            StackPanel s = V(M(T("เลือกพรีเซ็ตตอนเปิดเกม", 11, "T3"), 10, 6, 0, 4));
            BuildPresetGroups(s, true);
            s.Children.Add(Sep());
            s.Children.Add(M(Wrap("จัดกลุ่มจากรายชื่อเอฟเฟกต์ในไฟล์ (ประเมิน) · ผลวัดจริงจะมาพร้อมการวัด FPS", 11, "T3"), 10, 2, 10, 4));
            s.Children.Add(M(Wrap("สลับในเกมด้วยปุ่มลัดที่ตั้งไว้ใน ReShade เช่น PgUp", 11, "T3"), 10, 2, 10, 4));
            s.Children.Add(MenuRow(Cols("*,a", T(PresetView.Load().Count + " พรีเซ็ต", 11, "T3"), T("เปิดโฟลเดอร์", 11, "Acc")), delegate { OpenFolder(Preflight.PluginsDir); }));
            ScrollViewer sv = new ScrollViewer(); sv.Style = St("Scroll"); sv.MaxHeight = 440; sv.Content = s;
            popReShade = MakePopup(btnReShade, PlacementMode.Top, 340, sv);
            popReShade.IsOpen = true;
        }

        void BuildPresetGroups(Panel into, bool menu)
        {
            List<PresetView> all = PresetView.Load();
            string cur = Preflight.CurrentPresetPath();
            List<string> stars = app.Cfg.Stars;
            Func<PresetView, bool> starred = delegate(PresetView v) { return stars.Contains(v.File.Name); };
            AddGroup(into, "ติดดาวไว้", "", all.Where(starred).ToList(), cur, menu);
            AddGroup(into, "เบา · ตีกัน / เน้น FPS", "ไม่มีเอฟเฟกต์หนัก", all.Where(v => !starred(v) && v.Level == 1).ToList(), cur, menu);
            AddGroup(into, "ปานกลาง", "6 เอฟเฟกต์ขึ้นไป", all.Where(v => !starred(v) && v.Level == 2).ToList(), cur, menu);
            AddGroup(into, "หนัก · ถ่ายรูป", "มี MXAO / DOF / RTGI…", all.Where(v => !starred(v) && v.Level == 3).ToList(), cur, menu);
            if (all.Count == 0) into.Children.Add(M(Wrap("ไม่พบไฟล์พรีเซ็ต (.ini ที่มีบรรทัด Techniques=) ในโฟลเดอร์ plugins", 12, "T3"), 10, 8, 10, 8));
        }

        void AddGroup(Panel into, string title, string note, List<PresetView> list, string cur, bool menu)
        {
            if (list.Count == 0) return;
            list.Sort(delegate(PresetView a, PresetView b) { int c = a.Effects.Count.CompareTo(b.Effects.Count); return c != 0 ? c : string.Compare(a.File.Name, b.File.Name, StringComparison.OrdinalIgnoreCase); });
            Expander e = new Expander(); e.Style = St("Fold"); e.Padding = new Thickness(10, 7, 8, 7); e.Margin = new Thickness(0, 2, 0, 0);
            Border cnt = new Border(); cnt.Background = Br("S2"); cnt.CornerRadius = new CornerRadius(5); cnt.Padding = new Thickness(6, 0, 6, 1); cnt.Child = Mono(list.Count.ToString(), 10.5, "T3");
            cnt.VerticalAlignment = VerticalAlignment.Center;
            e.Header = Cols("a,a,*", T(title, 12, "T2"), M(cnt, 8, 0, 0, 0), Right(T(note, 10.5, "T3")));
            bool open; e.IsExpanded = groupOpen.TryGetValue(title, out open) && open;
            e.Expanded += delegate { groupOpen[title] = true; }; e.Collapsed += delegate { groupOpen[title] = false; };
            StackPanel rows = new StackPanel();
            foreach (PresetView v in list) rows.Children.Add(PresetRow(v, cur, menu));
            e.Content = rows;
            into.Children.Add(e);
        }

        static readonly string[] LevelName = new string[] { "", "เบา", "ปานกลาง", "หนัก" };
        static readonly string[] LevelColor = new string[] { "#5B6068", "#6FE3A0", "#F2D36B", "#FF7A6B" };

        UIElement PresetRow(PresetView v, string cur, bool menu)
        {
            bool on = cur.Length > 0 && string.Equals(Path.GetFullPath(cur), Path.GetFullPath(v.File.Full), StringComparison.OrdinalIgnoreCase);
            string fx = v.Effects.Count == 0 ? "0 เอฟเฟกต์" : string.Join(", ", v.Effects.Take(4).ToArray()) + (v.Effects.Count > 4 ? " +" + (v.Effects.Count - 4) : "");
            TextBlock name = T(v.File.Name, 13, "T1"); TextBlock fxT = T(fx, 11, "T3"); TextBlock src = T("ประเมินจากเอฟเฟกต์ · " + v.Effects.Count + " ตัว", 10.5, "T3");
            name.ToolTip = v.File.Rel; fxT.ToolTip = string.Join(", ", v.Effects.ToArray());
            Border lv = new Border(); lv.CornerRadius = new CornerRadius(6); lv.Background = Br("S2"); lv.Padding = new Thickness(7, 2, 8, 3); lv.VerticalAlignment = VerticalAlignment.Center;
            Border dot = new Border(); dot.Width = 8; dot.Height = 8; dot.CornerRadius = new CornerRadius(2); dot.Background = Hex(LevelColor[v.Level]); dot.VerticalAlignment = VerticalAlignment.Center;
            lv.Child = H(M(dot, 0, 0, 6, 0), T(LevelName[v.Level], 11, "T2"));
            bool starred = app.Cfg.Stars.Contains(v.File.Name);
            Shapes.Path star = new Shapes.Path(); star.Data = Geometry.Parse(IcoStar); star.StrokeThickness = 1.6; star.StrokeLineJoin = PenLineJoin.Round;
            star.Stroke = starred ? Hex("#F2D36B") : Br("T3"); star.Fill = starred ? Hex("#F2D36B") : Brushes.Transparent;
            Canvas sc = new Canvas(); sc.Width = 24; sc.Height = 24; sc.Children.Add(star); Viewbox svb = new Viewbox(); svb.Width = 15; svb.Height = 15; svb.Child = sc;
            Button sb = new Button(); sb.Style = St("Flat"); sb.Padding = new Thickness(5); sb.Content = svb; sb.ToolTip = starred ? "เอาดาวออก" : "ติดดาว";
            string key = v.File.Name;
            sb.Click += delegate(object o, RoutedEventArgs e)
            {
                e.Handled = true;
                if (app.Cfg.Stars.Contains(key)) app.Cfg.Stars.Remove(key); else app.Cfg.Stars.Add(key);
                app.Cfg.Save();
                if (menu) { popReShade.IsOpen = false; OpenReShadeMenu(); } else RefreshReShadePage();
            };
            StackPanel mid = V(name, M(fxT, 0, 1, 0, 0), M(src, 0, 1, 0, 0)); mid.MinWidth = 0;
            Grid g = Cols("a,*,a,a", M(Tick(on), 0, 0, 10, 0), mid, M(lv, 8, 0, 2, 0), sb);
            PresetView pv = v;
            return MenuRow(g, delegate
            {
                string err = Preflight.SetPreset(pv.File);
                if (menu && popReShade != null) popReShade.IsOpen = false;
                if (err.Length > 0) { Toast("เปลี่ยนพรีเซ็ตไม่ได้: " + err); return; }
                Toast("ใช้ " + pv.File.Name + " ตอนเปิดเกมครั้งถัดไป");
                RefreshLaunch(); if (!menu) RefreshReShadePage();
            });
        }

        // ---------------------------------------------------------------- modals
        void ShowModal(UIElement content, double width)
        {
            overlay.Children.Clear();
            Border box = new Border(); box.Background = Br("Pop"); box.BorderBrush = Br("Line2"); box.BorderThickness = new Thickness(1); box.CornerRadius = new CornerRadius(14);
            box.Padding = new Thickness(22, 20, 22, 20); box.Width = width; box.HorizontalAlignment = HorizontalAlignment.Center; box.VerticalAlignment = VerticalAlignment.Center;
            box.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.55, Color = Colors.Black };
            ScrollViewer sv = new ScrollViewer(); sv.Style = St("Scroll"); sv.MaxHeight = 612; sv.Content = content;
            box.Child = sv;
            overlay.Children.Add(box);
            overlay.Visibility = Visibility.Visible;
            overlay.Opacity = 0; Animate(overlay, UIElement.OpacityProperty, 1, 0.16);
            ScaleTransform st = new ScaleTransform(0.98, 0.98); box.RenderTransformOrigin = new Point(0.5, 0.5); box.RenderTransform = st;
            DoubleAnimation a = new DoubleAnimation(1, TimeSpan.FromSeconds(0.18)); a.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        void CloseModal() { overlay.Visibility = Visibility.Collapsed; overlay.Children.Clear(); }

        UIElement ModalHead(string icon, string iconColor, string title)
        {
            return H(M(Icon(icon, 20, Br(iconColor), false), 0, 0, 10, 0), TM(title, 15, "T1"));
        }

        UIElement Bullets(string head, string[] lines, string mark, string markColor)
        {
            StackPanel s = V(M(TM(head, 12, "T3"), 0, 16, 0, 6));
            foreach (string l in lines)
            {
                TextBlock m = T(mark, 12.5, markColor); m.Width = 18;
                s.Children.Add(M(Cols("a,*", m, Wrap(l, 12.5, "T2")), 0, 2, 0, 2));
            }
            return s;
        }

        void AskClose()
        {
            StackPanel s = V(TM("ปิด PCoreLock?", 15, "T1"),
                M(Wrap("ถ้าปิดแอป เกมที่เปิดหลังจากนี้จะไม่ถูกล็อก P-core ให้ (เกมที่ล็อกอยู่แล้วยังล็อกต่อจนกว่าจะปิดเกม)", 13, "T2"), 0, 8, 0, 0),
                M(Right(H(Btn("ซ่อนไปถาดแทน", "BtnSm", delegate { CloseModal(); HideToTray(); }), M(Btn("ปิดแอป", "BtnDanger", delegate { CloseModal(); app.ExitApp(); }), 8, 0, 0, 0))), 0, 20, 0, 0));
            ShowModal(s, 400);
        }

        void AskClearRam()
        {
            if (RamCleaner.Busy) { Toast("กำลังเคลียร์แรมอยู่"); return; }
            // the explanation can always be read; only the button that starts the clean-up waits for the game to be closed
            bool gameOn = app.QueryState().Running;
            CheckBox agree = new CheckBox(); agree.Style = St("Check"); agree.Content = Wrap("ฉันอ่านแล้ว และยินยอมให้เปิด UAC เพื่อเคลียร์แรมครั้งนี้", 13, "T1");
            Button go = Btn("ยินยอมและเปิด UAC", "BtnPriSm", delegate { CloseModal(); app.ClearRam(); Toast("ถ้าหน้าต่าง UAC ขึ้นมา ให้กด Yes"); });
            go.IsEnabled = false;
            agree.Checked += delegate { go.IsEnabled = !gameOn; }; agree.Unchecked += delegate { go.IsEnabled = false; };
            Border ab = Box(agree); ab.Margin = new Thickness(0, 18, 0, 0);
            Border gameWarn = gameOn ? WarnBox("เกมเปิดอยู่ตอนนี้ จึงยังกดเคลียร์ไม่ได้ ปิดเกมก่อน (เคลียร์แรมทำได้เฉพาะก่อนเล่น) แล้วเปิดหน้านี้ใหม่") : null;
            if (gameWarn != null) gameWarn.Margin = new Thickness(0, 16, 0, 0);
            StackPanel s = V(ModalHead(IcoShield, "Warn", "ขออนุญาตเคลียร์แรม"), gameWarn,
                Bullets("ใช้ทำอะไร", new string[] { "คืนแรมที่ Windows จองไว้ (standby) และบีบแรมของโปรแกรมเบื้องหลังก่อนเข้าเกม" }, "•", "T3"),
                Bullets("กดยินยอมแล้วจะเกิดอะไร", new string[] { "Windows ขึ้นหน้า UAC ให้คุณกด \"ใช่\" (ถามทุกครั้งที่กด)", "ตัวช่วยเล็กๆ (ไฟล์เดียวกันนี้) รันด้วยสิทธิ์แอดมินไม่กี่วินาทีแล้วปิดตัวเอง", "แอปแสดงผลว่าได้แรมว่างคืนมาเท่าไหร่" }, "✓", "Good"),
                Bullets("สิ่งที่ไม่ทำ", new string[] { "ไม่ปิดโปรแกรมของคุณ ไม่ลบไฟล์", "ไม่แตะเกม FiveM", "ตัวแอปหลักยังรันแบบผู้ใช้ปกติ ไม่ได้เป็นแอดมิน" }, "✕", "T3"),
                Bullets("หมายเหตุ", new string[] { "โปรแกรมที่ถูกบีบแรมอาจช้าลงนิดหน่อยตอนกลับไปใช้ครั้งแรก" }, "•", "T3"),
                ab,
                M(Right(H(Btn("ไม่อนุญาต", "BtnSm", delegate { CloseModal(); }), M(go, 8, 0, 0, 0))), 0, 18, 0, 0));
            ShowModal(s, 520);
        }

        // only log files directly inside %APPDATA%\PCoreLock (never anything outside it, never links); they go to the Recycle Bin
        void AskDeleteLogs()
        {
            string root = Path.GetFullPath(Settings.Dir).TrimEnd('\\') + "\\";
            List<string> files = new List<string>();
            try
            {
                foreach (string f in Directory.GetFiles(root, "*.log", SearchOption.TopDirectoryOnly))
                {
                    string full = Path.GetFullPath(f);
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
                    files.Add(full);
                }
            }
            catch { }
            StackPanel list = new StackPanel();
            List<CheckBox> picks = new List<CheckBox>();
            long total = 0;
            foreach (string f in files)
            {
                long len = 0; try { len = new FileInfo(f).Length; } catch { }
                total += len;
                CheckBox cb = new CheckBox(); cb.Style = St("Check"); cb.IsChecked = true; cb.Tag = f;
                cb.Content = Cols("*,a", Mono(f.Substring(root.Length), 12, "T1"), Mono(FmtSize(len), 12, "T2"));
                ((FrameworkElement)cb.Content).Width = 420;
                picks.Add(cb);
                list.Children.Add(M(cb, 12, 9, 12, 9));
            }
            if (files.Count == 0) list.Children.Add(M(T("ไม่มีไฟล์ log ให้ลบ", 12.5, "T3"), 12, 10, 12, 10));
            Border lb = new Border(); lb.BorderBrush = Br("Line2"); lb.BorderThickness = new Thickness(1); lb.CornerRadius = new CornerRadius(10); lb.Child = list; lb.Margin = new Thickness(0, 12, 0, 0);
            CheckBox agree = new CheckBox(); agree.Style = St("Check"); agree.Content = Wrap("ฉันเข้าใจว่าไฟล์ด้านบนจะถูกย้ายไปถังขยะ", 13, "T1");
            Button go = Btn("ย้ายไปถังขยะ", "BtnDanger", delegate
            {
                int ok = 0, fail = 0;
                foreach (CheckBox cb in picks)
                {
                    if (cb.IsChecked != true) continue;
                    string f = (string)cb.Tag;
                    try
                    {
                        string full = Path.GetFullPath(f);
                        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) { fail++; continue; }
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        ok++;
                    }
                    catch { fail++; }
                }
                CloseModal();
                Toast("ย้ายไปถังขยะแล้ว " + ok + " ไฟล์" + (fail > 0 ? " · ข้าม " + fail + " ไฟล์" : ""));
            });
            go.IsEnabled = false;
            agree.Checked += delegate { go.IsEnabled = files.Count > 0; }; agree.Unchecked += delegate { go.IsEnabled = false; };
            Border ab = Box(agree); ab.Margin = new Thickness(0, 16, 0, 0);
            StackPanel s = V(ModalHead(IcoTrash, "Bad", "ลบ log"),
                M(T("ไฟล์ที่จะถูกลบ (ติ๊กออกได้ถ้าอยากเก็บไว้) · รวม " + FmtSize(total), 12, "T3"), 0, 14, 0, 0), lb,
                Bullets("ขอบเขตการลบ", new string[] { "ลบเฉพาะไฟล์ .log ใน " + root + " เท่านั้น", "ไฟล์ถูกย้ายไปที่ถังขยะ (Recycle Bin) กู้คืนได้ ไม่ได้ลบถาวรทันที" }, "✓", "Good"),
                Bullets("สิ่งที่ไม่ทำ", new string[] { "ไม่แตะไฟล์นอกโฟลเดอร์ PCoreLock เช่น ไฟล์เกม FiveM, ReShade หรือไฟล์ของคุณ", "ไม่ตามทางลัดหรือลิงก์ (symlink) ที่ชี้ออกนอกโฟลเดอร์ ถ้าเจอจะข้าม", "ไม่ลบการตั้งค่า (settings.ini) และสำเนา ReShade.ini ในโฟลเดอร์ backup" }, "✕", "T3"),
                ab,
                M(Right(H(Btn("ยกเลิก", "BtnSm", delegate { CloseModal(); }), M(go, 8, 0, 0, 0))), 0, 18, 0, 0));
            ShowModal(s, 560);
        }

        static string FmtSize(long b)
        {
            if (b >= 1048576) return (b / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            if (b >= 1024) return (b / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            return b + " B";
        }

        void Toast(string text)
        {
            ((TextBlock)toast.Child).Text = text;
            Animate(toast, UIElement.OpacityProperty, 1, 0.18);
            if (toastTimer == null)
            {
                toastTimer = new DispatcherTimer(); toastTimer.Interval = TimeSpan.FromSeconds(2.2);
                toastTimer.Tick += delegate { toastTimer.Stop(); Animate(toast, UIElement.OpacityProperty, 0, 0.25); };
            }
            toastTimer.Stop(); toastTimer.Start();
        }

        static void OpenFolder(string dir)
        {
            try { if (Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
        }

        // ---------------------------------------------------------------- refresh
        void StartTick()
        {
            if (stats == null) stats = new SysStats(app.Cpu);
            if (procCpu == null) procCpu = new ProcCpu();
            if (cores == null) InitCores();
            if (tick == null) { tick = new DispatcherTimer(); tick.Tick += delegate { Sample(); }; }
            ApplyInterval();
            tick.Start();
            Sample();
            RefreshAll();
        }

        void StopTick() { if (tick != null) tick.Stop(); }

        void ApplyInterval()
        {
            int n = Math.Max(1, Math.Min(30, app.Cfg.RefreshSec));
            if (tick != null) tick.Interval = TimeSpan.FromSeconds(n);
            tbInterval.Text = n + " วินาที";
            tbIntervalHdr.Text = "อัปเดตทุก " + n + " วินาที";
        }

        void InitCores()
        {
            int n = Math.Max(1, Math.Min(64, app.Cpu.TotalCount));
            cores = new PerformanceCounter[n];
            for (int i = 0; i < n; i++) { try { cores[i] = new PerformanceCounter("Processor Information", "% Processor Utility", "0," + i, true); cores[i].NextValue(); } catch { cores[i] = null; } }
        }

        void DisposeCores()
        {
            if (cores != null) foreach (PerformanceCounter c in cores) if (c != null) c.Dispose();
            cores = null;
            if (rapl != null) rapl.Dispose(); rapl = null;
        }

        double ReadRapl()
        {
            if (rapl == null && !raplTried)
            {
                raplTried = true;
                try { rapl = new PerformanceCounter("Energy Meter", "Power", "rapl_package0_pkg", true); rapl.NextValue(); } catch { rapl = null; }
            }
            if (rapl == null) return -1;
            try { return rapl.NextValue() / 1000.0; } catch { return -1; }
        }

        void Sample()
        {
            stats.Sample();
            double sumP = 0, sumE = 0; int nP = 0, nE = 0;
            if (cores != null)
            {
                for (int i = 0; i < cores.Length; i++)
                {
                    double v = 0;
                    try { if (cores[i] != null) v = Math.Max(0, Math.Min(100, cores[i].NextValue())); } catch { }
                    bool isP = !app.Cpu.Hybrid || (app.Cpu.PMask & (1L << i)) != 0;
                    if (isP) { sumP += v; nP++; } else { sumE += v; nE++; }
                    if (i < coreBars.Children.Count) Animate((Border)coreBars.Children[i], FrameworkElement.HeightProperty, Math.Max(4, v / 100.0 * 150), 0.5);
                }
            }
            double avgP = nP > 0 ? sumP / nP : 0, avgE = nE > 0 ? sumE / nE : 0;
            tbBig.Text = nP > 0 ? Math.Round(avgP).ToString(CultureInfo.InvariantCulture) : "—";
            tbCpuAll.Text = stats.CpuPct >= 0 ? Math.Round(stats.CpuPct) + "%" : "—";
            tbEcore.Text = nE > 0 ? Math.Round(avgE) + "%" : "ไม่มี";
            int tot = nP + nE;
            double shP = tot > 0 ? avgP * nP / tot : 0, shE = tot > 0 ? avgE * nE / tot : 0;
            SetSplit(shP, shE);

            double wv = ReadRapl();
            if (wv >= 0) { maxW = Math.Max(maxW, wv); tbW.Text = Math.Round(wv) + " W"; tbWNote.Text = "สูงสุดตั้งแต่เปิดหน้าต่าง " + Math.Round(maxW) + " W"; SetMeter(mW, maxW > 0 ? wv / maxW : 0); }
            else { tbW.Text = "—"; tbWNote.Text = "เครื่องนี้อ่านค่าไฟ CPU ไม่ได้"; }
            if (stats.GpuPct >= 0) { tbGpu.Text = stats.GpuPct + "%"; tbGpuNote.Text = stats.GpuTemp >= 0 ? stats.GpuTemp + " °C" : (gpuName.Length > 0 ? gpuName : ""); SetMeter(mGpu, stats.GpuPct / 100.0); }
            else { tbGpu.Text = "—"; tbGpuNote.Text = "อ่านไม่ได้"; }
            if (stats.RamTotalGb > 0)
            {
                double free = stats.RamTotalGb - stats.RamUsedGb;
                tbRam.Text = free.ToString("0.0", CultureInfo.InvariantCulture) + " GB"; tbRamNote.Text = "จาก " + Math.Round(stats.RamTotalGb) + " GB";
                SetMeter(mRam, free / stats.RamTotalGb);
            }
            if (stats.VramUsedGb >= 0 && stats.VramTotalGb > 0)
            {
                tbVram.Text = stats.VramUsedGb.ToString("0.0", CultureInfo.InvariantCulture) + " / " + Math.Round(stats.VramTotalGb) + " GB";
                tbVramNote.Text = "เหลือ " + (stats.VramTotalGb - stats.VramUsedGb).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
                SetMeter(mVram, stats.VramUsedGb / stats.VramTotalGb);
            }
            else { tbVram.Text = "—"; tbVramNote.Text = "อ่านได้เฉพาะการ์ด NVIDIA"; }

            double now = Environment.TickCount / 1000.0;
            hist.Add(new double[] { now, stats.CpuPct, stats.GpuPct });
            while (hist.Count > 0 && now - hist[0][0] > 125) hist.RemoveAt(0);
            DrawChart();

            RefreshStatus();
            if (DateTime.UtcNow >= nextChecks) RefreshChecks(false);
        }

        void SetSplit(double p, double e)
        {
            double width = lastSplitW > 0 ? lastSplitW : 640, gaps = 8, usable = Math.Max(100, width - gaps);
            double idle = Math.Max(0, 100 - p - e);
            double minW = 118;
            double wp = Math.Max(minW, usable * p / 100), we = Math.Max(minW, usable * e / 100);
            if (wp + we > usable - minW) { double k = (usable - minW) / (wp + we); wp *= k; we *= k; }
            Animate(splitP, FrameworkElement.WidthProperty, wp, 0.6);
            Animate(splitE, FrameworkElement.WidthProperty, we, 0.6);
            splitPt.Text = (app.Cpu.Hybrid ? "P-core · " : "CPU · ") + Math.Round(p) + "%";
            splitEt.Text = app.Cpu.Hybrid ? "E-core · " + Math.Round(e) + "%" : "";
            splitIt.Text = "ว่าง " + Math.Round(idle) + "%";
            splitE.Visibility = app.Cpu.Hybrid ? Visibility.Visible : Visibility.Collapsed;
        }

        void DrawChart()
        {
            if (chart == null) return;
            chart.Children.Clear();
            double W = chart.ActualWidth, Hh = chart.ActualHeight;
            if (W <= 0 || Hh <= 0) return;
            foreach (int g in new int[] { 25, 50, 75 })
            {
                double y = Hh - g / 100.0 * (Hh - 6);
                Shapes.Line l = new Shapes.Line(); l.X1 = 0; l.X2 = W; l.Y1 = y; l.Y2 = y; l.Stroke = Br("Line"); l.StrokeThickness = 1; chart.Children.Add(l);
                TextBlock t = Mono(g + "%", 10, "T3"); Canvas.SetLeft(t, 2); Canvas.SetTop(t, y - 14); chart.Children.Add(t);
            }
            if (hist.Count < 2) return;
            double now = hist[hist.Count - 1][0];
            for (int series = 2; series >= 1; series--)
            {
                PointCollection pts = new PointCollection();
                foreach (double[] h in hist)
                {
                    if (h[series] < 0) continue;
                    double x = W - (now - h[0]) / 120.0 * W, y = Hh - Math.Min(100, h[series]) / 100.0 * (Hh - 6);
                    pts.Add(new Point(x, y));
                }
                if (pts.Count < 2) continue;
                if (series == 1)
                {
                    PointCollection area = new PointCollection(pts); area.Add(new Point(pts[pts.Count - 1].X, Hh)); area.Add(new Point(pts[0].X, Hh));
                    Shapes.Polygon pg = new Shapes.Polygon(); pg.Points = area;
                    LinearGradientBrush lg = new LinearGradientBrush(Color.FromArgb(70, 76, 154, 255), Color.FromArgb(0, 76, 154, 255), 90);
                    pg.Fill = lg; chart.Children.Add(pg);
                }
                Shapes.Polyline pl = new Shapes.Polyline(); pl.Points = pts; pl.StrokeThickness = series == 1 ? 1.8 : 1.4;
                pl.Stroke = series == 1 ? Br("Acc") : Br("T3"); pl.StrokeLineJoin = PenLineJoin.Round;
                chart.Children.Add(pl);
            }
        }

        void RefreshAll()
        {
            RefreshStatus(); RefreshLaunch(); RefreshUpdate(); RefreshSidebar(); SyncPure();
            nextChecks = DateTime.MinValue; RefreshChecks(true);
            if (page == "settings") BuildSettings();
            if (page == "reshade") RefreshReShadePage();
        }

        void RefreshSidebar()
        {
            if (sysSub == null) return;
            double a, t; Preflight.Memory(out a, out t);
            sysSub.Text = (gpuName.Length > 0 ? gpuName + " · " : "") + Math.Round(t) + " GB";
        }

        void SyncPure()
        {
            int lv = Math.Max(0, Math.Min(2, app.Cfg.LaunchPure));
            if (pureSeg[lv] != null && pureSeg[lv].IsChecked != true) pureSeg[lv].IsChecked = true;
        }

        void RefreshStatus()
        {
            GameState s = app.QueryState();
            bool on = app.Cfg.AutoLock;
            bool hybrid = s.Supported;
            string pill, pillColor;
            if (!hybrid) { pill = "ไม่รองรับ"; pillColor = "T3"; tbLockDesc.Text = "CPU นี้ไม่มี P-core/E-core แยกกัน"; swLock.IsEnabled = false; }
            else if (s.Running && s.Locked) { pill = "ล็อกอยู่"; pillColor = "Good"; tbLockDesc.Text = string.Format("FiveM ใช้ P-core {0} จาก {1} เธรด", app.Cpu.PCount, app.Cpu.TotalCount); }
            else if (s.Running && on) { pill = "กำลังล็อก…"; pillColor = "Warn"; tbLockDesc.Text = "เกมเพิ่งเปิด"; }
            else if (s.Running) { pill = "ไม่ได้ล็อก"; pillColor = "Warn"; tbLockDesc.Text = "Windows จัดคอร์เอง เกมอาจไปอยู่ E-core"; }
            else if (on) { pill = "รอเกมเปิด"; pillColor = "Acc"; tbLockDesc.Text = "จะล็อกให้เองตอนเกมเริ่ม"; }
            else { pill = "ปิดอยู่"; pillColor = "T3"; tbLockDesc.Text = "Windows จัดคอร์เอง"; }
            lockPillText.Text = pill; lockPillDot.Background = Br(pillColor);
            lockPill.Background = pillColor == "Good" ? Br("GoodSoft") : (pillColor == "Warn" ? Br("WarnSoft") : (pillColor == "Acc" ? Br("AccSoft") : Br("S2")));
            swLabel.Text = on && hybrid ? "เปิด" : "ปิด";
            bool active = hybrid && (s.Running ? s.Locked : on);
            swLock.IsChecked = on && hybrid;
            lockCard.Background = Br("S1");
            lockCard.BorderBrush = active ? Hex("#334C9AFF") : Br("Line");
            lockIcon.Background = active ? Br("Acc") : Br("S2");
            lockIcon.Child = Center(Icon(active ? IcoLock : IcoUnlock, 19, active ? Hex("#0F1A2B") : Br("T2"), false));
            ((FrameworkElement)lockIcon.Child).VerticalAlignment = VerticalAlignment.Center;

            statusDot.Background = s.Locked ? Br("Good") : (s.Running ? Br("Warn") : Br("T3"));
            tbStatus.Text = s.Locked ? "ล็อกคอร์อยู่" : (s.Running ? "เกมเปิดอยู่ · ไม่ได้ล็อก" : "รอเกมเปิด");
            liveDot.Background = s.Running ? Br("Good") : Br("T3");
            if (s.Running)
            {
                long up = Math.Max(0, s.UptimeSec);
                tbLive.Text = "เกมเปิดมา " + string.Format("{0:00}:{1:00}:{2:00}", up / 3600, up / 60 % 60, up % 60);
                tbUptime.Text = CpuTopology.BitCount(s.Mask) + " / " + app.Cpu.TotalCount;
                tbMask.Text = "0x" + s.Mask.ToString("X");
            }
            else { tbLive.Text = "เกมยังไม่เปิด"; tbUptime.Text = "—"; tbMask.Text = "—"; }
            string pure = app.Cfg.LaunchPure == 0 ? "ปกติ" : "Pure " + app.Cfg.LaunchPure;
            tbSub.Text = s.Running ? s.Name + " · pid " + s.Pid : "ตั้งเปิดเกมแบบ " + pure;
            btnLaunch.IsEnabled = !s.Running && app.CanLaunch();
            if (s.Running) btnLaunch.Content = "เกมเปิดอยู่";
            else if (!app.CanLaunch()) btnLaunch.Content = "ไม่พบ FiveM ในเครื่องนี้";
            else RefreshLaunch();
        }

        void OnLockSwitch(bool on)
        {
            app.SetAuto(on);
            GameState s = app.QueryState();
            if (s.Running && !on && s.Locked) app.ToggleNow();      // unlock now
            else if (s.Running && on) app.LockNow();
            Toast(on ? "เปิดล็อกคอร์ให้เกมแล้ว" : "ปิดล็อกคอร์แล้ว · Windows จัดคอร์เอง");
            RefreshStatus();
        }

        void RefreshLaunch()
        {
            if (btnLaunch == null) return;
            string pure = app.Cfg.LaunchPure == 0 ? "" : " · Pure " + app.Cfg.LaunchPure;
            bool srv = TrayApp.CleanServer(tbServer.Text).Length > 0;
            GameState s = app.QueryState();
            if (!s.Running && app.CanLaunch()) btnLaunch.Content = (srv ? "เข้าเซิร์ฟ" : "เปิด FiveM") + pure;
            UpdateServerLogo();
            if (tbServer.Text.Trim().Length > 0 && !srv) tbServer.ToolTip = "รูปแบบไม่ถูก · ใช้ IP:port, ชื่อโดเมน หรือ cfx.re/join/xxxx"; else tbServer.ToolTip = null;

            if (!ReShadeSetup.DllPresent())
            {
                rsDot.Background = Br("T3"); rsName.Text = "ยังไม่มี ReShade"; rsMeta.Text = "กดเพื่อติดตั้ง";
                return;
            }
            string cur = Preflight.CurrentPresetPath();
            PresetView hit = null;
            foreach (PresetView v in PresetView.Load()) { try { if (cur.Length > 0 && string.Equals(Path.GetFullPath(cur), Path.GetFullPath(v.File.Full), StringComparison.OrdinalIgnoreCase)) { hit = v; break; } } catch { } }
            if (hit == null) { rsDot.Background = Br("T3"); rsName.Text = cur.Length == 0 ? "ไม่ได้เลือกพรีเซ็ต" : Path.GetFileNameWithoutExtension(cur); rsMeta.Text = ""; }
            else { rsDot.Background = Hex(LevelColor[hit.Level]); rsName.Text = hit.File.Name; rsMeta.Text = hit.Effects.Count + " เอฟเฟกต์"; }
        }

        void RefreshUpdate()
        {
            Updater.Release f = Updater.Found;
            if (f != null) { tbUpdBanner.Text = "มีเวอร์ชันใหม่ " + f.Tag; updBanner.Visibility = Visibility.Visible; }
            else updBanner.Visibility = Visibility.Collapsed;
        }

        void RefreshChecks(bool force)
        {
            if (!force && DateTime.UtcNow < nextChecks) return;
            if (procCpu == null) procCpu = new ProcCpu();
            procCpu.Sample();
            List<CheckItem> items = Checks.Build(app, procCpu, stats);
            nextChecks = DateTime.UtcNow.AddSeconds(procCpu.Ready ? 10 : 2);
            int warns = items.Count(i => i.Level == CheckLevel.Warn);
            if (warns != warnCount)
            {
                warnCount = warns;
                badge.Text = warns.ToString(); ((Border)badge.Parent).Visibility = warns > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            checksList.Children.Clear();
            for (int i = 0; i < items.Count; i++) checksList.Children.Add(CheckRowUi(items[i], i < items.Count - 1, true));
            homeChecks.Children.Clear();
            List<CheckItem> top = items.Where(i => i.Level == CheckLevel.Warn).ToList();
            if (top.Count == 0) homeChecks.Children.Add(M(T("ไม่มีเรื่องที่ต้องดู", 13, "T3"), 0, 12, 0, 0));
            UniformGrid ug = new UniformGrid(); ug.Columns = 2; ug.Margin = new Thickness(0, 8, 0, 0);
            foreach (CheckItem it in top.Take(4)) ug.Children.Add(CheckRowUi(it, false, false));
            if (top.Count > 0) homeChecks.Children.Add(ug);
        }

        UIElement CheckRowUi(CheckItem it, bool line, bool full)
        {
            string color = it.Level == CheckLevel.Ok ? "Good" : (it.Level == CheckLevel.Warn ? "Warn" : "T3");
            TextBlock d = T(it.Detail, 12.5, "T2"); d.ToolTip = it.Detail;
            UIElement act = null;
            if (it.Action.Length > 0) { string a = it.Action; act = Btn(it.ActionText, "BtnSm", delegate { RunAction(a); }); }
            Grid g = full ? Cols("a,200,*,a", M(Dot(color, 7), 4, 0, 14, 0), TM(it.Title, 13, "T1"), M(d, 0, 0, 12, 0), act)
                          : Cols("a,a,*,a", M(Dot(color, 7), 0, 0, 10, 0), M(TM(it.Title, 13, "T1"), 0, 0, 10, 0), M(d, 0, 0, 10, 0), act);
            foreach (UIElement c in g.Children) ((FrameworkElement)c).VerticalAlignment = VerticalAlignment.Center;
            Border b = new Border(); b.Padding = full ? new Thickness(14, 0, 14, 0) : new Thickness(0, 0, 12, 0); b.MinHeight = 52; b.Child = g;
            if (line) { b.BorderBrush = Br("Line"); b.BorderThickness = new Thickness(0, 0, 0, 1); }
            return b;
        }

        void RunAction(string key)
        {
            if (key == "lock") app.LockNow();
            else if (key == "auto") app.SetAuto(true);
            else if (key == "startup") app.SetStartupEnabled(true);
            else if (key == "checkupdate") { app.CheckForUpdate(true); Toast("กำลังเช็กเวอร์ชันใหม่…"); }
            else if (key == "openrelease") app.OpenReleasePage();
            else if (key == "clearram") { AskClearRam(); return; }
            else if (key == "installrs") app.InstallReShade();
            else if (key == "ack") app.ShowAckDialog();
            nextChecks = DateTime.MinValue; RefreshChecks(true); RefreshStatus();
        }

        static string ReadGpuName()
        {
            try
            {
                string best = "";
                using (System.Management.ManagementObjectSearcher q = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (System.Management.ManagementObject o in q.Get())
                    {
                        string n = Convert.ToString(o["Name"]);
                        if (n.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Arc", StringComparison.OrdinalIgnoreCase) >= 0) { best = n; break; }
                        if (best.Length == 0 && n.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) < 0 && n.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) < 0) best = n;
                    }
                return best.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "Radeon ").Trim();
            }
            catch { return ""; }
        }
    }
}
