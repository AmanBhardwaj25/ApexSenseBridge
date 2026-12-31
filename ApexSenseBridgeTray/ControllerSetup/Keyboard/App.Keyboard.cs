using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using System;
using System.Runtime.InteropServices;

namespace ApexSenseBridgeTray
{
    // Wires the on-screen keyboard to the action that opens it and to our own views.
    public partial class App
    {
        private KeyboardHost keyboard;

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint thread);

        private void InitializeKeyboard()
        {
            TextEntries.Create = () => new KeyboardTextEntry(LocalizationManager.Get,
                () => new WindowsKeyLayout(GetKeyboardLayout(0)));
            actionRunner.OpenKeyboard = () => Dispatcher.BeginInvoke(new Action(ToggleKeyboard));
        }

        // For a view that needs the controller: true when the strip was open and
        // "then" will run once it has closed.
        private bool CloseKeyboardThen(Action then)
        {
            return keyboard != null && keyboard.CloseThen(then);
        }

        private void ToggleKeyboard()
        {
            if (keyboard == null)
                keyboard = new KeyboardHost(remapping, playniteServer, LocalizationManager.Get, DataFolder.Root)
                {
                    Busy = () => quickPanel != null && quickPanel.IsOpen,
                    ControllerAbsent = () => sessionManager.ControllerLost,
                    Notify = ShowRemapBalloon
                };
            keyboard.Toggle();
        }

        private void DisposeKeyboard()
        {
            if (keyboard != null) keyboard.Dispose();
            keyboard = null;
        }
    }
}
