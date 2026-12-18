// LianLiCtl: config file, agent commands, sensors, tray and the local web UI.
// One setup, then only a tiny tray process keeps everything running.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LianLiCtl
{
    static partial class Program
    {
        public const string Version = "1.0.0";
        public const int UiPort = 7377;

        /// Repo root: the folder above bin\, or the exe folder itself.
        public static string RootDir
        {
            get
            {
                string d = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                return Path.GetFileName(d).Equals("bin", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(d) : d;
            }
        }
        static string BinDir { get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); } }
        static string TrayExe { get { return Path.Combine(BinDir, "lianlictl-tray.exe"); } }

        // ------------------------------------------------------------ config.ini
        // One line per option of "play": "key = value", or "key = on". "#" starts a comment.
        public static class Cfg
        {
            public static string FilePath { get { return Path.Combine(RootDir, "config.ini"); } }
            static readonly string[] NotForPlay = { "library" };

            public static List<KeyValuePair<string, string>> Load()
            {
                var l = new List<KeyValuePair<string, string>>();
                if (!File.Exists(FilePath)) return l;
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    string k = (eq < 0 ? line : line.Substring(0, eq)).Trim().TrimStart('-').ToLowerInvariant();
                    string v = eq < 0 ? "on" : line.Substring(eq + 1).Trim();
                    if (k.Length > 0) l.Add(new KeyValuePair<string, string>(k, v));
                }
                return l;
            }

            public static void Save(List<KeyValuePair<string, string>> l)
            {
                var sb = new StringBuilder();
                sb.AppendLine("# lianlictl config. Every line is one option of \"lianlictl play\".");
                sb.AppendLine("# Edit by hand, with \"lianlictl set key value\", in the UI, or let your agent do it.");
                sb.AppendLine("# Then run \"lianlictl apply\". All keys: see AGENTS.md");
                foreach (var kv in l) sb.AppendLine(kv.Key + " = " + kv.Value);
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }

            public static string Get(List<KeyValuePair<string, string>> l, string key)
            {
                foreach (var kv in l) if (kv.Key == key) return kv.Value;
                return null;
            }

            public static void Set(List<KeyValuePair<string, string>> l, string key, string value)
            {
                key = key.Trim().TrimStart('-').ToLowerInvariant();
                int i = l.FindIndex(x => x.Key == key);
                if (value == null) { if (i >= 0) l.RemoveAt(i); return; }
                var kv = new KeyValuePair<string, string>(key, value);
                if (i >= 0) l[i] = kv; else l.Add(kv);
            }

            /// Relative paths in config.ini are relative to the repo folder.
            static string Resolve(string v)
            {
                return string.Join(";", v.Split(';').Select(p =>
                {
                    string t = p.Trim();
                    if (t.Length == 0 || Path.IsPathRooted(t) || t.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return p;
                    string full = Path.Combine(RootDir, t);
                    return Directory.Exists(full) || File.Exists(full) ? full : p;
                }));
            }

            static bool IsOn(string v) { v = v.ToLowerInvariant(); return v == "on" || v == "true" || v == "yes" || v == "1"; }
            static bool IsOff(string v) { v = v.ToLowerInvariant(); return v == "off" || v == "false" || v == "no" || v == "0" || v == ""; }

            public static string[] ToArgs(List<KeyValuePair<string, string>> l)
            {
                var a = new List<string> { "play" };
                foreach (var kv in l)
                {
                    if (NotForPlay.Contains(kv.Key)) continue;
                    if (IsOn(kv.Value)) a.Add("--" + kv.Key);
                    else if (IsOff(kv.Value)) continue;
                    else { a.Add("--" + kv.Key); a.Add(Resolve(kv.Value)); }
                }
                return a.ToArray();
            }
        }

        // ------------------------------------------------------------ media library
        public class MediaItem { public string name, pump, fan, thumb; }

        static string FirstDir(string root, params string[] names)
        {
            foreach (var n in names) { var p = Path.Combine(root, n); if (Directory.Exists(p) && Directory.EnumerateFiles(p, "*.jpg").Any()) return p; }
            return null;
        }

        /// Every folder in media\ (and in "library" from config.ini) that holds pump or fan frames.
        public static List<MediaItem> Media(List<KeyValuePair<string, string>> cfg)
        {
            var roots = new List<string> { Path.Combine(RootDir, "media") };
            string lib = Cfg.Get(cfg, "library");
            if (lib != null) roots.AddRange(lib.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0));
            var res = new List<MediaItem>();
            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                foreach (var d in Directory.GetDirectories(r).OrderBy(x => x))
                {
                    var m = new MediaItem { name = Path.GetFileName(d) };
                    m.pump = FirstDir(d, "pump-480", "Pumpe-480");
                    m.fan = FirstDir(d, "fan-400", "Luefter-400");
                    if (m.pump == null && m.fan == null) continue;
                    m.thumb = m.pump ?? m.fan;
                    res.Add(m);
                }
            }
            return res;
        }

        // ------------------------------------------------------------ sensors
        public static class Sensors
        {
            [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);

            // NVIDIA, ships with the driver
            [DllImport("nvml.dll")] static extern int nvmlInit_v2();
            [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
            [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
            static bool nvOk, nvTried; static IntPtr nvDev;

            public static int? Gpu()
            {
                try
                {
                    if (!nvTried) { nvTried = true; nvOk = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out nvDev) == 0; }
                    uint t;
                    if (nvOk && nvmlDeviceGetTemperature(nvDev, 0, out t) == 0) return (int)t;
                }
                catch { nvOk = false; }
                return null;
            }

            // AMD Ryzen via PawnIO (signed driver, also used by OpenRGB). Needs admin rights.
            [DllImport("PawnIOLib.dll")] static extern int pawnio_open(out IntPtr h);
            [DllImport("PawnIOLib.dll")] static extern int pawnio_load(IntPtr h, byte[] blob, UIntPtr size);
            [DllImport("PawnIOLib.dll", CharSet = CharSet.Ansi)]
            static extern int pawnio_execute(IntPtr h, string name, ulong[] inp, UIntPtr inCount, ulong[] outp, UIntPtr outCount, out UIntPtr written);
            static bool pwTried, pwOk; static IntPtr pw;
            public static string CpuNote = "";

            public static double? Cpu()
            {
                try
                {
                    if (!pwTried)
                    {
                        pwTried = true;
                        string mod = Path.Combine(BinDir, "AMDFamily17.bin");
                        if (!File.Exists(mod)) { CpuNote = "AMDFamily17.bin missing, run build.ps1"; return null; }
                        string lib = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
                        if (!File.Exists(lib)) { CpuNote = "PawnIO not installed (winget install namazso.PawnIO)"; return null; }
                        LoadLibrary(lib);
                        if (pawnio_open(out pw) != 0) { CpuNote = "needs admin: lianlictl install --admin"; return null; }
                        var blob = File.ReadAllBytes(mod);
                        if (pawnio_load(pw, blob, (UIntPtr)blob.Length) != 0) { CpuNote = "no AMD Zen CPU"; return null; }
                        pwOk = true;
                    }
                    if (!pwOk) return null;
                    var o = new ulong[1]; UIntPtr n;
                    if (pawnio_execute(pw, "ioctl_read_smn", new ulong[] { 0x00059800 }, (UIntPtr)1, o, (UIntPtr)1, out n) != 0) return null;
                    uint v = (uint)o[0];
                    double t = (v >> 21) * 0.125;
                    if ((v & 0x80000) != 0) t -= 49;
                    return Math.Round(t, 1);
                }
                catch (Exception e) { pwOk = false; CpuNote = e.Message; return null; }
            }
        }

        // ------------------------------------------------------------ state for agents and UI
        static bool PlayRunning()
        {
            Mutex m;
            if (Mutex.TryOpenExisting("Global\\LianLiCtlPlay", out m)) { m.Dispose(); return true; }
            return false;
        }

        static bool TrayRunning()
        {
            Mutex m;
            if (Mutex.TryOpenExisting("Local\\LianLiCtlTray", out m)) { m.Dispose(); return true; }
            return false;
        }

        static readonly string[] OrgbTypes = { "mainboard", "ram", "gpu", "cooler", "ledstrip", "keyboard", "mouse", "mousemat", "headset", "headset stand", "gamepad", "light", "speaker", "virtual", "storage", "case", "microphone", "accessory", "keypad" };

        /// Names and kinds of everything the OpenRGB SDK server offers. null if no server runs.
        static List<Dictionary<string, object>> OpenRgbList()
        {
            try
            {
                using (var tc = new System.Net.Sockets.TcpClient())
                {
                    var ar = tc.BeginConnect("127.0.0.1", 6742, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(300) || !tc.Connected) return null;
                    var s = tc.GetStream(); s.ReadTimeout = 2000;
                    Action<uint, uint> snd = (dev, id) => { var h = B.Cat(Encoding.ASCII.GetBytes("ORGB"), BitConverter.GetBytes(dev), BitConverter.GetBytes(id), BitConverter.GetBytes(0u)); s.Write(h, 0, h.Length); };
                    Func<byte[]> rcv = () =>
                    {
                        var h = new byte[16]; int n = 0;
                        while (n < 16) { int k = s.Read(h, n, 16 - n); if (k <= 0) throw new IOException(); n += k; }
                        var b = new byte[BitConverter.ToUInt32(h, 12)]; n = 0;
                        while (n < b.Length) { int k = s.Read(b, n, b.Length - n); if (k <= 0) throw new IOException(); n += k; }
                        return b;
                    };
                    snd(0, 0);
                    uint cnt = BitConverter.ToUInt32(rcv(), 0);
                    var l = new List<Dictionary<string, object>>();
                    for (uint i = 0; i < cnt; i++)
                    {
                        snd(i, 1);
                        var b = rcv();
                        int type = BitConverter.ToInt32(b, 4), len = BitConverter.ToUInt16(b, 8);
                        string name = len > 0 ? Encoding.ASCII.GetString(b, 10, len - 1) : "";
                        l.Add(new Dictionary<string, object> { { "name", name }, { "kind", type >= 0 && type < OrgbTypes.Length ? OrgbTypes[type] : "device" } });
                    }
                    return l;
                }
            }
            catch { return null; }
        }

        static int OpenRgbDevices() { var l = OpenRgbList(); return l == null ? -1 : l.Count; }

        public static Dictionary<string, object> State(bool live)
        {
            var cfg = Cfg.Load();
            var st = new Dictionary<string, object>();
            st["version"] = Version;
            st["running"] = PlayRunning();
            st["tray"] = TrayRunning();
            var orgb = OpenRgbList();
            st["devices"] = new Dictionary<string, object>
            {
                { "pumpLcd", UsbDev.Find(VID_LCD, PID_H2).Count },
                { "fanLcds", UsbDev.Find(VID_LCD, PID_FLEX).Count },
                { "fanController", UsbDev.Find(VID_RX, PID_RX).Count },
                { "wirelessDongle", UsbDev.Find(0x0416, 0x8040).Count },
                { "openrgbDevices", orgb == null ? -1 : orgb.Count }
            };
            st["openrgb"] = orgb;
            var sens = new Dictionary<string, object>();
            sens["gpu"] = Sensors.Gpu();
            sens["cpu"] = Sensors.Cpu();
            if (Sensors.CpuNote.Length > 0) sens["cpuNote"] = Sensors.CpuNote;
            if (live && coolant > 0) sens["water"] = coolant;
            st["sensors"] = sens;
            var c = new Dictionary<string, object>();
            foreach (var kv in cfg) c[kv.Key] = kv.Value;
            st["config"] = c;
            st["configFile"] = Cfg.FilePath;
            st["media"] = Media(cfg).Select(m => new Dictionary<string, object> { { "name", m.name }, { "pump", m.pump }, { "fan", m.fan } }).ToList();
            st["root"] = RootDir;
            return st;
        }

        static string Json(object o) { return new JavaScriptSerializer { MaxJsonLength = 8 << 20 }.Serialize(o); }

        // ------------------------------------------------------------ agent commands
        static int StatusCmd(string[] a)
        {
            var st = State(false);
            if (Flag(a, "--json")) { Console.WriteLine(Json(st)); return 0; }
            var d = (Dictionary<string, object>)st["devices"];
            var s = (Dictionary<string, object>)st["sensors"];
            Console.WriteLine("lianlictl " + Version + "   running: " + ((bool)st["running"] ? "yes" : "no") + "   tray: " + ((bool)st["tray"] ? "yes" : "no"));
            Console.WriteLine("devices   pump lcd " + d["pumpLcd"] + ", fan lcds " + d["fanLcds"] + ", fan controller " + d["fanController"] + ", wireless dongle " + d["wirelessDongle"] + ", openrgb devices " + d["openrgbDevices"]);
            Console.WriteLine("sensors   cpu " + (s["cpu"] ?? "n/a") + ", gpu " + (s["gpu"] ?? "n/a") + (s.ContainsKey("cpuNote") ? "   (" + s["cpuNote"] + ")" : ""));
            Console.WriteLine("config    " + st["configFile"]);
            foreach (var kv in (Dictionary<string, object>)st["config"]) Console.WriteLine("          " + kv.Key + " = " + kv.Value);
            Console.WriteLine("media");
            foreach (Dictionary<string, object> m in (List<Dictionary<string, object>>)st["media"])
                Console.WriteLine("          " + m["name"] + (m["pump"] != null ? "  pump " + m["pump"] : "") + (m["fan"] != null ? "  fan " + m["fan"] : ""));
            return 0;
        }

        static int ConfigCmd()
        {
            Console.WriteLine("# " + Cfg.FilePath);
            foreach (var kv in Cfg.Load()) Console.WriteLine(kv.Key + " = " + kv.Value);
            return 0;
        }

        static int SetCmd(string[] a)
        {
            if (a.Length < 3) { Console.WriteLine("lianlictl set <key> <value>   (value off removes a switch)"); return 1; }
            var l = Cfg.Load();
            Cfg.Set(l, a[1], string.Join(" ", a.Skip(2)));
            Cfg.Save(l);
            Console.WriteLine(a[1] + " = " + string.Join(" ", a.Skip(2)) + "   (run: lianlictl apply)");
            return 0;
        }

        static int UnsetCmd(string[] a)
        {
            if (a.Length < 2) return 1;
            var l = Cfg.Load(); Cfg.Set(l, a[1], null); Cfg.Save(l);
            Console.WriteLine(a[1] + " removed   (run: lianlictl apply)");
            return 0;
        }

        static void Signal(string name)
        {
            EventWaitHandle e;
            if (EventWaitHandle.TryOpenExisting(name, out e)) { e.Set(); e.Dispose(); }
        }

        static int ApplyCmd()
        {
            if (TrayRunning()) { Signal("Local\\LianLiCtlApply"); Console.WriteLine("applied, the tray restarts playback (about 5 s)"); return 0; }
            if (PlayRunning()) { Console.WriteLine("an older lianlictl play is still running. Stop it first: lianlictl stop"); return 1; }
            Process.Start(new ProcessStartInfo(TrayExe) { WorkingDirectory = BinDir, UseShellExecute = false });
            Console.WriteLine("tray started");
            return 0;
        }

        static int StopCmd()
        {
            if (TrayRunning()) { Signal("Local\\LianLiCtlQuit"); Console.WriteLine("tray stops"); return 0; }
            Console.WriteLine("tray is not running");
            return 0;
        }

        static int UiCmd()
        {
            if (TrayRunning()) Signal("Local\\LianLiCtlUi");
            else Process.Start(new ProcessStartInfo(TrayExe, "--ui") { WorkingDirectory = BinDir, UseShellExecute = false });
            Console.WriteLine("http://localhost:" + UiPort + "/");
            return 0;
        }

        static int SensorsCmd()
        {
            var c = Sensors.Cpu(); var g = Sensors.Gpu();
            Console.WriteLine("cpu " + (c.HasValue ? c.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "n/a") + (Sensors.CpuNote.Length > 0 ? "  (" + Sensors.CpuNote + ")" : ""));
            Console.WriteLine("gpu " + (g.HasValue ? g.Value.ToString() : "n/a"));
            return 0;
        }

        static string FindFfmpeg()
        {
            foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { var f = Path.Combine(p.Trim(), "ffmpeg.exe"); if (File.Exists(f)) return f; } catch { }
            }
            var wg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wg))
                foreach (var d in Directory.GetDirectories(wg, "*FFmpeg*"))
                {
                    var f = Directory.GetFiles(d, "ffmpeg.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (f != null) return f;
                }
            return null;
        }

        /// lianlictl video <file> [name] [--fps 30]: turns any video or gif into frames for pump and fans.
        static int VideoCmd(string[] a)
        {
            if (a.Length < 2 || !File.Exists(a[1])) { Console.WriteLine("lianlictl video <file.mp4|webm|gif> [name] [--fps 30]"); return 1; }
            string ff = FindFfmpeg();
            if (ff == null) { Console.WriteLine("ffmpeg not found. Install: winget install Gyan.FFmpeg"); return 1; }
            string name = a.Length > 2 && !a[2].StartsWith("--") ? a[2] : Path.GetFileNameWithoutExtension(a[1]);
            foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            string fps = Arg(a, "--fps", "30");
            string dir = Path.Combine(RootDir, "media", name);
            foreach (var t in new[] { new { sub = "pump-480", px = 480 }, new { sub = "fan-400", px = 400 } })
            {
                string o = Path.Combine(dir, t.sub);
                if (Directory.Exists(o)) foreach (var f in Directory.GetFiles(o, "*.jpg")) File.Delete(f);
                Directory.CreateDirectory(o);
                string vf = string.Format("fps={0},scale={1}:{1}:force_original_aspect_ratio=increase:flags=lanczos,crop={1}:{1}", fps, t.px);
                var psi = new ProcessStartInfo(ff, "-v error -y -i \"" + a[1] + "\" -vf " + vf + " -q:v 3 \"" + Path.Combine(o, "f%04d.jpg") + "\"") { UseShellExecute = false, CreateNoWindow = true };
                using (var p = Process.Start(psi)) p.WaitForExit();
                Console.WriteLine(t.sub + ": " + Directory.GetFiles(o, "*.jpg").Length + " frames  " + o);
            }
            Console.WriteLine("use it:  lianlictl set pump \"" + Path.Combine(dir, "pump-480") + "\"   or   lianlictl set fans \"" + Path.Combine(dir, "fan-400") + "\"");
            return 0;
        }

        static void Shortcut(string lnk, string target, string args)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            var st = sc.GetType();
            st.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { args });
            st.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            st.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { "lianlictl" });
            st.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        }

        static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "LianLiCtl.lnk"); } }

        /// install: start the tray at logon. --admin: as scheduled task with admin rights (needed for the CPU temperature).
        static int InstallCmd(string[] a)
        {
            if (Flag(a, "--admin"))
            {
                string tr = "\\\"" + TrayExe + "\\\"";
                var psi = new ProcessStartInfo("schtasks.exe", "/Create /F /TN LianLiCtl /SC ONLOGON /RL HIGHEST /DELAY 0000:10 /TR \"" + tr + "\"") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                try { using (var p = Process.Start(psi)) p.WaitForExit(); }
                catch { Console.WriteLine("admin rights were not granted"); return 1; }
                if (File.Exists(StartupLink)) File.Delete(StartupLink);
                Console.WriteLine("installed: scheduled task \"LianLiCtl\" at logon, with admin rights");
                return 0;
            }
            Shortcut(StartupLink, TrayExe, "");
            Console.WriteLine("installed: " + StartupLink);
            return 0;
        }

        static int UninstallCmd()
        {
            if (File.Exists(StartupLink)) { File.Delete(StartupLink); Console.WriteLine("removed " + StartupLink); }
            using (var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/Query /TN LianLiCtl") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            {
                p.WaitForExit();
                if (p.ExitCode == 0)
                    using (var q = Process.Start(new ProcessStartInfo("schtasks.exe", "/Delete /F /TN LianLiCtl") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })) q.WaitForExit();
            }
            return 0;
        }

#if TRAY
        // ------------------------------------------------------------ tray
        static System.Windows.Forms.NotifyIcon cpuIcon, gpuIcon;
        static Thread playThread;
        static WebUi web;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static int TrayMain(string[] args)
        {
            int wait = Array.IndexOf(args, "--wait");
            if (wait >= 0 && wait + 1 < args.Length)
            {
                try { Process.GetProcessById(int.Parse(args[wait + 1])).WaitForExit(15000); } catch { }
                Thread.Sleep(3000); // the pump needs a moment between two sessions
            }
            bool created;
            using (var single = new Mutex(true, "Local\\LianLiCtlTray", out created))
            {
                if (!created) { if (Flag(args, "--ui")) Signal("Local\\LianLiCtlUi"); return 0; }
                System.Windows.Forms.Application.EnableVisualStyles();
                var apply = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\LianLiCtlApply");
                var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\LianLiCtlQuit");
                var ui = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\LianLiCtlUi");

                var cfg = Cfg.Load();
                if (wait >= 0) Cfg.Set(cfg, "delay", null); // the logon delay is only needed after boot
                if (cfg.Count > 0)
                {
                    var pa = Cfg.ToArgs(cfg);
                    playThread = new Thread(() => { try { Play(pa); } catch (Exception e) { Log.W("play: " + e.Message); } }) { IsBackground = true };
                    playThread.Start();
                }

                var menu = new System.Windows.Forms.ContextMenuStrip();
                menu.Items.Add("Open lianlictl", null, (s, e) => OpenUi());
                menu.Items.Add("Restart", null, (s, e) => Restart());
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add("Quit", null, (s, e) => Quit());
                cpuIcon = new System.Windows.Forms.NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "CPU" };
                gpuIcon = new System.Windows.Forms.NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "GPU" };
                cpuIcon.DoubleClick += (s, e) => OpenUi();
                gpuIcon.DoubleClick += (s, e) => OpenUi();

                var ctx = System.Threading.SynchronizationContext.Current ?? new System.Windows.Forms.WindowsFormsSynchronizationContext();
                var timer = new System.Windows.Forms.Timer { Interval = 2000 };
                timer.Tick += (s, e) => UpdateIcons();
                timer.Start();
                UpdateIcons();

                var watcher = new Thread(() =>
                {
                    var hs = new WaitHandle[] { apply, quit, ui };
                    while (true)
                    {
                        int w = WaitHandle.WaitAny(hs);
                        if (w == 0) ctx.Post(_ => Restart(), null);
                        else if (w == 1) { ctx.Post(_ => Quit(), null); return; }
                        else ctx.Post(_ => OpenUi(), null);
                    }
                }) { IsBackground = true };
                watcher.Start();
                if (Flag(args, "--ui")) OpenUi();

                System.Windows.Forms.Application.Run();
                cpuIcon.Visible = false; gpuIcon.Visible = false;
                return 0;
            }
        }

        static bool LightTaskbar()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k != null && Convert.ToInt32(k.GetValue("SystemUsesLightTheme", 0)) == 1;
            }
            catch { return false; }
        }

        static void SetIcon(System.Windows.Forms.NotifyIcon ni, string label, double? v, string note)
        {
            var sz = System.Windows.Forms.SystemInformation.SmallIconSize;
            using (var bmp = new Bitmap(sz.Width, sz.Height))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    string t = v.HasValue ? ((int)Math.Round(v.Value)).ToString() : "?";
                    float px = sz.Height * (t.Length > 2 ? 0.62f : 0.86f);
                    using (var f = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var br = new SolidBrush(LightTaskbar() ? Color.Black : Color.White))
                    {
                        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        g.DrawString(t, f, br, new RectangleF(-2, 0, sz.Width + 4, sz.Height + 1), sf);
                    }
                }
                IntPtr h = bmp.GetHicon();
                var old = ni.Icon;
                ni.Icon = Icon.FromHandle(h);
                if (old != null) { DestroyIcon(old.Handle); old.Dispose(); }
            }
            string tip = label + " " + (v.HasValue ? Math.Round(v.Value).ToString() + " °C" : "n/a");
            if (!v.HasValue && note.Length > 0) tip += ", " + note;
            if (label == "CPU" && coolant > 0) tip += "\nWater " + coolant + " °C";
            ni.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }

        static void UpdateIcons()
        {
            try
            {
                var c = Sensors.Cpu(); var g = Sensors.Gpu();
                SetIcon(cpuIcon, "CPU", c, Sensors.CpuNote);
                SetIcon(gpuIcon, "GPU", g.HasValue ? (double?)g.Value : null, "");
            }
            catch (Exception e) { Log.W("tray: " + e.Message); }
        }

        static void OpenUi()
        {
            try
            {
                if (web == null) { web = new WebUi(); web.Start(); }
                Process.Start(new ProcessStartInfo("http://localhost:" + UiPort + "/") { UseShellExecute = true });
            }
            catch (Exception e) { Log.W("ui: " + e.Message); }
        }

        static void StopPlay()
        {
            stopping = true;
            if (playThread != null) playThread.Join(5000);
        }

        static void Restart()
        {
            StopPlay();
            Process.Start(new ProcessStartInfo(TrayExe, "--wait " + Process.GetCurrentProcess().Id + (web != null ? "" : "")) { WorkingDirectory = BinDir, UseShellExecute = false });
            Quit();
        }

        static void Quit()
        {
            StopPlay();
            if (web != null) web.Stop();
            cpuIcon.Visible = false; gpuIcon.Visible = false;
            System.Windows.Forms.Application.Exit();
        }

        // ------------------------------------------------------------ local web UI (localhost only)
        class WebUi
        {
            HttpListener http;

            public void Start()
            {
                http = new HttpListener();
                http.Prefixes.Add("http://localhost:" + UiPort + "/");
                http.Start();
                new Thread(Loop) { IsBackground = true }.Start();
            }

            public void Stop() { try { http.Stop(); } catch { } }

            void Loop()
            {
                while (http.IsListening)
                {
                    HttpListenerContext c;
                    try { c = http.GetContext(); } catch { return; }
                    ThreadPool.QueueUserWorkItem(_ => { try { Handle(c); } catch (Exception e) { Log.W("ui: " + e.Message); } finally { try { c.Response.Close(); } catch { } } });
                }
            }

            static byte[] Res(string name)
            {
                using (var s = typeof(Program).Assembly.GetManifestResourceStream(name))
                {
                    if (s == null) return null;
                    var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
                }
            }

            static void Send(HttpListenerResponse r, int code, string type, byte[] body)
            {
                r.StatusCode = code; r.ContentType = type;
                r.Headers["Cache-Control"] = "no-store";
                r.Headers["X-Content-Type-Options"] = "nosniff";
                r.ContentLength64 = body.Length;
                r.OutputStream.Write(body, 0, body.Length);
            }

            static void Text(HttpListenerResponse r, int code, string type, string s) { Send(r, code, type, Encoding.UTF8.GetBytes(s)); }

            void Handle(HttpListenerContext c)
            {
                var q = c.Request; var r = c.Response;
                // only this machine, only this origin (blocks DNS rebinding and foreign websites)
                string host = (q.Headers["Host"] ?? "").ToLowerInvariant();
                if (host != "localhost:" + UiPort && host != "127.0.0.1:" + UiPort) { Text(r, 403, "text/plain", "forbidden"); return; }
                string path = q.Url.AbsolutePath;

                if (q.HttpMethod == "GET" && (path == "/" || path == "/index.html")) { Send(r, 200, "text/html; charset=utf-8", Res("ui.html")); return; }
                if (q.HttpMethod == "GET" && path.StartsWith("/fonts/"))
                {
                    var b = Res("font." + Path.GetFileName(path));
                    if (b == null) { Text(r, 404, "text/plain", "not found"); return; }
                    r.Headers["Cache-Control"] = "max-age=86400";
                    r.ContentType = "font/woff2"; r.ContentLength64 = b.Length; r.OutputStream.Write(b, 0, b.Length); return;
                }
                if (q.HttpMethod == "GET" && path == "/api/state") { Text(r, 200, "application/json", Json(State(true))); return; }
                if (q.HttpMethod == "GET" && path == "/api/thumb")
                {
                    string dir = q.QueryString["dir"] ?? "";
                    int fr; int.TryParse(q.QueryString["f"] ?? "0", out fr); // position 0..999 in the video
                    var cfg = Cfg.Load();
                    bool known = Media(cfg).Any(m => string.Equals(m.pump, dir, StringComparison.OrdinalIgnoreCase) || string.Equals(m.fan, dir, StringComparison.OrdinalIgnoreCase))
                              || cfg.Any(kv => kv.Value.Split(';').Any(x => string.Equals(x.Trim(), dir, StringComparison.OrdinalIgnoreCase)));
                    if (!known || !Directory.Exists(dir)) { Text(r, 404, "text/plain", "not found"); return; }
                    var files = Directory.GetFiles(dir, "*.jpg").OrderBy(x => x).ToArray();
                    if (files.Length == 0) { Text(r, 404, "text/plain", "empty"); return; }
                    var jpg = File.ReadAllBytes(files[Math.Min(files.Length - 1, Math.Abs(fr) % 1000 * files.Length / 1000)]);
                    r.StatusCode = 200; r.ContentType = "image/jpeg"; r.Headers["Cache-Control"] = "max-age=3600";
                    r.ContentLength64 = jpg.Length; r.OutputStream.Write(jpg, 0, jpg.Length);
                    return;
                }
                if (q.HttpMethod == "POST")
                {
                    // custom header: a foreign website cannot send it without a CORS preflight, which we never allow
                    if (q.Headers["X-LianLiCtl"] != "1") { Text(r, 403, "text/plain", "forbidden"); return; }
                    if (path == "/api/config")
                    {
                        string body; using (var sr = new StreamReader(q.InputStream, Encoding.UTF8)) body = sr.ReadToEnd();
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                        var l = Cfg.Load();
                        foreach (var kv in d) Cfg.Set(l, kv.Key, kv.Value == null ? null : Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture));
                        Cfg.Save(l);
                        Text(r, 200, "application/json", "{\"ok\":true}");
                        return;
                    }
                    if (path == "/api/apply")
                    {
                        Text(r, 200, "application/json", "{\"ok\":true}");
                        r.Close();
                        Signal("Local\\LianLiCtlApply");
                        return;
                    }
                }
                Text(r, 404, "text/plain", "not found");
            }
        }
#endif
    }
}
