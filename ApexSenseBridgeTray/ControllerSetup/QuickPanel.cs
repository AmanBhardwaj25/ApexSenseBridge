using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The panel over one monitor: a scrim and the settings on the right.
    internal sealed class QuickPanelWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x80;
        private const int WsExNoActivate = 0x08000000;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rectangle32 { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rectangle32 Monitor, Work;
            public uint Flags;
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
            int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private readonly bool takeFocus;
        private readonly IntPtr behind;
        private readonly TextBlock note;
        private readonly Grid layout = new Grid();
        private readonly Border card;

        internal QuickPanelWindow(GameSettingsView view, GameCard game, bool takeFocus, IntPtr behind)
        {
            this.takeFocus = takeFocus;
            this.behind = behind;
            Title = LocalizationManager.Get("Loc_Panel_Title");
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = takeFocus;
            Topmost = true;
            Left = Top = -32000;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/Themes/ConsoleTheme.xaml", UriKind.Relative) });
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, sans-serif");
            Content = Compose(view, game, out note, out card);
        }

        // The window's content, on its own so that it can be drawn without a window.
        internal static Grid Compose(GameSettingsView view, GameCard game, out TextBlock note, out Border card)
        {
            var layout = new Grid { Background = SetupUi.Color("#8C000000") };
            var panel = new DockPanel();
            var head = new StackPanel { Margin = new Thickness(4, 0, 4, 12) };
            head.Children.Add(Label(LocalizationManager.Get("Loc_Panel_Title"), 14, "#AAB4CC", FontWeights.SemiBold));
            head.Children.Add(Label(game != null ? game.Title : LocalizationManager.Get("Loc_Panel_NoGame"),
                26, "#F4F6FB", FontWeights.SemiBold));
            note = Label(string.Empty, 15, "#FCD34D", FontWeights.Normal);
            note.Visibility = Visibility.Collapsed;
            head.Children.Add(note);
            DockPanel.SetDock(head, Dock.Top);
            panel.Children.Add(head);
            var hint = Label(LocalizationManager.Get("Loc_Panel_Hint"), 13, "#AAB4CC", FontWeights.Normal);
            hint.Margin = new Thickness(4, 10, 4, 0);
            DockPanel.SetDock(hint, Dock.Bottom);
            panel.Children.Add(hint);
            panel.Children.Add(view);
            card = new Border
            {
                Child = panel, Width = 640, Padding = new Thickness(22), Margin = new Thickness(24),
                CornerRadius = new CornerRadius(18), HorizontalAlignment = HorizontalAlignment.Right,
                Background = SetupUi.Color("#F5101830"), BorderBrush = SetupUi.Color("#33FFFFFF"),
                BorderThickness = new Thickness(1)
            };
            layout.Children.Add(card);
            return layout;
        }

        private static TextBlock Label(string text, double size, string colour, FontWeight weight)
        {
            return new TextBlock
            {
                Text = text, FontSize = size, FontWeight = weight, Foreground = SetupUi.Color(colour),
                TextWrapping = TextWrapping.Wrap
            };
        }

        internal void SetNote(string text)
        {
            note.Text = text ?? string.Empty;
            note.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle,
                GetWindowLong(handle, GwlExStyle) | WsExToolWindow | (takeFocus ? 0 : WsExNoActivate));
        }

        // Covers the monitor the window in front is on.
        internal void Open()
        {
            Show();
            var handle = new WindowInteropHelper(this).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (GetMonitorInfo(MonitorFromWindow(behind, MonitorDefaultToNearest), ref info))
            {
                var width = info.Monitor.Right - info.Monitor.Left;
                var height = info.Monitor.Bottom - info.Monitor.Top;
                SetWindowPos(handle, new IntPtr(-1), info.Monitor.Left, info.Monitor.Top, width, height, SwpNoActivate);
                var source = HwndSource.FromHwnd(handle);
                var scale = source != null && source.CompositionTarget != null
                    ? source.CompositionTarget.TransformToDevice.M11 : 1;
                Width = width / scale;
                Height = height / scale;
                SetWindowPos(handle, new IntPtr(-1), info.Monitor.Left, info.Monitor.Top, width, height, SwpNoActivate);
            }
            if (takeFocus) TakeFocus(handle);
        }

        // Windows refuses a background process the foreground unless its input is joined
        // to the window that has it.
        private static void TakeFocus(IntPtr handle)
        {
            uint processId;
            var front = GetForegroundWindow();
            var other = front != IntPtr.Zero ? GetWindowThreadProcessId(front, out processId) : 0;
            var own = GetCurrentThreadId();
            var joined = other != 0 && other != own && AttachThreadInput(own, other, true);
            try { SetForegroundWindow(handle); }
            finally { if (joined) AttachThreadInput(own, other, false); }
        }

        // Back to the window the panel opened over.
        internal void GiveBack()
        {
            if (takeFocus && behind != IntPtr.Zero) SetForegroundWindow(behind);
        }
    }

    // Opens and closes the panel. Made and called on the UI thread.
    internal sealed class QuickPanelHost : IDisposable
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        private readonly GameSettingsModel model;
        private readonly RemappingCoordinator remapping;
        private readonly PlayniteServer server;
        private readonly Func<string> gameInFront;
        private readonly Action<string> fullSetup;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private QuickPanelSession session;

        internal QuickPanelHost(GameSettingsModel model, RemappingCoordinator remapping, PlayniteServer server,
            Func<string> gameInFront, Action<string> fullSetup)
        {
            this.model = model;
            this.remapping = remapping;
            this.server = server;
            this.gameInFront = gameInFront;
            this.fullSetup = fullSetup;
        }

        internal bool IsOpen { get { return session != null; } }

        internal static bool IsPlaynite(string executablePath)
        {
            if (string.IsNullOrEmpty(executablePath)) return false;
            var name = executablePath.Substring(executablePath.LastIndexOf('\\') + 1);
            return name.Equals("Playnite.DesktopApp.exe", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("Playnite.FullscreenApp.exe", StringComparison.OrdinalIgnoreCase);
        }

        // playniteId: the game the add-on asked for; null from the radial menu entry.
        internal void Open(string playniteId)
        {
            if (session != null) return;
            var front = FocusedWindow.Capture();
            var overPlaynite = front != null && IsPlaynite(front.Path);
            var game = playniteId != null ? model.Find(null, playniteId)
                : overPlaynite ? model.Find(null, server.SelectedId) : model.Find(gameInFront());
            var sessionActive = remapping != null && remapping.ChannelReady;
            // Over Playnite it takes focus, which Playnite needs to stop reacting; over a game never.
            var takeFocus = overPlaynite || !sessionActive;

            var view = new GameSettingsView(model, true);
            view.Show(game);
            var window = new QuickPanelWindow(view, game, takeFocus, GetForegroundWindow());
            var current = new QuickPanelSession(command => view.Handle(command), remapping, !overPlaynite && sessionActive,
                work => dispatcher.BeginInvoke(work));
            view.Leave = current.RequestClose;
            current.ControllerAbsent = () => model.Sessions != null && model.Sessions.ControllerLost;
            current.PlayniteConnected = () => server.IsConnected;
            // The add-on's events arrive on worker threads.
            Action<string, bool> button = (name, down) =>
                dispatcher.BeginInvoke(new Action(() => current.Playnite(name, down, DateTime.UtcNow)));
            Action connection = () =>
            {
                if (!server.IsConnected)
                    dispatcher.BeginInvoke(new Action(() => current.PlayniteGone(DateTime.UtcNow)));
            };
            server.PadButton += button;
            server.ConnectionChanged += connection;
            var timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
            GamepadNavigationService pad = null;
            // With neither a session nor the add-on the pad is read directly, which works
            // while the window is active.
            if (takeFocus)
            {
                pad = new GamepadNavigationService(window) { WaitForNeutral = true };
                pad.UpPressed += () => current.XInput(PadCommand.Up);
                pad.DownPressed += () => current.XInput(PadCommand.Down);
                pad.LeftPressed += () => current.XInput(PadCommand.Left);
                pad.RightPressed += () => current.XInput(PadCommand.Right);
                pad.DirectionNavigated += direction => { };
                pad.TabCycleRequested += by => current.XInput(by < 0 ? PadCommand.PreviousSection : PadCommand.NextSection);
                pad.ActionPressed += action =>
                {
                    if (action == GamepadButtonAction.Select) current.XInput(PadCommand.Select);
                    else if (action == GamepadButtonAction.Back) current.XInput(PadCommand.Back);
                };
                var reading = pad;
                current.PadNeutral = () => !window.IsActive || !reading.IsControllerConnected || reading.IsNeutral;
            }
            window.PreviewKeyDown += (s, e) =>
            {
                var command = KeyCommand(e.Key);
                if (!command.HasValue) return;
                e.Handled = true;
                view.Handle(command.Value);
            };
            current.BlockedChanged = blocked =>
                window.SetNote(blocked ? LocalizationManager.Get("Loc_Panel_NotBlocked") : null);
            current.Closed = () =>
            {
                timer.Stop();
                server.PadButton -= button;
                server.ConnectionChanged -= connection;
                if (pad != null) pad.Dispose();
                session = null;
                window.GiveBack();
                window.Close();
                server.SetPanelOpen(false);
                // Fullscreen Playnite only reacts to the controller while it is in front.
                if (overPlaynite) server.Focus();
            };
            view.FullSetup = key =>
            {
                current.End();
                fullSetup(key);
            };
            // Alt+F4 and the like.
            window.Closed += (s, e) => current.End();
            timer.Tick += (s, e) => current.Tick(DateTime.UtcNow);

            session = current;
            server.SetPanelOpen(true);
            window.Open();
            current.Start();
            timer.Start();
        }

        internal static PadCommand? KeyCommand(Key key)
        {
            switch (key)
            {
                case Key.Up: return PadCommand.Up;
                case Key.Down: return PadCommand.Down;
                case Key.Left: return PadCommand.Left;
                case Key.Right: return PadCommand.Right;
                case Key.Enter: return PadCommand.Select;
                case Key.Space: return PadCommand.Select;
                case Key.Escape: return PadCommand.Back;
                case Key.PageUp: return PadCommand.PreviousSection;
                case Key.PageDown: return PadCommand.NextSection;
                default: return null;
            }
        }

        public void Dispose()
        {
            if (session != null) session.End();
        }
    }
}
