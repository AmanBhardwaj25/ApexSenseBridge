using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // The running engine session as remapping sees it.
    internal sealed class SessionEndpoint
    {
        internal string Token;
        internal int ProcessId;
        // The app the session's settings belong to.
        internal string AppKey;
        // The mode button the engine was started with, or null.
        internal string ModeButton;
        // No game: only an app's own profile goes before the global one.
        internal bool Ready;
    }

    // How the controller is kept from the game while the Tray reads it: by the engine,
    // or on an engine without that by a profile that mutes everything.
    internal enum HeldBack { None, Engine, Muted }

    internal enum CaptureChange { Started, Ended, Stopped, Ready }

    internal enum RemapNoticeKind { ProfileRejected, ActionFailed, Stopped, MenusUnsupported }

    // The radial menu the engine has open. Never changed once handed out.
    internal sealed class MenuState
    {
        internal RemapProfile Profile;
        internal RadialMenu Menu;
        internal string AppKey;
        // The main entry whose submenu is open, or 0; numbered from 1.
        internal int Submenu;
        // The highlighted entry of the shown ring, or 0.
        internal int Highlight;
        // Counts the entries run, and the menus opened.
        internal int Fired;
        internal int Opened;

        internal MenuState With(int submenu, int highlight, int fired)
        {
            return new MenuState
            {
                Profile = Profile, Menu = Menu, AppKey = AppKey, Opened = Opened,
                Submenu = submenu, Highlight = highlight, Fired = fired
            };
        }
    }

    // Decides which profile the running engine should have and what its events do.
    internal sealed class RemappingCoordinator : IDisposable
    {
        private static readonly TimeSpan RepeatGuard = TimeSpan.FromMilliseconds(500);
        private readonly object sync = new object();
        private readonly ProfileToolset toolset;
        private readonly TraySettings settings;
        private readonly Func<SessionEndpoint> probe;
        private readonly Func<SessionEndpoint, MappingChannel> createChannel;
        private readonly ActionRunner runner;
        private readonly Action<Action> dispatch;
        private readonly Func<DateTime> clock;
        private readonly Dictionary<string, DateTime> lastRun = new Dictionary<string, DateTime>();
        // Revisions the engine may still report, with the profile each stood for.
        private readonly Dictionary<uint, RemapProfile> sent = new Dictionary<uint, RemapProfile>();
        private MappingChannel channel;
        private SessionEndpoint session;
        private string foregroundKey;
        // The key is the default entry's, for want of anything about the app in front.
        private bool foregroundFallback;
        private string wanted;
        private string loadedProfileId;
        // Mouse mode layouts the engine may run actions of, by their revision.
        private readonly Dictionary<uint, RemapProfile> layouts = new Dictionary<uint, RemapProfile>();
        private string wantedLayout;
        private bool mouseOn;
        // Null until an app in front is known; true for a game or Playnite.
        private bool? frontController;
        private uint revision;
        private uint loadedRevision;
        private bool stopped;
        private bool disposed;
        private int inputWatchers;
        private bool overlayReady;
        private bool menusWarned;
        private int menusOpened;
        private volatile MenuState menu;
        private const int CaptureRepeatMs = 2000;
        private HeldBack capture;
        private Timer captureTimer;
        // CAPTURE OFF answers still to come for our own CAPTURE OFF.
        private int ownCaptureOffs;
        // The channel whose handshake OnReady has handled.
        private MappingChannel greeted;

        // Ended: the engine dropped or refused it. Stopped: emergency stop or session end.
        // Ready: a channel that can capture just connected.
        internal event Action<CaptureChange> CaptureChanged;
        internal HeldBack Capture { get { lock (sync) return capture; } }

        // Mouse and keyboard mode went on or off.
        internal event Action<bool> MouseChanged;
        internal bool MouseOn { get { lock (sync) return mouseOn; } }
        // False only for a connected engine without the mode.
        internal bool MouseSupported
        {
            get { lock (sync) return channel == null || !channel.IsReady || channel.HasMouse; }
        }

        // Read CurrentMenu: the lines may have moved on since the event.
        internal event Action MenuChanged;
        internal MenuState CurrentMenu { get { return menu; } }

        internal event Action<bool> StoppedChanged;
        internal event Action<bool> SessionActiveChanged;
        // detail: the engine's text, or the action runner's reason.
        internal event Action<RemapNoticeKind, string> Notice;
        internal event Action<MappingInput> InputReceived;

        internal bool IsStopped { get { lock (sync) return stopped; } }
        // True: an emergency stop outlives its session and lasts until Resume.
        internal Func<bool> KeepStop = () => false;
        internal bool SessionActive { get { lock (sync) return session != null; } }
        // The session's engine, for the Tray's own keys; null without one. No
        // lock: the keyboard's UI must never wait here.
        internal IEngineKeys EngineKeys { get { return Volatile.Read(ref channel); } }
        internal bool ChannelReady { get { lock (sync) return channel != null && channel.IsReady; } }
        internal uint LoadedRevision { get { lock (sync) return loadedRevision; } }
        // The app whose profile should be in the engine now.
        internal string ActiveAppKey { get { lock (sync) return session == null ? null : SelectKey(); } }

        internal RemappingCoordinator(ProfileToolset toolset, TraySettings settings, Func<SessionEndpoint> probe,
            Func<SessionEndpoint, MappingChannel> createChannel, ActionRunner runner,
            Action<Action> dispatch = null, Func<DateTime> clock = null)
        {
            this.toolset = toolset;
            this.settings = settings;
            this.probe = probe;
            this.createChannel = createChannel;
            this.runner = runner;
            this.dispatch = dispatch ?? (work => ThreadPool.QueueUserWorkItem(_ => work()));
            this.clock = clock ?? (() => DateTime.UtcNow);
            toolset.ProfileChanged += OnProfileChanged;
            settings.ModeButtonChanged += Refresh;
        }

        // Call once menus can be drawn (true) or no longer (false).
        internal void SetOverlayReady(bool ready)
        {
            lock (sync) overlayReady = ready;
            ApplyOverlay();
        }

        private bool OverlayWanted { get { return overlayReady && !settings.HideRadialMenus; } }

        private void ApplyOverlay()
        {
            bool closed = false;
            lock (sync)
            {
                if (channel != null) channel.SetOverlay(OverlayWanted);
                if (!OverlayWanted) closed = CloseMenu();
            }
            if (closed) RaiseMenu();
        }

        // Call with the lock held; true when a menu was open.
        private bool CloseMenu()
        {
            if (menu == null) return false;
            menu = null;
            return true;
        }

        private void RaiseMenu()
        {
            var handler = MenuChanged;
            if (handler != null) handler();
        }

        private void OnMenu(MappingChannel source, MenuLine line)
        {
            lock (sync)
            {
                if (source != channel || disposed) return;
                var current = menu;
                if (line.Kind == MenuLineKind.Close) menu = null;
                else if (stopped) return;
                else if (line.Kind == MenuLineKind.Open)
                {
                    RemapProfile profile;
                    if (!OverlayWanted || !sent.TryGetValue(line.Revision, out profile)) return;
                    var found = profile.FindMenu(line.MenuId);
                    if (found == null) return;
                    menu = new MenuState
                    { Profile = profile, Menu = found, AppKey = SelectKey(), Opened = ++menusOpened };
                }
                else
                {
                    if (current == null) return;
                    var next = Moved(current, line);
                    if (next == null) return;
                    menu = next;
                }
            }
            RaiseMenu();
        }

        // Null for a line that does not fit the menu.
        private static MenuState Moved(MenuState state, MenuLine line)
        {
            var items = state.Menu.Items;
            if (line.Item > items.Count) return null;
            var sub = line.Item > 0 && items[line.Item - 1].IsSubmenu ? items[line.Item - 1].Items.Count : 0;
            switch (line.Kind)
            {
                case MenuLineKind.Sub:
                    if (line.Item > 0 && sub == 0) return null;
                    // Back on the main ring the entry just left stays lit until AT says otherwise.
                    return state.With(line.Item, line.Item == 0 ? state.Submenu : 0, state.Fired);
                case MenuLineKind.At:
                    if (line.SubItem > sub) return null;
                    if (line.SubItem > 0) return state.With(line.Item, line.SubItem, state.Fired);
                    return state.With(state.Submenu, state.Submenu > 0 ? 0 : line.Item, state.Fired);
                default:
                    return state.With(state.Submenu, state.Highlight, state.Fired + 1);
            }
        }

        internal bool InputStreaming { get { lock (sync) return inputWatchers > 0; } }

        // Counted: pass true once per viewer and false when it closes. INPUT
        // lines arrive through InputReceived while anyone watches.
        internal void SetInputStreaming(bool on)
        {
            lock (sync)
            {
                bool before = inputWatchers > 0;
                inputWatchers = Math.Max(0, inputWatchers + (on ? 1 : -1));
                if (channel != null && before != inputWatchers > 0) channel.SetInputStreaming(inputWatchers > 0);
            }
        }

        // Keeps the controller from the game until called with false. None: not possible now.
        internal HeldBack SetCapture(bool on)
        {
            lock (sync)
            {
                if (!on)
                {
                    var was = capture;
                    EndCapture();
                    if (was == HeldBack.Engine && channel != null && channel.SetCapture(false)) ownCaptureOffs++;
                    else if (was == HeldBack.Muted) Update();
                    return HeldBack.None;
                }
                if (disposed || stopped || channel == null || !channel.IsReady) return HeldBack.None;
                if (channel.HasCapture)
                {
                    if (!channel.SetCapture(true)) return HeldBack.None;
                    capture = HeldBack.Engine;
                    if (captureTimer == null)
                        captureTimer = new Timer(_ => RepeatCapture(), null, CaptureRepeatMs, CaptureRepeatMs);
                }
                else
                {
                    capture = HeldBack.Muted;
                    Update();
                }
                return capture;
            }
        }

        private void RepeatCapture()
        {
            lock (sync)
                if (capture == HeldBack.Engine && channel != null) channel.SetCapture(true);
        }

        // Call with the lock held.
        private void EndCapture()
        {
            capture = HeldBack.None;
            if (captureTimer != null) captureTimer.Dispose();
            captureTimer = null;
        }

        private void RaiseCapture(CaptureChange change)
        {
            var handler = CaptureChanged;
            if (handler != null) handler(change);
        }

        private void OnCapture(MappingChannel source, bool on)
        {
            lock (sync)
            {
                if (source != channel) return;
                if (!on)
                {
                    if (ownCaptureOffs > 0) { ownCaptureOffs--; return; }
                    if (capture != HeldBack.Engine) return;
                    EndCapture();
                }
            }
            RaiseCapture(on ? CaptureChange.Started : CaptureChange.Ended);
        }

        // Nothing gets through: every button does nothing, sticks and triggers stay near rest.
        private static RemapProfile MutedProfile()
        {
            var muted = new RemapProfile { Id = "@capture", Name = "capture", GyroSensitivity = 25 };
            foreach (var source in ProfileText.Sources) muted.Mappings.Add(RemapMapping.Single(source, "none"));
            muted.LeftStick = new StickTuning { Inner = 90, Sensitivity = 10 };
            muted.RightStick = new StickTuning { Inner = 90, Sensitivity = 10 };
            muted.LeftTrigger = new TriggerTuning { Start = 90 };
            muted.RightTrigger = new TriggerTuning { Start = 90 };
            return muted;
        }

        // Call after a session started or stopped. Waits for an old channel, so
        // not on the UI thread.
        internal void SessionChanged()
        {
            MappingChannel old = null, added = null;
            bool? active = null;
            bool cleared = false;
            bool closed = false;
            bool captureLost = false;
            lock (sync)
            {
                if (disposed) return;
                var now = probe();
                if (now != null && session != null && now.ProcessId == session.ProcessId && now.Token == session.Token)
                {
                    // A handover: the same engine now serves a game, or no longer does.
                    bool wasReady = session.Ready;
                    session = now;
                    wantedLayout = null;
                    Update();
                    // A game starting ends mouse mode; only the automatic switch brings it back.
                    if (channel != null && wasReady && !now.Ready) channel.SetMouse(false);
                    else if (!wasReady && now.Ready) ApplyFront();
                    return;
                }
                if (session != null)
                {
                    old = channel;
                    channel = null;
                    session = null;
                    captureLost = capture != HeldBack.None;
                    EndCapture();
                    Forget();
                    if (!KeepStop())
                    {
                        cleared = stopped;
                        stopped = false;
                    }
                    closed = CloseMenu();
                    active = false;
                }
                if (now != null)
                {
                    session = now;
                    channel = added = createChannel(now);
                    Attach(added);
                    if (inputWatchers > 0) added.SetInputStreaming(true);
                    added.SetOverlay(OverlayWanted);
                    active = true;
                }
            }
            if (old != null) old.Dispose();
            if (added != null) added.Start();
            if (closed) RaiseMenu();
            if (captureLost) RaiseCapture(CaptureChange.Stopped);
            if (cleared) Raise(StoppedChanged, false);
            if (active.HasValue) Raise(SessionActiveChanged, active.Value);
        }

        private void Attach(MappingChannel target)
        {
            // Events of a replaced channel are ignored.
            target.Ready += () =>
            {
                lock (sync)
                {
                    if (target != channel) return;
                    OnReady();
                }
                RaiseCapture(CaptureChange.Ready);
            };
            target.CaptureReported += on => OnCapture(target, on);
            target.MouseReported += on => OnMouse(target, on);
            target.LayoutRejected += (rev, line, text) =>
            {
                lock (sync)
                {
                    if (target != channel || !layouts.Remove(rev)) return;
                }
                Raise(RemapNoticeKind.ProfileRejected, text);
            };
            target.ProfileAccepted += rev =>
            {
                lock (sync)
                {
                    if (target != channel || !sent.ContainsKey(rev)) return;
                    loadedRevision = rev;
                    loadedProfileId = sent[rev].Id;
                    foreach (var older in sent.Keys.Where(k => k < rev).ToList()) sent.Remove(older);
                }
            };
            target.ProfileRejected += (rev, line, text) =>
            {
                lock (sync)
                {
                    if (target != channel || !sent.ContainsKey(rev)) return;
                    // Another app's mappings must not stay behind.
                    if (sent[rev].Id != loadedProfileId)
                    {
                        channel.Clear();
                        loadedRevision = 0;
                        loadedProfileId = null;
                    }
                    sent.Remove(rev);
                }
                Raise(RemapNoticeKind.ProfileRejected, text);
            };
            target.StoppedChanged += value => OnStopped(target, value);
            target.RunRequested += (id, rev) => OnRun(target, id, rev);
            target.MenuReported += line => OnMenu(target, line);
            // The engine closes its menu when the client goes, but cannot say so.
            target.Disconnected += () =>
            {
                bool closed = false;
                lock (sync)
                {
                    if (target == channel)
                    {
                        greeted = null;
                        closed = CloseMenu();
                        // The engine leaves the mode with its client.
                        mouseOn = false;
                    }
                }
                if (closed) RaiseMenu();
            };
            target.InputReceived += input =>
            {
                var handler = InputReceived;
                if (handler != null) handler(input);
            };
        }

        private void Forget()
        {
            wanted = loadedProfileId = wantedLayout = null;
            mouseOn = false;
            layouts.Clear();
            menusWarned = false;
            loadedRevision = 0;
            sent.Clear();
            ownCaptureOffs = 0;
        }

        // The engine keeps its profile over a reconnect, but it is sent again:
        // it may have changed meanwhile.
        private void OnReady()
        {
            greeted = channel;
            wanted = wantedLayout = null;
            ownCaptureOffs = 0;
            if (capture == HeldBack.Engine) channel.SetCapture(true);
            // A new profile would end an emergency stop.
            if (stopped) channel.Stop();
            else
            {
                Update();
                if (session.Ready) ApplyFront();
            }
        }

        // Call with the lock held: the automatic switch for the app in front.
        private void ApplyFront()
        {
            if (settings.MouseModeAutomatic && frontController == false && !stopped && channel != null)
                channel.SetMouse(true);
        }

        // The kind of app in front, once it has stayed there. Only a change of kind
        // switches, so that a switch by hand lasts until then.
        internal void SetFrontApp(bool controller)
        {
            lock (sync)
            {
                if (frontController == controller) return;
                frontController = controller;
                if (settings.MouseModeAutomatic && !stopped && channel != null) channel.SetMouse(!controller);
            }
        }

        // The automatic switch was just turned on.
        internal void ApplyAutomaticMouse()
        {
            lock (sync)
                if (settings.MouseModeAutomatic && frontController.HasValue && !stopped && channel != null)
                    channel.SetMouse(!frontController.Value);
        }

        private void OnMouse(MappingChannel source, bool on)
        {
            lock (sync)
            {
                if (source != channel || disposed || mouseOn == on) return;
                mouseOn = on;
            }
            var handler = MouseChanged;
            if (handler != null) handler(on);
        }

        // The app in front, after the focus delay; null when neither it nor a
        // default entry is known.
        internal void SetForeground(ForegroundTarget target)
        {
            lock (sync)
            {
                foregroundKey = target != null ? RemapProfile.AppKey(target.Id) : null;
                foregroundFallback = target != null && target.Fallback;
                Update();
            }
        }

        // Settings that affect the choice or the text changed.
        internal void Refresh()
        {
            ApplyOverlay();
            lock (sync) Update();
        }

        private void OnProfileChanged(string appKey)
        {
            Refresh();
        }

        private string SelectKey()
        {
            var sessionKey = session != null ? session.AppKey : null;
            var key = foregroundKey;
            if (session != null && session.Ready)
                return key != null && !foregroundFallback && toolset.HasProfile(key) ? key : RemapProfile.GlobalKey;
            if (key == null) return sessionKey;
            if (key == sessionKey || toolset.HasProfile(key)) return key;
            var fallback = RemapProfile.AppKey(settings.DefaultCustomAppId);
            return fallback != null && toolset.HasProfile(fallback) ? fallback : key;
        }

        // Call with the lock held: the layout of the app in front, when it changed.
        private void UpdateLayout()
        {
            if (!channel.HasMouse) return;
            var key = foregroundKey != null && !foregroundFallback && toolset.HasMouseLayout(foregroundKey)
                ? foregroundKey : SelectKey();
            var layout = toolset.Read(MouseLayouts.For(key));
            var mode = settings.GetModeButton();
            var lines = ProfileText.Lines(layout, mode == ControllerTypes.ModeButtonOff ? null : mode,
                session.ModeButton, false, channel.HasSwitcher);
            var signature = string.Join("\n", lines.ToArray()) + "\n" + Behaviour(layout);
            if (signature == wantedLayout) return;
            uint next = revision + 1;
            layouts[next] = layout;
            if (!channel.SendLayout(next, lines)) { layouts.Remove(next); return; }
            revision = next;
            wantedLayout = signature;
            foreach (var old in layouts.Keys.OrderByDescending(k => k).Skip(2).ToList()) layouts.Remove(old);
        }

        // Call with the lock held.
        private void Update()
        {
            // Before OnReady nothing is sent: it would send the same again, and
            // every profile releases what is held.
            if (disposed || stopped || channel == null || !channel.IsReady || greeted != channel) return;
            UpdateLayout();
            // An app nothing is known about still gets the global profile.
            var profile = capture == HeldBack.Muted ? MutedProfile()
                : toolset.Read(SelectKey() ?? RemapProfile.GlobalKey);
            if (profile == null)
            {
                if (wanted == "CLEAR") return;
                if (channel.Clear()) { wanted = "CLEAR"; loadedRevision = 0; loadedProfileId = null; }
                return;
            }
            var mode = settings.GetModeButton();
            // The engine keeps the button it started with until the next session.
            bool menus = channel.HasMenu;
            var lines = ProfileText.Lines(profile, mode == ControllerTypes.ModeButtonOff ? null : mode,
                session.ModeButton, menus, channel.HasSwitcher, channel.HasMouse, channel.HasSubOpen);
            // The menu drawn must be the menu sent.
            if (!channel.HasMouse) profile = MouseLayouts.Without(profile);
            if (!menus && !menusWarned && ProfileText.UsesMenus(profile))
            {
                menusWarned = true;
                dispatch(() => Raise(RemapNoticeKind.MenusUnsupported, null));
            }
            // Sending releases everything held, so an identical profile is not sent twice.
            // Apps that only inherit share one text, so changing between them sends nothing.
            var signature = string.Join("\n", lines.ToArray()) + "\n" + Behaviour(profile);
            if (signature == wanted)
            {
                if (loadedProfileId != null) loadedProfileId = profile.Id;
                return;
            }
            uint next = revision + 1;
            sent[next] = profile;
            if (!channel.SendProfile(next, lines)) { sent.Remove(next); return; }
            revision = next;
            wanted = signature;
        }

        // What the Tray itself does with a profile the engine holds.
        private static string Behaviour(RemapProfile profile)
        {
            var copy = profile.Clone();
            copy.Id = copy.Name = string.Empty;
            copy.Slot = 1;
            copy.Apps.Clear();
            copy.Executables.Clear();
            copy.Own = null;
            return ComparableJson.Of(copy);
        }

        private void OnStopped(MappingChannel source, bool value)
        {
            bool closed = false;
            bool captureLost = false;
            lock (sync)
            {
                if (source != channel || stopped == value) return;
                stopped = value;
                if (value)
                {
                    closed = CloseMenu();
                    captureLost = capture != HeldBack.None;
                    EndCapture();
                }
                else Update();
            }
            if (closed) RaiseMenu();
            if (captureLost) RaiseCapture(CaptureChange.Stopped);
            Raise(StoppedChanged, value);
            if (value) Raise(RemapNoticeKind.Stopped, null);
        }

        internal void EmergencyStop()
        {
            MappingChannel target;
            lock (sync) target = channel;
            if (target != null && target.Stop()) OnStopped(target, true);
        }

        internal void Resume()
        {
            MappingChannel target;
            lock (sync)
            {
                if (!stopped) return;
                target = channel;
                if (target == null) stopped = false;
                else if (!target.Resume()) return;
            }
            // Between two sessions there is nothing to tell.
            if (target == null) Raise(StoppedChanged, false);
            else OnStopped(target, false);
        }

        private void OnRun(MappingChannel source, string id, uint rev)
        {
            TrayAction action;
            lock (sync)
            {
                RemapProfile profile;
                if (source != channel || stopped || disposed ||
                    !(sent.TryGetValue(rev, out profile) || layouts.TryGetValue(rev, out profile)) ||
                    !profile.Actions.TryGetValue(id, out action) || action == null) return;
                if (action.Type != "media")
                {
                    DateTime last;
                    var now = clock();
                    if (lastRun.TryGetValue(id, out last) && now - last < RepeatGuard) return;
                    lastRun[id] = now;
                }
            }
            dispatch(() =>
            {
                string error;
                if (runner.Run(action, out error)) return;
                // Never the path or the action's name in a log.
                Common.AppLog.WriteLine("tray_remap.log", "Action of kind " + action.Type + " failed: " + error);
                Raise(RemapNoticeKind.ActionFailed, error);
            });
        }

        private void Raise(Action<bool> handler, bool value)
        {
            if (handler != null) handler(value);
        }

        private void Raise(RemapNoticeKind kind, string detail)
        {
            var handler = Notice;
            if (handler != null) handler(kind, detail);
        }

        public void Dispose()
        {
            MappingChannel old;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                old = channel;
                channel = null;
                session = null;
                menu = null;
                EndCapture();
            }
            RaiseMenu();
            toolset.ProfileChanged -= OnProfileChanged;
            settings.ModeButtonChanged -= Refresh;
            if (old != null) old.Dispose();
        }
    }
}
