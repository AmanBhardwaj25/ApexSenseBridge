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
    }

    internal enum RemapNoticeKind { ProfileRejected, ActionFailed, Stopped }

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
        private string wanted;
        private string wantedProfileId;
        private string loadedProfileId;
        private uint revision;
        private uint loadedRevision;
        private bool stopped;
        private bool disposed;
        private int inputWatchers;

        internal event Action<bool> StoppedChanged;
        internal event Action<bool> SessionActiveChanged;
        // detail: the engine's text, or the action runner's reason.
        internal event Action<RemapNoticeKind, string> Notice;
        internal event Action<MappingInput> InputReceived;

        internal bool IsStopped { get { lock (sync) return stopped; } }
        internal bool SessionActive { get { lock (sync) return session != null; } }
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

        // Call after a session started or stopped. Waits for an old channel, so
        // not on the UI thread.
        internal void SessionChanged()
        {
            MappingChannel old = null, added = null;
            bool? active = null;
            bool cleared = false;
            lock (sync)
            {
                if (disposed) return;
                var now = probe();
                if (now != null && session != null && now.ProcessId == session.ProcessId && now.Token == session.Token)
                {
                    session = now;
                    return;
                }
                if (session != null)
                {
                    old = channel;
                    channel = null;
                    session = null;
                    Forget();
                    cleared = stopped;
                    stopped = false;
                    active = false;
                }
                if (now != null)
                {
                    session = now;
                    channel = added = createChannel(now);
                    Attach(added);
                    if (inputWatchers > 0) added.SetInputStreaming(true);
                    active = true;
                }
            }
            if (old != null) old.Dispose();
            if (added != null) added.Start();
            if (cleared) Raise(StoppedChanged, false);
            if (active.HasValue) Raise(SessionActiveChanged, active.Value);
        }

        private void Attach(MappingChannel target)
        {
            // Events of a replaced channel are ignored.
            target.Ready += () => { lock (sync) { if (target == channel) OnReady(); } };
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
            target.InputReceived += input =>
            {
                var handler = InputReceived;
                if (handler != null) handler(input);
            };
        }

        private void Forget()
        {
            wanted = wantedProfileId = loadedProfileId = null;
            loadedRevision = 0;
            sent.Clear();
        }

        // The engine keeps its profile over a reconnect, but it is sent again:
        // it may have changed meanwhile.
        private void OnReady()
        {
            wanted = null;
            // A new profile would end an emergency stop.
            if (stopped) channel.Stop();
            else Update();
        }

        // The app in front, after the focus delay; null when neither it nor a
        // default entry is known.
        internal void SetForeground(ForegroundTarget target)
        {
            lock (sync)
            {
                foregroundKey = target != null ? RemapProfile.AppKey(target.Id) : null;
                Update();
            }
        }

        // Settings that affect the choice or the text changed.
        internal void Refresh()
        {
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
            if (key == null) return sessionKey;
            if (key == sessionKey || toolset.HasProfile(key)) return key;
            var fallback = RemapProfile.AppKey(settings.DefaultCustomAppId);
            return fallback != null && toolset.HasProfile(fallback) ? fallback : key;
        }

        // Call with the lock held.
        private void Update()
        {
            if (disposed || stopped || channel == null || !channel.IsReady) return;
            var key = SelectKey();
            var profile = key != null ? toolset.Read(key) : null;
            if (profile == null)
            {
                if (wanted == "CLEAR") return;
                if (channel.Clear()) { wanted = "CLEAR"; loadedRevision = 0; loadedProfileId = null; }
                return;
            }
            var mode = settings.GetModeButton();
            // The engine keeps the button it started with until the next session.
            var lines = ProfileText.Lines(profile, mode == ControllerTypes.ModeButtonOff ? null : mode,
                session.ModeButton);
            // Sending releases everything held, so an identical profile is not sent twice.
            var signature = string.Join("\n", lines.ToArray()) + "\n" + profile.ToJson();
            if (signature == wanted && profile.Id == wantedProfileId) return;
            uint next = revision + 1;
            sent[next] = profile;
            if (!channel.SendProfile(next, lines)) { sent.Remove(next); return; }
            revision = next;
            wanted = signature;
            wantedProfileId = profile.Id;
        }

        private void OnStopped(MappingChannel source, bool value)
        {
            lock (sync)
            {
                if (source != channel || stopped == value) return;
                stopped = value;
                if (!value) Update();
            }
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
                if (!stopped || channel == null || !channel.Resume()) return;
                target = channel;
            }
            OnStopped(target, false);
        }

        private void OnRun(MappingChannel source, string id, uint rev)
        {
            TrayAction action;
            lock (sync)
            {
                RemapProfile profile;
                if (source != channel || stopped || disposed || !sent.TryGetValue(rev, out profile) ||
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
            }
            toolset.ProfileChanged -= OnProfileChanged;
            settings.ModeButtonChanged -= Refresh;
            if (old != null) old.Dispose();
        }
    }
}
