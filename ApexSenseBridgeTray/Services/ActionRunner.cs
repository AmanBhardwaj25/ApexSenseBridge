using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class ProgramStart
    {
        internal string FileName;
        // Already quoted.
        internal string Arguments;
        internal string WorkingDirectory;
        internal bool Hidden;
    }

    // Everything an action can do to the computer. Tests use a fake.
    internal interface IActionPlatform
    {
        // True when the Tray runs elevated, so that a child would too.
        bool IsElevated { get; }
        bool FileExists(string path);
        // The full path of python.exe or py.exe, or null.
        string FindPython();
        string SystemDirectory { get; }
        void Start(ProgramStart start);
        bool TryFocus(string executablePath);
        void OpenUrl(string url);
        // Pressed in order, released in reverse.
        void TapKeys(params ushort[] virtualKeys);
        void Lock();
        void Suspend(bool hibernate);
        void LogOff();
        void CloseForegroundWindow();
    }

    // Carries out a Tray action from the user's own saved profile.
    internal sealed class ActionRunner
    {
        private readonly IActionPlatform platform;
        private readonly Func<TrayAction, bool> confirm;
        private readonly object sync = new object();
        private bool confirming;
        // Opens the quick settings panel; null when the Tray cannot.
        internal Action OpenControllerSettings;
        // Opens or closes the on-screen keyboard; null when the Tray cannot.
        internal Action OpenKeyboard;
        // "Open or focus an app"; null when the Tray cannot.
        internal AppFocus Focus;

        internal ActionRunner(IActionPlatform platform, Func<TrayAction, bool> confirm)
        {
            this.platform = platform;
            this.confirm = confirm;
        }

        internal static bool NeedsConfirmation(TrayAction action)
        {
            return action.Confirm ?? (action.Type == "system" &&
                (action.Command == "logOut" || action.Command == "shutDown" || action.Command == "hibernate"));
        }

        // False with a reason: "invalid", "missing", "elevated", "python",
        // "nowindow", "notfront", "adminfocus" or "failed". A declined confirmation is true: nothing went wrong.
        internal bool Run(TrayAction action, out string error)
        {
            error = null;
            if (ProfileText.CheckTrayAction(action) != null) { error = "invalid"; return false; }
            try
            {
                if (NeedsConfirmation(action))
                {
                    // Turbo or repeated presses never stack dialogs.
                    lock (sync)
                    {
                        if (confirming) return true;
                        confirming = true;
                    }
                    try { if (confirm == null || !confirm(action)) return true; }
                    finally { lock (sync) confirming = false; }
                }
                switch (action.Type)
                {
                    case "launch": return Launch(action, out error);
                    case "script": return Script(action, out error);
                    case "url":
                        if (platform.IsElevated) { error = "elevated"; return false; }
                        platform.OpenUrl(new Uri(action.Url).AbsoluteUri);
                        return true;
                    case "media":
                        platform.TapKeys(MediaKey(action.Command));
                        return true;
                    default:
                        System(action.Command);
                        return true;
                }
            }
            catch (Exception)
            {
                error = "failed";
                return false;
            }
        }

        private static string WorkingDirectory(TrayAction action)
        {
            return string.IsNullOrEmpty(action.WorkingDirectory)
                ? Path.GetDirectoryName(action.Path) : action.WorkingDirectory;
        }

        private bool Launch(TrayAction action, out string error)
        {
            error = null;
            if (action.OpenOrFocus)
            {
                if (Focus != null) return Focus.Run(action, platform, out error);
                error = "failed";
                return false;
            }
            if (action.FocusIfRunning && platform.TryFocus(action.Path)) return true;
            if (platform.IsElevated) { error = "elevated"; return false; }
            if (!platform.FileExists(action.Path)) { error = "missing"; return false; }
            platform.Start(new ProgramStart
            {
                FileName = action.Path,
                Arguments = CommandLine.Join(action.Arguments),
                WorkingDirectory = WorkingDirectory(action),
                Hidden = action.Hidden
            });
            return true;
        }

        private bool Script(TrayAction action, out string error)
        {
            error = null;
            if (platform.IsElevated) { error = "elevated"; return false; }
            if (!platform.FileExists(action.Path)) { error = "missing"; return false; }
            var start = new ProgramStart { WorkingDirectory = WorkingDirectory(action), Hidden = action.Hidden };
            var arguments = action.Arguments ?? new List<string>();
            var withScript = new[] { action.Path }.Concat(arguments);
            switch (Path.GetExtension(action.Path).ToLowerInvariant())
            {
                case ".ps1":
                    start.FileName = Path.Combine(platform.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                    start.Arguments = "-NoProfile -ExecutionPolicy RemoteSigned -File " + CommandLine.Join(withScript);
                    break;
                case ".bat":
                case ".cmd":
                    // Every part is quoted and none may hold " % or !, so cmd
                    // reads the whole line as plain text.
                    start.FileName = Path.Combine(platform.SystemDirectory, "cmd.exe");
                    start.Arguments = "/d /v:off /s /c \"" +
                        string.Join(" ", withScript.Select(a => "\"" + a + "\"").ToArray()) + "\"";
                    break;
                case ".py":
                    start.FileName = platform.FindPython();
                    if (start.FileName == null) { error = "python"; return false; }
                    start.Arguments = CommandLine.Join(withScript);
                    break;
                default:
                    // AutoHotkey through its file association.
                    start.FileName = action.Path;
                    start.Arguments = CommandLine.Join(arguments);
                    break;
            }
            platform.Start(start);
            return true;
        }

        internal static ushort MediaKey(string command)
        {
            switch (command)
            {
                case "volumeUp": return 0xAF;
                case "volumeDown": return 0xAE;
                case "mute": return 0xAD;
                case "next": return 0xB0;
                case "previous": return 0xB1;
                default: return 0xB3;
            }
        }

        private void System(string command)
        {
            const ushort control = 0x11, shift = 0x10, escape = 0x1B, windows = 0x5B;
            switch (command)
            {
                case "lock": platform.Lock(); break;
                case "sleep": platform.Suspend(false); break;
                case "hibernate": platform.Suspend(true); break;
                case "logOut": platform.LogOff(); break;
                case "shutDown":
                    platform.Start(new ProgramStart
                    {
                        FileName = Path.Combine(platform.SystemDirectory, "shutdown.exe"),
                        Arguments = "/s /t 0",
                        WorkingDirectory = platform.SystemDirectory,
                        Hidden = true
                    });
                    break;
                case "minimiseAll": platform.TapKeys(windows, 0x4D); break;
                case "mute": platform.TapKeys(MediaKey("mute")); break;
                case "screenshot": platform.TapKeys(windows, 0x2C); break;
                case "closeApp": platform.CloseForegroundWindow(); break;
                case "taskManager": platform.TapKeys(control, shift, escape); break;
                case "keyboard":
                    if (OpenKeyboard != null) OpenKeyboard();
                    break;
                case "controllerSettings":
                    if (OpenControllerSettings != null) OpenControllerSettings();
                    break;
            }
        }
    }
}
