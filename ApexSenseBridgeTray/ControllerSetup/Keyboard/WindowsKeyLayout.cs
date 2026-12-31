using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // A Windows keyboard layout, only asked about. ToUnicodeEx is told to leave
    // the keyboard's state, with any pending accent, as it is.
    internal sealed class WindowsKeyLayout : IKeyLayout
    {
        private const uint VirtualKeyToScanEx = 4, ScanToVirtualKeyEx = 3, KeepState = 4;
        private const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkCapital = 0x14;

        internal Func<bool> CapsLock = CapsLockState.IsOn;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern short VkKeyScanExW(char c, IntPtr layout);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint MapVirtualKeyExW(uint code, uint mapType, IntPtr layout);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int ToUnicodeEx(uint virtualKey, uint scan, byte[] state,
            [Out] StringBuilder buffer, int size, uint flags, IntPtr layout);

        internal IntPtr Handle { get; private set; }

        internal WindowsKeyLayout(IntPtr handle)
        {
            Handle = handle;
        }

        public bool TryChar(char c, out CharKey key)
        {
            key = new CharKey();
            var found = VkKeyScanExW(c, Handle);
            if (found == -1) return false;
            var virtualKey = (uint)(found & 0xFF);
            var state = (found >> 8) & 0xFF;
            // Anything past Shift, Ctrl and Alt needs keys we cannot name.
            if (state > 7) return false;
            var scan = MapVirtualKeyExW(virtualKey, VirtualKeyToScanEx, Handle);
            if (scan == 0) return false;
            key.Scan = (ushort)(scan & 0xFF);
            key.Extended = (scan >> 8) == 0xE0;
            key.Shift = (state & 1) != 0;
            key.Ctrl = (state & 2) != 0;
            key.Alt = (state & 4) != 0;
            char typed;
            key.Dead = Translate(virtualKey, key.Scan, key.Shift, key.Ctrl, key.Alt, false, out typed) < 0;
            return true;
        }

        public char CharAt(ushort scan)
        {
            var virtualKey = MapVirtualKeyExW(scan, ScanToVirtualKeyEx, Handle);
            char typed;
            return virtualKey != 0 && Translate(virtualKey, scan, false, false, false, false, out typed) != 0
                ? typed : '\0';
        }

        public bool CapsInverts(char c, CharKey key)
        {
            if (key.Dead || !CapsLock()) return false;
            var virtualKey = MapVirtualKeyExW(key.Scan, ScanToVirtualKeyEx, Handle);
            char typed;
            // With Caps Lock on, does the plain combination still give the character?
            return Translate(virtualKey, key.Scan, key.Shift, key.Ctrl, key.Alt, true, out typed) == 1 && typed != c;
        }

        private int Translate(uint virtualKey, ushort scan, bool shift, bool ctrl, bool alt, bool caps, out char typed)
        {
            var state = new byte[256];
            if (shift) state[VkShift] = 0x80;
            if (ctrl) state[VkControl] = 0x80;
            if (alt) state[VkMenu] = 0x80;
            if (caps) state[VkCapital] = 1;
            var buffer = new StringBuilder(8);
            var result = ToUnicodeEx(virtualKey, scan, state, buffer, buffer.Capacity, KeepState, Handle);
            typed = buffer.Length > 0 ? buffer[0] : '\0';
            return result;
        }
    }

    // Caps Lock for a program that never has the focus. GetKeyState follows the calling
    // thread's own input, and GetAsyncKeyState does not report toggles. So the keyboard
    // light the system keeps is asked for. That request is documented for drivers only,
    // so GetKeyState stands in when no keyboard answers it.
    internal static class CapsLockState
    {
        private const uint QueryIndicators = 0x000B0040;
        private const int CapsLight = 4, VkCapital = 0x14;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref ushort input, int inputSize,
            [Out] ushort[] output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("user32.dll")]
        private static extern short GetKeyState(int key);

        internal static bool IsOn()
        {
            return Decide(Lights(), () => (GetKeyState(VkCapital) & 1) != 0);
        }

        // One keyboard with the light on is enough: one that was never told reads as off.
        internal static bool Decide(IList<int> lights, Func<bool> threadState)
        {
            return lights.Count == 0 ? threadState() : lights.Any(flags => (flags & CapsLight) != 0);
        }

        // The lights of each keyboard device that answers. Opened with no access rights.
        private static List<int> Lights()
        {
            var lights = new List<int>();
            for (var index = 0; index < 8; index++)
            {
                using (var device = CreateFileW(@"\\?\GLOBALROOT\Device\KeyboardClass" + index, 0, 3, IntPtr.Zero,
                    3, 0, IntPtr.Zero))
                {
                    if (device.IsInvalid) continue;
                    ushort unit = 0;
                    var output = new ushort[2];
                    int returned;
                    if (DeviceIoControl(device, QueryIndicators, ref unit, sizeof(ushort), output, 4, out returned,
                        IntPtr.Zero) && returned == 4)
                        lights.Add(output[1]);
                }
            }
            return lights;
        }
    }
}
