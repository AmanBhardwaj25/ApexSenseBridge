using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // While the capture box has focus, keys come here instead of going to
    // Windows, so that Win, Alt+Tab and Alt+F4 can be typed. Installed only
    // then and removed as soon as the box or the window loses focus.
    internal sealed class KeyCaptureHook : IDisposable
    {
        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyData { internal uint VirtualKey, ScanCode, Flags, Time; internal IntPtr Extra; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        private readonly HashSet<uint> swallowed = new HashSet<uint>();
        private readonly IntPtr window;
        private readonly Action<string, bool> key;
        private readonly HookProc callback;
        private IntPtr hook;

        internal bool Installed { get { return hook != IntPtr.Zero; } }

        // key: the token and whether it went down.
        internal KeyCaptureHook(IntPtr window, Action<string, bool> key)
        {
            this.window = window;
            this.key = key;
            callback = OnKey;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        }

        private IntPtr OnKey(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0 && GetForegroundWindow() == window)
            {
                var info = (KeyData)Marshal.PtrToStructure(data, typeof(KeyData));
                bool down = message.ToInt32() == 0x100 || message.ToInt32() == 0x104;
                var token = KeyCapture.Token((int)info.VirtualKey, (info.Flags & 1) != 0 &&
                    (info.VirtualKey == 0x0D || info.VirtualKey == 0x11 || info.VirtualKey == 0x12));
                if (token != null)
                {
                    // A key that was already down keeps its release.
                    if (down) swallowed.Add(info.VirtualKey);
                    else if (!swallowed.Remove(info.VirtualKey)) return CallNextHookEx(hook, code, message, data);
                    key(token, down);
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(hook, code, message, data);
        }

        public void Dispose()
        {
            if (hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }
}
