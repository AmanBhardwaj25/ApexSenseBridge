using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Globalization;

namespace ApexSenseBridgeTray.Services
{
    // A session on a streaming client's pad instead of an APEX: the engine's
    // bridge-stream command, otherwise run like any other session.
    public partial class EngineSessionManager
    {
        internal const string StreamControllerName = "Steam Deck";
        private const string StreamVisibleStatus = "ASB_READY|stream-visible";

        private volatile string streamPad;
        // The running session is a stream session; guarded by syncLock.
        private bool streamSession;

        // Set by the keeper: the pad a session should use now, or null for an APEX.
        internal string StreamPad { get { return streamPad; } set { streamPad = value; } }

        internal bool IsStreamSession { get { lock (syncLock) return streamSession && activeSession != null; } }

        // Games can still see the stream's pad, so it has no virtual controller.
        internal bool StreamExposed
        {
            get
            {
                lock (syncLock)
                    return streamSession && activeSession != null &&
                           activeSession.ReadStatus().Message == StreamVisibleStatus;
            }
        }

        internal static string BuildStreamArguments(string pad, string controllerType, TraySettings settings,
                                                    string settingsKey)
        {
            var tuning = settings != null ? settings.GetGameTuning(settingsKey) : null;
            var vibration = tuning != null ? Math.Max(0, Math.Min(100, tuning.VibrationStrengthPercent)) : 100;
            var modeButton = settings != null ? settings.GetModeButton() : ControllerTypes.ModeButtonOff;
            // A Deck has nothing a DualSense adds.
            var type = ControllerTypes.Value(controllerType) == ControllerTypes.Value(ControllerTypes.DualShock4)
                ? "ds4" : "xbox";
            return "bridge-stream --pad \"" + pad + "\" --controller-type " + type +
                   " --vibration-strength " + vibration.ToString(CultureInfo.InvariantCulture) +
                   (settings != null ? settings.BuildBackButtonArguments(settingsKey) : string.Empty) +
                   (modeButton == ControllerTypes.ModeButtonOff ? string.Empty : " --mode-button " + modeButton);
        }
    }
}
