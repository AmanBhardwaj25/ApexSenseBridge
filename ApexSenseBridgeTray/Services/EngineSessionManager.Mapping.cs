using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Models;

namespace ApexSenseBridgeTray.Services
{
    public partial class EngineSessionManager
    {
        // The running engine's mode button; guarded by syncLock.
        private string activeModeButton;

        // Null when no session of the Tray's runs.
        internal SessionEndpoint ReadSessionEndpoint(TraySettings settings)
        {
            int processId;
            string appKey, modeButton;
            lock (syncLock)
            {
                if (activeSession == null || isStopping) return null;
                processId = activeSession.ProcessId;
                modeButton = activeModeButton;
                appKey = RemapProfile.AppKey(ControllerTypeKeyFor(activeGameTitle, settings));
            }
            if (processId == 0) return null;
            var discovered = BridgeSession.ReadActiveSession(sessionDiscoveryName);
            if (discovered == null || discovered.EngineProcessId != processId) return null;
            return new SessionEndpoint { Token = discovered.Token, ProcessId = processId, AppKey = appKey, ModeButton = modeButton };
        }
    }
}
