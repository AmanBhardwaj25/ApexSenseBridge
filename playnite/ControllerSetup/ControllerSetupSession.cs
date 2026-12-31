using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;

namespace ApexSense.ControllerSetup
{
    // Everything the add-on does between application start and stop.
    internal sealed class ControllerSetupSession : IDisposable
    {
        internal const string NotificationId = "apexsense-controller-setup-tray";
        private const int SettleMs = 100;
        private const int SettleLimitMs = 2000;

        private readonly IPlayniteAPI api;
        private readonly Func<ControllerInput> holdButton;
        private readonly Dispatcher ui;
        private readonly LibrarySnapshot snapshot;
        private readonly PipeClient pipe;
        private readonly HoldShortcut shortcut;
        private readonly PadForwarder pad = new PadForwarder();
        private readonly object stateLock = new object();
        private readonly Dictionary<Guid, int?> running = new Dictionary<Guid, int?>();
        private Guid? selected;
        private DispatcherTimer opening;
        private volatile bool panelOpen;
        private bool disposed;

        // Replaced by tests, which have no WPF application.
        internal Func<bool> IsPlayniteActive = AnyWindowActive;

        public ControllerSetupSession(IPlayniteAPI api, Func<ControllerInput> holdButton, string pipeName,
            string dataFolder, int debounceMs = 2000, int holdMs = 500, int retryMs = 5000)
        {
            this.api = api;
            this.holdButton = holdButton;
            ui = api.MainView.UIDispatcher;
            snapshot = dataFolder == null ? null : new LibrarySnapshot(api, dataFolder, debounceMs);
            pipe = new PipeClient(pipeName, retryMs);
            pipe.Connected = OnConnected;
            pipe.Disconnected = () => panelOpen = false;
            pipe.MessageReceived = OnMessage;
            pipe.OpenFailed = OnOpenFailed;
            shortcut = new HoldShortcut(holdMs, action => ui.BeginInvoke(action), OnHeld);
        }

        internal bool PanelOpen { get { return panelOpen; } }

        internal bool PipeConnected { get { return pipe.IsConnected; } }

        public void Start()
        {
            api.Database.Games.ItemCollectionChanged += OnGamesAddedOrRemoved;
            api.Database.Games.ItemUpdated += OnGamesUpdated;
            snapshot?.Request();
            pipe.Start();
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            api.Database.Games.ItemCollectionChanged -= OnGamesAddedOrRemoved;
            api.Database.Games.ItemUpdated -= OnGamesUpdated;
            shortcut.Cancel();
            opening?.Stop();
            snapshot?.Dispose();
            pipe.Dispose();
        }

        public void LibraryChanged()
        {
            snapshot?.Request();
        }

        public void Selected(Guid? id)
        {
            lock (stateLock)
            {
                selected = id;
            }

            pipe.Select(id);
        }

        public void Starting(Guid id)
        {
            SetRunning(id, null);
            pipe.Send(Messages.Game("starting", id));
        }

        public void Started(Guid id, int processId)
        {
            SetRunning(id, processId);
            pipe.Send(Messages.Started(id, processId));
        }

        public void Stopped(Guid id)
        {
            lock (stateLock)
            {
                running.Remove(id);
            }

            pipe.Send(Messages.Game("stopped", id));
        }

        public void Open(Guid id)
        {
            pipe.Open(id);
        }

        // From a menu entry, on the UI thread. Playnite reports the press that chose the entry only after
        // the entry's action, so the panel is asked for once every button is up again.
        public void OpenFromMenu(Guid id)
        {
            opening?.Stop();
            var waited = Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.Normal, ui)
            {
                Interval = TimeSpan.FromMilliseconds(SettleMs)
            };
            timer.Tick += (sender, args) => Safe(() =>
            {
                // The limit covers a release that never arrives.
                if (pad.AnyHeld && waited.ElapsedMilliseconds < SettleLimitMs)
                {
                    return;
                }

                timer.Stop();
                Open(id);
            });
            opening = timer;
            timer.Start();
        }

        // Called on Playnite's UI thread.
        public void Button(ControllerInput button, ControllerInputState state, int controller = 0)
        {
            // The Tray's panel cannot read every controller itself.
            var down = state == ControllerInputState.Pressed;
            if (pad.Changed(controller, button, down) && panelOpen)
            {
                pipe.Send(Messages.Pad(button.ToString(), down));
            }

            if (state == ControllerInputState.Released)
            {
                shortcut.Release(button);
                return;
            }

            var chosen = holdButton();
            if (chosen != ControllerInput.None && button == chosen && !panelOpen && IsPlayniteActive())
            {
                shortcut.Press(button);
            }
        }

        public void ControllerLost(int controller = 0)
        {
            shortcut.Cancel();
            foreach (var button in pad.Lost(controller))
            {
                if (panelOpen)
                {
                    pipe.Send(Messages.Pad(button.ToString(), false));
                }
            }
        }

        // On the UI thread, after the button has stayed down.
        private void OnHeld()
        {
            if (disposed || panelOpen || !IsPlayniteActive())
            {
                return;
            }

            var game = api.MainView.SelectedGames?.FirstOrDefault();
            if (game != null)
            {
                Open(game.Id);
            }
        }

        private void SetRunning(Guid id, int? processId)
        {
            lock (stateLock)
            {
                running[id] = processId;
            }
        }

        private IEnumerable<object> OnConnected()
        {
            var messages = new List<object>
            {
                Messages.Hello(api.ApplicationInfo.Mode == ApplicationMode.Fullscreen)
            };
            lock (stateLock)
            {
                foreach (var game in running)
                {
                    messages.Add(game.Value.HasValue
                        ? Messages.Started(game.Key, game.Value.Value)
                        : Messages.Game("starting", game.Key));
                }

                if (selected.HasValue)
                {
                    messages.Add(Messages.Selected(selected));
                }
            }

            ui.BeginInvoke(new Action(() => Safe(() => api.Notifications.Remove(NotificationId))));
            return messages;
        }

        private void OnMessage(IDictionary<string, object> message)
        {
            object type;
            message.TryGetValue("type", out type);
            if (Equals(type, "panel"))
            {
                object open;
                panelOpen = message.TryGetValue("open", out open) && Equals(open, true);
                if (panelOpen)
                {
                    shortcut.Cancel();
                }
            }
            else if (Equals(type, "focus"))
            {
                ui.BeginInvoke(new Action(() => Safe(FocusMainWindow)));
            }
        }

        private void OnOpenFailed()
        {
            ui.BeginInvoke(new Action(() => Safe(() =>
            {
                api.Notifications.Remove(NotificationId);
                api.Notifications.Add(new NotificationMessage(NotificationId,
                    api.Resources.GetString("LOCApexSetupTrayNotRunning"), NotificationType.Info));
            })));
        }

        private void OnGamesAddedOrRemoved(object sender, ItemCollectionChangedEventArgs<Game> args)
        {
            LibraryChanged();
        }

        private void OnGamesUpdated(object sender, ItemUpdatedEventArgs<Game> args)
        {
            LibraryChanged();
        }

        private static void Safe(Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                LogManager.GetLogger().Error(exception, "ApexSense Controller Setup failed.");
            }
        }

        private static bool AnyWindowActive()
        {
            var application = Application.Current;
            return application != null && application.Windows.Cast<Window>().Any(window => window.IsActive);
        }

        private static void FocusMainWindow()
        {
            var window = Application.Current?.MainWindow;
            if (window == null)
            {
                return;
            }

            window.Show();
            var handle = new WindowInteropHelper(window).Handle;
            if (IsIconic(handle))
            {
                // Restore keeps a maximised window maximised.
                ShowWindow(handle, 9);
            }

            window.Activate();
            SetForegroundWindow(handle);
        }

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
    }
}
