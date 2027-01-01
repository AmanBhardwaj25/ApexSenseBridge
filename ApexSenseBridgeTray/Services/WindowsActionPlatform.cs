using ApexSenseBridgeTray.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ApexSenseBridgeTray.Services
{
    // The real effects behind actions and HELD releases. Never built into the tests.
    internal sealed class WindowsActionPlatform : IActionPlatform, IHeldInputReleaser
    {
        private const uint InputMouse = 0, InputKeyboard = 1;
        private const uint KeyExtended = 0x0001, KeyUp = 0x0002;
        private const uint WmClose = 0x0010;
        private const int Restore = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey, Scan;
            public uint Flags, Time;
            public IntPtr Extra;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyboardInput Keyboard;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputUnion Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")]
        private static extern bool LockWorkStation();
        [DllImport("user32.dll")]
        private static extern bool ExitWindowsEx(uint flags, uint reason);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder className, int maximum);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int returned);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        public bool IsElevated
        {
            get
            {
                IntPtr token;
                using (var process = Process.GetCurrentProcess())
                    if (!OpenProcessToken(process.Handle, 0x0008, out token)) return false;
                try
                {
                    int type, length;
                    // TokenElevationType: 2 is the elevated half of a split token.
                    return GetTokenInformation(token, 18, out type, sizeof(int), out length) && type == 2;
                }
                finally { CloseHandle(token); }
            }
        }

        public bool FileExists(string path) { return File.Exists(path); }

        public string SystemDirectory { get { return Environment.SystemDirectory; } }

        public string FindPython()
        {
            var folders = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.Windows) };
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';'));
            foreach (var name in new[] { "py.exe", "python.exe" })
                foreach (var folder in folders)
                {
                    try
                    {
                        if (folder.Length == 0 || !Path.IsPathRooted(folder)) continue;
                        var path = Path.Combine(folder, name);
                        // The Store alias only opens the Store.
                        if (File.Exists(path) && path.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) < 0)
                            return path;
                    }
                    catch (ArgumentException) { }
                }
            return null;
        }

        public void Start(ProgramStart start)
        {
            var info = new ProcessStartInfo(start.FileName, start.Arguments ?? string.Empty)
            {
                WorkingDirectory = start.WorkingDirectory ?? string.Empty,
                // A hidden console program needs CreateNoWindow, which the shell ignores.
                UseShellExecute = !start.Hidden,
                CreateNoWindow = start.Hidden,
                WindowStyle = start.Hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal
            };
            using (Process.Start(info)) { }
        }

        public bool TryFocus(string executablePath)
        {
            bool found = false;
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executablePath)))
                using (process)
                {
                    try
                    {
                        var window = process.MainWindowHandle;
                        if (found || window == IntPtr.Zero ||
                            !string.Equals(NativeMethods.GetProcessPath((uint)process.Id), executablePath,
                                StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsIconic(window)) ShowWindow(window, Restore);
                        SetForegroundWindow(window);
                        found = true;
                    }
                    catch (InvalidOperationException) { }
                }
            return found;
        }

        public void OpenUrl(string url)
        {
            using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { }
        }

        // The bridge's virtual keyboard, when it has one.
        internal Func<IEngineKeys> EngineKeys = () => null;

        public void TapKeys(params ushort[] virtualKeys)
        {
            // 4 is MAPVK_VK_TO_VSC_EX.
            if (EngineKeyCodes.TryTap(EngineKeys(), virtualKeys, k => MapVirtualKey(k, 4))) return;
            var inputs = virtualKeys.Select(k => Key(k, false, false))
                .Concat(virtualKeys.Reverse().Select(k => Key(k, false, true))).ToArray();
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        }

        public void Release(HeldInput held)
        {
            Input input;
            if (held.Scan != 0)
            {
                input = new Input { Type = InputKeyboard };
                // Scan code, key up, and extended for an 0xE0 code.
                input.Data.Keyboard = new KeyboardInput
                {
                    Scan = (ushort)(held.Scan & 0xFF),
                    Flags = 0x0008u | KeyUp | ((held.Scan >> 8) != 0 ? KeyExtended : 0)
                };
            }
            else if (held.MouseButton == null) input = Key(held.VirtualKey, held.NumberPadEnter, true);
            else
            {
                // Left, right, middle, X1, X2 "up" flags; the data names the side button.
                uint flags = held.MouseButton == "left" ? 0x0004u : held.MouseButton == "right" ? 0x0010u
                    : held.MouseButton == "middle" ? 0x0040u : 0x0100u;
                uint data = held.MouseButton == "x1" ? 1u : held.MouseButton == "x2" ? 2u : 0u;
                input = new Input { Type = InputMouse };
                input.Data.Mouse = new MouseInput { Flags = flags, Data = data };
            }
            SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Input)));
        }

        private static Input Key(ushort virtualKey, bool numberPadEnter, bool up)
        {
            bool extended = numberPadEnter || (virtualKey >= 0x21 && virtualKey <= 0x28) ||
                virtualKey == 0x2C || virtualKey == 0x2D || virtualKey == 0x2E || (virtualKey >= 0x5B && virtualKey <= 0x5D) ||
                virtualKey == 0x6F || virtualKey == 0x90 || virtualKey == 0xA3 || virtualKey == 0xA5 ||
                (virtualKey >= 0xA6 && virtualKey <= 0xB7);
            var input = new Input { Type = InputKeyboard };
            input.Data.Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                Scan = (ushort)MapVirtualKey(virtualKey, 0),
                Flags = (extended ? KeyExtended : 0) | (up ? KeyUp : 0)
            };
            return input;
        }

        public void Lock() { LockWorkStation(); }

        public void Suspend(bool hibernate)
        {
            System.Windows.Forms.Application.SetSuspendState(
                hibernate ? System.Windows.Forms.PowerState.Hibernate : System.Windows.Forms.PowerState.Suspend,
                false, false);
        }

        public void LogOff() { ExitWindowsEx(0, 0); }

        public void CloseForegroundWindow()
        {
            var window = NativeMethods.GetForegroundWindow();
            if (window == IntPtr.Zero) return;
            uint processId;
            NativeMethods.GetWindowThreadProcessId(window, out processId);
            var className = new StringBuilder(256);
            GetClassName(window, className, className.Capacity);
            var name = className.ToString();
            using (var own = Process.GetCurrentProcess())
                if (processId == (uint)own.Id || name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd") return;
            PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
