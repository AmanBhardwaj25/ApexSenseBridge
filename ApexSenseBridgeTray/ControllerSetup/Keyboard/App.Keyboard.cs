using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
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

        private bool IsGameProcess(uint processId)
        {
            var path = NativeMethods.GetProcessPath(processId);
            var owner = string.IsNullOrEmpty(path) ? null : monitorService.FindExecutableOwner(path);
            var custom = owner as CustomGame;
            return owner != null && (custom == null ||
                   custom.StartBridge && custom.Normalized != settings.DefaultCustomAppId);
        }

        private void ToggleKeyboard()
        {
            if (monitorService.HasBlockers) return;
            if (keyboard == null)
                keyboard = new KeyboardHost(remapping, playniteServer, LocalizationManager.Get, DataFolder.Root)
                {
                    Busy = () => quickPanel != null && quickPanel.IsOpen,
                    ControllerAbsent = () => sessionManager.ControllerLost,
                    Notify = ShowRemapBalloon,
                    GameProcess = IsGameProcess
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
