using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray
{
    // "Controller type" on the game details page, and the two related settings.
    public partial class GameListWindow
    {
        private sealed class ControllerTypeOption
        {
            public string Type { get; set; }
            public string Label { get; set; }
        }

        private bool updatingControllerType;
        // The game the dropdown was filled for; edits are saved to this one.
        private string controllerTypeGame;
        private string controllerTypeTitle;

        private void UpdateControllerTypePanel()
        {
            var game = SelectedGame;
            if (CmbControllerType == null || settings == null || game == null) return;
            // Do not replace the items under an open dropdown.
            if (CmbControllerType.IsDropDownOpen && controllerTypeGame == game.Normalized) return;
            controllerTypeGame = game.Normalized;
            controllerTypeTitle = game.SettingsTitle;
            var options = new[] { (string)null }.Concat(ControllerTypes.Names).Select(type => new ControllerTypeOption
            {
                Type = type,
                Label = type != null ? ControllerTypes.DisplayName(type) : LocalizationManager.Format(
                    "Loc_ControllerTypeDefault", ControllerTypes.DisplayName(settings.GetDefaultControllerType()))
            }).ToArray();
            var own = settings.GetControllerType(game.Normalized);
            updatingControllerType = true;
            try
            {
                CmbControllerType.ItemsSource = options;
                CmbControllerType.SelectedIndex = own == null ? 0 : (int)ControllerTypes.Value(own);
            }
            finally { updatingControllerType = false; }
        }

        private void OnControllerTypeSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // A dropdown browsed with the controller saves only once confirmed.
            if (updatingControllerType || ReferenceEquals(sender, browsingBackButton)) return;
            SaveControllerType();
        }

        private void SaveControllerType()
        {
            var option = CmbControllerType.SelectedItem as ControllerTypeOption;
            if (settings == null || controllerTypeGame == null || option == null) return;
            if (option.Type == settings.GetControllerType(controllerTypeGame)) return;
            settings.SetControllerType(controllerTypeGame, controllerTypeTitle, option.Type);
            settings.Save();
            PushControllerType(controllerTypeGame, controllerTypeTitle);
        }

        // Off the UI thread: submitting can wait for the tuning writer lock.
        private void PushControllerType(string game, string title)
        {
            var manager = sessionManager;
            var current = settings;
            if (manager != null) Task.Run(() => manager.ApplyLiveControllerType(current, game, title));
        }

        internal void OnControllerTypeSaved(ControllerTypeNotice notice)
        {
            if (notice.Kind != ControllerTypeNoticeKind.Saved) return;
            if (notice.Save.AddedApp) LoadGames();
            UpdateControllerTypePanel();
        }

        private void UpdateControllerTypeSettings()
        {
            if (settings == null || TxtSettingControllerType == null) return;
            TxtSettingControllerType.Text = ControllerTypes.DisplayName(settings.GetDefaultControllerType());
            var mode = settings.GetModeButton();
            TxtSettingModeButton.Text = LocalizationManager.Get(mode == ControllerTypes.ModeButtonOff
                ? "Loc_ModeButtonOff" : "Loc_BackButtonPosition_" + mode);
        }

        private void OnSettingControllerTypeClick(object sender, MouseButtonEventArgs e)
        {
            if (settings == null) return;
            settings.DefaultControllerType =
                TraySettings.NextChoice(settings.GetDefaultControllerType(), ControllerTypes.Names);
            settings.Save();
            UpdateControllerTypeSettings();
            UpdateControllerTypePanel();
            PushControllerType(null, null);
        }

        private void OnSettingModeButtonClick(object sender, MouseButtonEventArgs e)
        {
            if (settings == null) return;
            settings.SetModeButton(TraySettings.NextChoice(settings.GetModeButton(), ControllerTypes.ModeButtons));
            settings.Save();
            UpdateControllerTypeSettings();
        }
    }
}
