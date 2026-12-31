using Microsoft.Win32;
using System;

namespace ApexSenseBridgeTray.Services
{
    // The two per-user values that decide whether Windows starts the Tray.
    internal interface IStartupStore
    {
        string ReadCommand();
        void WriteCommand(string command);
        void DeleteCommand();
        // Windows' own record from its startup settings, or null.
        byte[] ReadApproval();
        void DeleteApproval();
    }

    internal sealed class RegistryStartupStore : IStartupStore
    {
        // The value the installer writes.
        private const string Name = "ApexSenseBridgeTray";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public string ReadCommand()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key == null ? null : key.GetValue(Name) as string;
        }

        public void WriteCommand(string command)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                key.SetValue(Name, command, RegistryValueKind.String);
        }

        public void DeleteCommand() { Delete(RunKey); }

        public byte[] ReadApproval()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(ApprovalKey))
                return key == null ? null : key.GetValue(Name) as byte[];
        }

        public void DeleteApproval() { Delete(ApprovalKey); }

        private static void Delete(string path)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(path, true))
                if (key != null) key.DeleteValue(Name, false);
        }
    }

    internal enum StartupState { Off, On, DisabledByWindows }

    internal sealed class StartWithWindows
    {
        // Set by the app; null in tests, so they never reach the registry.
        internal static StartWithWindows Current;

        private readonly IStartupStore store;
        private readonly string executable;

        internal StartWithWindows(IStartupStore store, string executable)
        {
            this.store = store;
            this.executable = executable;
        }

        // Null when it cannot be read.
        internal StartupState? Read()
        {
            try
            {
                if (string.IsNullOrWhiteSpace(store.ReadCommand())) return StartupState.Off;
                var approval = store.ReadApproval();
                // An odd first byte: disabled in Task Manager or Windows Settings.
                return approval != null && approval.Length > 0 && (approval[0] & 1) != 0
                    ? StartupState.DisabledByWindows : StartupState.On;
            }
            catch (Exception error)
            {
                Common.AppLog.WriteLine("tray_crash.log", "[StartWithWindows] " + error.Message);
                return null;
            }
        }

        // Turning it on also lifts a disable set in Windows: the user just asked for it.
        internal bool Set(bool on)
        {
            try
            {
                if (on)
                {
                    store.WriteCommand("\"" + executable + "\"");
                    store.DeleteApproval();
                }
                else store.DeleteCommand();
                return true;
            }
            catch (Exception error)
            {
                Common.AppLog.WriteLine("tray_crash.log", "[StartWithWindows] " + error.Message);
                return false;
            }
        }
    }
}
