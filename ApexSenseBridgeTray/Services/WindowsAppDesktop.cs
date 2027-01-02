using ApexSenseBridgeTray.Common;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // The real processes and windows. Never built into the tests. Nothing here
    // elevates or changes a system setting.
    internal sealed class WindowsAppDesktop : IAppDesktop
    {
        private delegate bool WindowVisitor(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Placement
        {
            public int Length, Flags, Show, MinX, MinY, MaxX, MaxY;
            public Rect Normal;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size, Time; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public MouseInput Mouse;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, Id;
            public IntPtr Heap;
            public uint Module, Threads, Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }

        [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out bool current);
            [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid desktop);
        }

        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr window, StringBuilder text, int maximum);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr window, bool altTab);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int returned);

        private readonly int session;
        private readonly string user;

        internal WindowsAppDesktop()
        {
            using (var process = Process.GetCurrentProcess()) session = process.SessionId;
            using (var identity = WindowsIdentity.GetCurrent()) user = identity.User.Value;
        }

        public int Session { get { return session; } }
        public string User { get { return user; } }
        public long Now { get { return (long)GetTickCount64(); } }
        public void Sleep(int milliseconds) { Thread.Sleep(milliseconds); }

        public IList<AppProcess> Processes()
        {
            var parents = Parents();
            var result = new List<AppProcess>();
            foreach (var process in Process.GetProcesses())
                using (process)
                {
                    var entry = new AppProcess { Id = process.Id };
                    try { entry.Session = process.SessionId; }
                    catch (InvalidOperationException) { continue; }
                    parents.TryGetValue(entry.Id, out entry.Parent);
                    if (entry.Session == session && entry.Id != 0)
                    {
                        entry.Path = NativeMethods.GetProcessPath((uint)entry.Id);
                        bool elevated;
                        ReadToken(entry.Id, out entry.User, out elevated);
                    }
                    result.Add(entry);
                }
            return result;
        }

        private static Dictionary<int, int> Parents()
        {
            var result = new Dictionary<int, int>();
            var snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) return result;
            try
            {
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                    result[(int)entry.Id] = (int)entry.Parent;
            }
            finally { CloseHandle(snapshot); }
            return result;
        }

        // user is null and elevated true when Windows will not show the token.
        private static void ReadToken(int id, out string user, out bool elevated)
        {
            user = null;
            elevated = true;
            // PROCESS_QUERY_LIMITED_INFORMATION and TOKEN_QUERY.
            var process = OpenProcess(0x1000, false, (uint)id);
            if (process == IntPtr.Zero) return;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(process, 0x0008, out token)) return;
                try
                {
                    using (var identity = new WindowsIdentity(token)) user = identity.User.Value;
                    int value, length;
                    // TokenElevation.
                    elevated = GetTokenInformation(token, 20, out value, sizeof(int), out length) && value != 0;
                }
                catch (ArgumentException) { }
                catch (System.Security.SecurityException) { }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(process); }
        }

        public IList<AppWindow> Windows()
        {
            var result = new List<AppWindow>();
            var desktops = VirtualDesktops();
            EnumWindows((window, parameter) =>
            {
                if (!IsWindowVisible(window)) return true;
                uint id;
                GetWindowThreadProcessId(window, out id);
                var style = GetWindowLong(window, -20); // GWL_EXSTYLE
                var title = new StringBuilder(256);
                GetWindowText(window, title, title.Capacity);
                var placement = new Placement { Length = Marshal.SizeOf(typeof(Placement)) };
                GetWindowPlacement(window, ref placement);
                var popup = GetLastActivePopup(window);
                result.Add(new AppWindow
                {
                    Handle = window,
                    ProcessId = (int)id,
                    Visible = true,
                    Minimised = IsIconic(window),
                    ToolWindow = (style & 0x80) != 0,
                    AppStyle = (style & 0x40000) != 0,
                    NoActivate = (style & 0x08000000) != 0,
                    Owned = GetWindow(window, 4) != IntPtr.Zero, // GW_OWNER
                    Popup = popup != window && IsWindowVisible(popup) && IsWindowEnabled(popup) ? popup : IntPtr.Zero,
                    Cloaked = IsCloaked(window, desktops),
                    Title = title.ToString(),
                    Area = (long)Math.Max(0, placement.Normal.Right - placement.Normal.Left) *
                           Math.Max(0, placement.Normal.Bottom - placement.Normal.Top)
                });
                return true;
            }, IntPtr.Zero);
            // Elevation is asked for once per program, and only for real windows.
            var elevation = new Dictionary<int, bool>();
            foreach (var window in result)
            {
                if (!AppFocus.IsMain(window)) continue;
                bool elevated;
                if (!elevation.TryGetValue(window.ProcessId, out elevated))
                {
                    string owner;
                    ReadToken(window.ProcessId, out owner, out elevated);
                    elevation[window.ProcessId] = elevated;
                }
                window.Elevated = elevated;
            }
            return result;
        }

        private static IVirtualDesktopManager VirtualDesktops()
        {
            try
            {
                return (IVirtualDesktopManager)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")));
            }
            catch (Exception) { return null; }
        }

        private static bool IsCloaked(IntPtr window, IVirtualDesktopManager desktops)
        {
            int cloaked;
            // DWMWA_CLOAKED; 2 is cloaked by the shell, as on another desktop.
            if (DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) != 0 || cloaked == 0) return false;
            if (cloaked != 2 || desktops == null) return true;
            bool current;
            Guid desktop;
            return desktops.IsWindowOnCurrentVirtualDesktop(window, out current) != 0 || current ||
                   desktops.GetWindowDesktopId(window, out desktop) != 0 || desktop == Guid.Empty;
        }

        public IntPtr Foreground() { return GetForegroundWindow(); }

        public int ProcessOf(IntPtr window)
        {
            uint id;
            GetWindowThreadProcessId(window, out id);
            return (int)id;
        }

        public bool IsMinimised(IntPtr window) { return IsIconic(window); }

        public void Restore(IntPtr window) { ShowWindowAsync(window, 9); }

        public void Activate(IntPtr window, int attempt)
        {
            if (attempt == 0) SetForegroundWindow(window);
            else if (attempt == 1)
            {
                // A mouse move by nothing: Windows lets the program that sent
                // the last input choose the foreground window.
                var input = new[] { new Input { Mouse = new MouseInput { Flags = 0x0001 } } };
                SendInput(1, input, Marshal.SizeOf(typeof(Input)));
                SetForegroundWindow(window);
            }
            else if (attempt == 2)
            {
                var front = GetForegroundWindow();
                uint process;
                var thread = GetWindowThreadProcessId(front, out process);
                var own = GetCurrentThreadId();
                var attached = front != IntPtr.Zero && !IsHungAppWindow(front) && AttachThreadInput(own, thread, true);
                try
                {
                    BringWindowToTop(window);
                    SetForegroundWindow(window);
                }
                finally
                {
                    if (attached) AttachThreadInput(own, thread, false);
                }
            }
            else SwitchToThisWindow(window, true);
        }

        public bool InputSince(long time)
        {
            var input = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
            if (!GetLastInputInfo(ref input)) return false;
            var age = unchecked((uint)Environment.TickCount - input.Time);
            return Now - age > time;
        }

        public string ShortcutTarget(string path)
        {
            try
            {
                var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                var link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                    new object[] { path });
                var target = link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                return string.IsNullOrWhiteSpace(target) ? null : target;
            }
            catch (Exception) { return null; }
        }

        public string PlayniteFullscreen()
        {
            foreach (var folder in PlayniteFolders())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(folder)) continue;
                    var path = Path.Combine(folder, AppFocus.PlayniteFullscreenName);
                    if (File.Exists(path)) return path;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        // The installer's entry, the playnite: link, then a running portable copy.
        private static IEnumerable<string> PlayniteFolders()
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    yield return Value(hive, view,
                        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Playnite_is1", "InstallLocation");
            var command = Value(RegistryHive.CurrentUser, RegistryView.Default,
                @"Software\Classes\Playnite\shell\open\command", null);
            if (command != null && command.StartsWith("\"", StringComparison.Ordinal))
            {
                var end = command.IndexOf('"', 1);
                var slash = end > 1 ? command.LastIndexOf('\\', end) : -1;
                if (slash > 1) yield return command.Substring(1, slash - 1);
            }
            foreach (var name in new[] { "Playnite.DesktopApp", "Playnite.FullscreenApp" })
                foreach (var process in Process.GetProcessesByName(name))
                    using (process)
                    {
                        var path = NativeMethods.GetProcessPath((uint)process.Id);
                        if (path != null) yield return Path.GetDirectoryName(path);
                    }
        }

        private static string Value(RegistryHive hive, RegistryView view, string key, string name)
        {
            try
            {
                using (var root = RegistryKey.OpenBaseKey(hive, view))
                using (var found = root.OpenSubKey(key))
                    return found == null ? null : found.GetValue(name) as string;
            }
            catch (Exception) { return null; }
        }
    }
}
