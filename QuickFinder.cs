// Quick Finder - a tiny Spotlight-style folder launcher for Windows.
// Build with build.bat (uses the C# compiler that ships with Windows).
// Settings: %USERPROFILE%\.quickfinder\config.ini
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Quick Finder")]
[assembly: System.Reflection.AssemblyProduct("Quick Finder")]

namespace QuickFinder
{
    // ------------------------------------------------------------------ Win32
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)] public struct AccentPolicy { public int AccentState, AccentFlags; public uint GradientColor; public int AnimationId; }
        [StructLayout(LayoutKind.Sequential)] public struct WinCompAttrData { public int Attribute; public IntPtr Data; public int SizeOfData; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHSTOCKICONINFO { public uint cbSize; public IntPtr hIcon; public int iSysImageIndex, iIcon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath; }

        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int SetWindowCompositionAttribute(IntPtr h, ref WinCompAttrData d);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", EntryPoint = "SetProcessDpiAwarenessContext")] public static extern bool SetDpiContext(IntPtr ctx);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr mon, int type, out uint x, out uint y);
        [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSize(IntPtr p, IntPtr min, IntPtr max);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetStockIconInfo(uint siid, uint flags, ref SHSTOCKICONINFO info);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItemImageFactory { [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm); }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, [In] ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

        // The same icon Explorer shows (works for files, shell: folders and Store apps)
        public static Bitmap ShellIcon(string parseName, int size)
        {
            IShellItemImageFactory f = null;
            IntPtr hbm = IntPtr.Zero;
            try
            {
                Guid iid = typeof(IShellItemImageFactory).GUID;
                int hr = SHCreateItemFromParsingName(parseName, IntPtr.Zero, ref iid, out f);
                if (hr != 0 || f == null) return null;
                hr = f.GetImage(new SIZE(size, size), 0x4 /*ICONONLY*/, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                return BitmapWithAlpha(hbm);
            }
            catch (Exception ex) { Program.Log("icon " + parseName + ": " + ex.Message); return null; }
            finally
            {
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
                if (f != null) Marshal.ReleaseComObject(f);
            }
        }

        static Bitmap BitmapWithAlpha(IntPtr hbm)
        {
            using (var src = Image.FromHbitmap(hbm))
            {
                if (Image.GetPixelFormatSize(src.PixelFormat) != 32) return new Bitmap(src);
                int w = src.Width, h = src.Height;
                var rect = new Rectangle(0, 0, w, h);
                var data = src.LockBits(rect, ImageLockMode.ReadOnly, src.PixelFormat);
                var px = new byte[w * 4 * h];
                try
                {
                    // Stride can be negative (bottom-up bitmap): walk row by row.
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), px, y * w * 4, w * 4);
                }
                finally { src.UnlockBits(data); }
                bool anyAlpha = false;
                for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { anyAlpha = true; break; }
                if (!anyAlpha) for (int i = 3; i < px.Length; i += 4) px[i] = 255;
                var dst = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                var dd = dst.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                for (int y = 0; y < h; y++)
                    Marshal.Copy(px, y * w * 4, new IntPtr(dd.Scan0.ToInt64() + (long)y * dd.Stride), w * 4);
                dst.UnlockBits(dd);
                return dst;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHELLEXECUTEINFO
        {
            public int cbSize; public uint fMask; public IntPtr hwnd;
            public string lpVerb, lpFile, lpParameters, lpDirectory;
            public int nShow; public IntPtr hInstApp, lpIDList; public string lpClass;
            public IntPtr hkeyClass; public uint dwHotKey; public IntPtr hIcon, hProcess;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO i);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHParseDisplayName(string name, IntPtr bc, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

        // Runs one of the item's own shell verbs (runas, properties...), exactly like Explorer's right-click menu.
        // Returns 0 on success, otherwise the Win32 error (1223 = user cancelled the UAC prompt).
        public static int InvokeVerb(string parseName, string verb)
        {
            IntPtr pidl; uint o;
            if (SHParseDisplayName(parseName, IntPtr.Zero, out pidl, 0, out o) != 0) return 2;
            try
            {
                var i = new SHELLEXECUTEINFO();
                i.cbSize = Marshal.SizeOf(typeof(SHELLEXECUTEINFO));
                i.fMask = 0xC; // SEE_MASK_INVOKEIDLIST
                i.lpVerb = verb; i.lpIDList = pidl; i.nShow = 1;
                return ShellExecuteEx(ref i) ? 0 : Marshal.GetLastWin32Error();
            }
            finally { CoTaskMemFree(pidl); }
        }

        public static string KnownFolder(Guid id)
        {
            IntPtr p;
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out p) != 0) return null;
            try { return Marshal.PtrToStringUni(p); } finally { CoTaskMemFree(p); }
        }

        public static Bitmap StockIcon(uint siid)
        {
            var info = new SHSTOCKICONINFO();
            info.cbSize = (uint)Marshal.SizeOf(typeof(SHSTOCKICONINFO));
            if (SHGetStockIconInfo(siid, 0x101 /*ICON|SMALLICON*/, ref info) != 0) return null;
            Bitmap b;
            using (var ic = Icon.FromHandle(info.hIcon)) b = ic.ToBitmap();
            DestroyIcon(info.hIcon);
            return b;
        }

        public static void TrimMemory()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
    }

    // ------------------------------------------------------------------ config
    class Config
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".quickfinder");
        public static readonly string File_ = Path.Combine(Dir, "config.ini");

        public string Hotkey = "ctrl+space";
        public string Theme = "auto";
        public int GlassOpacity = 40;
        public int MaxDepth = 7;
        public int MaxResults = 8;
        public int ReindexMinutes = 30;
        public bool IncludeFiles = false;
        public bool Autostart = true;
        public bool SearchFiles = true;
        public bool SearchApps = true;
        public List<string> Roots = new List<string>();
        public HashSet<string> Excludes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Favorites = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static readonly string[] DefaultExcludes = {
            "node_modules", ".git", "__pycache__", "AppData", "$Recycle.Bin", "Windows", "Program Files",
            "Program Files (x86)", "ProgramData", ".venv", "venv", "env", "site-packages", ".cache", ".npm",
            ".gradle", ".m2", ".nuget", ".cargo", ".rustup", "System Volume Information", "Recovery", "PerfLogs",
            "dist", "build", ".next", ".idea", ".vs", "obj", "bin", "MSOCache", "Config.Msi", "chrome-profile",
            "User Data", "Cache", "Code Cache", "GPUCache", "Service Worker", "CacheStorage", "Crashpad", "Pods",
            ".dart_tool", ".pub-cache", "DerivedData", "Packages", "target" };

        public static Config Load()
        {
            Directory.CreateDirectory(Dir);
            if (!File.Exists(File_)) WriteDefault();
            var c = new Config();
            foreach (var raw in File.ReadAllLines(File_))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant(), v = line.Substring(eq + 1).Trim();
                int n;
                switch (k)
                {
                    case "hotkey": c.Hotkey = v; break;
                    case "theme": c.Theme = v.ToLowerInvariant(); break;
                    case "glass_opacity": if (int.TryParse(v, out n)) c.GlassOpacity = Math.Max(1, Math.Min(255, n)); break;
                    case "max_depth": if (int.TryParse(v, out n)) c.MaxDepth = n; break;
                    case "max_results": if (int.TryParse(v, out n)) c.MaxResults = Math.Max(1, Math.Min(15, n)); break;
                    case "reindex_minutes": if (int.TryParse(v, out n)) c.ReindexMinutes = Math.Max(1, n); break;
                    case "include_files": c.IncludeFiles = v.ToLowerInvariant() == "true"; break;
                    case "autostart": c.Autostart = v.ToLowerInvariant() != "false"; break;
                    case "search_files": c.SearchFiles = v.ToLowerInvariant() != "false"; break;
                    case "search_apps": c.SearchApps = v.ToLowerInvariant() != "false"; break;
                    case "root": c.Roots.Add(Environment.ExpandEnvironmentVariables(v)); break;
                    case "exclude": c.Excludes.Add(v); break;
                    case "favorite":
                        int bar = v.IndexOf('|');
                        if (bar > 0) c.Favorites[v.Substring(0, bar).Trim()] = Environment.ExpandEnvironmentVariables(v.Substring(bar + 1).Trim());
                        break;
                }
            }
            return c;
        }

        static void WriteDefault()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var sb = new StringBuilder();
            sb.AppendLine("# Quick Finder settings. After editing: tray icon > Restart.");
            sb.AppendLine("# Shortcut that opens the search box, e.g. ctrl+space, alt+space, ctrl+shift+f, win+f1");
            sb.AppendLine("hotkey=ctrl+space");
            sb.AppendLine("# auto | dark | light");
            sb.AppendLine("theme=auto");
            sb.AppendLine("# Glass tint 1-255 (lower = clearer glass)");
            sb.AppendLine("glass_opacity=40");
            sb.AppendLine("max_results=8");
            sb.AppendLine("# How deep to look inside each root folder");
            sb.AppendLine("max_depth=7");
            sb.AppendLine("reindex_minutes=30");
            sb.AppendLine("# Search installed apps, Windows settings and system actions");
            sb.AppendLine("search_apps=true");
            sb.AppendLine("# Search files using the Windows Search index (uses no extra memory)");
            sb.AppendLine("search_files=true");
            sb.AppendLine("# Also put files into Quick Finder's own index (usually not needed)");
            sb.AppendLine("include_files=false");
            sb.AppendLine("# Start automatically when Windows starts");
            sb.AppendLine("autostart=true");
            sb.AppendLine();
            sb.AppendLine("# Folders to search (add as many root= lines as you like, e.g. root=D:\\)");
            sb.AppendLine("root=%USERPROFILE%");
            foreach (var d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && !d.Name.StartsWith("C", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine("root=" + d.Name);
            sb.AppendLine();
            sb.AppendLine("# Short names: type the alias to jump straight to the folder.  favorite=alias|path");
            sb.AppendLine("favorite=desktop|%USERPROFILE%\\Desktop");
            sb.AppendLine("favorite=downloads|%USERPROFILE%\\Downloads");
            sb.AppendLine("favorite=documents|%USERPROFILE%\\Documents");
            sb.AppendLine();
            sb.AppendLine("# Folder names that are skipped while indexing");
            foreach (var e in DefaultExcludes) sb.AppendLine("exclude=" + e);
            File.WriteAllText(File_, sb.ToString(), Encoding.UTF8);
        }

        public static void SetValue(string key, string value)
        {
            var lines = File.ReadAllLines(File_).ToList();
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].TrimStart().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) { lines[i] = key + "=" + value; found = true; }
            if (!found) lines.Add(key + "=" + value);
            File.WriteAllLines(File_, lines, Encoding.UTF8);
        }
    }

    // ------------------------------------------------------------------ index + usage
    class IndexData
    {
        public string[] Paths = new string[0], NamesL = new string[0], PathsL = new string[0];
        public bool[] Dirs = new bool[0];
        public string[][] Words = new string[0][];
    }

    class Indexer
    {
        static readonly string CacheFile = Path.Combine(Config.Dir, "index.txt");
        public volatile IndexData Data = new IndexData();
        volatile bool building;
        readonly Config cfg;

        public Indexer(Config c)
        {
            cfg = c;
            try { if (File.Exists(CacheFile)) Data = Prepare(File.ReadAllLines(CacheFile)); } catch { }
        }

        static IndexData Prepare(IList<string> lines)
        {
            var d = new IndexData { Paths = new string[lines.Count], NamesL = new string[lines.Count], PathsL = new string[lines.Count], Dirs = new bool[lines.Count], Words = new string[lines.Count][] };
            for (int i = 0; i < lines.Count; i++)
            {
                string l = lines[i];
                if (l.Length < 3) { d.Paths[i] = ""; d.NamesL[i] = ""; d.PathsL[i] = ""; d.Words[i] = new string[0]; continue; }
                string p = l.Substring(2);
                d.Dirs[i] = l[0] == 'D';
                d.Paths[i] = p;
                d.PathsL[i] = p.ToLowerInvariant();
                d.NamesL[i] = Path.GetFileName(p).ToLowerInvariant();
                d.Words[i] = Search.Words(d.NamesL[i]);
            }
            return d;
        }

        public void RebuildAsync(Action done)
        {
            if (building) return;
            building = true;
            var t = new Thread(() =>
            {
                try
                {
                    var lines = Build();
                    try { File.WriteAllLines(CacheFile, lines, Encoding.UTF8); } catch { }
                    Data = Prepare(lines);
                }
                finally { building = false; }
                if (done != null) done();
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        List<string> Build()
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            const FileAttributes skip = FileAttributes.Hidden | FileAttributes.System;
            foreach (var r in cfg.Roots)
            {
                if (!Directory.Exists(r)) continue;
                var stack = new Stack<KeyValuePair<string, int>>();
                stack.Push(new KeyValuePair<string, int>(r, 0));
                while (stack.Count > 0)
                {
                    var cur = stack.Pop();
                    try
                    {
                        foreach (var fi in new DirectoryInfo(cur.Key).EnumerateFileSystemInfos())
                        {
                            string name = fi.Name;
                            if (name.StartsWith(".") || cfg.Excludes.Contains(name)) continue;
                            var a = fi.Attributes;
                            if ((a & skip) != 0) continue;
                            if ((a & FileAttributes.Directory) != 0)
                            {
                                if ((a & FileAttributes.ReparsePoint) != 0) continue;
                                if (!seen.Add(fi.FullName)) continue;
                                list.Add("D|" + fi.FullName);
                                if (cur.Value + 1 < cfg.MaxDepth) stack.Push(new KeyValuePair<string, int>(fi.FullName, cur.Value + 1));
                            }
                            else if (cfg.IncludeFiles) list.Add("F|" + fi.FullName);
                        }
                    }
                    catch { }
                }
            }
            return list;
        }
    }

    class Usage
    {
        static readonly string FileName = Path.Combine(Config.Dir, "usage.txt");
        readonly Dictionary<string, KeyValuePair<int, long>> data = new Dictionary<string, KeyValuePair<int, long>>(StringComparer.OrdinalIgnoreCase);

        public Usage()
        {
            try
            {
                if (!File.Exists(FileName)) return;
                foreach (var l in File.ReadAllLines(FileName))
                {
                    var p = l.Split('\t');
                    int c; long t;
                    if (p.Length == 3 && int.TryParse(p[0], out c) && long.TryParse(p[1], out t)) data[p[2]] = new KeyValuePair<int, long>(c, t);
                }
            }
            catch { }
        }

        public void Hit(string path)
        {
            KeyValuePair<int, long> v;
            int c = data.TryGetValue(path, out v) ? v.Key : 0;
            data[path] = new KeyValuePair<int, long>(c + 1, DateTime.UtcNow.Ticks);
            try { File.WriteAllLines(FileName, data.Select(kv => kv.Value.Key + "\t" + kv.Value.Value + "\t" + kv.Key), Encoding.UTF8); } catch { }
        }

        public void Remove(string key) { if (data.Remove(key)) Save(); }
        public void Clear() { data.Clear(); Save(); }
        void Save()
        {
            try { File.WriteAllLines(FileName, data.Select(kv => kv.Value.Key + "\t" + kv.Value.Value + "\t" + kv.Key), Encoding.UTF8); } catch { }
        }

        public double Boost(string path)
        {
            KeyValuePair<int, long> v;
            if (!data.TryGetValue(path, out v)) return 0;
            double days = (DateTime.UtcNow.Ticks - v.Value) / (double)TimeSpan.TicksPerDay;
            return 60 * Math.Log(1 + v.Key, 2) + Math.Max(0, 40 - days * 4);
        }

        public List<string> Recent(int n)
        {
            return data.OrderByDescending(kv => kv.Value.Value).Select(kv => kv.Key).Take(n * 3).ToList();
        }
    }

    enum Kind { Folder, File, App, Setting, Command }

    class Result
    {
        public Kind Kind;
        public string Path, Name, Sub, Tag = "";
        public bool IsDir;
        public char Glyph;
        public double Score;
        public string Key
        {
            get
            {
                switch (Kind)
                {
                    case Kind.App: return "app:" + Path;
                    case Kind.Setting: return "set:" + Path;
                    case Kind.Command: return "cmd:" + Path;
                    default: return Path;
                }
            }
        }
        public static Result ForPath(string p, bool dir)
        {
            string n = System.IO.Path.GetFileName(p.TrimEnd('\\'));
            return new Result { Kind = dir ? Kind.Folder : Kind.File, Path = p, IsDir = dir, Name = n.Length > 0 ? n : p, Sub = p };
        }
    }

    // ------------------------------------------------------------------ apps (everything in the Start menu, incl. Store apps)
    class AppEntry { public string Name, NameL, Id, Initials; public string[] Words; }

    class AppIndex
    {
        static readonly string CacheFile = Path.Combine(Config.Dir, "apps.txt");
        public volatile List<AppEntry> Apps = new List<AppEntry>();
        static readonly Regex Junk = new Regex(@"\b(uninstall|uninstaller|readme|read me|help|documentation|manual|website|release notes|license)\b", RegexOptions.IgnoreCase);

        public AppIndex()
        {
            try { if (File.Exists(CacheFile)) Apps = Parse(File.ReadAllLines(CacheFile)); } catch { }
        }

        static AppEntry Make(string name, string id)
        {
            var words = name.ToLowerInvariant().Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            return new AppEntry { Name = name, NameL = name.ToLowerInvariant(), Id = id, Initials = new string(words.Select(w => w[0]).ToArray()), Words = Search.Words(name) };
        }

        static List<AppEntry> Parse(IEnumerable<string> lines)
        {
            var list = new List<AppEntry>();
            foreach (var l in lines)
            {
                int t = l.IndexOf('\t');
                if (t > 0) list.Add(Make(l.Substring(0, t), l.Substring(t + 1)));
            }
            return list;
        }

        public void RefreshAsync(Action done)
        {
            var th = new Thread(() =>
            {
                try
                {
                    var lines = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    foreach (dynamic item in folder.Items())
                    {
                        string name = item.Name, id = item.Path;
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(id) || Junk.IsMatch(name)) continue;
                        string low = id.ToLowerInvariant();
                        if (low.StartsWith("http") || low.EndsWith(".url") || low.EndsWith(".html") || low.EndsWith(".htm") ||
                            low.EndsWith(".chm") || low.EndsWith(".txt") || low.EndsWith(".pdf") || low.EndsWith(".rtf")) continue;
                        try { if (Directory.Exists(id)) continue; } catch { }
                        if (!seen.Add(name)) continue;
                        lines.Add(name.Replace("\t", " ") + "\t" + id);
                    }
                    Marshal.FinalReleaseComObject(folder);
                    Marshal.FinalReleaseComObject(shell);
                    if (lines.Count > 0)
                    {
                        try { File.WriteAllLines(CacheFile, lines, Encoding.UTF8); } catch { }
                        Apps = Parse(lines);
                    }
                }
                catch { }
                if (done != null) done();
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }
    }

    // ------------------------------------------------------------------ settings pages + system actions
    static class Builtins
    {
        public class Item
        {
            public string Name, NameL, Target, Keywords; public Kind Kind; public char Glyph;
            string[] words, kwWords;
            public string KeywordsL { get { return Keywords; } }
            public string[] Words { get { return words ?? (words = Search.Words(NameL)); } }
            public string[] KwWords { get { return kwWords ?? (kwWords = Search.Words(Keywords)); } }
        }

        static Item S(string name, string target, string kw)
        { return new Item { Name = name, NameL = name.ToLowerInvariant(), Target = target, Keywords = kw, Kind = Kind.Setting }; }
        static Item C(string name, string target, string kw, char glyph)
        { return new Item { Name = name, NameL = name.ToLowerInvariant(), Target = target, Keywords = kw, Kind = Kind.Command, Glyph = glyph }; }

        public static readonly Item[] All = {
            S("Wi-Fi", "ms-settings:network-wifi", "wifi wireless internet network"),
            S("Bluetooth & devices", "ms-settings:bluetooth", "bluetooth devices headphones earbuds pair"),
            S("Display", "ms-settings:display", "screen resolution brightness scale monitor"),
            S("Sound", "ms-settings:sound", "audio volume speaker microphone headphones"),
            S("Notifications", "ms-settings:notifications", "alerts"),
            S("Power & battery", "ms-settings:powersleep", "battery power sleep energy saver"),
            S("Storage", "ms-settings:storagesense", "disk space storage cleanup"),
            S("Installed apps", "ms-settings:appsfeatures", "uninstall programs apps remove features"),
            S("Default apps", "ms-settings:defaultapps", "default browser open with"),
            S("Startup apps", "ms-settings:startupapps", "startup boot autostart"),
            S("Windows Update", "ms-settings:windowsupdate", "update upgrade patch"),
            S("Background", "ms-settings:personalization-background", "wallpaper personalize"),
            S("Colors", "ms-settings:personalization-colors", "dark mode light mode theme accent color"),
            S("Themes", "ms-settings:themes", "theme cursor icons"),
            S("Taskbar", "ms-settings:taskbar", "start menu tray"),
            S("Lock screen", "ms-settings:lockscreen", "screen saver"),
            S("Night light", "ms-settings:nightlight", "blue light night"),
            S("Mouse", "ms-settings:mousetouchpad", "cursor pointer scroll"),
            S("Touchpad", "ms-settings:devices-touchpad", "trackpad gestures"),
            S("Typing", "ms-settings:typing", "keyboard autocorrect"),
            S("Language & region", "ms-settings:regionlanguage", "language region keyboard layout input"),
            S("Date & time", "ms-settings:dateandtime", "clock time zone"),
            S("Network & internet", "ms-settings:network", "ethernet internet ip"),
            S("VPN", "ms-settings:network-vpn", "vpn"),
            S("Proxy", "ms-settings:network-proxy", "proxy"),
            S("Mobile hotspot", "ms-settings:network-mobilehotspot", "hotspot tethering"),
            S("Printers & scanners", "ms-settings:printers", "printer scanner print"),
            S("Your info", "ms-settings:yourinfo", "account profile user picture"),
            S("Sign-in options", "ms-settings:signinoptions", "password pin windows hello fingerprint"),
            S("Privacy & security", "ms-settings:privacy", "permissions camera microphone location"),
            S("Windows Security", "windowsdefender:", "antivirus defender virus firewall"),
            S("About this PC", "ms-settings:about", "system info specs device name ram processor"),
            S("Clipboard", "ms-settings:clipboard", "clipboard history"),
            S("Focus", "ms-settings:focus", "do not disturb"),
            S("Multitasking", "ms-settings:multitasking", "snap windows alt tab desktops"),
            S("Accessibility", "ms-settings:easeofaccess", "ease of access text size"),
            S("Game Bar", "ms-settings:gaming-gamebar", "gaming xbox"),
            S("Recovery", "ms-settings:recovery", "reset pc"),
            S("Activation", "ms-settings:activation", "product key license"),
            S("Optional features", "ms-settings:optionalfeatures", "features"),
            S("Environment variables", "rundll32.exe|sysdm.cpl,EditEnvironmentVariables", "path env variables"),
            S("Device Manager", "devmgmt.msc", "drivers hardware"),
            S("Disk Management", "diskmgmt.msc", "partition format drive"),
            S("Services", "services.msc", "service"),
            S("Event Viewer", "eventvwr.msc", "logs errors"),
            S("Task Scheduler", "taskschd.msc", "scheduled tasks"),
            S("Network Connections", "ncpa.cpl", "adapter ethernet ip"),
            S("Programs and Features", "appwiz.cpl", "uninstall control panel"),
            S("System Properties", "sysdm.cpl", "advanced system settings computer name"),
            S("Registry Editor", "regedit.exe", "registry regedit"),
            S("Recycle Bin", "shell:RecycleBinFolder", "trash deleted"),
            S("This PC", "shell:MyComputerFolder", "computer drives"),
            S("Startup folder", "shell:startup", "autostart"),
            C("Lock", "lock", "lock screen", '\uE72E'),
            C("Sleep", "sleep", "suspend", '\uE708'),
            C("Restart", "restart", "reboot", '\uE777'),
            C("Shut down", "shutdown", "power off turn off", '\uE7E8'),
            C("Sign out", "signout", "log off logout", '\uF3B1'),
        };

        public static Item Find(Kind k, string target)
        {
            return All.FirstOrDefault(i => i.Kind == k && i.Target == target);
        }

        public static Result ToResult(Item i)
        {
            return new Result
            {
                Kind = i.Kind, Path = i.Target, Name = i.Name, Glyph = i.Glyph,
                Sub = i.Kind == Kind.Command ? "System" : i.Target.StartsWith("ms-settings") ? "Settings" : "Windows tool"
            };
        }
    }

    // ------------------------------------------------------------------ understanding what the user typed
    class Query
    {
        public string Raw = "";                                 // lower-case, trimmed
        public List<string> Terms = new List<string>();         // words to look for in names
        public HashSet<string> Exts;                            // file-type filter (null = any)
        public string TypeLabel, DateLabel;
        public DateTime? Since, Until;                          // local time
        public bool HasFilter { get { return Exts != null || Since != null; } }
        public bool FilesOnly { get { return HasFilter && Terms.Count > 0; } }
        public string Phrase { get { return string.Join(" ", Terms); } }

        static readonly Dictionary<string, KeyValuePair<string, string[]>> Types = BuildTypes();

        static Dictionary<string, KeyValuePair<string, string[]>> BuildTypes()
        {
            var t = new Dictionary<string, KeyValuePair<string, string[]>>();
            Action<string, string, string> add = (words, label, exts) =>
            {
                var e = exts.Split(' ');
                foreach (var w in words.Split(' ')) t[w] = new KeyValuePair<string, string[]>(label, e);
            };
            add("pdf pdfs", "PDF", ".pdf");
            add("word doc docs docx document documents", "Word", ".doc .docx .odt .rtf");
            add("excel xls xlsx sheet sheets spreadsheet spreadsheets csv", "spreadsheet", ".xls .xlsx .csv .ods");
            add("ppt pptx powerpoint slides slide presentation presentations deck", "presentation", ".ppt .pptx .odp");
            add("image images photo photos picture pictures pic pics img screenshot screenshots png jpg jpeg", "image", ".jpg .jpeg .png .gif .bmp .webp .heic .svg");
            add("video videos movie movies mp4 clip clips recording recordings", "video", ".mp4 .mkv .mov .avi .wmv .webm");
            add("audio music song songs mp3 voice", "audio", ".mp3 .wav .m4a .flac .aac .ogg");
            add("zip zips archive archives rar compressed", "archive", ".zip .rar .7z .tar .gz");
            add("code script scripts source", "code", ".py .js .ts .tsx .jsx .cs .java .cpp .c .h .go .rs .php .rb .html .css .ipynb .sql .kt .dart .sh .ps1");
            add("notebook notebooks ipynb", "notebook", ".ipynb");
            add("txt text note notes markdown md", "text", ".txt .md");
            add("installer installers setup exe msi", "installer", ".exe .msi");
            return t;
        }

        public static Query Parse(string text)
        {
            var q = new Query { Raw = text.Trim().ToLowerInvariant() };
            var toks = q.Raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            DateTime today = DateTime.Today;
            int dow = ((int)today.DayOfWeek + 6) % 7; // Monday = 0
            for (int i = 0; i < toks.Count; i++)
            {
                string a = toks[i], b = i + 1 < toks.Count ? toks[i + 1] : "";
                string two = a + " " + b;
                DateTime? s = null, u = null; string label = null; int used = 1;
                if (a == "today") { s = today; label = "today"; }
                else if (a == "yesterday") { s = today.AddDays(-1); u = today; label = "yesterday"; }
                else if (a == "recent" || a == "recently" || a == "latest" || a == "new") { s = today.AddDays(-7); label = "the last 7 days"; }
                else if (two == "this week") { s = today.AddDays(-dow); label = "this week"; used = 2; }
                else if (two == "last week") { s = today.AddDays(-dow - 7); u = today.AddDays(-dow); label = "last week"; used = 2; }
                else if (two == "this month") { s = new DateTime(today.Year, today.Month, 1); label = "this month"; used = 2; }
                else if (two == "last month") { var m = new DateTime(today.Year, today.Month, 1); s = m.AddMonths(-1); u = m; label = "last month"; used = 2; }
                else if (two == "this year") { s = new DateTime(today.Year, 1, 1); label = "this year"; used = 2; }
                else if (two == "last year") { s = new DateTime(today.Year - 1, 1, 1); u = new DateTime(today.Year, 1, 1); label = "last year"; used = 2; }
                if (label != null)
                {
                    q.Since = s; q.Until = u; q.DateLabel = label;
                    toks.RemoveRange(i, used); i--;
                    continue;
                }
                KeyValuePair<string, string[]> type;
                if (q.Exts == null && Types.TryGetValue(a, out type))
                {
                    q.Exts = new HashSet<string>(type.Value, StringComparer.OrdinalIgnoreCase);
                    q.TypeLabel = type.Key;
                    toks.RemoveAt(i); i--;
                    continue;
                }
                if (a == "file" || a == "files" || a == "the" || a == "a" || a == "my" || a == "from" || a == "of" || a == "in") { if (toks.Count > 1) { toks.RemoveAt(i); i--; } continue; }
            }
            q.Terms = toks;
            return q;
        }

        public string FilterText()
        {
            if (!HasFilter) return null;
            return "Showing " + (TypeLabel != null ? TypeLabel + " files" : "files") + (DateLabel != null ? " changed " + DateLabel : "");
        }
    }

    // ------------------------------------------------------------------ files, via the Windows Search index (no memory cost for us)
    static class WinSearch
    {
        static string Esc(string s) { return s.Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]"); }
        static string Clean(string s) { return new string(s.Where(char.IsLetterOrDigit).ToArray()); }
        static string Date(DateTime local) { return local.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss"); }

        // Returns (path, foundByContent)
        public static List<KeyValuePair<string, bool>> Query(Query q)
        {
            var outp = new List<KeyValuePair<string, bool>>();
            var basic = new StringBuilder("SCOPE='file:' AND System.ItemType <> 'Directory' AND System.ItemPathDisplay NOT LIKE '%\\AppData\\%'");
            if (q.Exts != null) basic.Append(" AND (" + string.Join(" OR ", q.Exts.Select(e => "System.FileExtension = '" + Esc(e) + "'")) + ")");
            if (q.Since != null) basic.Append(" AND System.DateModified >= '" + Date(q.Since.Value) + "'");
            if (q.Until != null) basic.Append(" AND System.DateModified < '" + Date(q.Until.Value) + "'");

            // 1) by file name — each word may contain a typo, so also try its two halves
            var name = new StringBuilder();
            foreach (var t in q.Terms)
            {
                var frags = new List<string> { t };
                if (t.Length >= 5) { frags.Add(t.Substring(0, (t.Length + 1) / 2)); frags.Add(t.Substring(t.Length / 2)); }
                name.Append(" AND (" + string.Join(" OR ", frags.Select(f => "System.FileName LIKE '%" + Esc(f) + "%'")) + ")");
            }
            if (q.Terms.Count == 0 && !q.HasFilter) return outp;
            string sql1 = "SELECT TOP 50 System.ItemPathDisplay FROM SystemIndex WHERE " + basic + name + " ORDER BY System.DateModified DESC";

            // 2) by what is written inside the file (Word, PDF, text, code…)
            var words = q.Terms.Select(Clean).Where(w => w.Length >= 3).ToList();
            string sql2 = words.Count == 0 ? null :
                "SELECT TOP 12 System.ItemPathDisplay FROM SystemIndex WHERE " + basic +
                " AND CONTAINS(*, '" + string.Join(" AND ", words.Select(w => "\"" + w + "*\"")) + "') ORDER BY System.Search.Rank DESC";
            try
            {
                using (var c = new System.Data.OleDb.OleDbConnection("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';"))
                {
                    c.Open();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var sql in new[] { sql1, sql2 })
                    {
                        if (sql == null) continue;
                        bool content = sql == sql2;
                        try
                        {
                            using (var cmd = c.CreateCommand())
                            {
                                cmd.CommandText = sql;
                                using (var r = cmd.ExecuteReader())
                                    while (r.Read())
                                        if (!r.IsDBNull(0) && seen.Add(r.GetString(0))) outp.Add(new KeyValuePair<string, bool>(r.GetString(0), content));
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return outp;
        }
    }

    static class Search
    {
        static readonly Regex PathLike = new Regex(@"^([a-zA-Z]:[\\/]|~|\\\\)");
        public static bool IsPathQuery(string q) { return PathLike.IsMatch(q.Trim()); }

        // "Lab3_Report-final.docx" -> lab, 3, report, final, docx
        public static string[] Words(string s)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            int prev = 0;
            foreach (char ch in s)
            {
                int t = char.IsLetter(ch) ? 1 : char.IsDigit(ch) ? 2 : 0;
                if (t == 0 || (sb.Length > 0 && t != prev)) { if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); } }
                if (t != 0) sb.Append(char.ToLowerInvariant(ch));
                prev = t;
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list.ToArray();
        }

        // Typo distance (insert / delete / replace / swap), -1 if more than max
        static int Dist(string a, string b, int max)
        {
            int n = a.Length, m = b.Length;
            if (Math.Abs(n - m) > max) return -1;
            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++)
            {
                int rowMin = int.MaxValue;
                for (int j = 1; j <= m; j++)
                {
                    int v = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, d[i - 2, j - 2] + 1);
                    d[i, j] = v;
                    if (v < rowMin) rowMin = v;
                }
                if (rowMin > max) return -1;
            }
            return d[n, m] <= max ? d[n, m] : -1;
        }

        static int Fuzzy(string term, string word, int max)
        {
            int best = Dist(term, word, max);
            if (word.Length > term.Length)
            {
                int p = Dist(term, word.Substring(0, term.Length), max); // still typing the word
                if (p >= 0 && (best < 0 || p < best)) best = p;
            }
            return best;
        }

        static int SubseqSpan(string s, string t)
        {
            int j = 0, start = -1;
            for (int i = 0; i < s.Length && j < t.Length; i++)
                if (s[i] == t[j]) { if (j == 0) start = i; if (++j == t.Length) return i - start + 1; }
            return -1;
        }

        // How well one typed word matches a name. -1 = not at all.
        public static double TermScore(string name, string[] words, string term)
        {
            if (name == term) return 1000;
            if (name.StartsWith(term, StringComparison.Ordinal)) return 850;
            double best = -1;
            foreach (var w in words)
            {
                if (w == term) best = Math.Max(best, 760);
                else if (w.StartsWith(term, StringComparison.Ordinal)) best = Math.Max(best, 700);
            }
            if (best > 0) return best;
            if (name.IndexOf(term, StringComparison.Ordinal) >= 0) return 500;
            if (term.Length >= 4)
            {
                int max = term.Length >= 8 ? 2 : 1;
                foreach (var w in words)
                {
                    int d = Fuzzy(term, w, max);
                    if (d >= 0) best = Math.Max(best, 470 - d * 80);
                }
                if (best > 0) return best;
            }
            if (term.Length >= 3)
            {
                int span = SubseqSpan(name, term);
                if (span > 0 && span <= term.Length * 3) return Math.Max(60, 220 - (span - term.Length) * 8);
            }
            return -1;
        }

        // All typed words, in any order. Words not in the name may be in a parent folder's name.
        public static double MatchTerms(string name, string[] words, string pathL, Query q)
        {
            if (q.Terms.Count == 0) return -1;
            double total = 0; int nameHits = 0;
            foreach (var t in q.Terms)
            {
                double s = TermScore(name, words, t);
                if (s >= 0) { total += s; nameHits++; continue; }
                if (pathL != null && pathL.IndexOf(t, StringComparison.Ordinal) >= 0) { total += 260; continue; }
                return -1;
            }
            if (nameHits == 0) return -1;
            double score = total / q.Terms.Count + (nameHits - 1) * 15;
            if (q.Terms.Count > 1)
            {
                double p = TermScore(name, words, q.Phrase);
                if (p >= 0) score = Math.Max(score, p + 30);
            }
            return score;
        }

        static string Compact(string s) { return new string(s.Where(char.IsLetterOrDigit).ToArray()); }

        // Every typed word must start (or nearly start, with a typo) one of the keywords.
        static double KeywordScore(string[] kws, Query q)
        {
            if (q.Terms.Count == 0) return -1;
            foreach (var t in q.Terms)
            {
                bool hit = false;
                foreach (var k in kws)
                    if ((t.Length >= 2 && k.StartsWith(t, StringComparison.Ordinal)) || (t.Length >= 4 && Fuzzy(t, k, 1) >= 0)) { hit = true; break; }
                if (!hit) return -1;
            }
            return 540;
        }

        public static List<Result> Run(Indexer idx, AppIndex apps, Usage usage, Config cfg, Query q, string rawText)
        {
            int limit = cfg.MaxResults;
            if (q.Raw.Length == 0) return Recent(apps, usage, limit);
            if (IsPathQuery(q.Raw)) return PathMode(rawText.Trim(), limit);
            var best = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);
            if (q.FilesOnly) return new List<Result>(); // e.g. "report pdf last week": the file search fills the list

            // Words like "photos" or "word" are also app names: search them as plain words too.
            var nq = q.Terms.Count > 0 ? q : new Query { Raw = q.Raw, Terms = q.Raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList() };
            Action<Result> add = r =>
            {
                Result old;
                if (!best.TryGetValue(r.Key, out old) || old.Score < r.Score) best[r.Key] = r;
            };

            foreach (var f in cfg.Favorites)
            {
                string a = f.Key.ToLowerInvariant();
                if (!a.Contains(q.Raw)) continue;
                var r = Result.ForPath(f.Value, Directory.Exists(f.Value));
                r.Tag = "favorite"; r.Score = 2000 - a.Length;
                add(r);
            }

            string qc = Compact(nq.Raw);
            foreach (var a in apps.Apps)
            {
                double s = MatchTerms(a.NameL, a.Words, null, nq);
                if (qc.Length >= 3 && Compact(a.NameL).StartsWith(qc)) s = Math.Max(s, 820);
                if (qc.Length >= 2 && a.Initials.StartsWith(qc)) s = Math.Max(s, 720);
                if (s < 0) continue;
                var r = new Result { Kind = Kind.App, Path = a.Id, Name = a.Name, Sub = "Application" };
                r.Score = s + 300 - a.Name.Length * 0.3 + usage.Boost(r.Key);
                add(r);
            }

            foreach (var b in Builtins.All)
            {
                double s = MatchTerms(b.NameL, b.Words, null, nq);
                if (qc.Length >= 3 && Compact(b.NameL).StartsWith(qc)) s = Math.Max(s, 900);
                double k = KeywordScore(b.KwWords, nq);
                if (k >= 0) s = Math.Max(s, k);
                if (s < 0) continue;
                var r = Builtins.ToResult(b);
                r.Score = s + (b.Kind == Kind.Command ? 200 : 220) + usage.Boost(r.Key);
                add(r);
            }

            var d = idx.Data;
            for (int i = 0; i < d.Paths.Length; i++)
            {
                string name = d.NamesL[i];
                if (name.Length == 0) continue;
                double s = MatchTerms(name, d.Words[i], d.PathsL[i], nq);
                if (s < 0) continue;
                string path = d.Paths[i];
                s -= path.Count(ch => ch == '\\') * 6 + name.Length * 0.5;
                s += usage.Boost(path);
                if (!d.Dirs[i]) s -= 30;
                var r = Result.ForPath(path, d.Dirs[i]);
                r.Score = s;
                add(r);
            }
            return best.Values.OrderByDescending(r => r.Score).Take(limit).ToList();
        }

        public static Result ScoreFile(string path, Query q, Usage usage, bool byContent, int rank)
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            double s;
            if (q.Terms.Count == 0) s = 700 - rank * 4; // only a type/date filter: newest first
            else
            {
                s = MatchTerms(stem, Words(stem), path.ToLowerInvariant(), q);
                if (s < 0 && !byContent) return null;
                if (s < 0)
                {
                    // found by text inside: rank by how many typed words also appear in the name, then by relevance
                    var w = Words(stem);
                    int hits = q.Terms.Count(t => TermScore(stem, w, t) >= 0);
                    s = 300 + 120.0 * hits / q.Terms.Count - rank * 2;
                }
            }
            var r = Result.ForPath(path, false);
            if (byContent && MatchTerms(stem, Words(stem), null, q) < 0) r.Tag = "text inside";
            r.Score = s - (q.HasFilter ? 0 : 120) - path.Count(ch => ch == '\\') * 4 - stem.Length * 0.3 + usage.Boost(path);
            return r;
        }

        static List<Result> Recent(AppIndex apps, Usage usage, int limit)
        {
            var outp = new List<Result>();
            foreach (var key in usage.Recent(limit))
            {
                Result r = null;
                if (key.StartsWith("app:"))
                {
                    string id = key.Substring(4);
                    var a = apps.Apps.FirstOrDefault(x => x.Id == id);
                    if (a != null) r = new Result { Kind = Kind.App, Path = a.Id, Name = a.Name, Sub = "Application" };
                }
                else if (key.StartsWith("set:"))
                {
                    var b = Builtins.Find(Kind.Setting, key.Substring(4));
                    if (b != null) r = Builtins.ToResult(b);
                }
                else if (key.StartsWith("cmd:")) continue; // never suggest "shut down" unprompted
                else if (Directory.Exists(key)) r = Result.ForPath(key, true);
                else if (File.Exists(key)) r = Result.ForPath(key, false);
                if (r == null) continue;
                r.Tag = "recent";
                outp.Add(r);
                if (outp.Count >= limit) break;
            }
            return outp;
        }

        static List<Result> PathMode(string text, int limit)
        {
            if (text.StartsWith("~")) text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text.Substring(1);
            string folder, part;
            if (text.EndsWith("\\") || text.EndsWith("/")) { folder = text; part = ""; }
            else { folder = Path.GetDirectoryName(text) ?? text; part = Path.GetFileName(text).ToLowerInvariant(); }
            var outp = new List<Result>();
            try
            {
                foreach (var fi in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    string n = fi.Name.ToLowerInvariant();
                    if (part.Length > 0 && !n.Contains(part)) continue;
                    bool dir = (fi.Attributes & FileAttributes.Directory) != 0;
                    var r = Result.ForPath(fi.FullName, dir);
                    r.Score = (n.StartsWith(part) ? 0 : 2) + (dir ? 0 : 1);
                    outp.Add(r);
                }
            }
            catch { return outp; }
            return outp.OrderBy(r => r.Score).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
        }
    }

    // ------------------------------------------------------------------ the launcher window
    class Launcher : Form
    {
        const int HOTKEY_ID = 0xBEEF;
        readonly Config cfg;
        readonly Indexer index;
        readonly Usage usage;
        readonly AppIndex apps;
        int fileSeq;
        readonly bool dark;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer debounce, caretTimer, reindexTimer;

        string text = "";
        bool selectAll, caretOn = true, glassDone;
        List<Result> results = new List<Result>();
        int sel;
        float scale = 1;
        int posX, posY, curW;
        Font inputFont, nameFont, pathFont, hintFont, footBoldFont;
        Bitmap folderIcon;
        readonly Dictionary<string, Bitmap> icons = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        int S(float v) { return (int)Math.Round(v * scale); }

        public Launcher(Config c)
        {
            cfg = c;
            index = new Indexer(c);
            usage = new Usage();
            apps = new AppIndex();
            dark = c.Theme == "dark" || (c.Theme != "light" && SystemDark());

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Text = "Quick Finder";

            debounce = new System.Windows.Forms.Timer { Interval = 40 };
            debounce.Tick += (s, e) => { debounce.Stop(); RunSearch(); Render(); };
            caretTimer = new System.Windows.Forms.Timer { Interval = 530 };
            caretTimer.Tick += (s, e) => { caretOn = !caretOn; Render(); };
            reindexTimer = new System.Windows.Forms.Timer { Interval = c.ReindexMinutes * 60000 };
            reindexTimer.Tick += (s, e) => Reindex(false);
            reindexTimer.Start();

            tray = new NotifyIcon { Icon = AppIcon(SystemInformation.SmallIconSize.Width), Text = "Quick Finder (" + c.Hotkey + ")", Visible = true };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open  (" + c.Hotkey + ")", null, (s, e) => BeginInvoke(new Action(ShowLauncher)));
            menu.Items.Add("Rebuild index", null, (s, e) => Reindex(true));
            menu.Items.Add("Clear recent list", null, (s, e) => { usage.Clear(); tray.ShowBalloonTip(2000, "Quick Finder", "Recent list cleared.", ToolTipIcon.Info); });
            menu.Items.Add("Edit settings…", null, (s, e) => Process.Start("notepad.exe", "\"" + Config.File_ + "\""));
            var auto = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = Autostart.IsOn() };
            auto.CheckedChanged += (s, e) => { Autostart.Set(auto.Checked); try { Config.SetValue("autostart", auto.Checked ? "true" : "false"); } catch { } };
            menu.Items.Add(auto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Restart", null, (s, e) => { Process.Start(Application.ExecutablePath, "--restart"); ExitApp(); });
            menu.Items.Add("Quit", null, (s, e) => ExitApp());
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Toggle(); };

            var h = Handle; // create the native window now (needed for the hotkey)
            uint mods, vk;
            bool ok = ParseHotkey(c.Hotkey, out mods, out vk) && Native.RegisterHotKey(h, HOTKEY_ID, mods, vk);
            if (Environment.GetEnvironmentVariable("QF_DEBUG") == "1") Program.Log("hotkey registered: " + ok + " err=" + Marshal.GetLastWin32Error());
            if (!ok)
                tray.ShowBalloonTip(6000, "Quick Finder", "The shortcut " + c.Hotkey + " is used by another app. Change \"hotkey\" in settings (e.g. alt+space).", ToolTipIcon.Warning);
            else if (index.Data.Paths.Length == 0)
                tray.ShowBalloonTip(4000, "Quick Finder", "Indexing your folders… press " + c.Hotkey + " to search.", ToolTipIcon.Info);

            Reindex(false);
        }

        void Reindex(bool notify)
        {
            if (cfg.SearchApps) apps.RefreshAsync(null);
            index.RebuildAsync(() =>
            {
                if (!IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (notify) tray.ShowBalloonTip(3000, "Quick Finder", index.Data.Paths.Length + " folders and " + apps.Apps.Count + " apps indexed.", ToolTipIcon.Info);
                    if (Visible) { RunSearch(); Render(); } else Native.TrimMemory();
                }));
            });
        }

        void ExitApp()
        {
            tray.Visible = false;
            Native.UnregisterHotKey(Handle, HOTKEY_ID);
            Application.Exit();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 /*LAYERED*/ | 0x80 /*TOOLWINDOW*/ | 0x8 /*TOPMOST*/;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HOTKEY_ID)
            {
                if (Environment.GetEnvironmentVariable("QF_DEBUG") == "1") Program.Log("hotkey pressed, visible=" + Visible);
                Toggle();
                return;
            }
            base.WndProc(ref m);
        }

        static bool SystemDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v == null || (int)v == 0;
                }
            }
            catch { return true; }
        }

        static bool ParseHotkey(string s, out uint mods, out uint vk)
        {
            mods = 0x4000; vk = 0; // MOD_NOREPEAT
            foreach (var raw in s.ToLowerInvariant().Replace(" ", "").Split('+'))
            {
                switch (raw)
                {
                    case "alt": mods |= 1; break;
                    case "ctrl": case "control": mods |= 2; break;
                    case "shift": mods |= 4; break;
                    case "win": mods |= 8; break;
                    case "space": vk = 0x20; break;
                    case "`": vk = 0xC0; break;
                    case "/": vk = 0xBF; break;
                    case ".": vk = 0xBE; break;
                    case ";": vk = 0xBA; break;
                    default:
                        int f;
                        if (raw.Length > 1 && raw[0] == 'f' && int.TryParse(raw.Substring(1), out f) && f >= 1 && f <= 24) vk = (uint)(0x70 + f - 1);
                        else if (raw.Length == 1 && char.IsLetterOrDigit(raw[0])) vk = char.ToUpperInvariant(raw[0]);
                        break;
                }
            }
            return vk != 0;
        }

        // ---------------- show / hide
        public void Toggle() { if (Visible) HideLauncher(); else ShowLauncher(); }

        void ShowLauncher()
        {
            if (Visible) return;
            text = ""; selectAll = false; sel = 0; lastMouse = Cursor.Position;
            var pt = Cursor.Position;
            uint dx = 96, dy;
            try { Native.GetDpiForMonitor(Native.MonitorFromPoint(new Native.POINT(pt.X, pt.Y), 2), 0, out dx, out dy); } catch { }
            float ns = dx / 96f;
            if (inputFont == null || Math.Abs(ns - scale) > 0.01) { scale = ns; MakeFonts(); }
            var wa = Screen.FromPoint(pt).WorkingArea;
            curW = S(680);
            posX = wa.Left + (wa.Width - curW) / 2;
            posY = wa.Top + (int)(wa.Height * 0.22);
            RunSearch();
            Show();
            if (!glassDone) { ApplyGlass(); glassDone = true; }
            Render();
            Activate();
            Native.SetForegroundWindow(Handle);
            caretOn = true;
            caretTimer.Start();
        }

        void HideLauncher()
        {
            caretTimer.Stop();
            debounce.Stop();
            Hide();
            results = new List<Result>();
            Native.TrimMemory();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (Environment.GetEnvironmentVariable("QF_DEBUG") == "1") Program.Log("deactivate");
            if (menuOpen) return;
            if (Visible) HideLauncher();
        }

        void ApplyGlass()
        {
            var tint = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
            var accent = new Native.AccentPolicy
            {
                AccentState = 4, // ACCENT_ENABLE_ACRYLICBLURBEHIND
                GradientColor = ((uint)cfg.GlassOpacity << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R
            };
            int size = Marshal.SizeOf(accent);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, p, false);
                var data = new Native.WinCompAttrData { Attribute = 19, Data = p, SizeOfData = size };
                Native.SetWindowCompositionAttribute(Handle, ref data);
            }
            finally { Marshal.FreeHGlobal(p); }
            int round = 2; // Windows 11 rounded corners
            try { Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
        }

        void MakeFonts()
        {
            if (inputFont != null) { inputFont.Dispose(); nameFont.Dispose(); pathFont.Dispose(); hintFont.Dispose(); footBoldFont.Dispose(); }
            inputFont = new Font("Segoe UI", S(22), FontStyle.Regular, GraphicsUnit.Pixel);
            nameFont = new Font("Segoe UI Semibold", S(15), FontStyle.Regular, GraphicsUnit.Pixel);
            pathFont = new Font("Segoe UI", S(12), FontStyle.Regular, GraphicsUnit.Pixel);
            hintFont = new Font("Segoe UI", S(11), FontStyle.Regular, GraphicsUnit.Pixel);
            footBoldFont = new Font("Segoe UI Semibold", S(11), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        // ---------------- search + text
        void RunSearch()
        {
            query = Query.Parse(text);
            results = Search.Run(index, cfg.SearchApps ? apps : EmptyApps, usage, cfg, query, text);
            sel = results.Count > 0 ? 0 : -1;
            StartFileSearch();
        }

        static readonly Regex NoisePath = new Regex(@"\\\.|\\node_modules\\|\\(site-packages|__pycache__|\$Recycle\.Bin)\\|\.(lnk|url|tmp|log|ini|db|dat)$", RegexOptions.IgnoreCase);
        static bool NoiseFile(string f) { return NoisePath.IsMatch(f); }

        Query query = new Query();
        static readonly AppIndex EmptyApps = new AppIndex { Apps = new List<AppEntry>() };

        // Ask the Windows Search index for matching files in the background, then merge them in.
        void StartFileSearch()
        {
            int seq = ++fileSeq;
            var q = query;
            if (!cfg.SearchFiles || Search.IsPathQuery(q.Raw)) return;
            if (!q.HasFilter && q.Raw.Length < 2) return;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(60);
                if (seq != fileSeq) return;
                var found = WinSearch.Query(q);
                if (seq != fileSeq || found.Count == 0 || !IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (seq != fileSeq || !Visible) return;
                    string selKey = sel >= 0 && sel < results.Count ? results[sel].Key : null;
                    var have = new HashSet<string>(results.Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
                    var merged = new List<Result>(results);
                    int rank = 0;
                    foreach (var f in found)
                    {
                        if (have.Contains(f.Key) || NoiseFile(f.Key)) continue;
                        var r = Search.ScoreFile(f.Key, q, usage, f.Value, rank++);
                        if (r != null) merged.Add(r);
                    }
                    results = merged.OrderByDescending(r => r.Score).Take(cfg.MaxResults).ToList();
                    sel = 0;
                    if (selKey != null && userMoved)
                    {
                        int i = results.FindIndex(r => r.Key == selKey);
                        if (i >= 0) sel = i;
                    }
                    Render();
                }));
            });
        }

        // Predicts the rest of what the user is typing from the best results ("ghost" text).
        string Suggestion()
        {
            if (text.Length == 0 || selectAll || text.EndsWith(" ") || Search.IsPathQuery(text)) return "";
            string typed = text.TrimStart();
            int sp = typed.LastIndexOf(' ');
            string lastWord = sp >= 0 ? typed.Substring(sp + 1) : typed;
            if (lastWord.Length == 0) return "";
            if (query.Terms.Count == 0 || query.Terms[query.Terms.Count - 1] != lastWord.ToLowerInvariant() ||
                !typed.EndsWith(lastWord)) return "";
            if (query.HasFilter) typed = lastWord; // only complete the word itself
            foreach (var r in results.Take(4))
            {
                if (r.Name.Length > typed.Length && r.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                    return r.Name.Substring(typed.Length);
                foreach (var w in Regex.Split(r.Name, @"[\s\-_.()\[\],]+"))
                    if (w.Length > lastWord.Length && w.StartsWith(lastWord, StringComparison.OrdinalIgnoreCase))
                        return w.Substring(lastWord.Length);
            }
            return "";
        }

        bool AcceptSuggestion()
        {
            string g = Suggestion();
            if (g.Length == 0) return false;
            SetText(text + g);
            return true;
        }

        bool userMoved;
        void SetText(string t)
        {
            text = t; selectAll = false; caretOn = true; userMoved = false; fileSeq++;
            Render();
            debounce.Stop(); debounce.Start();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) != 0, shift = (keyData & Keys.Shift) != 0, alt = (keyData & Keys.Alt) != 0;
            switch (key)
            {
                case Keys.Down: case Keys.Up:
                    if (results.Count > 0) { sel = (sel + (key == Keys.Down ? 1 : -1) + results.Count) % results.Count; userMoved = true; Render(); }
                    return true;
                case Keys.Enter:
                    Act(ctrl && shift ? "admin" : ctrl ? "reveal" : shift ? "terminal" : alt ? "code" : "open");
                    return true;
                case Keys.Apps:
                case Keys.F10:
                    if (key == Keys.F10 && !shift) break;
                    if (sel >= 0 && sel < results.Count)
                    {
                        var rr = RowRect(sel);
                        ShowMenu(sel, new Point(rr.X + S(50), rr.Bottom));
                    }
                    return true;
                case Keys.Tab: if (!AcceptSuggestion()) Act("complete"); return true;
                case Keys.Right:
                case Keys.End:
                    AcceptSuggestion();
                    return true;
                case Keys.Escape:
                    if (text.Length > 0) SetText(""); else HideLauncher();
                    return true;
                case Keys.Back:
                    if (selectAll) SetText("");
                    else if (text.Length > 0)
                    {
                        if (ctrl)
                        {
                            int i = text.TrimEnd(' ', '\\', '/').Length;
                            while (i > 0 && text[i - 1] != ' ' && text[i - 1] != '\\' && text[i - 1] != '/') i--;
                            SetText(text.Substring(0, i));
                        }
                        else SetText(text.Substring(0, text.Length - 1));
                    }
                    return true;
                case Keys.V:
                    if (ctrl)
                    {
                        string clip = Clipboard.ContainsText() ? Clipboard.GetText().Replace("\r", "").Replace("\n", " ").Trim('"', ' ') : "";
                        SetText((selectAll ? "" : text) + clip);
                        return true;
                    }
                    break;
                case Keys.Delete:
                    if (sel >= 0 && sel < results.Count && results[sel].Tag == "recent") { RemoveRecent(sel); return true; }
                    break;
                case Keys.A:
                    if (ctrl) { selectAll = text.Length > 0; Render(); return true; }
                    break;
                case Keys.C:
                    if (ctrl && shift) { Act("copy"); return true; }
                    if (ctrl && selectAll) { Clipboard.SetText(text); return true; }
                    break;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            char c = e.KeyChar;
            if (c < 32 || c == 127) return;
            SetText((selectAll ? "" : text) + c);
            e.Handled = true;
        }

        int RowAt(int y)
        {
            int top = S(64) + S(4);
            if (y < top) return -1;
            int r = (y - top) / S(52);
            return r >= 0 && r < results.Count && y < top + results.Count * S(52) ? r : -1;
        }

        Point lastMouse;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            // Windows sends fake moves when the window appears/resizes under a still cursor
            if (Cursor.Position == lastMouse) return;
            lastMouse = Cursor.Position;
            int r = RowAt(e.Y);
            bool hot = r >= 0 && results[r].Tag == "recent" && CloseRect(r).Contains(e.Location);
            if (r >= 0 && r != sel) { sel = r; userMoved = true; hoverClose = hot; Render(); }
            else if (hot != hoverClose) { hoverClose = hot; Render(); }
        }

        bool hoverClose;

        Rectangle CloseRect(int row)
        {
            int size = S(24);
            int top = S(64) + S(4) + row * S(52) + S(2);
            return new Rectangle(curW - S(8) - S(12) - size, top + (S(52) - S(4) - size) / 2, size, size);
        }

        void DrawRemoveButton(Graphics g, Rectangle r, bool hot)
        {
            using (var bg = new SolidBrush(hot ? Color.FromArgb(200, 232, 17, 35) : dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0)))
                g.FillEllipse(bg, r);
            float m = r.Width * 0.34f;
            using (var pen = new Pen(hot || dark ? Color.White : Color.FromArgb(60, 60, 60), Math.Max(1.4f, S(1.6f))) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, r.X + m, r.Y + m, r.Right - m, r.Bottom - m);
                g.DrawLine(pen, r.Right - m, r.Y + m, r.X + m, r.Bottom - m);
            }
        }

        void RemoveRecent(int row)
        {
            if (row < 0 || row >= results.Count || results[row].Tag != "recent") return;
            usage.Remove(results[row].Key);
            results.RemoveAt(row);
            sel = Math.Min(row, results.Count - 1);
            hoverClose = false;
            Render();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int r = RowAt(e.Y);
            if (r < 0) return;
            if (results[r].Tag == "recent" && CloseRect(r).Contains(e.Location)) { RemoveRecent(r); return; }
            sel = r;
            if (e.Button == MouseButtons.Right) ShowMenu(r, e.Location);
            else Act("open");
        }

        Rectangle RowRect(int row)
        {
            int top = S(64) + S(4) + row * S(52) + S(2);
            return new Rectangle(S(8), top, curW - S(16), S(52) - S(4));
        }

        // ---------------- right-click menu
        bool menuOpen;
        Bitmap shieldIcon;
        static readonly HashSet<string> Runnable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".bat", ".cmd", ".msi", ".ps1", ".lnk", ".vbs", ".com" };

        void ShowMenu(int row, Point at)
        {
            if (row < 0 || row >= results.Count) return;
            sel = row; hoverClose = false; Render();
            var r = results[row];
            if (shieldIcon == null) shieldIcon = Native.StockIcon(77 /*SIID_SHIELD*/);

            var m = new ContextMenuStrip
            {
                Renderer = new MenuRenderer(dark),
                Font = new Font("Segoe UI", S(13), FontStyle.Regular, GraphicsUnit.Pixel),
                ShowImageMargin = true,
                ImageScalingSize = new Size(S(16), S(16)),
                Padding = new Padding(S(4))
            };
            string pending = null;
            Action<string, string, string, Image> add = (label, action, keys, img) =>
            {
                var it = new ToolStripMenuItem(label, img, (s, e) => pending = action);
                if (keys != null) it.ShortcutKeyDisplayString = keys;
                it.Padding = new Padding(S(2), S(5), S(2), S(5));
                m.Items.Add(it);
            };
            Action sep = () => m.Items.Add(new ToolStripSeparator());

            switch (r.Kind)
            {
                case Kind.App:
                    add("Open", "open", "Enter", null);
                    add("Run as administrator", "admin", "Ctrl+Shift+Enter", shieldIcon);
                    if (AppLocation(r) != null) add("Open file location", "reveal", "Ctrl+Enter", null);
                    sep();
                    add("Uninstall…", "uninstall", null, null);
                    break;
                case Kind.File:
                    add("Open", "open", "Enter", null);
                    if (Runnable.Contains(Path.GetExtension(r.Path))) add("Run as administrator", "admin", "Ctrl+Shift+Enter", shieldIcon);
                    add("Open with…", "openwith", null, null);
                    sep();
                    add("Show in Explorer", "reveal", "Ctrl+Enter", null);
                    add("Open terminal here", "terminal", "Shift+Enter", null);
                    add("Open in VS Code", "code", "Alt+Enter", null);
                    add("Copy path", "copy", "Ctrl+Shift+C", null);
                    sep();
                    add("Properties", "properties", null, null);
                    break;
                case Kind.Folder:
                    add("Open", "open", "Enter", null);
                    add("Open terminal here", "terminal", "Shift+Enter", null);
                    add("Open terminal as administrator", "terminal-admin", "Ctrl+Shift+Enter", shieldIcon);
                    add("Open in VS Code", "code", "Alt+Enter", null);
                    sep();
                    add("Show in Explorer", "reveal", "Ctrl+Enter", null);
                    add("Copy path", "copy", "Ctrl+Shift+C", null);
                    sep();
                    add("Properties", "properties", null, null);
                    break;
                case Kind.Setting:
                    add("Open", "open", "Enter", null);
                    if (!r.Path.Contains(":")) add("Run as administrator", "admin", "Ctrl+Shift+Enter", shieldIcon);
                    break;
                case Kind.Command:
                    add(r.Name, "open", "Enter", null);
                    break;
            }
            if (r.Tag == "recent") { sep(); add("Remove from recents", "remove", "Del", null); }

            menuOpen = true;
            m.Closed += (s, e) => BeginInvoke(new Action(() =>
            {
                menuOpen = false;
                m.Dispose();
                if (pending == "remove") { RemoveRecent(sel); FocusLauncher(); }
                else if (pending != null) Act(pending);
                else FocusLauncher();
            }));
            m.Show(this, at);
        }

        void FocusLauncher()
        {
            if (!Visible) return;
            Activate();
            Native.SetForegroundWindow(Handle);
        }

        // Real file behind a Start-menu app (exe or shortcut), or null for Store apps.
        static string AppLocation(Result r)
        {
            if (r.Kind != Kind.App) return File.Exists(r.Path) || Directory.Exists(r.Path) ? r.Path : null;
            string id = r.Path;
            var m = Regex.Match(id, @"^\{([0-9A-Fa-f\-]{36})\}\\(.+)$");
            if (m.Success)
            {
                string root = Native.KnownFolder(new Guid(m.Groups[1].Value));
                if (root != null)
                {
                    string full = Path.Combine(root, m.Groups[2].Value);
                    if (File.Exists(full)) return full;
                }
            }
            if (File.Exists(id)) return id;
            foreach (var dir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) })
            {
                try
                {
                    var f = Directory.EnumerateFiles(dir, r.Name + ".lnk", SearchOption.AllDirectories).FirstOrDefault();
                    if (f != null) return f;
                }
                catch { }
            }
            return null;
        }

        static void StartElevated(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args ?? "") { UseShellExecute = true, Verb = "runas" }); }
            catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 1223) throw; } // 1223 = UAC cancelled
        }

        static void RunAsAdmin(Result r)
        {
            if (r.Kind == Kind.File && Path.GetExtension(r.Path).Equals(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                StartElevated("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -NoExit -File " + Q(r.Path));
                return;
            }
            if (r.Kind == Kind.Setting)
            {
                int bar = r.Path.IndexOf('|');
                if (bar > 0) StartElevated(r.Path.Substring(0, bar), r.Path.Substring(bar + 1));
                else StartElevated(r.Path, null);
                return;
            }
            string target = r.Kind == Kind.App ? (AppLocation(r) ?? "shell:AppsFolder\\" + r.Path) : r.Path;
            int err = Native.InvokeVerb(target, "runas");
            if (err != 0 && err != 1223)
                MessageBox.Show(r.Name + " can't be run as administrator.", "Quick Finder", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static void OpenTerminal(string folder, bool admin)
        {
            string wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
            string file, args;
            if (File.Exists(wt)) { file = wt; args = "-d " + Q(folder); }
            else { file = "powershell.exe"; args = "-NoExit -Command \"Set-Location -LiteralPath '" + folder.Replace("'", "''") + "'\""; }
            if (admin) StartElevated(file, args);
            else Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = folder });
        }

        static string Q(string p) { return "\"" + (p.EndsWith("\\") ? p + "." : p) + "\""; }

        void Act(string a)
        {
            if (sel < 0 || sel >= results.Count) return;
            var r = results[sel];
            bool isFs = r.Kind == Kind.Folder || r.Kind == Kind.File;
            if (a == "complete")
            {
                if (r.IsDir) SetText(r.Path.TrimEnd('\\') + "\\");
                return;
            }
            if (a == "admin" && r.Kind == Kind.Folder) a = "terminal-admin";
            if (!isFs && (a == "terminal" || a == "code" || a == "terminal-admin")) a = "open";
            if (r.Kind == Kind.App && a == "reveal" && AppLocation(r) == null) return;
            if (r.Kind == Kind.Command && a != "open") return;
            if (r.Kind == Kind.Command && (r.Path == "restart" || r.Path == "shutdown" || r.Path == "signout"))
            {
                HideLauncher();
                if (MessageBox.Show(r.Name + " now? Unsaved work in open apps may be lost.", "Quick Finder",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            usage.Hit(r.Key);
            HideLauncher();
            try
            {
                switch (a)
                {
                    case "copy": Clipboard.SetText(r.Kind == Kind.App ? (AppLocation(r) ?? r.Path) : r.Path); return;
                    case "reveal": Process.Start("explorer.exe", "/select," + Q(r.Kind == Kind.App ? AppLocation(r) : r.Path)); return;
                    case "admin": RunAsAdmin(r); return;
                    case "terminal-admin": OpenTerminal(r.Path, true); return;
                    case "properties": Native.InvokeVerb(r.Path, "properties"); return;
                    case "openwith": Process.Start("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + r.Path); return;
                    case "uninstall": Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); return;
                }
                switch (r.Kind)
                {
                    case Kind.App:
                        Process.Start("explorer.exe", "shell:AppsFolder\\" + r.Path);
                        return;
                    case Kind.Setting:
                        int bar = r.Path.IndexOf('|');
                        if (bar > 0) Process.Start(r.Path.Substring(0, bar), r.Path.Substring(bar + 1));
                        else if (r.Path.StartsWith("shell:")) Process.Start("explorer.exe", r.Path);
                        else Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true });
                        return;
                    case Kind.Command:
                        switch (r.Path)
                        {
                            case "lock": Process.Start("rundll32.exe", "user32.dll,LockWorkStation"); break;
                            case "sleep": Application.SetSuspendState(PowerState.Suspend, false, false); break;
                            case "restart": Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
                            case "shutdown": Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false }); break;
                            case "signout": Process.Start(new ProcessStartInfo("shutdown.exe", "/l") { CreateNoWindow = true, UseShellExecute = false }); break;
                        }
                        return;
                }
                switch (a)
                {
                    case "open": Process.Start(new ProcessStartInfo(r.Path) { UseShellExecute = true }); break;
                    case "terminal":
                        OpenTerminal(r.IsDir ? r.Path : Path.GetDirectoryName(r.Path), false);
                        break;
                    case "code":
                        Process.Start(new ProcessStartInfo("cmd.exe", "/c code " + Q(r.Path)) { CreateNoWindow = true, UseShellExecute = false });
                        break;
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Quick Finder"); }
        }

        // ---------------- drawing (per-pixel alpha on top of acrylic glass)
        const string SettingsAppId = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
        static readonly HashSet<string> OwnIconExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".appref-ms", ".msc", ".cpl" };

        Bitmap IconFor(Result r)
        {
            string key, parse;
            switch (r.Kind)
            {
                case Kind.Folder:
                    if (folderIcon == null) folderIcon = StockFolderIcon();
                    return folderIcon;
                case Kind.Command: return null; // drawn as a glyph
                case Kind.App: key = parse = "shell:AppsFolder\\" + r.Path; break;
                case Kind.Setting:
                    if (r.Path.StartsWith("ms-settings") || r.Path.StartsWith("windowsdefender")) { key = "settings"; parse = "shell:AppsFolder\\" + SettingsAppId; }
                    else if (r.Path.StartsWith("shell:")) key = parse = r.Path;
                    else
                    {
                        string f = r.Path.Split('|', ',')[r.Path.Contains('|') ? 1 : 0];
                        parse = Path.Combine(Environment.SystemDirectory, f);
                        if (!File.Exists(parse)) parse = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), f);
                        key = parse;
                    }
                    break;
                default:
                    string ext = Path.GetExtension(r.Path);
                    key = OwnIconExt.Contains(ext) || ext.Length == 0 ? r.Path : "ext" + ext;
                    parse = r.Path;
                    break;
            }
            Bitmap b;
            if (!icons.TryGetValue(key, out b))
            {
                b = Native.ShellIcon(parse, S(32));
                if (b == null && r.Kind == Kind.File)
                    try { using (var ic = Icon.ExtractAssociatedIcon(r.Path)) b = ic.ToBitmap(); } catch { }
                if (icons.Count > 150) { foreach (var v in icons.Values) if (v != null) v.Dispose(); icons.Clear(); }
                icons[key] = b;
            }
            return b;
        }

        static Bitmap StockFolderIcon()
        {
            var info = new Native.SHSTOCKICONINFO();
            info.cbSize = (uint)Marshal.SizeOf(typeof(Native.SHSTOCKICONINFO));
            if (Native.SHGetStockIconInfo(3 /*SIID_FOLDER*/, 0x100 /*SHGSI_ICON*/, ref info) != 0) return null;
            Bitmap b;
            using (var ic = Icon.FromHandle(info.hIcon)) b = ic.ToBitmap();
            Native.DestroyIcon(info.hIcon);
            return b;
        }

        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void Render()
        {
            if (!Visible || inputFont == null) return;
            int rows = results.Count;
            int bar = S(64), rowH = S(52), hint = rows > 0 ? S(28) : 0, foot = S(34);
            int listH = rows > 0 ? rows * rowH + S(8) : 0;
            int W = curW, H = bar + listH + hint + foot;
            if (Bounds != new Rectangle(posX, posY, W, H)) Bounds = new Rectangle(posX, posY, W, H);

            Color fg = dark ? Color.White : Color.FromArgb(20, 20, 20);
            Color dim = dark ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(140, 0, 0, 0);
            Color faint = dark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(100, 0, 0, 0);

            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.Clear(Color.FromArgb(1, 0, 0, 0)); // keeps the whole window clickable

                    using (var pen = new Pen(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0), 1))
                    using (var path = Rounded(new RectangleF(0.5f, 0.5f, W - 1, H - 1), S(8)))
                        g.DrawPath(pen, path);

                    // magnifier
                    float ix = S(22), iy = (bar - S(22)) / 2f, isz = S(22);
                    using (var pen = new Pen(dark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(170, 0, 0, 0), Math.Max(1.5f, isz * 0.11f)))
                    {
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        g.DrawEllipse(pen, ix + isz * 0.06f, iy + isz * 0.06f, isz * 0.6f, isz * 0.6f);
                        g.DrawLine(pen, ix + isz * 0.6f, iy + isz * 0.6f, ix + isz * 0.92f, iy + isz * 0.92f);
                    }

                    // input text
                    var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
                    sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                    float tx = S(58), avail = W - tx - S(20);
                    float ty = (bar - inputFont.GetHeight(g)) / 2f;
                    var region = g.Clip;
                    g.SetClip(new RectangleF(tx - 2, 0, avail + 4, bar));
                    if (text.Length == 0)
                    {
                        using (var b = new SolidBrush(faint)) g.DrawString("Search apps, folders, files, settings…", inputFont, b, tx, ty, sf);
                        if (caretOn) using (var b = new SolidBrush(fg)) g.FillRectangle(b, tx, ty + S(3), Math.Max(1, S(1.5f)), inputFont.GetHeight(g) - S(5));
                    }
                    else
                    {
                        float tw = g.MeasureString(text, inputFont, PointF.Empty, sf).Width;
                        float off = Math.Min(0, avail - tw - S(4));
                        if (selectAll)
                            using (var b = new SolidBrush(Color.FromArgb(150, 10, 132, 255))) g.FillRectangle(b, tx + off, ty + S(2), tw, inputFont.GetHeight(g) - S(3));
                        using (var b = new SolidBrush(fg)) g.DrawString(text, inputFont, b, tx + off, ty, sf);
                        string ghost = Suggestion();
                        if (ghost.Length > 0)
                            using (var b = new SolidBrush(faint)) g.DrawString(ghost, inputFont, b, tx + off + tw, ty, sf);
                        if (caretOn && !selectAll) using (var b = new SolidBrush(fg)) g.FillRectangle(b, tx + off + tw + S(1), ty + S(3), Math.Max(1, S(1.5f)), inputFont.GetHeight(g) - S(5));
                    }
                    g.Clip = region;

                    if (rows > 0)
                    {
                        using (var pen = new Pen(dark ? Color.FromArgb(25, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0), 1))
                            g.DrawLine(pen, S(16), bar, W - S(16), bar);

                        var nameSf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
                        var pathSf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisPath, LineAlignment = StringAlignment.Center };
                        var tagSf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                        using (var fgB = new SolidBrush(fg))
                        using (var dimB = new SolidBrush(dim))
                        using (var selB = new SolidBrush(dark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0)))
                        {
                            for (int i = 0; i < rows; i++)
                            {
                                var r = results[i];
                                var rect = new RectangleF(S(8), bar + S(4) + i * rowH + S(2), W - S(16), rowH - S(4));
                                if (i == sel) using (var p = Rounded(rect, S(8))) g.FillPath(selB, p);
                                var iconRect = new RectangleF(rect.X + S(10), rect.Y + (rect.Height - S(28)) / 2, S(28), S(28));
                                if (r.Kind == Kind.Command) DrawGlyph(g, r.Glyph, iconRect);
                                else
                                {
                                    var icon = IconFor(r);
                                    if (icon != null) g.DrawImage(icon, iconRect);
                                }
                                float x = rect.X + S(50), w = rect.Width - S(60);
                                g.DrawString(r.Name, nameFont, fgB, new RectangleF(x, rect.Y + S(4), w - S(80), S(22)), nameSf);
                                string tag = r.Tag.Length > 0 ? r.Tag : r.Kind == Kind.App ? "App" : r.Kind == Kind.File ? "File" : "";
                                if (r.Tag == "recent" && i == sel) DrawRemoveButton(g, CloseRect(i), hoverClose);
                                else if (tag.Length > 0) g.DrawString(tag, pathFont, dimB, new RectangleF(x, rect.Y + S(4), w, S(22)), tagSf);
                                g.DrawString(r.Sub, pathFont, dimB, new RectangleF(x, rect.Y + S(25), w, S(18)), pathSf);
                            }
                        }
                        var hintSf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                        using (var b = new SolidBrush(faint))
                            g.DrawString(query.FilterText() != null
                                ? query.FilterText() + "   ·   Enter open   ·   Ctrl+Enter show in Explorer"
                                : results.Any(x => x.Tag == "recent")
                                ? "Enter open   ·   Del remove from recents   ·   Ctrl+Enter show in Explorer   ·   Tab go inside"
                                : "Enter open   ·   Tab complete   ·   Right-click for more   ·   Ctrl+Shift+Enter run as admin",
                                         hintFont, b, new RectangleF(0, bar + listH, W, hint), hintSf);
                    }

                    // ---- footer: hairline separator + credit
                    float fy = H - foot;
                    using (var pen = new Pen(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0), 1))
                        g.DrawLine(pen, S(16), fy, W - S(16), fy);
                    var footRect = new RectangleF(S(20), fy, W - S(40), foot);
                    using (var left = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center })
                    using (var right = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center })
                    using (var dot = new SolidBrush(Color.FromArgb(220, 10, 132, 255)))
                    using (var footDim = new SolidBrush(dim))
                    using (var footFaint = new SolidBrush(faint))
                    {
                        float d = S(16);
                        if (footIcon == null)
                            using (var st = typeof(Launcher).Assembly.GetManifestResourceStream("icon-48.png"))
                                if (st != null) using (var tmp = new Bitmap(st)) footIcon = new Bitmap(tmp);
                        if (footIcon != null)
                        g.DrawImage(footIcon, footRect.X, fy + (foot - d) / 2f, d, d);
                        g.DrawString("Quick Finder", footBoldFont, footDim, new RectangleF(footRect.X + d + S(7), fy, footRect.Width, foot), left);
                        g.DrawString("Designed & developed by Mohammad Asef", hintFont, footFaint, footRect, right);
                    }
                }
                Blit(bmp);
            }
        }

        static string glyphFont;
        void DrawGlyph(Graphics g, char glyph, RectangleF r)
        {
            if (glyphFont == null)
                using (var fonts = new InstalledFontCollection())
                    glyphFont = fonts.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            using (var p = Rounded(r, S(6)))
            using (var bg = new SolidBrush(Color.FromArgb(230, 10, 132, 255)))
                g.FillPath(bg, p);
            using (var f = new Font(glyphFont, S(15), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(glyph.ToString(), f, Brushes.White, r, sf);
        }

        void Blit(Bitmap bmp)
        {
            IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(mem, hbmp);
            try
            {
                var size = new Native.SIZE(bmp.Width, bmp.Height);
                var src = new Native.POINT(0, 0);
                var dst = new Native.POINT(posX, posY);
                var blend = new Native.BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteObject(hbmp);
                Native.DeleteDC(mem);
                Native.ReleaseDC(IntPtr.Zero, screen);
            }
        }

        Bitmap footIcon;

        // The app icon is embedded in the exe (QuickFinder.ico); pick the size Windows needs.
        static Icon AppIcon(int size)
        {
            using (var st = typeof(Launcher).Assembly.GetManifestResourceStream("QuickFinder.ico"))
                return st != null ? new Icon(st, size, size) : SystemIcons.Application;
        }
    }

    class MenuColors : ProfessionalColorTable
    {
        readonly bool dark;
        public MenuColors(bool d) { dark = d; UseSystemColors = false; }
        Color Bg { get { return dark ? Color.FromArgb(44, 44, 46) : Color.FromArgb(250, 250, 250); } }
        Color Line { get { return dark ? Color.FromArgb(70, 70, 74) : Color.FromArgb(220, 220, 220); } }
        public override Color ToolStripDropDownBackground { get { return Bg; } }
        public override Color ImageMarginGradientBegin { get { return Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Bg; } }
        public override Color ImageMarginGradientEnd { get { return Bg; } }
        public override Color MenuBorder { get { return Line; } }
        public override Color SeparatorDark { get { return Line; } }
        public override Color SeparatorLight { get { return Bg; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return dark ? Color.FromArgb(62, 62, 66) : Color.FromArgb(232, 232, 236); } }
    }

    class MenuRenderer : ToolStripProfessionalRenderer
    {
        readonly bool dark;
        public MenuRenderer(bool d) : base(new MenuColors(d)) { dark = d; RoundedEdges = true; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = new GraphicsPath())
            {
                int d = 8;
                p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                using (var b = new SolidBrush(dark ? Color.FromArgb(66, 66, 72) : Color.FromArgb(228, 230, 236))) e.Graphics.FillPath(b, p);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var mi = e.Item as ToolStripMenuItem;
            bool shortcut = mi != null && e.Text == mi.ShortcutKeyDisplayString;
            e.TextColor = shortcut ? (dark ? Color.FromArgb(150, 150, 155) : Color.FromArgb(120, 120, 125))
                                   : (dark ? Color.FromArgb(240, 240, 242) : Color.FromArgb(25, 25, 28));
            base.OnRenderItemText(e);
        }
    }

    // ------------------------------------------------------------------ autostart
    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "QuickFinder";
        static string Command { get { return "\"" + Application.ExecutablePath + "\""; } }

        public static bool IsOn()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(Name) != null;
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(Name, Command);
                else if (k.GetValue(Name) != null) k.DeleteValue(Name);
            }
        }

        // keep the registered path correct even if the exe was moved
        public static void Ensure(bool wanted)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    object v = k == null ? null : k.GetValue(Name);
                    if (wanted && (v == null || (string)v != Command)) Set(true);
                }
            }
            catch { }
        }
    }

    static class Program
    {
        public static void Log(string msg)
        {
            try { File.AppendAllText(Path.Combine(Config.Dir, "error.log"), DateTime.Now + "  " + msg + Environment.NewLine); } catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            var mutex = new Mutex(true, "QuickFinderSingleInstance", out created);
            if (!created)
            {
                bool restart = args.Contains("--restart");
                try { if (!restart || !mutex.WaitOne(5000)) return; }
                catch (AbandonedMutexException) { }
            }

            try { Native.SetDpiContext((IntPtr)(-4)); } // per-monitor v2
            catch { try { Native.SetProcessDPIAware(); } catch { } }

            Application.ThreadException += (s, e) => Log(e.Exception.ToString());
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject.ToString());
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var cfg = Config.Load();
            Autostart.Ensure(cfg.Autostart);
            var launcher = new Launcher(cfg);
            if (args.Contains("--show")) launcher.BeginInvoke(new Action(launcher.Toggle));
            var t = new System.Windows.Forms.Timer { Interval = 3000 };
            t.Tick += (s, e) => { t.Stop(); t.Dispose(); Native.TrimMemory(); };
            t.Start();
            Application.Run();
            GC.KeepAlive(mutex);
        }
    }
}
