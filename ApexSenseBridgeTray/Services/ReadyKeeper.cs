using ApexSenseBridgeTray.Models;
using System;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // Starts the session that needs no game, and starts it again when it is lost.
    internal sealed class ReadyKeeper : IDisposable
    {
        private const string RetryKey = "@ready";
        private const int TickMilliseconds = 2000;
        // A stream that drops and comes back keeps its session.
        internal static readonly TimeSpan StreamGrace = TimeSpan.FromSeconds(6);

        private readonly TraySettings settings;
        private readonly EngineSessionManager sessions;
        private readonly Func<bool> controllerPresent;
        private readonly Func<DateTime> clock;
        private readonly StartRetryPolicy retries = new StartRetryPolicy();
        private readonly object tickLock = new object();
        private Timer timer;
        private bool wasPresent;
        private int pauses;
        private string staleShape;
        private DateTime? streamMissingSince;
        private bool exposureTold;
        private volatile bool disposed;

        // A blocked game is running.
        internal Func<bool> Blocked = () => false;
        // Detection has looked at the running programs once.
        internal Func<bool> DetectionReady = () => true;
        // The pad of a connected stream, or null; asked only with the Deck support on.
        internal Func<string> StreamPad = () => null;
        // A stream session could not hide its pad; raised once for each session.
        internal event Action StreamExposed;

        // Automatic starts gave up, with the reason; raised once until something changes.
        internal event Action<string> Paused;

        internal ReadyKeeper(TraySettings settings, EngineSessionManager sessions, Func<bool> controllerPresent,
            string title, Func<DateTime> clock = null)
        {
            this.settings = settings;
            this.sessions = sessions;
            this.controllerPresent = controllerPresent;
            this.clock = clock ?? (() => DateTime.UtcNow);
            sessions.ReadyTitle = title;
            sessions.KeepsReady = () => !disposed && !Blocked() &&
                (sessions.StreamPad != null || (!Suspended && settings.KeepsControllerReady));
        }

        private bool Suspended { get { return Volatile.Read(ref pauses) > 0; } }

        // A window needs the real controller until it disposes the handle.
        internal KeptSessionPause Suspend()
        {
            Interlocked.Increment(ref pauses);
            var stopped = System.Threading.Tasks.Task.Run(() =>
            {
                // A stream session leaves the real controller alone.
                if (!sessions.IsStreamSession)
                    sessions.StopReadySession("The controller is needed by a Tray window");
            });
            return new KeptSessionPause(stopped, () => Interlocked.Decrement(ref pauses));
        }

        internal void Start()
        {
            timer = new Timer(_ => Tick(), null, TickMilliseconds, TickMilliseconds);
        }

        // After sleep, or when the user asks: earlier failures no longer count.
        internal void Reset()
        {
            lock (retries) retries.Reset();
        }

        internal void Tick()
        {
            if (disposed || !Monitor.TryEnter(tickLock)) return;
            try { Reconcile(); }
            catch (Exception ex) { Common.AppLog.WriteLine("tray_detection.log", "[Ready] " + ex.Message); }
            finally { Monitor.Exit(tickLock); }
        }

        private void Reconcile()
        {
            int exitCode;
            string reason;
            if (sessions.TryTakeReadyExit(out exitCode, out reason)) Failed(exitCode, reason);
            var stream = ChooseStreamPad();
            var exposed = sessions.StreamExposed;
            if (exposed && !exposureTold && StreamExposed != null) StreamExposed();
            exposureTold = exposed;
            if (!settings.KeepsControllerReady && stream == null)
            {
                sessions.ReleaseHold();
                sessions.StopReadySession("Keeping the controller ready was turned off");
                Reset();
                return;
            }
            if (Blocked())
            {
                sessions.StopReadySession("A blocked game is running");
                return;
            }
            if (Suspended && stream == null)
            {
                sessions.StopReadySession("The controller is needed by a Tray window");
                return;
            }
            // A changed launch setting needs a new engine, once it has stopped changing.
            var stale = sessions.StaleReadyShape(settings);
            var settled = stale != null && stale == staleShape;
            staleShape = stale;
            if (settled)
            {
                staleShape = null;
                sessions.StopReadySession("Controller settings changed");
            }
            // Prepared launches run the engine by hand and end it themselves.
            if (settings.ForcedProfile == "standard" || !DetectionReady()) return;
            if (sessions.HeldByEmergencyStop || sessions.IsSessionActive || sessions.IsBusy ||
                sessions.AutomaticActivationBlocked || sessions.HasExternalSession) return;

            var present = stream != null || controllerPresent();
            if (present && !wasPresent) Reset();
            wasPresent = present;
            if (!present) return;
            DateTime retryAt;
            lock (retries)
                if (retries.IsDeferred(RetryKey, clock(), out retryAt)) return;

            string error;
            if (sessions.StartReadySession(settings, out error, out exitCode))
            {
                Reset();
                return;
            }
            // A game may have got there first; that is not a failure.
            if (sessions.IsSessionActive || sessions.IsBusy || sessions.HeldByEmergencyStop || Blocked() ||
                error == "Loc_ErrStartCancelled") return;
            Failed(exitCode, error);
        }

        // The pad the sessions started from now on use. An APEX goes first; it takes
        // over only once no game runs, as only the kept session is ever stopped here.
        private string ChooseStreamPad()
        {
            if (!settings.SteamDeckSupport)
            {
                streamMissingSince = null;
                if (sessions.IsStreamSession) sessions.StopReadySession("Steam Deck support was turned off");
                return sessions.StreamPad = null;
            }
            var pad = StreamPad();
            var streaming = sessions.IsStreamSession;
            if (pad == null && !streaming) return sessions.StreamPad = null;
            // A running APEX session answers for its controller; otherwise ask.
            var apex = sessions.IsSessionActive && !streaming ? !sessions.ControllerLost : controllerPresent();
            if (apex)
            {
                streamMissingSince = null;
                sessions.StreamPad = null;
                if (streaming) sessions.StopReadySession("An APEX is there");
                return null;
            }
            if (pad != null)
            {
                streamMissingSince = null;
                // A new stream is a new start: earlier failures no longer count.
                if (sessions.StreamPad != pad) Reset();
                return sessions.StreamPad = pad;
            }
            if (!streamMissingSince.HasValue) streamMissingSince = clock();
            if (clock() - streamMissingSince.Value < StreamGrace) return sessions.StreamPad;
            sessions.StreamPad = null;
            sessions.StopReadySession("The stream controller disconnected");
            return null;
        }

        private void Failed(int exitCode, string reason)
        {
            TimeSpan? delay;
            lock (retries) delay = retries.RecordFailure(RetryKey, exitCode, reason, clock());
            if (delay.HasValue) return;
            var handler = Paused;
            if (handler != null) handler(reason);
        }

        // Before the Tray stops the session on its way out.
        public void Dispose()
        {
            disposed = true;
            if (timer != null) timer.Dispose();
        }

        // Waits for a start that was already under way.
        internal void WaitForIdle()
        {
            lock (tickLock) { }
        }
    }

    // Whether an APEX answers, asked only while no session runs.
    internal sealed class ControllerPresence : IDisposable
    {
        private readonly ControllerDetectionService detector = new ControllerDetectionService(false);
        private volatile string status;

        internal ControllerPresence()
        {
            detector.StatusChanged += value => status = value;
        }

        internal bool Present(string selectedKey)
        {
            detector.Select(selectedKey);
            detector.Scan(null);
            return ControllerDetectionService.IsApexModel(status);
        }

        public void Dispose() { detector.Dispose(); }
    }
}
