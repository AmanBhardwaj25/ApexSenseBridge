using ApexSenseBridgeTray.Services;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Opens and closes the strip over a game or app. Made and used on the UI thread.
    internal sealed class KeyboardHost : IDisposable
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int value, int length, out int returned);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor, Work;
            public uint Flags;
        }

        private readonly RemappingCoordinator remapping;
        private readonly PlayniteServer server;
        private readonly Func<string, string> text;
        private readonly string dataFolder;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly KeyTyper typer;
        private readonly KeyTyperThread pump;
        private readonly KeyboardSlot slot = new KeyboardSlot();
        private readonly FullscreenNotice fullscreen = new FullscreenNotice();
        private PadFeed feed;

        // Another view of ours has the controller.
        internal Func<bool> Busy { set { slot.Busy = value; } }
        internal Func<bool> ControllerAbsent = () => false;
        // For what cannot be said on the strip.
        internal Action<string> Notify = message => { };
        internal Func<uint, bool> GameProcess = processId => false;

        internal KeyboardHost(RemappingCoordinator remapping, PlayniteServer server, Func<string, string> text,
            string dataFolder)
        {
            this.remapping = remapping;
            this.server = server;
            this.text = text;
            this.dataFolder = dataFolder;
            slot.Create = Open;
            typer = new KeyTyper(new RoutedKeySink(() => remapping == null ? null : remapping.EngineKeys,
                new WindowsKeySink()));
            pump = new KeyTyperThread(typer);
            typer.Refused += () => dispatcher.BeginInvoke(new Action(() => Notify(text("Loc_Keyboard_Refused"))));
            if (remapping != null) remapping.StoppedChanged += OnStopped;
            AppDomain.CurrentDomain.UnhandledException += OnCrash;
            if (Application.Current != null) Application.Current.DispatcherUnhandledException += OnViewCrash;
        }

        internal bool IsOpen { get { return slot.IsOpen; } }

        internal void Toggle() { slot.Toggle(); }

        internal void Close() { slot.End(); }

        internal bool CloseThen(Action then) { return slot.CloseThen(then); }

        private PadSession Open()
        {
            var front = GetForegroundWindow();
            uint processId;
            var thread = GetWindowThreadProcessId(front, out processId);
            var app = NameOf(processId);
            if (app.StartsWith("Playnite.", StringComparison.OrdinalIgnoreCase))
            {
                Notify(text("Loc_Keyboard_Playnite"));
                return null;
            }
            int state;
            if (SHQueryUserNotificationState(out state) == 0 && fullscreen.Due(state, app))
                Notify(text("Loc_Keyboard_Fullscreen"));

            var settings = new KeyboardSettings(dataFolder);
            var model = new KeyboardModel(typer, new WindowsKeyLayout(GetKeyboardLayout(thread)));
            var controller = new KeyboardController(model, typer);
            var view = new KeyboardView(model, text);
            var window = new KeyboardStripWindow(view);
            var target = front;
            var targetProcess = processId;
            var elevated = false;
            // It is an administrator app and no virtual keyboard reaches it.
            var ignored = false;
            var blocked = false;
            string note = null;

            Action render = () =>
            {
                view.Speed = settings.SpeedOf(app);
                view.SetNote(note ?? (ignored ? "Loc_Keyboard_Elevated" : blocked ? "Loc_Keyboard_NotBlocked" : null));
                view.Render();
                window.Refit(settings.Top);
            };
            // The window in front gets the keys, so its layout and timing apply.
            Action follow = () =>
            {
                target = GetForegroundWindow();
                uint id;
                var owner = GetWindowThreadProcessId(target, out id);
                app = NameOf(id);
                targetProcess = id;
                elevated = IgnoresUs(id);
                var engine = remapping == null ? null : remapping.EngineKeys;
                ignored = elevated && !(engine != null && engine.Available);
                var layout = GetKeyboardLayout(owner);
                if (layout != IntPtr.Zero && layout != ((WindowsKeyLayout)model.Layout).Handle)
                    model.Layout = new WindowsKeyLayout(layout);
                model.Timing = settings.TimingFor(app);
            };
            // A session alone says nothing: one runs on the desktop too. The shell covers
            // the monitor without being a game.
            // An administrator app also drops a character without a key of its own.
            model.InGame = () => (elevated && !ignored) || (!CustomAppRules.IsShellProcess(app) &&
                                 (GameProcess(targetProcess) || CoversMonitor(target)));
            controller.BeforeType = () =>
            {
                note = null;
                follow();
            };
            controller.Note = key => note = key;
            controller.Changed = render;
            controller.Move = () => settings.Top = !settings.Top;
            controller.Speed = () => settings.CycleSpeed(app);
            view.Clicked = controller.Click;

            var current = new PadSession(controller.Handle, remapping, true,
                work => dispatcher.BeginInvoke(work));
            // Without a session it still types; the app in front may react too.
            current.LimitWhenBlocked = false;
            current.ControllerAbsent = () => ControllerAbsent();
            current.BlockedChanged = value =>
            {
                blocked = value;
                render();
            };
            controller.Close = current.RequestClose;
            current.Closed = () =>
            {
                if (feed != null) feed.Dispose();
                feed = null;
                // What was queued still goes out and comes up; after a stop nothing does.
                if (remapping != null && remapping.IsStopped) typer.Abort();
                model.Forget();
                window.Close();
                if (server != null) server.SetPanelOpen(false);
            };
            window.Closed += (s, e) => current.End();

            follow();
            if (server != null) server.SetPanelOpen(true);
            render();
            window.Show();
            window.Place(front, settings.Top);
            current.Start();
            // Its first tick comes later, so the slot has the session before it can close.
            feed = new PadFeed(current, server, dispatcher);
            return current;
        }

        private static string NameOf(uint processId)
        {
            try
            {
                using (var process = Process.GetProcessById((int)processId)) return process.ProcessName + ".exe";
            }
            catch (ArgumentException) { return string.Empty; }
            catch (InvalidOperationException) { return string.Empty; }
        }

        // An elevated app drops keys from a program that is not.
        private static bool IgnoresUs(uint processId)
        {
            bool mine;
            using (var own = Process.GetCurrentProcess())
                if (Elevated(own.Handle, out mine) && mine) return false;
            // PROCESS_QUERY_LIMITED_INFORMATION
            var process = OpenProcess(0x1000, false, processId);
            if (process == IntPtr.Zero) return false;
            try
            {
                bool theirs;
                // A token that cannot be read at all belongs to someone above us.
                return !Elevated(process, out theirs) || theirs;
            }
            finally { CloseHandle(process); }
        }

        private static bool Elevated(IntPtr process, out bool elevated)
        {
            elevated = false;
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return false;
            try
            {
                int value, length;
                if (!GetTokenInformation(token, 20, out value, sizeof(int), out length)) return false;
                elevated = value != 0;
                return true;
            }
            finally { CloseHandle(token); }
        }

        internal static bool CoversMonitor(IntPtr window)
        {
            Rect rect;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            return window != IntPtr.Zero && GetWindowRect(window, out rect) &&
                   GetMonitorInfo(MonitorFromWindow(window, 2), ref info) &&
                   rect.Left <= info.Monitor.Left && rect.Top <= info.Monitor.Top &&
                   rect.Right >= info.Monitor.Right && rect.Bottom >= info.Monitor.Bottom;
        }

        // Emergency stop: nothing more goes out and nothing stays down.
        private void OnStopped(bool stopped)
        {
            if (!stopped) return;
            typer.Abort();
            dispatcher.BeginInvoke(new Action(slot.End));
        }

        private void OnCrash(object sender, UnhandledExceptionEventArgs args) { typer.Abort(); }

        private void OnViewCrash(object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            typer.Abort();
            slot.End();
        }

        public void Dispose()
        {
            slot.End();
            if (remapping != null) remapping.StoppedChanged -= OnStopped;
            AppDomain.CurrentDomain.UnhandledException -= OnCrash;
            if (Application.Current != null) Application.Current.DispatcherUnhandledException -= OnViewCrash;
            pump.Dispose();
        }
    }
}
