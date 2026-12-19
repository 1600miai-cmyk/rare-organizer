using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace RareOrganizer
{
    internal static class EntryPoint
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (Array.IndexOf(args, "--window") >= 0) OpenWindow();
            else Worker.Run(Array.IndexOf(args, "--background") >= 0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OpenWindow()
        {
            Program.Run();
        }
    }

    internal sealed class Worker : IDisposable
    {
        private const string WindowClass = "RareOrganizer.Worker.v2";
        private const uint Tray = 0x8000;
        private const uint Show = Tray + 1;
        internal const uint Reload = Tray + 2;
        internal const uint SortExisting = Tray + 3;
        private const uint Exit = Tray + 4;
        internal static readonly string Executable = Assembly.GetExecutingAssembly().Location;

        private readonly object gate = new object();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly Dictionary<string, Watch> watches = new Dictionary<string, Watch>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer timer;
        private readonly WindowProcedure windowProcedure;
        private readonly uint taskbarCreated;
        private IntPtr handle;
        private NotifyIconData icon;
        private Process ui;
        private bool stopped;
        private bool scanning;
        private long nextScan = Int64.MaxValue;

        internal static void Run(bool background)
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\RareOrganizer.Window.v1", out first))
            {
                if (!first)
                {
                    if (!background)
                    {
                        for (int attempt = 0; attempt < 20 && !Send(Show); attempt++) Thread.Sleep(50);
                    }
                    return;
                }

                using (var worker = new Worker(Settings.EnabledRoots))
                {
                    if (!background) worker.OpenWindow();
                    Message message;
                    while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
                        DispatchMessage(ref message);
                }
            }
        }

        private readonly Func<HashSet<string>> enabledRoots;

        internal Worker(Func<HashSet<string>> enabledRoots)
        {
            this.enabledRoots = enabledRoots;
            timer = new Timer(Scan, null, Timeout.Infinite, Timeout.Infinite);
            windowProcedure = WindowProc;
            taskbarCreated = RegisterWindowMessage("TaskbarCreated");
            IntPtr instance = GetModuleHandle(null);
            var window = new WindowClassData { ClassName = WindowClass, Procedure = windowProcedure, Instance = instance };
            if (RegisterClass(ref window) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            handle = CreateWindowEx(0, WindowClass, "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr image;
            ExtractIconEx(Executable, 0, IntPtr.Zero, out image, 1);
            icon = new NotifyIconData
            {
                Size = Marshal.SizeOf(typeof(NotifyIconData)), Window = handle, Id = 1,
                Flags = 7, Callback = Tray, Icon = image, Tip = "Rare Organizer"
            };
            Shell_NotifyIcon(0, ref icon);
            LoadSettings();
        }

        internal static bool Send(uint message)
        {
            IntPtr window = FindWindow(WindowClass, null);
            return window != IntPtr.Zero && PostMessage(window, message, IntPtr.Zero, IntPtr.Zero);
        }

        internal static void StopForUpdate()
        {
            IntPtr window = FindWindow(WindowClass, null);
            if (window == IntPtr.Zero) return;
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            Process process;
            try { process = Process.GetProcessById((int)pid); }
            catch (ArgumentException) { return; }
            using (process)
            {
                if (!PostMessage(window, Exit, new IntPtr(1), IntPtr.Zero) && !process.HasExited)
                    throw new System.IO.IOException("Couldn't stop the background organizer.");
                if (!process.WaitForExit(5000))
                    throw new System.IO.IOException("The background organizer is still stopping. Retry the update.");
            }
        }

        private void LoadSettings()
        {
            try
            {
                var roots = enabledRoots();
                var removed = new List<Watch>();
                lock (gate)
                {
                    foreach (var old in watches.Keys.Where(root => !roots.Contains(root)).ToArray())
                    {
                        removed.Add(watches[old]);
                        watches.Remove(old);
                    }
                    foreach (var root in roots)
                    {
                        if (watches.ContainsKey(root)) continue;
                        var watch = new Watch(root);
                        watches.Add(root, watch);
                        Schedule(watch, 1);
                    }
                }
                foreach (var watch in removed) watch.Stop();   // outside the lock: see Watch.Stop
            }
            catch (Exception error) { Trace.WriteLine("Couldn't load Rare Organizer settings: " + error.Message); }
        }

        private void QueueAll()
        {
            lock (gate)
            {
                foreach (var watch in watches.Values)
                {
                    watch.QueueExisting();
                    Schedule(watch, 1);
                }
            }
        }

        private void Wake(Watch watch)
        {
            lock (gate) Schedule(watch, 350);
        }

        private void Schedule(Watch watch, int delay)
        {
            Watch current;
            if (stopped || !watches.TryGetValue(watch.Root, out current) || !ReferenceEquals(current, watch)) return;
            long now = clock.ElapsedMilliseconds;
            long due = now + delay;
            if (due < watch.NextScan) watch.NextScan = due;
            if (due >= nextScan) return;
            nextScan = due;
            if (!scanning) timer.Change(delay, Timeout.Infinite);
        }

        private void Scan(object state)
        {
            Watch[] snapshot;
            lock (gate)
            {
                if (stopped || scanning) return;
                scanning = true;
                nextScan = Int64.MaxValue;
                long now = clock.ElapsedMilliseconds;
                snapshot = watches.Values.Where(watch => watch.NextScan <= now).ToArray();
                foreach (var watch in snapshot) watch.NextScan = Int64.MaxValue;
            }

            try
            {
                foreach (var watch in snapshot)
                {
                    int retry = ScanFolder(watch);
                    if (retry > 0)
                        lock (gate) Schedule(watch, retry);
                }
            }
            finally
            {
                lock (gate)
                {
                    if (!stopped)
                    {
                        scanning = false;
                        nextScan = Int64.MaxValue;
                        foreach (var watch in watches.Values) nextScan = Math.Min(nextScan, watch.NextScan);
                        if (nextScan != Int64.MaxValue)
                            timer.Change((int)Math.Max(1, nextScan - clock.ElapsedMilliseconds), Timeout.Infinite);
                    }
                }
            }
        }

        private int ScanFolder(Watch watch)
        {
            try
            {
                bool listening = watch.Listen(() => Wake(watch));
                Organizer.Scan(watch, clock.ElapsedMilliseconds, message => Trace.WriteLine(message));
                if (watch.ScanError != null) watch.ResetListener();
                if (!listening || watch.ScanError != null) return 10000;
                if (watch.ModelRetry || watch.Entries.Values.Any(entry => entry.Pending && !entry.IsModel && !entry.WaitingForDownload))
                    return 1500;
                return 0;
            }
            catch (Exception error)
            {
                Trace.WriteLine("Couldn't scan Rare Organizer folders: " + error.Message);
                return 10000;
            }
        }

        private IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
        {
            if (message == Tray)
            {
                int action = lParam.ToInt32();
                if (action == 0x0203) OpenWindow();
                if (action == 0x0205 || action == 0x007B) ShowMenu();
            }
            else if (message == Show) OpenWindow();
            else if (message == Reload) LoadSettings();
            else if (message == SortExisting) QueueAll();
            else if (message == taskbarCreated) Shell_NotifyIcon(0, ref icon);
            else if (message == Exit || message == 0x0010 || (message == 0x0016 && wParam != IntPtr.Zero))
            {
                if (wParam == IntPtr.Zero && ui != null && !ui.HasExited)
                    PostMessage(ui.MainWindowHandle, 0x0010, IntPtr.Zero, IntPtr.Zero);
                PostQuitMessage(0);
            }
            else return DefWindowProc(window, message, wParam, lParam);
            return IntPtr.Zero;
        }

        private void OpenWindow()
        {
            try
            {
                if (ui != null && !ui.HasExited)
                {
                    ui.Refresh();
                    var main = ui.MainWindowHandle;
                    if (main != IntPtr.Zero)
                    {
                        ShowWindowAsync(main, 9);
                        SetForegroundWindow(main);
                    }
                    return;
                }
                if (ui != null) ui.Dispose();
                ui = Process.Start(new ProcessStartInfo(Executable, "--window") { UseShellExecute = false });
            }
            catch (Win32Exception error) { Trace.WriteLine(error.Message); }
        }

        private void ShowMenu()
        {
            IntPtr menu = CreatePopupMenu();
            try
            {
                AppendMenu(menu, 0, new UIntPtr(1), "Open Rare Organizer");
                AppendMenu(menu, 0x800, UIntPtr.Zero, null);
                AppendMenu(menu, 0, new UIntPtr(2), "Quit");
                var point = new Point();
                if (!GetCursorPos(out point)) return;
                SetForegroundWindow(handle);
                uint choice = TrackPopupMenu(menu, 0x0102, point.X, point.Y, 0, handle, IntPtr.Zero);
                if (choice == 1) OpenWindow();
                if (choice == 2) Send(Exit);
                PostMessage(handle, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { DestroyMenu(menu); }
        }

        public void Dispose()
        {
            Watch[] remaining;
            lock (gate)
            {
                stopped = true;
                timer.Dispose();
                remaining = watches.Values.ToArray();
            }
            foreach (var watch in remaining) watch.Stop();
            Shell_NotifyIcon(2, ref icon);
            if (icon.Icon != IntPtr.Zero) DestroyIcon(icon.Icon);
            if (ui != null) ui.Dispose();
            DestroyWindow(handle);
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClassData
        {
            public uint Style;
            public WindowProcedure Procedure;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string MenuName, ClassName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            public IntPtr Window;
            public uint Id;
            public IntPtr WParam, LParam;
            public uint Time;
            public Point Position;
            public uint Private;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NotifyIconData
        {
            public int Size;
            public IntPtr Window;
            public uint Id, Flags, Callback;
            public IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
            public uint State, StateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
            public uint Timeout;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
            public uint InfoFlags;
            public Guid Item;
            public IntPtr BalloonIcon;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string module);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClass(ref WindowClassData window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width,
            int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string text);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int exitCode);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetMessage(out Message message, IntPtr window, uint minimum, uint maximum);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DispatchMessage(ref Message message);
        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string text);
        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr owner, IntPtr ignored);
        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);
    }
}
