using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Text.RegularExpressions;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // The session kept up with no game, and its handover to a game and back without
    // taking the virtual controller away. Fields are guarded by syncLock.
    public partial class EngineSessionManager
    {
        private const int ReadyWaitMilliseconds = 45000;
        internal static int TypeSwitchWaitMilliseconds = 5000;

        private bool ready, startingReady, stoppingReady, heldByStop;
        private Tuple<int, string> readyExit;
        // The settings the running engine was started with that cannot change while it runs.
        private string launchShape;

        // Set by the keeper: whether a game's session is kept once the game has closed.
        internal Func<bool> KeepsReady { get; set; }
        // Set by detection: a blocked game is running, so nothing may start.
        internal Func<bool> Blocked { get; set; }
        internal string ReadyTitle { get; set; }

        internal bool IsReadySession { get { lock (syncLock) return ready && activeSession != null; } }
        internal bool HeldByEmergencyStop { get { lock (syncLock) return heldByStop; } }

        internal bool StartReadySession(TraySettings settings, out string error, out int exitCode)
        {
            var title = ReadyTitle ?? "Desktop";
            lock (syncLock) manualSessionTitle = title;
            return StartSessionCore(title, null, "standard", settings, 0, false, null, true, out error, out exitCode);
        }

        // Stops the session only when it is not a game's.
        internal void StopReadySession(string reason)
        {
            lock (syncLock)
            {
                if (startingReady && activeSession == null) { stopAfterStart = true; return; }
                if (!ready || activeSession == null) return;
            }
            StopSession(reason);
        }

        // With no game in the session: it stops, and nothing starts again until the user
        // asks. A game keeps its controller; the engine alone stops mappings and tuning.
        internal void HoldForEmergencyStop()
        {
            lock (syncLock)
            {
                if (!ready || activeSession == null) return;
                heldByStop = true;
            }
            StopSession("Emergency stop");
            StateChanged?.Invoke();
        }

        internal void ReleaseHold()
        {
            lock (syncLock)
            {
                if (!heldByStop) return;
                heldByStop = false;
            }
            StateChanged?.Invoke();
        }

        // The settings the kept engine would be started with now, when they differ from
        // those it was started with; otherwise null.
        internal string StaleReadyShape(TraySettings settings)
        {
            var shape = Shape(settings);
            lock (syncLock) return ready && activeSession != null && shape != launchShape ? shape : null;
        }

        // The kept session ended on its own.
        internal bool TryTakeReadyExit(out int exitCode, out string reason)
        {
            lock (syncLock)
            {
                exitCode = readyExit != null ? readyExit.Item1 : 0;
                reason = readyExit != null ? readyExit.Item2 : null;
                var taken = readyExit != null;
                readyExit = null;
                return taken;
            }
        }

        // The game has closed. Back to the kept session, or a full stop.
        internal void EndGameSession(string reason, TraySettings settings)
        {
            var keeps = KeepsReady;
            var keep = keeps != null && keeps() && settings != null;
            var shape = keep ? Shape(settings) : null;
            lock (syncLock)
            {
                if (ready && activeSession != null) return;
                // A profile slot the game chose is only given back by the engine exiting.
                keep = keep && activeSession != null && activeSession.ProcessId != 0 && !heldByStop &&
                       !recovery.BlocksAutomaticActivation && activeApexSlot == 0 && shape == launchShape;
                if (keep)
                {
                    ready = true;
                    manualSessionTitle = activeGameTitle = settingsKeyTitle = ReadyTitle ?? "Desktop";
                    settingsKey = null;
                    activeProfile = activeProfileName = "standard";
                    temporaryType = temporaryTypeKey = null;
                    lastReason = reason;
                }
            }
            if (!keep)
            {
                StopSession(reason);
                return;
            }
            RaiseLogMessage("Keeping the controller ready: " + reason);
            ApplyLook(settings, ReadyTitle ?? "Desktop", "standard");
            StateChanged?.Invoke();
            SessionStopped?.Invoke(reason);
        }

        private void WaitForReadyWork()
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(ReadyWaitMilliseconds);
            lock (syncLock)
                while (((isStarting && startingReady) || (isStopping && stoppingReady)) && DateTime.UtcNow < deadline)
                    Monitor.Wait(syncLock, 50);
        }

        // Gives the kept session to a game. False when there is none, or it had to
        // be stopped because the game needs a different engine: then start as usual.
        private bool TryAdopt(string gameTitle, string key, string profileName, TraySettings settings, int slot)
        {
            var shape = Shape(settings);
            bool restart;
            lock (syncLock)
            {
                if (!ready || activeSession == null || isStopping || heldByStop) return false;
                restart = activeSession.ProcessId == 0 || (slot != 0 && slot != activeApexSlot) ||
                          shape != launchShape || recovery.BlocksAutomaticActivation;
                if (!restart)
                {
                    ready = false;
                    recovery.Clear();
                    activeGameTitle = settingsKeyTitle = gameTitle;
                    settingsKey = key;
                    activeProfileName = profileName;
                    activeProfile = profileName + (slot > 0 ? " / APEX " + slot : "");
                    temporaryType = temporaryTypeKey = null;
                    lastReason = null;
                    failed = false;
                }
            }
            if (restart)
            {
                StopSession("Restarting the bridge for a game");
                return false;
            }
            RaiseLogMessage("The running session is now the game's.");
            ApplyLook(settings, gameTitle, profileName);
            StateChanged?.Invoke();
            SessionStarted?.Invoke(gameTitle, profileName);
            return true;
        }

        private string Shape(TraySettings settings)
        {
            return Shape(settings, StreamPad != null);
        }

        private static string Shape(TraySettings settings, bool stream)
        {
            if (settings == null) return stream ? "stream" : string.Empty;
            // The pad is not part of it: the engine follows it across reconnects.
            if (stream) return "stream " + settings.GetModeButton();
            // Trigger and vibration strength change live, so they do not count.
            var arguments = Regex.Replace(BuildArguments("none", settings, 0, null),
                @"(--controller-calibration \w+):\d+:\d+:", "$1:");
            return arguments + ControllerSelection.DeviceIndexArgument(settings.SelectedControllerKey) +
                   " " + settings.GetModeButton();
        }

        private static uint TouchpadValue(string profileName)
        {
            // TouchpadGestureProfile in the engine.
            switch ((profileName ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "spider-man-2": return 2;
                case "miles-morales": return 3;
                case "ghost-of-tsushima": return 4;
                case "warframe": return 5;
                case "death-stranding-2": return 6;
                case "alan-wake-2": return 7;
                default: return 0;
            }
        }

        // What differs between games, sent to the running engine. Waits for a type
        // change, so that a starting game finds the right controller.
        private void ApplyLook(TraySettings settings, string gameTitle, string profileName)
        {
            try
            {
                int processId;
                lock (syncLock)
                {
                    if (activeSession == null) return;
                    processId = activeSession.ProcessId;
                }
                var discovered = BridgeSession.ReadActiveSession(sessionDiscoveryName);
                if (processId == 0 || discovered == null || discovered.EngineProcessId != processId) return;
                PollControllerType();
                using (var client = SessionTuningClient.Open(discovered.Token))
                {
                    var applied = client != null ? client.ReadApplied() : null;
                    if (applied == null) return;
                    var model = applied.ControllerModel == 6 ? "apex6" : applied.ControllerModel == 4 ? "apex4" : "apex5";
                    var key = SettingsKeyFor(gameTitle);
                    var change = settings.BuildLiveTuning(key, model);
                    change.TouchpadProfile = TouchpadValue(profileName);
                    change.BackButtonMap = (settings.GetBackButtonMapping(key) ?? new BackButtonMapping()).ToTuningWord();
                    var wanted = ControllerTypes.Value(settings.EffectiveControllerType(
                        ControllerTypeKeyFor(gameTitle, settings)));
                    // A stream session keeps the type it has while a game runs.
                    var switching = !IsStreamSession && applied.ControllerType != 0 && wanted != applied.ControllerType;
                    if (switching)
                    {
                        change.ControllerType = wanted;
                        lock (watchLock) silentType = wanted;
                    }
                    if (!client.Submit(change) || !switching) return;
                    var deadline = DateTime.UtcNow.AddMilliseconds(TypeSwitchWaitMilliseconds);
                    while (DateTime.UtcNow < deadline)
                    {
                        var state = client.ReadApplied();
                        if (state == null || state.ControllerType == wanted ||
                            state.ControllerSwitchCounter != applied.ControllerSwitchCounter) break;
                        Thread.Sleep(50);
                    }
                }
                PollControllerType();
            }
            catch (Exception ex) { RaiseLogMessage("Handover: " + ex.Message); }
        }
    }
}
