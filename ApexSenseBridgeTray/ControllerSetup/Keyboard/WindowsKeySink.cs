using System;
using System.Runtime.InteropServices;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The one place the keyboard sends real input. Never built into the tests.
    internal sealed class WindowsKeySink : IKeySink
    {
        private const uint InputKeyboard = 1;
        private const uint Extended = 0x1, Released = 0x2, Unicode = 0x4, ScanCode = 0x8;

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort VirtualKey, Scan;
            public uint Flags, Time;
            public IntPtr Extra;
        }

        // Padded to the size of the largest member, the mouse's.
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MousePadding Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MousePadding
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputUnion Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, Input[] inputs, int size);

        public bool Send(KeyStroke stroke)
        {
            var input = new Input { Type = InputKeyboard };
            input.Data.Keyboard = stroke.Unicode != '\0'
                ? new KeyboardInput { Scan = stroke.Unicode, Flags = Unicode | (stroke.Up ? Released : 0) }
                : new KeyboardInput
                {
                    Scan = stroke.Scan,
                    Flags = ScanCode | (stroke.Extended ? Extended : 0) | (stroke.Up ? Released : 0)
                };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(Input))) == 1;
        }
    }
}
