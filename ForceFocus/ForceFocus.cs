// Force Focus - locks you into one window for a chosen amount of active time.
// Build: see build.ps1 (uses the C# compiler that ships with Windows / .NET Framework 4.x).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ForceFocus
{
    // ------------------------------------------------------------------ paths & logging
    static class Paths
    {
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForceFocus");
        public static readonly string Log = Path.Combine(Dir, "focus.log");
        public static readonly string State = Path.Combine(Dir, "session.state");
        public const string KioskMarker = "KioskProfile-";
    }

    static class Logger
    {
        static readonly object gate = new object();
        public static void Write(string msg)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Paths.Dir);
                    File.AppendAllText(Paths.Log,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ persisted session state
    class State
    {
        public Dictionary<string, string> D = new Dictionary<string, string>();

        public string Get(string k) { string v; return D.TryGetValue(k, out v) ? v : ""; }
        public void Set(string k, string v) { D[k] = v ?? ""; }
        public long GetLong(string k) { long v; return long.TryParse(Get(k), out v) ? v : 0; }
        public bool GetBool(string k) { return Get(k) == "1"; }
        public void SetBool(string k, bool b) { Set(k, b ? "1" : "0"); }

        public static State Load()
        {
            if (!File.Exists(Paths.State)) return null;
            var s = new State();
            foreach (var line in File.ReadAllLines(Paths.State, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i > 0) s.D[line.Substring(0, i)] = Unescape(line.Substring(i + 1));
            }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Paths.Dir);
            var sb = new StringBuilder();
            foreach (var kv in D) sb.Append(kv.Key).Append('=').Append(Escape(kv.Value)).Append("\r\n");
            string tmp = Paths.State + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
            if (File.Exists(Paths.State)) File.Replace(tmp, Paths.State, null);
            else File.Move(tmp, Paths.State);
        }

        static string Escape(string s) { return s.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n"); }
        static string Unescape(string s)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    sb.Append(n == 'n' ? '\n' : n == 'r' ? '\r' : n);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    // ------------------------------------------------------------------ Win32
    static class N
    {
        public const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
        public const long WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000, WS_SYSMENU = 0x00080000,
            WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
        public const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000,
            WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20;
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20, SWP_SHOWWINDOW = 0x40;
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1), HWND_NOTOPMOST = new IntPtr(-2);
        public const int SW_HIDE = 0, SW_SHOW = 5, SW_RESTORE = 9;
        public const uint GA_ROOTOWNER = 3, GW_OWNER = 4;
        public const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT min, max; public RECT normal; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }

        public delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
        public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool GetMonitorInfo(IntPtr hmon, ref MONITORINFO mi);
        [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
        [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT wp);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr l);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int val, int size);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc fn, IntPtr hMod, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string n);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
        [DllImport("kernel32.dll")] public static extern bool QueryUnbiasedInterruptTime(out ulong t);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int GetApplicationUserModelId(IntPtr h, ref int len, StringBuilder sb);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        // Milliseconds of time the machine has been awake (sleep/hibernate excluded).
        public static ulong AwakeMs() { ulong t; QueryUnbiasedInterruptTime(out t); return t / 10000; }
    }

    // ------------------------------------------------------------------ window helpers
    static class Win
    {
        static readonly string[] NonLockableClasses = {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow", "#32768" };
        static readonly string[] NonLockableProcesses = {
            "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp", "LockApp", "ForceFocus" };

        public static string Text(IntPtr h) { var sb = new StringBuilder(512); N.GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
        public static string Class(IntPtr h) { var sb = new StringBuilder(256); N.GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
        public static uint Pid(IntPtr h) { uint p; N.GetWindowThreadProcessId(h, out p); return p; }

        public static string ProcessName(uint pid)
        {
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return ""; }
        }

        public static string ProcessPath(uint pid)
        {
            IntPtr hp = N.OpenProcess(0x1000, false, pid);
            if (hp == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                return N.QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { N.CloseHandle(hp); }
        }

        public static string Aumid(uint pid)
        {
            IntPtr hp = N.OpenProcess(0x1000, false, pid);
            if (hp == IntPtr.Zero) return "";
            try
            {
                int len = 0;
                N.GetApplicationUserModelId(hp, ref len, null);
                if (len <= 0) return "";
                var sb = new StringBuilder(len);
                return N.GetApplicationUserModelId(hp, ref len, sb) == 0 ? sb.ToString() : "";
            }
            catch { return ""; }
            finally { N.CloseHandle(hp); }
        }

        public static string CommandLineOf(uint pid)
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                    foreach (ManagementObject o in s.Get()) return (o["CommandLine"] as string) ?? "";
            }
            catch { }
            return "";
        }

        public static HashSet<uint> KioskPids(string processName)
        {
            var set = new HashSet<uint>();
            try
            {
                string q = "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='" + processName.Replace("'", "") + ".exe'";
                using (var s = new ManagementObjectSearcher(q))
                    foreach (ManagementObject o in s.Get())
                    {
                        string cl = o["CommandLine"] as string;
                        if (cl != null && cl.IndexOf(Paths.KioskMarker, StringComparison.OrdinalIgnoreCase) >= 0)
                            set.Add(Convert.ToUInt32(o["ProcessId"]));
                    }
            }
            catch { }
            return set;
        }

        public static List<IntPtr> TopLevelWindows()
        {
            var list = new List<IntPtr>();
            N.EnumWindows((h, l) => { list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        public static List<IntPtr> ByClass(params string[] classes)
        {
            return TopLevelWindows().Where(h => classes.Contains(Class(h))).ToList();
        }

        public static bool IsCloaked(IntPtr h)
        {
            int v; return N.DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0;
        }

        // For UWP apps the visible frame belongs to ApplicationFrameHost; the real app owns a child CoreWindow.
        public static uint UwpChildPid(IntPtr frame)
        {
            uint framePid = Pid(frame), found = 0;
            N.EnumChildWindows(frame, (c, l) =>
            {
                if (Class(c) == "Windows.UI.Core.CoreWindow")
                {
                    uint p = Pid(c);
                    if (p != framePid) { found = p; return false; }
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static uint EffectivePid(IntPtr h)
        {
            if (Class(h) == "ApplicationFrameWindow") { uint c = UwpChildPid(h); if (c != 0) return c; }
            return Pid(h);
        }

        public static bool IsLockable(IntPtr h)
        {
            if (h == IntPtr.Zero || !N.IsWindowVisible(h)) return false;
            if (NonLockableClasses.Contains(Class(h))) return false;
            uint pid = Pid(h);
            if (pid == (uint)Process.GetCurrentProcess().Id) return false;
            return !NonLockableProcesses.Contains(ProcessName(pid), StringComparer.OrdinalIgnoreCase);
        }

        public static bool IsCandidate(IntPtr h)
        {
            if (!N.IsWindowVisible(h) || IsCloaked(h)) return false;
            if (N.GetWindow(h, N.GW_OWNER) != IntPtr.Zero) return false;
            if (NonLockableClasses.Contains(Class(h))) return false;
            if (N.IsIconic(h)) return true;
            N.RECT r; N.GetWindowRect(h, out r);
            return (r.Right - r.Left) >= 200 && (r.Bottom - r.Top) >= 150;
        }

        public static N.RECT MonitorRect(IntPtr h)
        {
            var mi = new N.MONITORINFO(); mi.cbSize = Marshal.SizeOf(typeof(N.MONITORINFO));
            N.GetMonitorInfo(N.MonitorFromWindow(h, 2), ref mi);
            return mi.rcMonitor;
        }

        public static string Describe(IntPtr h)
        {
            return "'" + Text(h) + "' [" + Class(h) + "] (" + ProcessName(Pid(h)) + ")";
        }

        public static string BrowserKind(string processName)
        {
            switch (processName.ToLowerInvariant())
            {
                case "chrome": case "brave": case "vivaldi": case "chromium": return "chromium";
                case "msedge": return "edge";
                case "firefox": return "firefox";
                default: return "";
            }
        }

        // Reads the address bar through UI Automation (with a timeout, since it can be slow).
        public static string BrowserUrl(IntPtr h)
        {
            string result = "";
            var t = new Thread(() =>
            {
                try
                {
                    var root = AutomationElement.FromHandle(h);
                    var edit = root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                    object p;
                    if (edit != null && edit.TryGetCurrentPattern(ValuePattern.Pattern, out p))
                        result = ((ValuePattern)p).Current.Value ?? "";
                }
                catch { }
            });
            t.IsBackground = true; t.Start(); t.Join(8000);
            string url = (result ?? "").Trim();
            if (url == "" || url.Contains(" ")) return "";
            if (!url.Contains("://") && !url.StartsWith("about:") && !url.StartsWith("chrome:") && !url.StartsWith("edge:"))
                url = "https://" + url;
            return url;
        }

        public static void ShowTaskbars()
        {
            foreach (var h in ByClass("Shell_TrayWnd", "Shell_SecondaryTrayWnd")) N.ShowWindow(h, N.SW_SHOW);
        }
    }

    // ------------------------------------------------------------------ URL guard for the kiosk browser (Chromium-based only)
    // The kiosk browser is launched with --remote-debugging-port=0 on its own profile; Chrome writes the chosen
    // port to <profile>\DevToolsActivePort. We list the open tabs over HTTP and, for any tab showing a page outside
    // the allowed site, send Page.navigate over the tab's WebSocket to return it to the last allowed page.
    static class UrlGuard
    {
        static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static readonly string[] SecondLevel = { "co", "com", "org", "net", "ac", "gov", "edu", "or", "ne", "go", "gob", "nic" };
        static bool connected, warned;

        // "https://www.khanacademy.org/math" -> "khanacademy.org"; "https://x.bbc.co.uk" -> "bbc.co.uk". "" if not http(s).
        public static string RegistrableDomain(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out u)) return "";
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return "";
            string host = u.Host.ToLowerInvariant().TrimEnd('.');
            if (u.HostNameType != UriHostNameType.Dns) return host;
            var parts = host.Split('.');
            if (parts.Length <= 2) return host;
            int take = (parts[parts.Length - 1].Length == 2 && SecondLevel.Contains(parts[parts.Length - 2])) ? 3 : 2;
            return string.Join(".", parts.Skip(parts.Length - take));
        }

        public static bool IsAllowed(string url, string domain)
        {
            if (url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)) url = url.Substring(5);
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u)) return false;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
            string host = u.Host.ToLowerInvariant().TrimEnd('.');
            return host == domain || host.EndsWith("." + domain);
        }

        // Transient/error pages: neither allowed nor a violation (e.g. the offline page of the allowed site).
        static bool IsNeutral(string url)
        {
            return url == "" || url == "about:blank" || url.StartsWith("chrome-error:", StringComparison.OrdinalIgnoreCase);
        }

        // Returns the newest allowed URL seen (to remember as "last allowed"), or null if none / browser unreachable.
        public static string Check(string profileDir, string domain, string lastAllowed)
        {
            int port = ReadPort(profileDir);
            object[] list = null;
            if (port > 0)
            {
                try { list = Json.DeserializeObject(HttpGet("http://127.0.0.1:" + port + "/json/list")) as object[]; }
                catch { list = null; }
            }
            if (list == null)
            {
                if (!warned) { warned = true; Logger.Write("URL guard: kiosk browser not reachable yet (will keep trying)."); }
                connected = false;
                return null;
            }
            if (!connected) { connected = true; warned = false; Logger.Write("URL guard: watching kiosk browser, only " + domain + " allowed."); }

            var pages = list.OfType<Dictionary<string, object>>().Where(d => Str(d, "type") == "page").ToList();
            string newest = null;
            foreach (var p in pages)   // Chrome lists the most recently active tab first
            {
                string url = Str(p, "url");
                if (IsAllowed(url, domain)) { newest = url; break; }
            }
            string back = newest ?? lastAllowed;
            foreach (var p in pages)
            {
                string url = Str(p, "url");
                if (IsAllowed(url, domain) || IsNeutral(url)) continue;
                string ws = Str(p, "webSocketDebuggerUrl");
                bool ok = ws != "" && Navigate(ws, back);
                Logger.Write("URL guard: blocked " + url + (ok ? "  ->  returned to " + back : "  (could not navigate back, will retry)"));
            }
            return newest;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        static int ReadPort(string profileDir)
        {
            try
            {
                using (var fs = new FileStream(Path.Combine(profileDir, "DevToolsActivePort"), FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(fs))
                {
                    int port; return int.TryParse((r.ReadLine() ?? "").Trim(), out port) ? port : 0;
                }
            }
            catch { return 0; }
        }

        static string HttpGet(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = 3000;
            req.ReadWriteTimeout = 3000;
            using (var resp = req.GetResponse())
            using (var r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return r.ReadToEnd();
        }

        static bool Navigate(string wsUrl, string url)
        {
            try
            {
                using (var ws = new ClientWebSocket())
                using (var cts = new CancellationTokenSource(5000))
                {
                    ws.ConnectAsync(new Uri(wsUrl), cts.Token).Wait();
                    string msg = Json.Serialize(new Dictionary<string, object> {
                        { "id", 1 }, { "method", "Page.navigate" },
                        { "params", new Dictionary<string, object> { { "url", url } } } });
                    var bytes = Encoding.UTF8.GetBytes(msg);
                    ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token).Wait();
                    var buf = new byte[16384];
                    var acc = new MemoryStream();
                    while (true)
                    {
                        var res = ws.ReceiveAsync(new ArraySegment<byte>(buf), cts.Token).Result;
                        if (res.MessageType == WebSocketMessageType.Close) return false;
                        acc.Write(buf, 0, res.Count);
                        if (!res.EndOfMessage) continue;
                        string reply = Encoding.UTF8.GetString(acc.ToArray());
                        acc.SetLength(0);
                        var d = Json.DeserializeObject(reply) as Dictionary<string, object>;
                        if (d != null && Str(d, "id") == "1")
                        {
                            try { ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None).Wait(1000); } catch { }
                            return !d.ContainsKey("error");
                        }
                    }
                }
            }
            catch { return false; }
        }
    }

    // ------------------------------------------------------------------ registry policies (HKCU, no admin needed)
    static class Policies
    {
        const string Sys = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
        const string Exp = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        static readonly string[][] Items = {
            new[] { Sys, "DisableTaskMgr" },          // Task Manager (also greys it out on Ctrl+Alt+Del)
            new[] { Sys, "DisableLockWorkstation" },  // Win+L and "Lock" on Ctrl+Alt+Del
            new[] { Sys, "DisableChangePassword" },   // "Change a password" on Ctrl+Alt+Del
            new[] { Exp, "NoLogoff" },                // "Sign out"
            new[] { Exp, "NoClose" },                 // Shut down / Restart entries in menus
        };
        static string Key(string[] it) { return "pol." + (it[0] == Sys ? "System." : "Explorer.") + it[1]; }

        public static void Apply(State st)
        {
            if (!st.GetBool("PoliciesSaved"))
            {
                foreach (var it in Items)
                {
                    object v = null;
                    try { using (var k = Registry.CurrentUser.OpenSubKey(it[0])) if (k != null) v = k.GetValue(it[1]); } catch { }
                    st.Set(Key(it), v == null ? "absent" : v.ToString());
                }
                st.SetBool("PoliciesSaved", true);
                st.Save();
            }
            foreach (var it in Items)
            {
                try { using (var k = Registry.CurrentUser.CreateSubKey(it[0])) k.SetValue(it[1], 1, RegistryValueKind.DWord); }
                catch (Exception ex) { Logger.Write("WARNING: could not set policy " + it[1] + ": " + ex.Message); }
            }
        }

        public static void Restore(State st)
        {
            if (!st.GetBool("PoliciesSaved")) return;
            foreach (var it in Items)
            {
                try
                {
                    string orig = st.Get(Key(it));
                    using (var k = Registry.CurrentUser.CreateSubKey(it[0]))
                    {
                        int n;
                        if (orig == "absent" || orig == "" || !int.TryParse(orig, out n)) k.DeleteValue(it[1], false);
                        else k.SetValue(it[1], n, RegistryValueKind.DWord);
                    }
                }
                catch (Exception ex) { Logger.Write("WARNING: could not restore policy " + it[1] + ": " + ex.Message); }
            }
            st.SetBool("PoliciesSaved", false);
        }
    }

    // ------------------------------------------------------------------ keyboard blocking (own thread so the hook never times out)
    static class KeyBlocker
    {
        public static volatile bool BrowserMode;
        static IntPtr hook;
        static uint threadId;
        static readonly N.LowLevelKeyboardProc proc = Callback;
        const uint WM_QUIT = 0x12, WM_REINSTALL = 0x8001;

        public static void Start()
        {
            var ready = new ManualResetEvent(false);
            var t = new Thread(() =>
            {
                threadId = N.GetCurrentThreadId();
                hook = N.SetWindowsHookEx(13, proc, N.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) Logger.Write("WARNING: keyboard hook failed, error " + Marshal.GetLastWin32Error());
                ready.Set();
                N.MSG msg;
                while (N.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    if (msg.message == WM_REINSTALL)
                    {
                        // Windows silently drops slow hooks; reinstalling periodically guarantees we stay active.
                        IntPtr nh = N.SetWindowsHookEx(13, proc, N.GetModuleHandle(null), 0);
                        if (nh != IntPtr.Zero) { N.UnhookWindowsHookEx(hook); hook = nh; }
                    }
                }
                N.UnhookWindowsHookEx(hook);
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.Highest;
            t.Start();
            ready.WaitOne(3000);
        }

        public static void Refresh() { if (threadId != 0) N.PostThreadMessage(threadId, WM_REINSTALL, IntPtr.Zero, IntPtr.Zero); }
        public static void Stop() { if (threadId != 0) N.PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); }

        static IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var k = (N.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(N.KBDLLHOOKSTRUCT));
                if (ShouldBlock(k.vkCode, (k.flags & 0x20) != 0)) return (IntPtr)1;
            }
            return N.CallNextHookEx(hook, nCode, wParam, lParam);
        }

        static bool Down(int vk) { return (N.GetAsyncKeyState(vk) & 0x8000) != 0; }

        static bool ShouldBlock(uint vk, bool alt)
        {
            bool ctrl = Down(0x11), shift = Down(0x10);

            // Everywhere: Windows key (and therefore every Win+X shortcut), app switching, closing, task manager.
            if (vk == 0x5B || vk == 0x5C) return true;                       // LWin / RWin
            if (alt && (vk == 0x09 || vk == 0x1B || vk == 0x73 || vk == 0x20)) return true; // Alt+Tab/Esc/F4/Space
            if (ctrl && vk == 0x1B) return true;                              // Ctrl+Esc, Ctrl+Shift+Esc

            if (!BrowserMode) return false;

            // Browsers: anything that opens/switches/closes tabs or windows, or reaches the address bar / menus.
            if (vk == 0x7A || vk == 0x7B || vk == 0x75 || vk == 0x79) return true; // F11 F12 F6 F10
            if (alt && !shift && (vk == 0x44 || vk == 0x24 || vk == 0x46 || vk == 0x45)) return true; // Alt+D/Home/F/E
            if (ctrl)
            {
                if (vk == 0x09 || vk == 0x21 || vk == 0x22 || vk == 0x73) return true; // Tab, PgUp, PgDn, F4
                if (vk >= 0x31 && vk <= 0x39) return true;                         // Ctrl+1..9
                switch ((char)vk)
                {
                    case 'T': case 'N': case 'W': case 'L': case 'H': case 'J': case 'O': case 'D': case 'Q':
                        return true;
                }
                if (shift)
                {
                    if (vk == 0x2E) return true; // Ctrl+Shift+Delete
                    switch ((char)vk) { case 'I': case 'A': case 'B': case 'M': return true; }
                }
            }
            return false;
        }
    }

    // ------------------------------------------------------------------ helper windows
    class BlockerForm : Form
    {
        readonly Label lbl;
        public BlockerForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            TopMost = true;
            lbl = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.FromArgb(150, 150, 150), Font = new Font("Segoe UI", 22f)
            };
            Controls.Add(lbl);
        }
        public Rectangle Target;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= N.WS_EX_NOACTIVATE | N.WS_EX_TOOLWINDOW | N.WS_EX_TOPMOST; return cp; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == N.WM_MOUSEACTIVATE) { m.Result = (IntPtr)N.MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }
        public void SetText(string s) { if (lbl.Text != s) lbl.Text = s; }
    }

    class OverlayForm : Form
    {
        readonly Label lbl;
        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(200, 40);
            BackColor = Color.FromArgb(25, 25, 25);
            ShowInTaskbar = false;
            TopMost = true;
            Opacity = 0.75;
            lbl = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White, Font = new Font("Segoe UI", 12f, FontStyle.Bold)
            };
            Controls.Add(lbl);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= N.WS_EX_NOACTIVATE | N.WS_EX_TOOLWINDOW | N.WS_EX_TOPMOST | N.WS_EX_LAYERED | N.WS_EX_TRANSPARENT;
                return cp;
            }
        }
        public void SetText(string s) { if (lbl.Text != s) lbl.Text = s; }
    }

    // ------------------------------------------------------------------ the lock itself
    class Session
    {
        readonly State st;
        IntPtr target;
        uint targetPid;
        bool haveOrig;
        IntPtr origStyle;
        N.WINDOWPLACEMENT origPlacement;
        readonly List<BlockerForm> blockers = new List<BlockerForm>();
        OverlayForm overlay;
        System.Windows.Forms.Timer timer;
        ulong lastTick, lastSave, lastBeat, lastFind, lastLaunch, lastStack, lastSlow, lastFs, lastBlockLog, lastHook;
        bool launchedOnce, finished;
        ulong lastUrlCheck;
        int urlCheckBusy;
        readonly object urlLock = new object();
        string pendingLastAllowed;

        bool Kiosk { get { return st.GetBool("Kiosk"); } }
        bool UrlGuardOn
        {
            get { return Kiosk && st.Get("BrowserKind") != "firefox" && st.Get("AllowedDomain") != ""; }
        }
        string KioskProfileDir { get { return Path.Combine(Paths.Dir, Paths.KioskMarker + st.Get("ProcessName")); } }
        bool SameProcessAllowed
        {
            get
            {
                return !st.GetBool("IsBrowser") && !st.GetBool("IsUwp") &&
                    !st.Get("ProcessName").Equals("explorer", StringComparison.OrdinalIgnoreCase);
            }
        }

        public Session(State s) { st = s; }

        public void Start(IntPtr initialTarget)
        {
            if (Kiosk && st.Get("BrowserKind") != "firefox" && st.Get("AllowedDomain") == "")
                st.Set("AllowedDomain", UrlGuard.RegistrableDomain(st.Get("Url")));   // sessions saved by older builds
            Policies.Apply(st);
            st.SetBool("Active", true);
            st.Save();
            KeyBlocker.BrowserMode = st.GetBool("IsBrowser");
            KeyBlocker.Start();
            BuildBlockers();
            overlay = new OverlayForm();
            overlay.Show();

            ulong now = N.AwakeMs();
            lastTick = lastSave = lastBeat = lastHook = now;
            if (initialTarget != IntPtr.Zero && !Kiosk && N.IsWindow(initialTarget)) Adopt(initialTarget);

            timer = new System.Windows.Forms.Timer { Interval = 200 };
            timer.Tick += (s, e) => SafeTick();
            timer.Start();
            SafeTick();
        }

        void SafeTick()
        {
            try { Tick(); }
            catch (Exception ex) { Logger.Write("ERROR in tick: " + ex); }
        }

        void Tick()
        {
            if (finished) return;
            ulong now = N.AwakeMs();
            long delta = (long)(now - lastTick);
            lastTick = now;
            long rem = st.GetLong("RemainingMs") - delta;
            st.Set("RemainingMs", rem.ToString());
            if (rem <= 0) { Finish(); return; }

            lock (urlLock)
            {
                if (pendingLastAllowed != null) { st.Set("LastAllowedUrl", pendingLastAllowed); pendingLastAllowed = null; }
            }

            if (now - lastSave >= 5000) { lastSave = now; Save(); }
            if (now - lastBeat >= 60000) { lastBeat = now; Logger.Write("Heartbeat: " + Fmt(rem) + " remaining, locked to " + DescribeTarget()); }
            if (now - lastHook >= 30000) { lastHook = now; KeyBlocker.Refresh(); }
            if (now - lastSlow >= 1000) { lastSlow = now; HideTaskbars(); EnsureBlockerLayout(); }

            if (target != IntPtr.Zero && (!N.IsWindow(target) || !N.IsWindowVisible(target)))
            {
                Logger.Write("Locked window disappeared (closed, crashed or hidden). Restoring it...");
                target = IntPtr.Zero; haveOrig = false;
            }
            if (target == IntPtr.Zero) Reacquire(now);

            UpdateTexts(rem);
            if (target == IntPtr.Zero) { StackBlockers(); return; }
            Enforce(now);
            MaybeCheckUrl(now);
        }

        // Every 5 seconds, off the UI thread so the lock never stalls.
        void MaybeCheckUrl(ulong now)
        {
            if (!UrlGuardOn || now - lastUrlCheck < 5000) return;
            if (Interlocked.CompareExchange(ref urlCheckBusy, 1, 0) != 0) return;
            lastUrlCheck = now;
            string prof = KioskProfileDir, domain = st.Get("AllowedDomain"), last = st.Get("LastAllowedUrl");
            if (last == "") last = st.Get("Url");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string newest = UrlGuard.Check(prof, domain, last);
                    if (newest != null) lock (urlLock) pendingLastAllowed = newest;
                }
                catch (Exception ex) { Logger.Write("URL guard error: " + ex.Message); }
                finally { Interlocked.Exchange(ref urlCheckBusy, 0); }
            });
        }

        void Save()
        {
            try { st.Save(); } catch (Exception ex) { Logger.Write("WARNING: could not save state: " + ex.Message); }
        }

        // ---- finding / relaunching the locked window
        void Reacquire(ulong now)
        {
            if (now - lastFind < 1000) return;
            lastFind = now;
            IntPtr h = FindTarget();
            if (h != IntPtr.Zero)
            {
                Adopt(h);
                Logger.Write("Locked to window: " + Win.Describe(h));
                return;
            }
            if (!launchedOnce || now - lastLaunch >= 30000)
            {
                launchedOnce = true; lastLaunch = now;
                Launch();
            }
        }

        IntPtr FindTarget()
        {
            string name = st.Get("ProcessName"), title = st.Get("Title");
            HashSet<uint> kioskPids = Kiosk ? Win.KioskPids(name) : null;
            if (kioskPids != null && kioskPids.Count == 0) return IntPtr.Zero;
            uint own = (uint)Process.GetCurrentProcess().Id;
            var names = new Dictionary<uint, string>();
            IntPtr best = IntPtr.Zero; long bestScore = -1;
            foreach (var h in Win.TopLevelWindows())
            {
                if (!Win.IsCandidate(h)) continue;
                uint pid = Win.EffectivePid(h);
                if (pid == own) continue;
                if (Kiosk) { if (!kioskPids.Contains(pid)) continue; }
                else
                {
                    string n;
                    if (!names.TryGetValue(pid, out n)) { n = Win.ProcessName(pid); names[pid] = n; }
                    if (!n.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                }
                N.RECT r; N.GetWindowRect(h, out r);
                long score = Math.Min((long)(r.Right - r.Left) * (r.Bottom - r.Top), 100000000L);
                if (Win.Text(h) == title) score += 1000000000L;
                if (score > bestScore) { bestScore = score; best = h; }
            }
            return best;
        }

        void Launch()
        {
            string exe = st.Get("ExePath");
            try
            {
                if (Kiosk)
                {
                    string prof = KioskProfileDir;
                    Directory.CreateDirectory(prof);
                    // After a restart/crash, reopen on the last allowed page rather than the original one.
                    string startUrl = st.Get("LastAllowedUrl");
                    if (startUrl == "") startUrl = st.Get("Url");
                    string url = Q(startUrl), kind = st.Get("BrowserKind"), args;
                    string debug = UrlGuardOn ? " --remote-debugging-port=0" : "";
                    if (kind == "firefox") args = "-kiosk -no-remote -profile " + Q(prof) + " " + url;
                    else if (kind == "edge") args = "--kiosk " + url + " --edge-kiosk-type=fullscreen --no-first-run --user-data-dir=" + Q(prof) + debug;
                    else args = "--kiosk --no-first-run --no-default-browser-check --user-data-dir=" + Q(prof) + debug + " " + url;
                    StartProcess(exe, args);
                    Logger.Write("Launched kiosk browser: " + exe + " " + args);
                }
                else if (st.GetBool("IsUwp"))
                {
                    Process.Start("explorer.exe", "shell:AppsFolder\\" + st.Get("Aumid"));
                    Logger.Write("Launched store app: " + st.Get("Aumid"));
                }
                else
                {
                    string args = ArgsFromCommandLine(st.Get("CommandLine"));
                    StartProcess(exe, args);
                    Logger.Write("Launched app: " + exe + " " + args);
                }
            }
            catch (Exception ex) { Logger.Write("Launch failed (will retry in 30s): " + ex.Message); }
        }

        static string Q(string s) { return "\"" + s.Replace("\"", "") + "\""; }

        static void StartProcess(string file, string args)
        {
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = false };
            try { psi.WorkingDirectory = Path.GetDirectoryName(file); } catch { }
            Process.Start(psi);
        }

        static string ArgsFromCommandLine(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd == "") return "";
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                return end < 0 ? "" : cmd.Substring(end + 1).Trim();
            }
            int sp = cmd.IndexOf(' ');
            return sp < 0 ? "" : cmd.Substring(sp + 1).Trim();
        }

        // ---- keeping it in front
        void Adopt(IntPtr h)
        {
            target = h;
            targetPid = Win.Pid(h);
            if (!Kiosk)
            {
                origStyle = N.GetWindowLongPtr(h, N.GWL_STYLE);
                origPlacement = new N.WINDOWPLACEMENT();
                origPlacement.length = Marshal.SizeOf(typeof(N.WINDOWPLACEMENT));
                haveOrig = N.GetWindowPlacement(h, ref origPlacement);
                MakeFullscreen(true);
            }
            if (N.IsIconic(h)) N.ShowWindow(h, N.SW_RESTORE);
            ForceForeground(h);
            RaiseTarget();
        }

        bool IsAllowed(IntPtr fg)
        {
            if (fg == IntPtr.Zero) return false;
            if (fg == target) return true;
            if (N.GetAncestor(fg, N.GA_ROOTOWNER) == target) return true;   // dialogs owned by the locked window
            if (SameProcessAllowed && Win.Pid(fg) == targetPid) return true;  // other windows of the same app
            return false;
        }

        void Enforce(ulong now)
        {
            IntPtr fg = N.GetForegroundWindow();
            if (!IsAllowed(fg))
            {
                if (fg != IntPtr.Zero && now - lastBlockLog >= 3000)
                {
                    lastBlockLog = now;
                    Logger.Write("Blocked switch to " + Win.Describe(fg));
                }
                if (N.IsIconic(target)) N.ShowWindow(target, N.SW_RESTORE);
                ForceForeground(target);
                RaiseTarget();
            }
            else if (fg != target)
            {
                // A same-app window that isn't owned by the target would sit below it; lift it.
                long ex = N.GetWindowLongPtr(fg, N.GWL_EXSTYLE).ToInt64();
                if ((ex & N.WS_EX_TOPMOST) == 0 && N.GetAncestor(fg, N.GA_ROOTOWNER) != target)
                    N.SetWindowPos(fg, N.HWND_TOPMOST, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
            }
            if (N.IsIconic(target)) N.ShowWindow(target, N.SW_RESTORE);
            if (!Kiosk && now - lastFs >= 1000) { lastFs = now; MakeFullscreen(false); }
            if (now - lastStack >= 2000) { lastStack = now; StackBlockers(); }
        }

        static void ForceForeground(IntPtr h)
        {
            IntPtr fg = N.GetForegroundWindow();
            uint dummy;
            uint fgThread = fg == IntPtr.Zero ? 0 : N.GetWindowThreadProcessId(fg, out dummy);
            uint cur = N.GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != cur && N.AttachThreadInput(cur, fgThread, true);
            N.BringWindowToTop(h);
            N.SetForegroundWindow(h);
            if (attached) N.AttachThreadInput(cur, fgThread, false);
            if (N.GetForegroundWindow() != h)
            {
                // Windows only lets the process that produced the last input change focus: produce some harmless input.
                N.keybd_event(0x87, 0, 0, UIntPtr.Zero);       // F24 down
                N.keybd_event(0x87, 0, 2, UIntPtr.Zero);       // F24 up
                N.SetForegroundWindow(h);
            }
        }

        void RaiseTarget()
        {
            N.SetWindowPos(target, N.HWND_TOPMOST, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
            StackBlockers();
        }

        void MakeFullscreen(bool force)
        {
            N.RECT m = Win.MonitorRect(target);
            long style = N.GetWindowLongPtr(target, N.GWL_STYLE).ToInt64();
            long want = style & ~(N.WS_CAPTION | N.WS_THICKFRAME | N.WS_SYSMENU | N.WS_MINIMIZEBOX | N.WS_MAXIMIZEBOX);
            bool changed = false;
            if (want != style) { N.SetWindowLongPtr(target, N.GWL_STYLE, new IntPtr(want)); changed = true; }
            if (N.IsZoomed(target) || N.IsIconic(target)) { N.ShowWindow(target, N.SW_RESTORE); changed = true; }
            N.RECT r; N.GetWindowRect(target, out r);
            bool wrongRect = r.Left != m.Left || r.Top != m.Top || r.Right != m.Right || r.Bottom != m.Bottom;
            if (force || changed || wrongRect)
            {
                N.SetWindowPos(target, N.HWND_TOPMOST, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top,
                    N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW | ((force || changed) ? N.SWP_FRAMECHANGED : 0));
            }
        }

        // ---- black covers on every monitor, kept directly under the locked window
        void BuildBlockers()
        {
            foreach (var b in blockers) b.Close();
            blockers.Clear();
            foreach (var s in Screen.AllScreens)
            {
                var b = new BlockerForm(s.Bounds);
                b.Target = s.Bounds;
                b.Show();
                blockers.Add(b);
            }
        }

        void EnsureBlockerLayout()
        {
            var screens = Screen.AllScreens.Select(s => s.Bounds).ToList();
            if (screens.Count != blockers.Count || blockers.Where((b, i) => b.Target != screens[i]).Any()) BuildBlockers();
        }

        void StackBlockers()
        {
            IntPtr after = target != IntPtr.Zero ? target : N.HWND_TOPMOST;
            foreach (var b in blockers)
                N.SetWindowPos(b.Handle, after, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
            if (overlay != null)
            {
                Rectangle area = Screen.PrimaryScreen.Bounds;
                if (target != IntPtr.Zero) { var m = Win.MonitorRect(target); area = Rectangle.FromLTRB(m.Left, m.Top, m.Right, m.Bottom); }
                var loc = new Point(area.Right - overlay.Width - 16, area.Bottom - overlay.Height - 16);
                if (overlay.Location != loc) overlay.Location = loc;
                N.SetWindowPos(overlay.Handle, N.HWND_TOPMOST, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
            }
        }

        void HideTaskbars()
        {
            foreach (var h in Win.ByClass("Shell_TrayWnd", "Shell_SecondaryTrayWnd"))
                if (N.IsWindowVisible(h)) N.ShowWindow(h, N.SW_HIDE);
        }

        void UpdateTexts(long rem)
        {
            string t = Fmt(rem);
            string big = target == IntPtr.Zero
                ? "Force Focus\n\nRestoring " + st.Get("ProcessName") + "...\n" + t + " remaining"
                : "Force Focus\n" + t + " remaining";
            foreach (var b in blockers) b.SetText(big);
            if (overlay != null) overlay.SetText("Focus  " + t);
        }

        string DescribeTarget()
        {
            return target == IntPtr.Zero ? "(restoring " + st.Get("ProcessName") + ")" : Win.Describe(target);
        }

        public static string Fmt(long ms)
        {
            if (ms < 0) ms = 0;
            var ts = TimeSpan.FromMilliseconds(ms);
            return ((int)ts.TotalHours) + ":" + ts.Minutes.ToString("00") + ":" + ts.Seconds.ToString("00");
        }

        // ---- the end
        void Finish()
        {
            finished = true;
            timer.Stop();
            KeyBlocker.Stop();
            try
            {
                if (target != IntPtr.Zero && N.IsWindow(target))
                {
                    if (haveOrig)
                    {
                        N.SetWindowLongPtr(target, N.GWL_STYLE, origStyle);
                        N.SetWindowPos(target, N.HWND_NOTOPMOST, 0, 0, 0, 0,
                            N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE | N.SWP_FRAMECHANGED);
                        N.SetWindowPlacement(target, ref origPlacement);
                    }
                    else N.SetWindowPos(target, N.HWND_NOTOPMOST, 0, 0, 0, 0, N.SWP_NOMOVE | N.SWP_NOSIZE | N.SWP_NOACTIVATE);
                }
            }
            catch (Exception ex) { Logger.Write("WARNING: could not restore window: " + ex.Message); }
            foreach (var b in blockers) b.Close();
            if (overlay != null) overlay.Close();
            Win.ShowTaskbars();
            Policies.Restore(st);
            try { File.Delete(Paths.State); } catch { }
            Logger.Write("=== Session complete. Everything unlocked. ===");

            string extra = Kiosk ? "\n\nThe kiosk browser window is still open; press Alt+F4 to close it." : "";
            using (var owner = new Form { TopMost = true, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = new Point(-3000, -3000), Size = new Size(1, 1) })
            {
                owner.Show();
                MessageBox.Show(owner, "Focus session complete. Nice work!" + extra, "Force Focus",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            Application.Exit();
        }
    }

    // ------------------------------------------------------------------ setup UI
    class CountdownForm : Form
    {
        readonly Label lbl;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        int count = 5;
        readonly Action<IntPtr> onCaptured;

        public CountdownForm(Action<IntPtr> captured)
        {
            onCaptured = captured;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(620, 130);
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + 40);
            BackColor = Color.FromArgb(30, 30, 30);
            TopMost = true; ShowInTaskbar = false;
            lbl = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.White, Font = new Font("Segoe UI", 14f)
            };
            Controls.Add(lbl);
            timer.Tick += (s, e) => Step();
            Render("");
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= N.WS_EX_NOACTIVATE | N.WS_EX_TOOLWINDOW | N.WS_EX_TOPMOST; return cp; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == N.WM_MOUSEACTIVATE) { m.Result = (IntPtr)N.MA_NOACTIVATE; return; }
            base.WndProc(ref m);
        }

        void Render(string note)
        {
            lbl.Text = (note == "" ? "" : note + "\n") + "Click the window you want to lock.\nCapturing in " + count + "...";
        }

        void Step()
        {
            count--;
            if (count > 0) { Render(""); return; }
            IntPtr fg = N.GetForegroundWindow();
            if (!Win.IsLockable(fg))
            {
                Logger.Write("Countdown ended on a non-lockable window (" + (fg == IntPtr.Zero ? "none" : Win.Describe(fg)) + "); restarting countdown.");
                count = 5;
                Render("That's the desktop/taskbar, not an app window.");
                return;
            }
            timer.Stop();
            Close();
            onCaptured(fg);
        }
    }

    class SetupForm : Form
    {
        readonly NumericUpDown hours, minutes;

        public SetupForm()
        {
            Text = "Force Focus";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 250);
            Font = new Font("Segoe UI", 10f);

            var title = new Label { Text = "How long do you want to stay locked in?", Location = new Point(20, 18), AutoSize = true,
                Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
            hours = new NumericUpDown { Location = new Point(20, 60), Width = 70, Minimum = 0, Maximum = 23, Value = 1 };
            var hl = new Label { Text = "hours", Location = new Point(95, 63), AutoSize = true };
            minutes = new NumericUpDown { Location = new Point(160, 60), Width = 70, Minimum = 0, Maximum = 59, Value = 0 };
            var ml = new Label { Text = "minutes", Location = new Point(235, 63), AutoSize = true };
            var info = new Label
            {
                Location = new Point(20, 100), Size = new Size(400, 90),
                Text = "After you press Start you get 5 seconds to click the window you want to lock. " +
                       "There is no way out until the time is up (only time the PC is on counts). " +
                       "Browsers are reopened full-screen in kiosk mode on the current page."
            };
            var start = new Button { Text = "Start", Location = new Point(320, 200), Size = new Size(100, 34) };
            start.Click += (s, e) => OnStart();
            AcceptButton = start;
            Controls.AddRange(new Control[] { title, hours, hl, minutes, ml, info, start });
        }

        void OnStart()
        {
            int totalMin = (int)hours.Value * 60 + (int)minutes.Value;
            if (totalMin < 1) { MessageBox.Show(this, "Pick at least 1 minute.", "Force Focus"); return; }
            var ok = MessageBox.Show(this,
                "You will be locked into one window for " + Session.Fmt(totalMin * 60000L) + " (h:mm:ss) of active time.\n\n" +
                "There is NO exit: switching apps, the Windows key, Alt+F4, Task Manager, lock and sign-out are all blocked, " +
                "and if Force Focus is in your Startup folder the lock comes back after a restart with the remaining time.\n\n" +
                "Start the 5-second countdown?",
                "Force Focus", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ok != DialogResult.Yes) return;

            Hide();
            Logger.Write("Setup: duration " + totalMin + " min. Starting 5 second countdown.");
            new CountdownForm(h => Begin(h, totalMin * 60000L)).Show();
        }

        static void Begin(IntPtr h, long totalMs)
        {
            var st = CaptureWindow(h, totalMs);
            new Session(st).Start(st.GetBool("Kiosk") ? IntPtr.Zero : h);
        }

        static State CaptureWindow(IntPtr h, long totalMs)
        {
            var st = new State();
            string cls = Win.Class(h), title = Win.Text(h);
            uint framePid = Win.Pid(h), pid = framePid;
            string aumid = "";
            if (cls == "ApplicationFrameWindow")
            {
                uint c = Win.UwpChildPid(h);
                if (c != 0) { pid = c; aumid = Win.Aumid(c); }
            }
            string name = Win.ProcessName(pid), path = Win.ProcessPath(pid), cmd = Win.CommandLineOf(pid);
            string kind = Win.BrowserKind(name);
            string url = kind != "" ? Win.BrowserUrl(h) : "";
            N.RECT r; N.GetWindowRect(h, out r);

            st.SetBool("Active", true);
            st.Set("TotalMs", totalMs.ToString());
            st.Set("RemainingMs", totalMs.ToString());
            st.Set("StartedAt", DateTime.Now.ToString("o"));
            st.Set("Title", title);
            st.Set("ClassName", cls);
            st.Set("ProcessName", name);
            st.Set("ExePath", path);
            st.Set("CommandLine", cmd);
            st.SetBool("IsBrowser", kind != "");
            st.Set("BrowserKind", kind);
            st.Set("Url", url);
            st.SetBool("Kiosk", kind != "" && url != "");
            string allowedDomain = (st.GetBool("Kiosk") && kind != "firefox") ? UrlGuard.RegistrableDomain(url) : "";
            st.Set("AllowedDomain", allowedDomain);
            st.SetBool("IsUwp", aumid != "");
            st.Set("Aumid", aumid);

            var sb = new StringBuilder();
            sb.AppendLine("=== Focus window captured ===");
            sb.AppendLine("    Title        : " + title);
            sb.AppendLine("    Class        : " + cls);
            sb.AppendLine("    HWND         : 0x" + h.ToInt64().ToString("X"));
            sb.AppendLine("    Process      : " + name + " (PID " + pid + (pid != framePid ? ", frame PID " + framePid : "") + ")");
            sb.AppendLine("    Path         : " + path);
            sb.AppendLine("    Command line : " + cmd);
            sb.AppendLine("    Rect         : " + r.Left + "," + r.Top + " - " + r.Right + "," + r.Bottom);
            if (aumid != "") sb.AppendLine("    Store app ID : " + aumid);
            if (kind != "") sb.AppendLine("    Browser      : " + kind + ", URL: " + (url == "" ? "(could not read)" : url));
            sb.AppendLine("    Lock mode    : " + (st.GetBool("Kiosk") ? "relaunch browser in kiosk mode" :
                kind != "" ? "lock existing browser window (URL unreadable, no kiosk)" : "lock window full-screen"));
            if (st.GetBool("Kiosk"))
                sb.AppendLine("    URL guard    : " + (allowedDomain != "" ? "only " + allowedDomain + " (and its subdomains) allowed, checked every 5s"
                    : kind == "firefox" ? "off (not supported for Firefox)" : "off (start page is not an http/https site)"));
            sb.Append("    Duration     : " + Session.Fmt(totalMs));
            Logger.Write(sb.ToString());

            if (IsElevated(pid)) Logger.Write("WARNING: the captured app runs as administrator; Force Focus (not elevated) cannot fully control it.");
            st.Save();
            return st;
        }

        static bool IsElevated(uint pid)
        {
            // If we can't even open it for limited query, it's almost certainly elevated/protected.
            IntPtr hp = N.OpenProcess(0x1000, false, pid);
            if (hp == IntPtr.Zero) return true;
            N.CloseHandle(hp);
            return false;
        }
    }

    // ------------------------------------------------------------------ entry point
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try { N.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch { try { N.SetProcessDPIAware(); } catch { } }

            bool created;
            var mutex = new Mutex(true, "Local\\ForceFocus.SingleInstance", out created);
            if (!created) return;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Logger.Write("ERROR: " + e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Logger.Write("FATAL: " + e.ExceptionObject);

            string startup = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            bool resumeOnly = args.Any(a => a.Equals("--resume", StringComparison.OrdinalIgnoreCase)) ||
                Application.ExecutablePath.StartsWith(startup, StringComparison.OrdinalIgnoreCase);

            State st = null;
            try { st = State.Load(); } catch (Exception ex) { Logger.Write("Could not read state file: " + ex.Message); }

            if (st != null && st.GetBool("Active") && st.GetLong("RemainingMs") > 0)
            {
                Logger.Write("=== Resuming interrupted session: " + Session.Fmt(st.GetLong("RemainingMs")) +
                    " remaining, target '" + st.Get("Title") + "' (" + st.Get("ProcessName") + ") ===");
                new Session(st).Start(IntPtr.Zero);
                Application.Run();
                GC.KeepAlive(mutex);
                return;
            }

            if (st != null)
            {
                // A session ended while we weren't running; undo anything it left behind.
                Policies.Restore(st);
                Win.ShowTaskbars();
                try { File.Delete(Paths.State); } catch { }
                Logger.Write("Cleaned up leftover state from a finished session.");
            }

            if (resumeOnly) return;
            Application.Run(new SetupForm());
            GC.KeepAlive(mutex);
        }
    }
}
