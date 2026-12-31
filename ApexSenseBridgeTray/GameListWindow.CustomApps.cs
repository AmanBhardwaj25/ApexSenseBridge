using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray
{
    // Custom apps and games in the list and on the details page.
    public partial class GameListWindow
    {
        private bool addCustomFocused;
        private bool updatingCustomDetail;
        // The entry whose removal is waiting for confirmation.
        private string customRemovePending;

        private void AddCustomViewModels()
        {
            // An entry made for a library game, with no executable of its own, lives on the Installed tab only.
            var custom = settings.GetCustomGames().Where(g => g.Executables.Length > 0).ToList();
            foreach (var game in custom)
            {
                allGameViewModels.Add(new GameItemViewModel
                {
                    Game = game,
                    SelectedApexProfileSlot = settings.GetApexProfileSlot(game.Normalized)
                });
            }
            RadCustom.Visibility = custom.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (custom.Count == 0 && RadCustom.IsChecked == true) RadAll.IsChecked = true;
        }

        private int CatalogueGameCount()
        {
            return allGameViewModels.Count(game => !game.IsCustom);
        }

        // Hides what does not apply to an entry and shows what only it has.
        private void UpdateCustomDetail(GameItemViewModel game)
        {
            var custom = game.Game as CustomGame;
            var whenCustom = custom != null ? Visibility.Visible : Visibility.Collapsed;
            var whenCatalogue = custom != null ? Visibility.Collapsed : Visibility.Visible;
            PnlCustomDetail.Visibility = whenCustom;
            BadgeDetailCustom.Visibility = whenCustom;
            PnlGameExecutable.Visibility = whenCatalogue;
            BtnDetailToggleExclude.Visibility = whenCatalogue;
            if (custom == null || customRemovePending != custom.Normalized) customRemovePending = null;
            PnlCustomActions.Visibility = customRemovePending == null ? Visibility.Visible : Visibility.Collapsed;
            PnlCustomRemoveConfirm.Visibility = customRemovePending != null ? Visibility.Visible : Visibility.Collapsed;
            if (custom == null) return;
            TxtCustomPaths.Text = string.Join("\n", custom.Executables);
            TxtCustomRemoveQuestion.Text = LocalizationManager.Format("Loc_CustomRemoveConfirm", custom.Title);
            updatingCustomDetail = true;
            bool launcher = CustomAppRules.IsLauncher(custom.Executables);
            ChkCustomBridge.IsEnabled = !launcher;
            TxtCustomBridgeHint.Text = LocalizationManager.Get(
                launcher ? "Loc_CustomLauncherNoBridge" : "Loc_CustomStartBridgeHint");
            try
            {
                ChkCustomBridge.IsChecked = custom.StartBridge;
                ChkCustomDefault.IsChecked = settings.DefaultCustomAppId == custom.Normalized;
            }
            finally { updatingCustomDetail = false; }
        }

        private void OnCustomBridgeChanged(object sender, RoutedEventArgs e)
        {
            var game = SelectedGame;
            if (updatingCustomDetail || game == null || !game.IsCustom) return;
            var id = game.Normalized;
            var app = settings.GetCustomApp(id);
            if (app == null) return;
            app.StartBridge = ChkCustomBridge.IsChecked == true;
            string detail;
            var error = settings.TrySaveCustomApp(ref id, app, out detail);
            if (error != null)
            {
                MessageBox.Show(this, LocalizationManager.Format(error, detail), "ApexSenseBridge",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                settings.Save();
                monitorService?.ForceCheck();
            }
            CustomGame saved;
            if (settings.TryGetCustomGame(app.Executables[0], out saved)) game.Game = saved;
            UpdateCustomDetail(game);
        }

        private void OnCustomBridgeRowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            ToggleCustomBridge();
        }

        private void ToggleCustomBridge()
        {
            if (!ChkCustomBridge.IsEnabled) return;
            ChkCustomBridge.IsChecked = ChkCustomBridge.IsChecked != true;
        }

        private void OnCustomDefaultChanged(object sender, RoutedEventArgs e)
        {
            var game = SelectedGame;
            if (updatingCustomDetail || game == null || !game.IsCustom) return;
            settings.SetDefaultCustomApp(game.Normalized, ChkCustomDefault.IsChecked == true);
            settings.Save();
        }

        private void OnCustomDefaultRowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            ToggleCustomDefault();
        }

        private void ToggleCustomDefault()
        {
            ChkCustomDefault.IsChecked = ChkCustomDefault.IsChecked != true;
        }

        private void OnAddCustomClick(object sender, RoutedEventArgs e)
        {
            EditCustomEntry(null);
        }

        private void OnEditCustomClick(object sender, RoutedEventArgs e)
        {
            var game = SelectedGame;
            if (game != null && game.IsCustom) EditCustomEntry(game.Normalized);
        }

        private void EditCustomEntry(string id)
        {
            if (settings == null) return;
            var dialog = new CustomAppWindow(settings, id) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            settings.Save();
            LoadGames();
            ShowCustomEntry(dialog.SavedId);
            monitorService?.ForceCheck();
        }

        private void ShowCustomEntry(string id)
        {
            Predicate<GameItemViewModel> wanted = game => game.IsCustom && game.Normalized == id;
            if (!filteredGames.Any(game => wanted(game)))
            {
                TxtSearch.Text = string.Empty;
                RadAll.IsChecked = true;
                ApplyFilter();
            }
            var target = filteredGames.FirstOrDefault(game => wanted(game));
            if (target != null) SelectGame(filteredGames.IndexOf(target));
        }

        private void OnRemoveCustomClick(object sender, RoutedEventArgs e)
        {
            var game = SelectedGame;
            if (game == null || !game.IsCustom) return;
            customRemovePending = game.Normalized;
            UpdateCustomDetail(game);
        }

        private void OnCancelRemoveCustomClick(object sender, RoutedEventArgs e)
        {
            customRemovePending = null;
            if (SelectedGame != null) UpdateCustomDetail(SelectedGame);
        }

        private void OnConfirmRemoveCustomClick(object sender, RoutedEventArgs e)
        {
            if (customRemovePending == null) return;
            LeaveBackButtonNavigation(false);
            settings.RemoveCustomApp(customRemovePending);
            customRemovePending = null;
            settings.Save();
            LoadGames();
            monitorService?.ForceCheck();
        }

        // Controller stops above the back buttons on an entry's details page.
        private IEnumerable<FrameworkElement> CustomNavElements()
        {
            var game = SelectedGame;
            if (game == null || !game.IsCustom) return Enumerable.Empty<FrameworkElement>();
            return customRemovePending != null
                ? new FrameworkElement[] { RowCustomBridge, RowCustomDefault, BtnCustomRemoveNo, BtnCustomRemoveYes }
                : new FrameworkElement[] { RowCustomBridge, RowCustomDefault, BtnCustomEdit, BtnCustomRemove };
        }

        // "Add app or game" sits above the list: Up from the first item reaches it.
        private bool TryMoveAddCustomFocus(int delta)
        {
            if (currentTabIndex != 1) return false;
            if (addCustomFocused)
            {
                if (delta > 0) LeaveAddCustomFocus();
                return true;
            }
            if (delta > 0 || selectedGameIndex > 0) return false;
            addCustomFocused = true;
            ApplyHighlight(BtnAddCustom);
            return true;
        }

        private void LeaveAddCustomFocus()
        {
            if (!addCustomFocused) return;
            addCustomFocused = false;
            ClearElementHighlight(BtnAddCustom);
        }

        private bool TryActivateAddCustom()
        {
            if (!addCustomFocused || currentTabIndex != 1) return false;
            OnAddCustomClick(BtnAddCustom, null);
            return true;
        }
    }

    public partial class GameItemViewModel
    {
        public bool IsCustom => Game is CustomGame;
        public Visibility CustomBadgeVisibility => IsCustom ? Visibility.Visible : Visibility.Collapsed;
        // Settings of an entry are stored under its ID only: its name may equal a catalogue title.
        internal string SettingsTitle => IsCustom ? null : Title;
    }
}
