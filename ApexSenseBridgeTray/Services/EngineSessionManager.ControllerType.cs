using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    internal enum ControllerTypeNoticeKind { Switched, Reverted, Rejected, Failed, Unsupported, Saved, SaveRefused }

    internal sealed class ControllerTypeNotice
    {
        internal ControllerTypeNoticeKind Kind;
        internal string Type;
        internal ControllerTypeSaveOutcome Save;

        // The localization key of the on-screen message; detail is its {0}.
        internal string MessageKey(Func<string, string> localize, out string detail)
        {
            detail = ControllerTypes.DisplayName(Type);
            switch (Kind)
            {
                case ControllerTypeNoticeKind.Switched: return "Loc_ControllerNoticeMode";
                case ControllerTypeNoticeKind.Reverted: return "Loc_ControllerNoticeReverted";
                case ControllerTypeNoticeKind.Rejected: return "Loc_ControllerNoticeRejected";
                case ControllerTypeNoticeKind.Failed: return "Loc_ControllerNoticeFailed";
                case ControllerTypeNoticeKind.Unsupported: return "Loc_ControllerNoticeUnsupported";
                case ControllerTypeNoticeKind.Saved:
                    detail = Save.AppName;
                    return "Loc_ControllerNoticeSaved";
                default:
                    detail = localize(Save.RefusalKey);
                    return "Loc_ControllerNoticeSaveRefused";
            }
        }
    }

    // Controller type of the running session: what to start with, live changes,
    // and watching the engine's switch and save counters.
    public partial class EngineSessionManager
    {
        private const string NotApex4Marker = "--mode-button require a Flydigi APEX 4";
        private const string NoDInputMarker = "--mode-button need the APEX 4 DInput";
        internal const int ControllerPollMilliseconds = 200;

        private readonly object watchLock = new object();
        private Timer controllerTimer;
        private SessionTuningClient watchClient;
        private int watchProcessId;
        private bool watchBaselined;
        private uint seenSwitchCounter;
        private uint seenSaveCounter;
        private uint appliedControllerType;
        // Chosen with the mode button or the Tray menu; lasts until the game closes.
        private string temporaryType;
        private string temporaryTypeKey;
        private string manualSessionTitle;
        // A type asked for at a handover: its switch is not news. Guarded by watchLock.
        private uint silentType;

        // Set by the Tray: saves the type for the focused app.
        internal Func<string, string, string, ControllerTypeSaveOutcome> SaveControllerTypeHandler { get; set; }
        internal event Action<ControllerTypeNotice> ControllerTypeNotified;

        // 1 DualSense, 2 DualShock 4, 3 Xbox; 0 while unknown or nothing runs.
        internal uint AppliedControllerType { get { lock (watchLock) return appliedControllerType; } }

        internal static bool IsControllerTypeUnsupported(string error)
        {
            return error != null && (error.IndexOf(NotApex4Marker, StringComparison.Ordinal) >= 0 ||
                                     error.IndexOf(NoDInputMarker, StringComparison.Ordinal) >= 0);
        }

        // A session started by hand has no game: the default entry's type applies.
        internal bool StartManualSession(string title, TraySettings settings, out string error)
        {
            lock (syncLock) manualSessionTitle = title;
            return StartSession(title, "standard", settings, out error);
        }

        internal string ControllerTypeKeyFor(string gameTitle, TraySettings settings)
        {
            lock (syncLock)
            {
                if (settings != null && manualSessionTitle != null &&
                    string.Equals(gameTitle, manualSessionTitle, StringComparison.Ordinal))
                    return settings.DefaultCustomAppId ?? gameTitle;
                return SettingsKeyFor(gameTitle);
            }
        }

        private string TemporaryTypeFor(string key)
        {
            lock (syncLock)
            {
                if (!string.Equals(temporaryTypeKey, key, StringComparison.OrdinalIgnoreCase))
                    temporaryType = temporaryTypeKey = null;
                return temporaryType;
            }
        }

        // A saved choice changed. editedKey null means the global default.
        internal bool ApplyLiveControllerType(TraySettings settings, string editedKey, string editedTitle)
        {
            if (settings == null) return false;
            string key;
            lock (syncLock)
            {
                if (activeSession == null || isStopping) return false;
                key = ControllerTypeKeyFor(activeGameTitle, settings);
                if (key == null) return false;
                if (editedKey == null && editedTitle == null)
                {
                    if (settings.GetControllerType(key) != null) return false;
                }
                else if (!IsSameSettingsKey(key, editedKey, editedTitle)) return false;
                temporaryType = temporaryTypeKey = null;
            }
            return RequestControllerType(ControllerTypes.Value(settings.EffectiveControllerType(key)));
        }

        // Asks the running session for a type. Nothing is saved.
        internal bool RequestControllerType(uint type)
        {
            if (ControllerTypes.FromValue(type) == null) return false;
            var notices = new List<ControllerTypeNotice>();
            bool sent = false;
            lock (watchLock)
            {
                try
                {
                    Watch(notices);
                    sent = watchClient != null && watchClient.Submit(new SessionTuningChange { ControllerType = type });
                }
                catch (Exception ex) { RaiseLogMessage("Controller type request: " + ex.Message); }
            }
            Raise(notices);
            return sent;
        }

        private void Raise(List<ControllerTypeNotice> notices)
        {
            var handler = ControllerTypeNotified;
            if (handler != null)
                foreach (var notice in notices) handler(notice);
        }

        internal void PollControllerType()
        {
            var notices = new List<ControllerTypeNotice>();
            // A slow save must not queue timer callbacks behind it.
            if (!Monitor.TryEnter(watchLock, ControllerPollMilliseconds)) return;
            try
            {
                Watch(notices);
                if (watchClient != null) Observe(watchClient.ReadApplied(), true, notices);
            }
            catch (Exception ex) { RaiseLogMessage("Controller type watch: " + ex.Message); }
            finally { Monitor.Exit(watchLock); }
            Raise(notices);
        }

        // Follows the active session's shared block. Call with watchLock held.
        private void Watch(List<ControllerTypeNotice> notices)
        {
            int processId = 0;
            lock (syncLock)
                if (activeSession != null && !isStopping) processId = activeSession.ProcessId;
            if (watchClient != null && processId != watchProcessId)
            {
                // The mapping outlives the engine while it is open: a failed switch
                // ends the session and is still reported.
                Observe(watchClient.ReadApplied(), false, notices);
                watchClient.Dispose();
                watchClient = null;
                appliedControllerType = 0;
            }
            if (watchClient != null || processId == 0) return;
            var discovered = BridgeSession.ReadActiveSession(sessionDiscoveryName);
            if (discovered == null || discovered.EngineProcessId != processId) return;
            watchClient = SessionTuningClient.Open(discovered.Token);
            watchProcessId = processId;
            watchBaselined = false;
            if (watchClient != null) Observe(watchClient.ReadApplied(), true, notices);
        }

        private void Observe(SessionTuningState state, bool running, List<ControllerTypeNotice> notices)
        {
            if (state == null) return;
            if (!watchBaselined)
            {
                // Whatever happened before the Tray attached is not replayed.
                watchBaselined = true;
                seenSwitchCounter = state.ControllerSwitchCounter;
                seenSaveCounter = state.SaveRequestCounter;
            }
            if (running) appliedControllerType = state.ControllerType;
            var type = ControllerTypes.FromValue(state.ControllerType);

            if (state.ControllerSwitchCounter != seenSwitchCounter)
            {
                seenSwitchCounter = state.ControllerSwitchCounter;
                var result = state.ControllerSwitchResult;
                var expected = result == 1 && silentType == state.ControllerType;
                silentType = 0;
                if (!expected && result >= 1 && result <= 4 && (running || result == 4))
                {
                    var kind = result == 1 ? ControllerTypeNoticeKind.Switched
                        : result == 2 ? ControllerTypeNoticeKind.Reverted
                        : result == 3 ? ControllerTypeNoticeKind.Rejected
                        : ControllerTypeNoticeKind.Failed;
                    if (result == 1 && type != null)
                        lock (syncLock)
                        {
                            temporaryType = type;
                            temporaryTypeKey = ControllerTypeKeyFor(activeGameTitle, watchSettings);
                        }
                    notices.Add(new ControllerTypeNotice { Kind = kind, Type = type });
                }
            }

            if (!running || state.SaveRequestCounter == seenSaveCounter) return;
            seenSaveCounter = state.SaveRequestCounter;
            var handler = SaveControllerTypeHandler;
            if (handler == null || type == null || seenSaveCounter == 0) return;
            string sessionTitle, sessionKey;
            lock (syncLock)
            {
                sessionTitle = activeGameTitle;
                sessionKey = ControllerTypeKeyFor(activeGameTitle, watchSettings);
            }
            var outcome = handler(type, sessionKey, sessionTitle);
            if (outcome == null) return;
            if (outcome.Saved)
            {
                // Only now: the engine answers with the two confirmation pulses.
                watchClient.AcknowledgeSave(seenSaveCounter);
                lock (syncLock)
                    if (IsSameSettingsKey(sessionKey ?? string.Empty, outcome.Key, outcome.AppName))
                        temporaryType = temporaryTypeKey = null;
            }
            notices.Add(new ControllerTypeNotice
            {
                Kind = outcome.Saved ? ControllerTypeNoticeKind.Saved : ControllerTypeNoticeKind.SaveRefused,
                Type = type,
                Save = outcome
            });
        }

        private TraySettings watchSettings;

        private void StartControllerWatch()
        {
            controllerTimer = new Timer(_ => PollControllerType(), null,
                ControllerPollMilliseconds, ControllerPollMilliseconds);
        }

        private void StopControllerWatch()
        {
            if (controllerTimer != null) controllerTimer.Dispose();
            lock (watchLock)
            {
                if (watchClient != null) watchClient.Dispose();
                watchClient = null;
            }
        }
    }
}
