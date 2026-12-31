using ApexSenseBridgeTray.Models;

namespace ApexSenseBridgeTray.Services
{
    public static class GameActivationPolicy
    {
        public static bool ShouldActivate(
            SupportedGame game,
            TraySettings settings,
            string executableTitle,
            string folderName,
            string fileName)
        {
            if (game == null || settings == null) return false;

            // The entry's own switch decides; catalogue names and criteria do not apply.
            var custom = game as CustomGame;
            if (custom != null) return custom.StartBridge && !settings.IsGameExcluded(custom.Normalized);

            if (IsExcluded(
                game, settings, executableTitle, folderName, fileName))
            {
                return false;
            }

            bool fixApplied = settings.IsManualFixAllowed(game.Normalized);
            return (settings.TriggerOnAdaptiveTriggers && game.AdaptiveTriggers &&
                    (fixApplied || !game.AdaptiveTriggersManualFix)) ||
                   (settings.TriggerOnHapticFeedback && game.HapticFeedback &&
                    (fixApplied || !game.HapticFeedbackManualFix));
        }

        // No session may run while this game does: the user excluded it, or it needs a
        // manual fix that is not marked as applied.
        public static bool BlocksBridge(
            SupportedGame game,
            TraySettings settings,
            string executableTitle,
            string folderName,
            string fileName)
        {
            if (game == null || settings == null) return false;
            if (game is CustomGame) return settings.IsGameExcluded(game.Normalized);
            return IsExcluded(game, settings, executableTitle, folderName, fileName) ||
                   IsBlockedByManualFix(game, settings, executableTitle, folderName, fileName);
        }

        public static bool CanToggleManualFix(SupportedGame game, bool isExcluded)
        {
            return game != null && game.RequiresManualFix && !isExcluded;
        }

        public static bool IsBlockedByManualFix(
            SupportedGame game,
            TraySettings settings,
            string executableTitle,
            string folderName,
            string fileName)
        {
            if (game == null || settings == null) return false;
            if (IsExcluded(
                game, settings, executableTitle, folderName, fileName)) return false;
            if (settings.IsManualFixAllowed(game.Normalized)) return false;

            bool requestedManualFeature =
                (settings.TriggerOnAdaptiveTriggers && game.AdaptiveTriggers &&
                 game.AdaptiveTriggersManualFix) ||
                (settings.TriggerOnHapticFeedback && game.HapticFeedback &&
                 game.HapticFeedbackManualFix);
            bool requestedReadyFeature =
                (settings.TriggerOnAdaptiveTriggers && game.AdaptiveTriggers &&
                 !game.AdaptiveTriggersManualFix) ||
                (settings.TriggerOnHapticFeedback && game.HapticFeedback &&
                 !game.HapticFeedbackManualFix);

            return requestedManualFeature && !requestedReadyFeature;
        }

        private static bool IsExcluded(
            SupportedGame game,
            TraySettings settings,
            string executableTitle,
            string folderName,
            string fileName)
        {
            return settings.IsGameExcluded(game.Normalized) ||
                   settings.IsGameExcluded(game.Title) ||
                   settings.IsGameExcluded(executableTitle) ||
                   settings.IsGameExcluded(folderName) ||
                   settings.IsGameExcluded(fileName) ||
                   (game.SteamAppIdVerified && game.SteamAppId > 0 &&
                    settings.IsGameExcluded(game.SteamAppId.ToString()));
        }
    }
}
