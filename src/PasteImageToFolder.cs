// 图片直存 v2 (ImageDropper) —— 让资源管理器支持「Ctrl+V 粘贴图片成文件」
//
// 背景：Windows 11 的资源管理器不支持把剪贴板里的图片粘贴成文件（实测按 Ctrl+V 毫无反应）。
// 本程序用一个键盘钩子补齐这个能力：只要前台窗口是文件夹（或桌面），按 Ctrl+V 时
// 直接把剪贴板里的图片写成 PNG，落到那个文件夹里。
//
// 主要功能：
//   1. 【核心】文件夹里 Ctrl+V → 图片立刻变成该文件夹里的 PNG 文件
//   2. 桌面 Ctrl+V → 存到桌面
//   3. 可选：浏览器复制图片的瞬间就存到指定文件夹（默认关闭，避免和粘贴重复）
//   4. 可选：复制图片「链接」时自动下载原图（保留 gif/webp 原始字节）
//   5. 托盘菜单：保存文件夹、暂停、按日期分文件夹、开机自启
//
// 技术要点：钩子只做「极轻」判断（按键 + 前台窗口类名），不做文件 IO，
//           真正的保存放到 400ms 的定时器里执行，绝不拖慢系统输入。
//           不吞掉按键，Ctrl+V 照常传给系统，所以绝不会干扰正常粘贴。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ImageDropper
{
    internal static class Program
    {
        internal const string AppTitle = "图片直存";
        internal const string MutexName = "ImageDropper_SingleInstance_9B3C";

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && String.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                SelfTest.Run();
                return;
            }

            bool created;
            using (Mutex mtx = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    MessageBox.Show("「图片直存」已经在运行了，请查看屏幕右下角的托盘图标（可能在 ^ 里）。",
                        AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log(e.ExceptionObject as Exception); };

                TrayApp app = new TrayApp();
                Application.Run(app);
            }
        }

        internal static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(Settings.DirPath);
                File.AppendAllText(Path.Combine(Settings.DirPath, "error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + ex + Environment.NewLine);
            }
            catch { }
        }

        // 轻量轨迹日志：只在粘贴事件时写，便于排查「为什么存错了文件夹」
        internal static void Trace(string msg)
        {
            try
            {
                Directory.CreateDirectory(Settings.DirPath);
                string p = Path.Combine(Settings.DirPath, "debug.log");
                File.AppendAllText(p, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine);
                FileInfo fi = new FileInfo(p);
                if (fi.Length > 256 * 1024) File.Delete(p);
            }
            catch { }
        }
    }

    // ---------------- 配置 ----------------

    internal class Settings
    {
        internal string SaveFolder;
        internal bool PasteToFolder = true;        // 核心：文件夹里 Ctrl+V 存图
        internal bool CopyOnCopy = false;          // 复制瞬间就存到 SaveFolder
        internal bool DateSubfolder = false;
        internal bool Paused = false;
        internal bool AutoStart = false;
        internal bool DownloadImageUrls = false;
        internal string FilePrefix = "img";

        internal static string DirPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ImageDropper"); }
        }

        internal static string FilePath
        {
            get { return Path.Combine(DirPath, "settings.ini"); }
        }

        internal static bool Exists()
        {
            try { return File.Exists(FilePath); } catch { return false; }
        }

        internal static Settings Load()
        {
            Settings s = new Settings();
            s.SaveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "浏览器图片");
            s.AutoStart = AutoStartManager.IsEnabled();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        switch (k)
                        {
                            case "SaveFolder": if (v.Length > 0) s.SaveFolder = v; break;
                            case "PasteToFolder": s.PasteToFolder = v == "1"; break;
                            case "CopyOnCopy": s.CopyOnCopy = v == "1"; break;
                            case "DateSubfolder": s.DateSubfolder = v == "1"; break;
                            case "Paused": s.Paused = v == "1"; break;
                            case "AutoStart": s.AutoStart = v == "1"; break;
                            case "DownloadImageUrls": s.DownloadImageUrls = v == "1"; break;
                            case "FilePrefix": if (v.Length > 0) s.FilePrefix = v; break;
                        }
                    }
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            return s;
        }

        internal void Save()
        {
            try
            {
                Directory.CreateDirectory(DirPath);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 图片直存 配置文件");
                sb.AppendLine("SaveFolder=" + SaveFolder);
                sb.AppendLine("PasteToFolder=" + (PasteToFolder ? "1" : "0"));
                sb.AppendLine("CopyOnCopy=" + (CopyOnCopy ? "1" : "0"));
                sb.AppendLine("DateSubfolder=" + (DateSubfolder ? "1" : "0"));
                sb.AppendLine("Paused=" + (Paused ? "1" : "0"));
                sb.AppendLine("AutoStart=" + (AutoStart ? "1" : "0"));
                sb.AppendLine("DownloadImageUrls=" + (DownloadImageUrls ? "1" : "0"));
                sb.AppendLine("FilePrefix=" + FilePrefix);
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Program.Log(ex); }
        }
    }

    internal static class AutoStartManager
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "ImageDropper";

        internal static bool IsEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (k == null) return false;
                    string v = k.GetValue(ValueName) as string;
                    return !String.IsNullOrEmpty(v);
                }
            }
            catch { return false; }
        }

        internal static void Set(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return;
                    if (on) k.SetValue(ValueName, "\"" + Application.ExecutablePath + "\"");
                    else
                    {
                        if (k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                    }
                }
            }
            catch (Exception ex) { Program.Log(ex); }
        }
    }

    // ---------------- 保存逻辑 ----------------

    internal class SaveService
    {
        private readonly Dictionary<string, DateTime> recent = new Dictionary<string, DateTime>();
        private const double DuplicateWindowSeconds = 8.0;

        internal static string HashBytes(byte[] data)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(data);
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private bool IsDuplicate(string hash)
        {
            DateTime t;
            if (recent.TryGetValue(hash, out t))
            {
                if ((DateTime.Now - t).TotalSeconds < DuplicateWindowSeconds) return true;
            }
            return false;
        }

        private void Remember(string hash)
        {
            if (recent.Count > 128) recent.Clear();
            recent[hash] = DateTime.Now;
        }

        internal string SaveBytes(byte[] data, string ext, string folder, string prefix, string originalBaseName)
        {
            if (data == null || data.Length == 0) return null;
            string hash = HashBytes(data);
            if (IsDuplicate(hash)) return null;

            Directory.CreateDirectory(folder);
            string baseName = String.IsNullOrEmpty(originalBaseName)
                ? prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
                : originalBaseName;
            string realExt = String.IsNullOrEmpty(ext) ? ".png" : ext;
            if (!realExt.StartsWith(".")) realExt = "." + realExt;

            string full = UniquePath(Path.Combine(folder, baseName + realExt));
            File.WriteAllBytes(full, data);
            Remember(hash);
            return full;
        }

        internal string SaveBitmap(Bitmap bmp, string folder, string prefix)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return SaveBytes(ms.ToArray(), ".png", folder, prefix, null);
            }
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 1; i < 10000; i++)
            {
                string candidate = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, name + "_" + DateTime.Now.Ticks + ext);
        }
    }

    // ---------------- 剪贴板 ----------------

    internal static class Clip
    {
        private static uint _pngFormatId;
        private static bool _pngFormatReady;

        internal static uint PngFormatId
        {
            get
            {
                if (!_pngFormatReady)
                {
                    _pngFormatId = Native.RegisterClipboardFormat("PNG");
                    _pngFormatReady = true;
                }
                return _pngFormatId;
            }
        }

        // 轻量判断：剪贴板里有没有位图（不读取任何数据，微秒级）
        internal static bool HasImageQuick()
        {
            try
            {
                if (Native.IsClipboardFormatAvailable(8)) return true;      // CF_DIB
                if (Native.IsClipboardFormatAvailable(2)) return true;      // CF_BITMAP
                uint png = PngFormatId;
                if (png != 0 && Native.IsClipboardFormatAvailable(png)) return true;
            }
            catch { }
            return false;
        }

        internal static bool HasFileDrop()
        {
            try { return Native.IsClipboardFormatAvailable(15); } catch { return false; }
        }

        internal static IDataObject GetDataObject(int tries)
        {
            for (int i = 0; i < tries; i++)
            {
                try
                {
                    IDataObject o = Clipboard.GetDataObject();
                    if (o != null) return o;
                }
                catch (Exception) { }
                Thread.Sleep(60);
            }
            return null;
        }

        internal static Bitmap GetImage(IDataObject o)
        {
            if (o == null) return null;

            // 1) 优先 PNG 流，保留透明通道（浏览器「复制图片」会带这个格式）
            try
            {
                if (o.GetDataPresent("PNG"))
                {
                    object d = o.GetData("PNG");
                    MemoryStream ms = d as MemoryStream;
                    if (ms == null)
                    {
                        byte[] raw = d as byte[];
                        if (raw != null) ms = new MemoryStream(raw);
                    }
                    if (ms != null)
                    {
                        ms.Position = 0;
                        using (Bitmap tmp = new Bitmap(ms)) return new Bitmap(tmp);
                    }
                }
            }
            catch (Exception) { }

            // 2) 退回 DIB / Bitmap
            try
            {
                if (o.GetDataPresent(DataFormats.Bitmap))
                {
                    object d = o.GetData(DataFormats.Bitmap);
                    Bitmap b = d as Bitmap;
                    if (b != null) return new Bitmap(b);
                    Image img = d as Image;
                    if (img != null) return new Bitmap(img);
                }
            }
            catch (Exception) { }

            return null;
        }

        internal static string GetText(IDataObject o)
        {
            try
            {
                if (o != null && o.GetDataPresent(DataFormats.UnicodeText))
                    return o.GetData(DataFormats.UnicodeText) as string;
            }
            catch { }
            return null;
        }
    }

    // ---------------- 资源管理器路径 ----------------

    internal static class ExplorerPath
    {
        internal static string GetFolder(IntPtr hwnd)
        {
            try
            {
                object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                if (shell == null) return null;
                // Shell.Application.Windows 是方法，不是属性（VBS 里写作 shell.Windows()）
                object windows = Call(shell, "Windows");
                if (windows == null) windows = GetProp(shell, "Windows");
                if (windows == null) { Program.Trace("explorer: 取不到 Windows 集合"); return null; }
                int count = Convert.ToInt32(GetProp(windows, "Count"));
                Program.Trace("explorer: 枚举 " + count + " 个窗口，目标 hwnd=" + hwnd);
                for (int i = 0; i < count; i++)
                {
                    object w = Call(windows, "Item", i);
                    if (w == null) continue;
                    object hw = GetProp(w, "HWND");
                    if (hw == null) continue;
                    long h = Convert.ToInt64(hw);
                    if (h != hwnd.ToInt64()) continue;

                    object doc = GetProp(w, "Document");
                    if (doc == null) continue;
                    object folder = GetProp(doc, "Folder");
                    if (folder == null) continue;
                    object self = GetProp(folder, "Self");
                    if (self == null) continue;
                    string path = GetProp(self, "Path") as string;
                    Program.Trace("explorer: 命中窗口 i=" + i + " path=" + path);
                    if (!String.IsNullOrEmpty(path) && Directory.Exists(path)) return path;
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            return null;
        }

        private static object GetProp(object o, string name)
        {
            try { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
            catch { return null; }
        }

        private static object Call(object o, string name, params object[] args)
        {
            try { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args); }
            catch { return null; }
        }
    }

    // ---------------- Win32 ----------------

    internal static class Native
    {
        [DllImport("user32.dll")]
        internal static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassName")]
        private static extern int GetClassNameNative(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        internal static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterClipboardFormat(string lpszFormat);

        [DllImport("user32.dll")]
        internal static extern bool IsClipboardFormatAvailable(uint format);

        internal static string GetClassName(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            int n = GetClassNameNative(h, sb, sb.Capacity);
            return n > 0 ? sb.ToString() : String.Empty;
        }

        // 前台窗口是不是「能存文件的文件夹窗口」
        internal static bool IsFolderWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            string cls = GetClassName(h);
            return cls == "CabinetWClass" || cls == "ExploreWClass";
        }

        // 前台窗口是不是桌面
        internal static bool IsDesktopWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            string cls = GetClassName(h);
            return cls == "Progman" || cls == "WorkerW";
        }
    }

    // ---------------- 键盘钩子（只做极轻判断） ----------------

    internal class KeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;

        private delegate IntPtr HookProcDelegate(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProcDelegate lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        // 委托必须被强引用，否则被 GC 回收后系统回调会崩
        private HookProcDelegate _proc;
        private IntPtr _hook = IntPtr.Zero;

        // 触发时回调（在 UI 线程上执行，只允许做极轻的工作）
        internal Action OnPasteHotkey;

        internal bool IsInstalled
        {
            get { return _hook != IntPtr.Zero; }
        }

        internal bool Install()
        {
            if (_hook != IntPtr.Zero) return true;
            _proc = HookCallback;
            IntPtr hMod = GetModuleHandle(null);
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hMod, 0);
            return _hook != IntPtr.Zero;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        // 直接读 lParam 第一个字段 vkCode，避免整结构体 marshal
                        int vk = Marshal.ReadInt32(lParam);
                        if (vk == 0x56) // 'V'
                        {
                            bool ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
                            bool alt = (Native.GetAsyncKeyState(0x12) & 0x8000) != 0;
                            bool shift = (Native.GetAsyncKeyState(0x10) & 0x8000) != 0;
                            if (ctrl && !alt && !shift)
                            {
                                IntPtr fg = Native.GetForegroundWindow();
                                if (Native.IsFolderWindow(fg) || Native.IsDesktopWindow(fg))
                                {
                                    Program.Trace("V keydown, ctrl=1 fgcls=" + Native.GetClassName(fg));
                                    Action h = OnPasteHotkey;
                                    if (h != null) h();
                                }
                                else if (Clip.HasImageQuick())
                                {
                                    // 诊断：剪贴板里确实是图片，但前台不是文件夹窗口
                                    Program.Trace("V ignored: fg=" + fg + " cls=" + Native.GetClassName(fg));
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 不吞键：Ctrl+V 照常传给系统，正常粘贴完全不受影响
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hook); } catch { }
                _hook = IntPtr.Zero;
            }
            _proc = null;
        }
    }

    // ---------------- 托盘主程序 ----------------

    internal class TrayApp : ApplicationContext
    {
        private readonly Settings settings;
        private readonly SaveService saver = new SaveService();
        private readonly NotifyIcon icon;
        private readonly System.Windows.Forms.Timer timer;
        private readonly KeyboardHook hook;
        private readonly ToolStripMenuItem miFolder;
        private readonly ToolStripMenuItem miPaste;
        private readonly ToolStripMenuItem miCopyOnCopy;
        private readonly ToolStripMenuItem miDate;
        private readonly ToolStripMenuItem miPause;
        private readonly ToolStripMenuItem miAutoStart;
        private readonly ToolStripMenuItem miUrl;

        private uint lastSeq;
        private IntPtr pendingPasteHwnd = IntPtr.Zero;
        private DateTime pendingPasteAt = DateTime.MinValue;
        private readonly bool firstRun;
        private bool hookTried;

        internal TrayApp()
        {
            firstRun = !Settings.Exists();
            settings = Settings.Load();
            try { Directory.CreateDirectory(settings.SaveFolder); } catch { }

            miFolder = new ToolStripMenuItem("保存文件夹…");
            miFolder.Click += OnChooseFolder;

            ToolStripMenuItem miOpen = new ToolStripMenuItem("打开保存文件夹");
            miOpen.Click += OnOpenFolder;

            ToolStripMenuItem miPasteNow = new ToolStripMenuItem("把剪贴板图片存到当前文件夹（手动）");
            miPasteNow.Click += OnManualPaste;

            miPaste = new ToolStripMenuItem("在文件夹里按 Ctrl+V 生成图片文件 ★");
            miPaste.CheckOnClick = true;
            miPaste.Checked = settings.PasteToFolder;
            miPaste.CheckedChanged += delegate
            {
                settings.PasteToFolder = miPaste.Checked;
                settings.Save();
                ShowBalloon(miPaste.Checked ? "粘贴存图已开启" : "粘贴存图已关闭",
                    miPaste.Checked ? "文件夹里按 Ctrl+V，图片就直接变成文件" : "现在 Ctrl+V 不再生成图片文件");
            };

            miCopyOnCopy = new ToolStripMenuItem("复制图片时立刻存到保存文件夹");
            miCopyOnCopy.CheckOnClick = true;
            miCopyOnCopy.Checked = settings.CopyOnCopy;
            miCopyOnCopy.CheckedChanged += delegate { settings.CopyOnCopy = miCopyOnCopy.Checked; settings.Save(); };

            miDate = new ToolStripMenuItem("按日期建子文件夹");
            miDate.CheckOnClick = true;
            miDate.Checked = settings.DateSubfolder;
            miDate.CheckedChanged += delegate { settings.DateSubfolder = miDate.Checked; settings.Save(); };

            miPause = new ToolStripMenuItem("暂停监听");
            miPause.CheckOnClick = true;
            miPause.Checked = settings.Paused;
            miPause.CheckedChanged += delegate
            {
                settings.Paused = miPause.Checked;
                settings.Save();
                lastSeq = Native.GetClipboardSequenceNumber();
                ShowBalloon(settings.Paused ? "已暂停" : "已恢复监听", settings.Paused ? "现在复制/粘贴都不会自动存图" : "一切照常工作");
            };

            miAutoStart = new ToolStripMenuItem("开机自动启动");
            miAutoStart.CheckOnClick = true;
            miAutoStart.Checked = settings.AutoStart;
            miAutoStart.CheckedChanged += delegate
            {
                settings.AutoStart = miAutoStart.Checked;
                settings.Save();
                AutoStartManager.Set(miAutoStart.Checked);
            };

            miUrl = new ToolStripMenuItem("复制图片链接时自动下载原图");
            miUrl.CheckOnClick = true;
            miUrl.Checked = settings.DownloadImageUrls;
            miUrl.CheckedChanged += delegate { settings.DownloadImageUrls = miUrl.Checked; settings.Save(); };

            ToolStripMenuItem miHelp = new ToolStripMenuItem("使用说明");
            miHelp.Click += OnHelp;

            ToolStripMenuItem miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate { ExitThread(); };

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Items.Add(miFolder);
            menu.Items.Add(miOpen);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPaste);
            menu.Items.Add(miPasteNow);
            menu.Items.Add(miCopyOnCopy);
            menu.Items.Add(miDate);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miPause);
            menu.Items.Add(miAutoStart);
            menu.Items.Add(miUrl);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miHelp);
            menu.Items.Add(miExit);

            icon = new NotifyIcon();
            icon.Icon = BuildIcon();
            icon.Text = "图片直存 · Ctrl+V 即存";
            icon.ContextMenuStrip = menu;
            icon.Visible = true;
            icon.DoubleClick += OnOpenFolder;

            UpdateFolderMenuText();

            if (firstRun) settings.Save();

            lastSeq = Native.GetClipboardSequenceNumber();

            hook = new KeyboardHook();
            hook.OnPasteHotkey = OnPasteHotkey;

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 400;
            timer.Tick += OnTick;
            timer.Start();

            // 钩子在消息循环跑起来之后再装
            Application.Idle += OnFirstIdle;
        }

        private void OnFirstIdle(object sender, EventArgs e)
        {
            if (hookTried) return;
            hookTried = true;
            Application.Idle -= OnFirstIdle;

            bool ok = hook.Install();
            Program.Trace("hook install=" + ok + " err=" + Marshal.GetLastWin32Error());
            if (!ok)
            {
                ShowBalloon("功能受限", "Ctrl+V 存图没能启用（可能被安全软件拦截）\n可先用菜单里的「把剪贴板图片存到当前文件夹」");
                Program.Log(new Exception("SetWindowsHookEx failed, err=" + Marshal.GetLastWin32Error()));
            }
            else if (firstRun)
            {
                ShowBalloon("已就绪：Ctrl+V 就能存图",
                    "复制图片后，打开任意文件夹按 Ctrl+V，\n图片就会直接变成文件夹里的 PNG 文件");
            }
        }

        private void UpdateFolderMenuText()
        {
            string t = settings.SaveFolder;
            if (t != null && t.Length > 40) t = t.Substring(0, 6) + "…" + t.Substring(t.Length - 30);
            miFolder.Text = "保存文件夹：" + t;
        }

        private void OnPasteHotkey()
        {
            // 极轻：只记下前台窗口，真正的保存交给定时器
            if (settings.Paused) return;
            if (!settings.PasteToFolder) return;
            pendingPasteHwnd = Native.GetForegroundWindow();
            pendingPasteAt = DateTime.Now;
            Program.Trace("hotkey: hwnd=" + pendingPasteHwnd + " cls=" + Native.GetClassName(pendingPasteHwnd));
        }

        private void OnTick(object sender, EventArgs e)
        {
            try
            {
                if (pendingPasteAt != DateTime.MinValue)
                {
                    DateTime at = pendingPasteAt;
                    IntPtr hwnd = pendingPasteHwnd;
                    pendingPasteAt = DateTime.MinValue;
                    pendingPasteHwnd = IntPtr.Zero;
                    if ((DateTime.Now - at).TotalMilliseconds < 3000)
                        HandlePaste(hwnd);
                }

                uint seq = Native.GetClipboardSequenceNumber();
                if (seq == lastSeq) return;
                lastSeq = seq;
                if (settings.Paused) return;
                if (!settings.CopyOnCopy) return;
                HandleClipboardCopy();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // ---------- 核心：Ctrl+V 落盘 ----------

        private void HandlePaste(IntPtr hwnd)
        {
            // 剪贴板里是"文件"就交给资源管理器自己粘贴，绝不插手
            if (Clip.HasFileDrop()) return;
            if (!Clip.HasImageQuick()) return;

            string folder = ResolveFolderForWindow(hwnd);
            Program.Trace("paste: hwnd=" + hwnd + " cls=" + Native.GetClassName(hwnd) +
                " folderWindow=" + Native.IsFolderWindow(hwnd) + " desktop=" + Native.IsDesktopWindow(hwnd) +
                " resolved=" + folder);
            if (folder == null) return;

            IDataObject dobj = Clip.GetDataObject(4);
            Bitmap bmp = Clip.GetImage(dobj);
            if (bmp == null)
            {
                ShowBalloon("这张图读不出来", "有些网站的图片被保护了，试试右键另存为或截图");
                return;
            }

            try
            {
                if (settings.DateSubfolder) folder = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd"));
                string saved = saver.SaveBitmap(bmp, folder, settings.FilePrefix);
                if (saved != null)
                    ShowBalloon("已粘贴保存", Path.GetFileName(saved) + "\n→ " + folder);
                else
                    ShowBalloon("重复图片已跳过", "同一张图 8 秒内只存一次");
            }
            catch (Exception ex)
            {
                ShowBalloon("保存失败", ex.Message);
                Program.Log(ex);
            }
            finally { bmp.Dispose(); }
        }

        private string ResolveFolderForWindow(IntPtr hwnd)
        {
            if (Native.IsDesktopWindow(hwnd))
            {
                string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (Directory.Exists(desk)) return desk;
            }
            else if (Native.IsFolderWindow(hwnd))
            {
                string p = ExplorerPath.GetFolder(hwnd);
                if (!String.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
            }
            else
            {
                // 前台不是文件夹（比如从菜单手动触发），退回保存文件夹
                return settings.SaveFolder;
            }
            return settings.SaveFolder;
        }

        private void OnManualPaste(object sender, EventArgs e)
        {
            if (Clip.HasFileDrop())
            {
                ShowBalloon("剪贴板里是文件", "这种情况请直接在文件夹里按 Ctrl+V");
                return;
            }
            if (!Clip.HasImageQuick())
            {
                ShowBalloon("剪贴板里没有图片", "先去浏览器里右键「复制图片」");
                return;
            }
            HandlePaste(Native.GetForegroundWindow());
        }

        // ---------- 可选：复制即存 ----------

        private void HandleClipboardCopy()
        {
            IDataObject dobj = Clip.GetDataObject(4);
            if (dobj == null) return;

            try
            {
                if (dobj.GetDataPresent(DataFormats.FileDrop))
                {
                    string[] files = dobj.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        bool any = false;
                        foreach (string f in files)
                        {
                            if (IsImageFile(f)) { SaveExistingFile(f); any = true; }
                        }
                        if (any) return;
                    }
                }
            }
            catch (Exception ex) { Program.Log(ex); }

            Bitmap bmp = Clip.GetImage(dobj);
            if (bmp != null)
            {
                try
                {
                    string folder = settings.SaveFolder;
                    if (settings.DateSubfolder) folder = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd"));
                    string saved = saver.SaveBitmap(bmp, folder, settings.FilePrefix);
                    if (saved != null) ShowBalloon("已自动保存", Path.GetFileName(saved) + "\n→ " + folder);
                }
                catch (Exception ex) { ShowBalloon("保存失败", ex.Message); Program.Log(ex); }
                finally { bmp.Dispose(); }
                return;
            }

            if (settings.DownloadImageUrls)
            {
                string text = Clip.GetText(dobj);
                if (LooksLikeImageUrl(text))
                {
                    string url = text.Trim();
                    Thread t = new Thread(delegate () { DownloadUrl(url); });
                    t.IsBackground = true;
                    t.Start();
                }
            }
        }

        private static bool IsImageFile(string path)
        {
            try
            {
                if (String.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".png": case ".jpg": case ".jpeg": case ".gif": case ".webp":
                    case ".bmp": case ".tif": case ".tiff": case ".avif": case ".heic":
                    case ".ico": case ".svg":
                        return true;
                }
            }
            catch { }
            return false;
        }

        private void SaveExistingFile(string path)
        {
            try
            {
                string ext = Path.GetExtension(path);
                byte[] data = File.ReadAllBytes(path);
                string folder = settings.SaveFolder;
                if (settings.DateSubfolder) folder = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd"));
                string saved = saver.SaveBytes(data, ext, folder, settings.FilePrefix, Path.GetFileNameWithoutExtension(path));
                if (saved != null) ShowBalloon("已复制图片文件", Path.GetFileName(saved) + "\n→ " + folder);
            }
            catch (Exception ex) { ShowBalloon("保存失败", ex.Message); Program.Log(ex); }
        }

        private static bool LooksLikeImageUrl(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t.Length < 12 || t.Length > 2000) return false;
            if (t.IndexOf('\n') >= 0 || t.IndexOf('\r') >= 0) return false;
            if (!(t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return false;

            string path = t;
            int q = path.IndexOfAny(new char[] { '?', '#' });
            if (q > 0) path = path.Substring(0, q);
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".gif":
                case ".webp": case ".bmp": case ".avif":
                    return true;
            }
            return false;
        }

        private void DownloadUrl(string url)
        {
            try
            {
                byte[] data;
                using (WebClient wc = new WebClient())
                {
                    wc.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    wc.Headers.Add("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
                    data = wc.DownloadData(url);
                }
                if (data == null || data.Length < 24) throw new Exception("服务器返回内容为空");

                string ext = GuessExt(url, data);
                string folder = settings.SaveFolder;
                if (settings.DateSubfolder) folder = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd"));
                string saved = saver.SaveBytes(data, ext, folder, settings.FilePrefix, null);
                if (saved != null) ShowBalloon("已下载原图", Path.GetFileName(saved) + "\n→ " + folder);
            }
            catch (Exception ex)
            {
                ShowBalloon("下载失败", "可能被网站防盗链拦截\n" + ex.Message);
                Program.Log(ex);
            }
        }

        private static string GuessExt(string url, byte[] data)
        {
            string path = url;
            int q = path.IndexOfAny(new char[] { '?', '#' });
            if (q > 0) path = path.Substring(0, q);
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": case ".jpg": case ".jpeg": case ".gif":
                case ".webp": case ".bmp": case ".avif":
                    return Path.GetExtension(path).ToLowerInvariant();
            }
            if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50) return ".png";
            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8) return ".jpg";
            if (data.Length >= 4 && data[0] == 0x47 && data[1] == 0x49) return ".gif";
            if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D) return ".bmp";
            if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[8] == 0x57 && data[9] == 0x45) return ".webp";
            return ".png";
        }

        // ---------- 菜单动作 ----------

        private void OnChooseFolder(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择图片自动保存到的文件夹";
                dlg.ShowNewFolderButton = true;
                try { if (Directory.Exists(settings.SaveFolder)) dlg.SelectedPath = settings.SaveFolder; } catch { }
                if (dlg.ShowDialog() == DialogResult.OK)
                {
                    settings.SaveFolder = dlg.SelectedPath;
                    settings.Save();
                    UpdateFolderMenuText();
                    ShowBalloon("保存位置已更新", settings.SaveFolder);
                }
            }
        }

        private void OnOpenFolder(object sender, EventArgs e)
        {
            try
            {
                string folder = settings.SaveFolder;
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex) { ShowBalloon("打不开文件夹", ex.Message); }
        }

        private void OnHelp(object sender, EventArgs e)
        {
            try
            {
                string md = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "使用说明.md");
                if (File.Exists(md)) System.Diagnostics.Process.Start("notepad.exe", "\"" + md + "\"");
                else
                    MessageBox.Show(
                        "1. 浏览器里右键「复制图片」\n" +
                        "2. 打开任意文件夹，按 Ctrl+V —— 图片直接变成文件夹里的 PNG 文件\n" +
                        "3. 桌面按 Ctrl+V 就存到桌面\n" +
                        "4. 托盘图标右键可设置保存文件夹、暂停、开机自启",
                        "图片直存 使用说明", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        private void ShowBalloon(string title, string text)
        {
            try
            {
                icon.BalloonTipTitle = title;
                icon.BalloonTipText = text;
                icon.BalloonTipIcon = ToolTipIcon.Info;
                icon.ShowBalloonTip(2500);
            }
            catch { }
        }

        protected override void ExitThreadCore()
        {
            try { timer.Stop(); } catch { }
            try { timer.Dispose(); } catch { }
            try { hook.Dispose(); } catch { }
            try { icon.Visible = false; } catch { }
            try { icon.Dispose(); } catch { }
            base.ExitThreadCore();
        }

        private static Icon BuildIcon()
        {
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (Brush body = new SolidBrush(Color.FromArgb(0, 120, 215)))
                    g.FillRectangle(body, 2, 8, 28, 19);
                using (Brush tab = new SolidBrush(Color.FromArgb(0, 99, 177)))
                    g.FillRectangle(tab, 2, 5, 13, 6);
                using (Brush inner = new SolidBrush(Color.White))
                    g.FillRectangle(inner, 4, 11, 24, 14);
                using (Brush hill = new SolidBrush(Color.FromArgb(46, 160, 92)))
                    g.FillPolygon(hill, new Point[] { new Point(5, 24), new Point(12, 15), new Point(19, 24) });
                using (Brush sun = new SolidBrush(Color.FromArgb(255, 186, 32)))
                    g.FillEllipse(sun, 17, 13, 6, 6);
                using (Pen arrow = new Pen(Color.FromArgb(214, 62, 62), 3.5f))
                {
                    arrow.StartCap = LineCap.Round;
                    arrow.EndCap = LineCap.Round;
                    g.DrawLine(arrow, 26, 4, 26, 13);
                    g.DrawLine(arrow, 22, 9, 26, 13);
                    g.DrawLine(arrow, 30, 9, 26, 13);
                }
            }
            IntPtr h = bmp.GetHicon();
            bmp.Dispose();
            try { return Icon.FromHandle(h); }
            catch { return SystemIcons.Application; }
        }
    }

    // ---------------- 自检 ----------------

    internal static class SelfTest
    {
        private static StringBuilder _log = new StringBuilder();

        private static void W(string line)
        {
            _log.AppendLine(line);
            try { Console.WriteLine(line); } catch { }
        }

        internal static void Run()
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            string folder = Path.Combine(Path.GetDirectoryName(typeof(SelfTest).Assembly.Location) ?? ".", "自检");
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }

            SaveService svc = new SaveService();
            W("保存目录: " + folder);

            using (Bitmap b1 = MakeTestBitmap(Color.FromArgb(0, 120, 215)))
            {
                W("第一次保存: " + (svc.SaveBitmap(b1, folder, "img") ?? "失败"));
                W("重复保存(应为空): " + (svc.SaveBitmap(b1, folder, "img") ?? "已跳过(正确)"));
            }

            using (Bitmap b2 = MakeTestBitmap(Color.FromArgb(220, 80, 60)))
                W("第二张不同图片: " + (svc.SaveBitmap(b2, folder, "img") ?? "失败"));

            byte[] fake = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6, 7, 8 };
            W("带原文件名保存: " + (svc.SaveBytes(fake, ".png", folder, "img", "原文件名") ?? "失败"));

            string[] files = Directory.GetFiles(folder);
            W("目录内文件数: " + files.Length);
            foreach (string f in files) W("  " + Path.GetFileName(f) + "  " + new FileInfo(f).Length + " 字节");
            W(files.Length >= 3 ? "SELFTEST OK" : "SELFTEST FAILED");

            try
            {
                string report = Path.Combine(Path.GetDirectoryName(typeof(SelfTest).Assembly.Location) ?? ".", "自检报告.txt");
                File.WriteAllText(report, _log.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        private static Bitmap MakeTestBitmap(Color c)
        {
            Bitmap b = new Bitmap(240, 160, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                using (LinearGradientBrush lg = new LinearGradientBrush(new Rectangle(0, 0, 240, 160), c, Color.White, 45f))
                    g.FillRectangle(lg, 0, 0, 240, 160);
                using (Font f = new Font("微软雅黑", 16f))
                    g.DrawString("测试 " + DateTime.Now.ToString("HH:mm:ss.fff"), f, Brushes.Black, 12, 110);
            }
            return b;
        }
    }
}
