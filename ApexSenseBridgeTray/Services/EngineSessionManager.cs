using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    public partial class EngineSessionManager
    {
        private const string HidHideBusyMarker = "HidHide is busy: ";
        private const string HidHideFilterMissingMarker = "HidHide filter missing: ";
        private const string SpaceStationProxyUnverifiedMarker = "Space Station virtual gamepad unverified: ";
        // Engine waits up to 10 s for the HidHide control device on top of its normal startup.
        private const int MinimumInitializationSeconds = 30;
        private static readonly Regex ExecutableInParentheses =
            new Regex(@"\(([^()\s]+\.exe)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Recognizes the engine's "HidHide control device is held by another application" failure.
        internal static bool TryParseHidHideBusy(string reason, out string[] executables)
        {
            executables = new string[0];
            if (string.IsNullOrEmpty(reason)) return false;
            int marker = reason.IndexOf(HidHideBusyMarker, StringComparison.Ordinal);
            if (marker < 0) return false;
            var found = new List<string>();
            foreach (Match match in ExecutableInParentheses.Matches(reason.Substring(marker + HidHideBusyMarker.Length)))
                if (!found.Contains(match.Groups[1].Value)) found.Add(match.Groups[1].Value);
            executables = found.ToArray();
            return true;
        }

        internal static string IsolationFailureKey(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return null;
            if (reason.IndexOf(HidHideFilterMissingMarker, StringComparison.Ordinal) >= 0) return "Loc_HidHideFilterMissing";
            if (reason.IndexOf(SpaceStationProxyUnverifiedMarker, StringComparison.Ordinal) >= 0) return "Loc_SpaceStationProxyUnverified";
            return null;
        }

        public bool CanRetryHidHideBusy
        {
            get
            {
                string[] ignored;
                lock (syncLock)
                    return failed && !isStarting && !isStopping && activeSession == null &&
                           activeGameTitle != null && activeProfileName != null &&
                           TryParseHidHideBusy(lastReason, out ignored);
            }
        }

        public bool RetryLastStart(TraySettings settings, out string error)
        {
            string game, profile;
            int slot;
            lock (syncLock)
            {
                game = activeGameTitle; profile = activeProfileName; slot = activeApexSlot;
            }
            if (game == null || profile == null) { error = "Loc_RecoveryBusy"; return false; }
            return StartSession(game, profile, settings, slot, out error);
        }

        private const string EngineSessionMutexName =
            @"Local\ApexSenseBridge.ActiveSession.Owner.v1";
        private readonly object syncLock = new object();
        private BridgeSession activeSession;
        private string activeGameTitle;
        // A custom entry's settings are stored under its ID, not its display name.
        private string settingsKeyTitle;
        private string settingsKey;
        private string activeProfile;
        private bool isStarting;
        private bool isStopping;
        private bool stopAfterStart;
        private string lastReason;
        private bool failed;
        private bool unexpectedExit;
        private bool controllerLost;
        private int unexpectedExitCode;
        private string controller;
        private readonly Timer healthTimer;
        private int checkingHealth;
        private string activeProfileName;
        private int activeApexSlot;
        private readonly SessionRecoveryState recovery = new SessionRecoveryState();
        private BridgeSession.SessionInfo observedExternalSession;
        private readonly Func<string> engineLocator;
        private readonly Func<bool> externalSessionProbe;
        private readonly string sessionDiscoveryName;
        public SessionRecoveryState Recovery { get { lock (syncLock) return recovery.Snapshot(); } }
        public bool AutomaticActivationBlocked { get { lock (syncLock) return recovery.BlocksAutomaticActivation; } }
        public void UpdateRecoveryController(bool available) { lock (syncLock) recovery.ControllerDetected(available); }
        public void DismissRecovery() { lock (syncLock) recovery.Dismiss(); StateChanged?.Invoke(); }

        public bool ResumeSession(TraySettings settings, out string error)
        {
            string game, profile;
            int slot;
            lock (syncLock)
            {
                if (activeSession != null || isStarting || isStopping || !recovery.Begin())
                { error = "Loc_RecoveryBusy"; return false; }
                game = recovery.Game; profile = recovery.Profile; slot = recovery.ApexSlot;
            }
            StateChanged?.Invoke();
            bool success = false;
            int exitCode;
            try { success = StartSessionCore(game, SettingsKeyFor(game), profile, settings, slot, true, null, false, out error, out exitCode); return success; }
            finally { lock (syncLock) { if (recovery.Resuming) recovery.Complete(success); } StateChanged?.Invoke(); }
        }

        public EngineSessionManager() : this(() => InstallLocator.ResolveEngine(),
            "Local\\ApexSenseBridge.ActiveSession.Info.v1", IsExternalSessionActive) { }

        internal EngineSessionManager(Func<string> engineLocator, string discoveryName, Func<bool> externalSessionProbe)
        {
            this.engineLocator = engineLocator;
            this.externalSessionProbe = externalSessionProbe;
            sessionDiscoveryName = discoveryName;
            healthTimer = new Timer(CheckHealth, null, 500, 500);
            StartControllerWatch();
        }

        public string StateName { get { lock (syncLock) { return isStarting ? "Starting" : isStopping ? "Stopping" : activeSession != null ? activeSession.ReadStatus().Phase.ToString() : failed ? "Failed" : "Stopped"; } } }
        public string LastReason { get { lock (syncLock) { return lastReason; } } }
        public string ActiveController { get { lock (syncLock) { return controller; } } }
        public bool ControllerLost { get { lock (syncLock) { return controllerLost; } } }
        public bool HasExternalSession { get { return externalSessionProbe(); } }
        public event Action StateChanged;

        internal static bool IsWaitingForController(string phase, bool controllerLost)
        {
            return controllerLost && phase == "Ready";
        }

        internal static string SessionStatusKey(string phase, bool controllerLost, bool interrupted)
        {
            if (interrupted) return "Loc_SessionInterrupted";
            return IsWaitingForController(phase, controllerLost) ? "Loc_SessionControllerLost" : "Loc_Session" + phase;
        }

        private bool SetControllerLost(bool lost)
        {
            if (controllerLost == lost) return false;
            controllerLost = lost;
            return true;
        }

        private static bool ReportsLostController(BridgeSession.SessionInfo info)
        {
            return info != null && info.Phase == SessionPhase.Ready && info.ControllerLost;
        }

        private void CheckHealth(object unused)
        {
            if (Interlocked.Exchange(ref checkingHealth, 1) != 0) return;
            try
            {
                string exitReason;
                bool lostToggled;
                bool stopped;
                lock (syncLock) stopped = ObserveHealth(out exitReason, out lostToggled);
                if (lostToggled) StateChanged?.Invoke();
                if (!stopped) return;
                StateChanged?.Invoke();
                SessionStopped?.Invoke(exitReason);
            }
            catch (Exception ex) { RaiseLogMessage("Session health: " + ex.Message); }
            finally { Interlocked.Exchange(ref checkingHealth, 0); }
        }

        private bool ObserveHealth(out string exitReason, out bool lostToggled)
        {
            exitReason = null;
            lostToggled = false;
            if (activeSession == null)
            {
                if (isStarting || isStopping) return false;
                var external = BridgeSession.ReadActiveSession(sessionDiscoveryName);
                if (external != null && external.Owner != "Tray")
                {
                    observedExternalSession = external;
                    lostToggled = SetControllerLost(ReportsLostController(external));
                    if (external.Phase == SessionPhase.Ready) recovery.Clear();
                    return false;
                }
                lostToggled = SetControllerLost(false);
                if (observedExternalSession == null) return false;
                var previous = observedExternalSession;
                observedExternalSession = null;
                var final = BridgeSession.ReadSessionStatus(previous.Token);
                if (final == null || final.Phase != SessionPhase.Failed ||
                    !recovery.Offer(previous.Game, previous.Profile, 0, final.Interruption, final.Stages, previous.Owner)) return false;
                activeGameTitle = previous.Game;
                activeProfile = previous.Profile;
                controller = previous.Controller;
                failed = true;
                lastReason = final.Message;
                exitReason = lastReason;
                return true;
            }
            var status = activeSession.ReadStatus();
            if (activeSession.ProcessId != 0)
            {
                lostToggled = SetControllerLost(ReportsLostController(status));
                return false;
            }
            SetControllerLost(false);
            failed = status.Phase != SessionPhase.Stopped;
            lastReason = status.Message;
            if (string.IsNullOrWhiteSpace(lastReason) || status.Phase == SessionPhase.Ready || status.Phase == SessionPhase.Stopping)
                lastReason = "Loc_ErrEngineUnexpectedExit";
            exitReason = lastReason;
            if (ready)
            {
                // No game to recover: the keeper starts it again.
                ready = false;
                readyExit = Tuple.Create(status.ExitCode, lastReason);
            }
            else
            {
                unexpectedExit = true;
                unexpectedExitCode = status.ExitCode;
                if (!recovery.Offer(activeGameTitle, activeProfileName, activeApexSlot, status.Interruption, status.Stages)) recovery.Clear();
            }
            activeSession.Dispose();
            activeSession = null;
            return true;
        }

        public void Dispose() { healthTimer.Dispose(); StopControllerWatch(); }

        public bool TryTakeUnexpectedExit(out int exitCode, out string reason)
        {
            lock (syncLock)
            {
                exitCode = unexpectedExitCode;
                reason = lastReason;
                if (!unexpectedExit || activeSession != null || isStarting || isStopping) return false;
                unexpectedExit = false;
                return true;
            }
        }

        public void ReportActivationRefused(string gameTitle, string reason)
        {
            lock (syncLock)
            {
                if (activeSession != null || isStarting || isStopping || recovery.BlocksAutomaticActivation) return;
                activeGameTitle = gameTitle;
                activeProfile = null;
                lastReason = reason;
                failed = true;
            }
            StateChanged?.Invoke();
        }

        public bool IsSessionActive
        {
            get
            {
                lock (syncLock)
                {
                    return activeSession != null;
                }
            }
        }

        public bool IsBusy
        {
            get
            {
                lock (syncLock)
                {
                    return isStarting || isStopping;
                }
            }
        }

        public bool ApplyLiveTuning(TraySettings settings)
        {
            if (settings == null) return false;
            int processId;
            string gameTitle;
            lock (syncLock)
            {
                if (activeSession == null || isStopping) return false;
                processId = activeSession.ProcessId;
                gameTitle = activeGameTitle;
            }
            if (processId == 0) return false;
            try
            {
                var discovered = BridgeSession.ReadActiveSession();
                if (discovered == null || discovered.EngineProcessId != processId) return false;
                using (var client = SessionTuningClient.Open(discovered.Token))
                {
                    if (client == null) return false;
                    var applied = client.ReadApplied();
                    if (applied == null) return false;
                    var model = applied.ControllerModel == 6 ? "apex6" : applied.ControllerModel == 4 ? "apex4" : "apex5";
                    var change = settings.BuildLiveTuning(SettingsKeyFor(gameTitle), model);
                    return change != null && client.Submit(change);
                }
            }
            catch
            {
                return false;
            }
        }

        private readonly object backButtonLock = new object();

        // Sends the saved back buttons to the running session when that session
        // uses the edited game's settings. A custom entry is edited by its ID.
        internal bool ApplyLiveBackButtons(TraySettings settings, string editedKey, string editedTitle)
        {
            if (settings == null) return false;
            // The map is read inside the lock, so the last submission holds the latest edit.
            lock (backButtonLock)
            {
                int processId;
                string key;
                lock (syncLock)
                {
                    if (activeSession == null || isStopping) return false;
                    processId = activeSession.ProcessId;
                    key = SettingsKeyFor(activeGameTitle);
                }
                if (processId == 0 || key == null || !IsSameSettingsKey(key, editedKey, editedTitle)) return false;
                try
                {
                    var discovered = BridgeSession.ReadActiveSession(sessionDiscoveryName);
                    if (discovered == null || discovered.EngineProcessId != processId) return false;
                    using (var client = SessionTuningClient.Open(discovered.Token))
                    {
                        var mapping = settings.GetBackButtonMapping(key) ?? new BackButtonMapping();
                        return client != null && client.Submit(
                            new SessionTuningChange { BackButtonMap = mapping.ToTuningWord() });
                    }
                }
                catch (Exception ex)
                {
                    RaiseLogMessage("Live back buttons: " + ex.Message);
                    return false;
                }
            }
        }

        private static bool IsSameSettingsKey(string sessionKey, string editedKey, string editedTitle)
        {
            return string.Equals(sessionKey, editedKey, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(sessionKey, editedTitle, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(CloudGameListService.Normalize(sessionKey), editedKey, StringComparison.OrdinalIgnoreCase);
        }

        public bool IsSessionHealthy
        {
            get
            {
                lock (syncLock)
                {
                    return activeSession != null && activeSession.ProcessId != 0;
                }
            }
        }

        public string ActiveGameTitle
        {
            get
            {
                lock (syncLock)
                {
                    return activeGameTitle ?? "Aucun";
                }
            }
        }

        public string ActiveProfile
        {
            get
            {
                lock (syncLock)
                {
                    return activeProfile ?? "none";
                }
            }
        }

        public event Action<string, string> SessionStarted;
        public event Action<string> SessionStopped;
        public event Action<string> SessionError;
        public event Action<string> SessionErrorNotification;
        public event Action<string> LogMessage;
        public event Action SteamAlreadyRunning;

        public bool StartSession(string gameTitle, string profileName, TraySettings settings, out string error)
        {
            return StartSession(gameTitle, profileName, settings, 0, out error);
        }

        public bool StartSession(string gameTitle, string profileName, TraySettings settings,
                                 int apexProfileSlot, out string error)
        {
            int exitCode;
            return StartSession(gameTitle, profileName, settings, apexProfileSlot, out error, out exitCode);
        }

        public bool StartSession(string gameTitle, string profileName, TraySettings settings,
                                 int apexProfileSlot, out string error, out int exitCode)
        {
            return StartSession(gameTitle, profileName, settings, apexProfileSlot, null, out error, out exitCode);
        }

        internal bool StartSession(string gameTitle, string profileName, TraySettings settings,
                                 int apexProfileSlot, Func<int, string, bool> isAlreadyAnnounced,
                                 out string error, out int exitCode)
        {
            return StartSessionCore(gameTitle, null, profileName, settings, apexProfileSlot, false, isAlreadyAnnounced, false, out error, out exitCode);
        }

        internal bool StartSessionForKey(string key, string gameTitle, string profileName, TraySettings settings,
                                 int apexProfileSlot, Func<int, string, bool> isAlreadyAnnounced,
                                 out string error, out int exitCode)
        {
            return StartSessionCore(gameTitle, key, profileName, settings, apexProfileSlot, false, isAlreadyAnnounced, false, out error, out exitCode);
        }

        // The key the session's per-game settings are stored under.
        internal string SettingsKeyFor(string gameTitle)
        {
            lock (syncLock)
            {
                return settingsKey != null && string.Equals(gameTitle, settingsKeyTitle, StringComparison.Ordinal)
                    ? settingsKey : gameTitle;
            }
        }

        private bool StartSessionCore(string gameTitle, string key, string profileName, TraySettings settings,
                                 int apexProfileSlot, bool resuming, Func<int, string, bool> isAlreadyAnnounced,
                                 bool forReady, out string error, out int exitCode)
        {
            error = null;
            exitCode = 0;
            int engineExitCode = 0;
            string launchError = null;
            var pad = StreamPad;
            var stream = pad != null;
            // Onboard profiles are the APEX's.
            if (stream) apexProfileSlot = 0;

            var blocked = Blocked;
            if (blocked != null && blocked()) { error = "Loc_ErrGameBlocked"; return false; }
            if (!forReady && !resuming)
            {
                WaitForReadyWork();
                if (!HeldByEmergencyStop && TryAdopt(gameTitle, key, profileName, settings, apexProfileSlot)) return true;
            }

            lock (syncLock)
            {
                if (activeSession != null || isStarting || isStopping)
                {
                    error = "Une session est déjà active ou en cours d'initialisation.";
                    return false;
                }
                if (!resuming && recovery.BlocksAutomaticActivation)
                { error = "Loc_RecoveryBusy"; return false; }
                if (heldByStop) { error = "Loc_RemapStopped"; return false; }
                if (!resuming && !forReady) recovery.Clear();
                isStarting = true;
                startingReady = forReady;
                ready = false;
                readyExit = null;
                stopAfterStart = false;
                activeGameTitle = gameTitle;
                settingsKeyTitle = gameTitle;
                settingsKey = key;
                activeProfile = profileName + (apexProfileSlot > 0 ? " / APEX " + apexProfileSlot : "");
                lastReason = null;
                failed = false;
                unexpectedExit = false;
                controllerLost = false;
                controller = null;
                activeProfileName = profileName;
                activeApexSlot = apexProfileSlot;
            }
            StateChanged?.Invoke();

            try
            {
                if (externalSessionProbe())
                {
                    error = "Loc_ErrExternalSessionActive";
                    RaiseLogMessage(error);
                    RaiseSessionError(error, !forReady);
                    return false;
                }

                var enginePath = engineLocator();
                if (string.IsNullOrWhiteSpace(enginePath))
                {
                    error = "Loc_ErrEngineMissing";
                    RaiseSessionError(error, !forReady);
                    return false;
                }

                var backButtons = settings != null
                    ? settings.BuildBackButtonArguments(SettingsKeyFor(gameTitle)) : string.Empty;
                var args = stream ? null
                    : BuildArguments(profileName, settings, apexProfileSlot, SettingsKeyFor(gameTitle)) +
                      ControllerSelection.DeviceIndexArgument(settings != null ? settings.SelectedControllerKey : null);
                watchSettings = settings;
                var typeKey = ControllerTypeKeyFor(gameTitle, settings);
                var temporary = TemporaryTypeFor(typeKey);
                var configuredType = settings != null ? settings.EffectiveControllerType(typeKey) : null;
                var wantedType = temporary ?? configuredType;
                var typeArguments = !stream && settings != null
                    ? settings.BuildControllerTypeArguments(wantedType) : string.Empty;
                if (stream) args = BuildStreamArguments(pad, wantedType, settings, SettingsKeyFor(gameTitle));
                bool typeUnsupported = false;
                var modeButton = settings != null ? settings.GetModeButton() : ControllerTypes.ModeButtonOff;

                int timeoutSec = Math.Max(MinimumInitializationSeconds,
                    settings != null ? settings.InitializationTimeoutSeconds : 20);
                Func<string, BridgeSession> launch = arguments =>
                {
                RaiseLogMessage(string.Format("Starting bridge: {0} {1}", enginePath, arguments));
                string startError;
                var started = BridgeSession.TryStart(
                    enginePath,
                    arguments,
                    TimeSpan.FromSeconds(timeoutSec),
                    msg => RaiseLogMessage(msg),
                    err => RaiseLogMessage("[ERROR] " + err),
                    out startError, gameTitle, activeProfile, sessionDiscoveryName, progressChanged: state =>
                    {
                        if (state.Phase == SessionPhase.Failed) engineExitCode = state.ExitCode;
                        lock (syncLock) recovery.Observe(state.Stages);
                    });
                launchError = startError;
                return started;
                };
                var session = launch(args + typeArguments);
                // Other controllers and the APEX 4 XInput mode refuse the new options.
                // Starting as a plain DualSense beats not starting at all.
                if (session == null && typeArguments.Length > 0 && IsControllerTypeUnsupported(launchError))
                {
                    RaiseLogMessage("This controller connection only supports DualSense; starting without the mode button.");
                    typeUnsupported = wantedType != ControllerTypes.DualSense;
                    engineExitCode = 0;
                    session = launch(args + " --controller-type dualsense");
                    modeButton = ControllerTypes.ModeButtonOff;
                }
                error = launchError;

                if (session == null)
                {
                    exitCode = engineExitCode;
                    RaiseSessionError(error ?? "Loc_ErrBridgeStartFailed",
                        !forReady && (isAlreadyAnnounced == null || !isAlreadyAnnounced(exitCode, error)));
                    return false;
                }

                bool cancelled;
                lock (syncLock)
                {
                    cancelled = stopAfterStart;
                    if (!cancelled)
                    {
                        activeSession = session;
                        streamSession = stream;
                        ready = forReady;
                        launchShape = Shape(settings, stream);
                        activeModeButton = modeButton == ControllerTypes.ModeButtonOff ? null : modeButton;
                        activeGameTitle = gameTitle;
                        activeProfile = profileName + (apexProfileSlot > 0 ? " / APEX " + apexProfileSlot : "");
                        var status = session.ReadStatus();
                        controller = stream ? StreamControllerName
                            : status.Message != null && status.Message.StartsWith("ASB_READY|") ? status.Message.Substring(10) : null;
                    }
                }
                if (cancelled)
                {
                    session.StopAndEnsureExit(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5));
                    session.Dispose();
                    error = "Loc_ErrStartCancelled";
                    return false;
                }

                // An edit made while the engine was starting is not on its command line.
                if (settings != null &&
                    settings.BuildBackButtonArguments(SettingsKeyFor(gameTitle)) != backButtons)
                    ApplyLiveBackButtons(settings, SettingsKeyFor(gameTitle), null);
                PollControllerType();
                if (settings != null && settings.EffectiveControllerType(typeKey) != configuredType)
                    ApplyLiveControllerType(settings, typeKey, null);
                var notified = ControllerTypeNotified;
                if (typeUnsupported && !forReady && notified != null)
                    notified(new ControllerTypeNotice
                    {
                        Kind = ControllerTypeNoticeKind.Unsupported,
                        Type = ControllerTypes.DualSense
                    });

                try
                {
                    if (session.ProcessId != 0 && !forReady && !stream)
                    {
                        var engineStartTicks = ProcessLiveness.TryGetCreationTimeUtcTicks((uint)session.ProcessId);
                        if (engineStartTicks > 0 &&
                            SteamProcessChecker.ShouldWarn(new DateTime(engineStartTicks, DateTimeKind.Utc)))
                        {
                            var handler = SteamAlreadyRunning;
                            if (handler != null) handler();
                        }
                    }
                }
                catch { }

                var startHandler = SessionStarted;
                if (startHandler != null)
                {
                    startHandler(gameTitle, profileName);
                }
                return true;
            }
            finally
            {
                lock (syncLock)
                {
                    isStarting = false;
                    startingReady = false;
                }
                StateChanged?.Invoke();
            }
        }

        public void StopSession(string reason)
        {
            BridgeSession sessionToStop = null;
            lock (syncLock)
            {
                recovery.Clear();
                unexpectedExit = false;
                temporaryType = temporaryTypeKey = null;
                if (isStarting && activeSession == null) stopAfterStart = true;
                if (activeSession == null) return;
                sessionToStop = activeSession;
                activeSession = null;
                isStopping = true;
                stoppingReady = ready;
                ready = false;
                activeGameTitle = null;
                activeProfile = null;
                failed = false;
                controllerLost = false;
                lastReason = reason;
            }

            RaiseLogMessage(string.Format("Stopping session: {0}", reason));

            StateChanged?.Invoke();
            if (sessionToStop != null)
            {
                var clean = sessionToStop.StopAndEnsureExit(
                    TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(5));
                var final = sessionToStop.ReadStatus();
                lock (syncLock)
                {
                    isStopping = false;
                    stoppingReady = false;
                    if (!clean || final.Phase == SessionPhase.Failed)
                    {
                        failed = true;
                        lastReason = !clean ? "Loc_ErrStopNotConfirmed" : final.Message;
                    }
                }
                sessionToStop.Dispose();
            }
            StateChanged?.Invoke();

            var stopHandler = SessionStopped;
            if (stopHandler != null)
            {
                stopHandler(reason);
            }
        }

        private void RaiseSessionError(string err, bool notify = true)
        {
            lock (syncLock) { lastReason = err; failed = true; }
            StateChanged?.Invoke();
            var errHandler = SessionError;
            if (errHandler != null)
            {
                errHandler(err);
            }
            var notificationHandler = SessionErrorNotification;
            if (notify && notificationHandler != null) notificationHandler(err);
        }

        internal static bool IsExternalSessionActive()
        {
            try
            {
                using (var sessionMutex = Mutex.OpenExisting(EngineSessionMutexName))
                {
                    try
                    {
                        if (!sessionMutex.WaitOne(0)) return true;
                        sessionMutex.ReleaseMutex();
                        return false;
                    }
                    catch (AbandonedMutexException)
                    {
                        // The previous engine crashed. This thread now owns the
                        // abandoned mutex; release it and let the engine's
                        // recovery marker perform its normal cleanup.
                        sessionMutex.ReleaseMutex();
                        return false;
                    }
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // Fail closed: launching a second engine is unsafe if ownership
                // cannot be inspected.
                return true;
            }
        }

        private void RaiseLogMessage(string msg)
        {
            var logHandler = LogMessage;
            if (logHandler != null)
            {
                logHandler(msg);
            }
        }

        internal static string BuildArguments(string profileName, TraySettings settings,
                                             int apexProfileSlot, string gameTitle)
        {
            var arguments = BridgeArguments.Build(
                profileName, false, 12, false, apexProfileSlot,
                zoneEmulation: settings == null || settings.ZoneEmulation,
                apex6Rate2k: settings == null || settings.Apex6Rate2kHz,
                speakerAudioRouting: settings != null && settings.SpeakerAudioRoutingEnabled,
                speakerAudioOutputDeviceId: settings != null ? settings.SpeakerAudioOutputDeviceId : null,
                speakerAudioGainPercent: settings != null ? settings.SpeakerAudioGainPercent : 100,
                microphoneAudioRouting: settings != null && settings.MicrophoneAudioRoutingEnabled,
                microphoneAudioDeviceId: settings != null ? settings.MicrophoneAudioDeviceId : null,
                stickTouchpadMode: settings != null
                    ? TraySettings.NormalizeChoice(settings.StickTouchpadMode, TraySettings.StickTouchpadModes) : null,
                stickTouchpadButton: settings != null
                    ? TraySettings.NormalizeChoice(settings.StickTouchpadButton, TraySettings.StickTouchpadButtons) : null);
            // Send all model profiles; only the engine's verified device selects
            // one. A stale UI label / hot swap can never select another model's data.
            arguments += settings == null || settings.KeepControllerConnected
                ? " --reattach-seconds unlimited" : " --reattach-seconds 0";
            return arguments + (settings != null
                ? settings.BuildControllerCalibrationArguments(settings.GetGameTuning(gameTitle)) +
                  settings.BuildBackButtonArguments(gameTitle)
                : string.Empty);
        }
    }
}
