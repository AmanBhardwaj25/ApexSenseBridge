using ApexSenseBridgeTray.Common;
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ApexSenseBridgeTray.Services
{
    // Ctrl+Alt+F12. Use from the UI thread; registered only while a session runs.
    internal sealed class EmergencyStopHotkey : NativeWindow, IDisposable
    {
        private const int HotkeyMessage = 0x0312;
        private const int Id = 0x4153;
        private const uint Alt = 0x0001, Control = 0x0002, NoRepeat = 0x4000;
        private const uint F12 = 0x7B;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        private bool registered;

        internal event Action Pressed;

        internal void SetRegistered(bool wanted)
        {
            if (wanted == registered) return;
            if (!wanted)
            {
                UnregisterHotKey(Handle, Id);
                registered = false;
                return;
            }
            if (Handle == IntPtr.Zero) CreateHandle(new CreateParams());
            registered = RegisterHotKey(Handle, Id, Control | Alt | NoRepeat, F12);
            if (!registered) AppLog.WriteLine("tray_remap.log", "Ctrl+Alt+F12 is taken by another program.");
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == HotkeyMessage && message.WParam.ToInt32() == Id)
            {
                var handler = Pressed;
                if (handler != null) handler();
                return;
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            SetRegistered(false);
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
