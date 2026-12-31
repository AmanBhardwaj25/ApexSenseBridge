using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray
{
    // The Installed tab: hooks between the window and InstalledGamesView.
    public partial class GameListWindow
    {
        private const int InstalledTab = 5;
        private InstalledGamesView installedView;
        // The other tabs reread the games only once this one is left.
        private bool gamesStale;
        private PlayniteLibrary playnite;

        // Set by the app; null in tests without a library.
        internal PlayniteLibrary Playnite
        {
            get { return playnite; }
            set
            {
                playnite = value;
                if (playnite != null) playnite.Changed += OnLibraryChanged;
            }
        }

        private InstalledGamesView InstalledView
        {
            get
            {
                if (installedView == null)
                {
                    var model = new GameSettingsModel(settings, Profiles, playnite, gameListService)
                    {
                        Sessions = sessionManager,
                        ControllerModel = () => lastControllerStatus,
                        Recheck = () => { if (monitorService != null) monitorService.ForceCheck(); },
                        AutomaticMouseChanged = () => { if (Remapping != null) Remapping.ApplyAutomaticMouse(); }
                    };
                    model.Changed += OnGameSettingsChanged;
                    installedView = new InstalledGamesView(model);
                    installedView.FullSetup = OpenControllerSetup;
                    PanelInstalled.Children.Add(installedView);
                }
                return installedView;
            }
        }

        private void UpdateInstalledTab(bool changed)
        {
            bool shown = currentTabIndex == InstalledTab;
            if (PanelInstalled != null) PanelInstalled.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            // Settings may have changed on other tabs.
            if (shown && changed) InstalledView.Reload();
            if (!shown && gamesStale)
            {
                gamesStale = false;
                LoadGames();
            }
        }

        private void OnLibraryChanged()
        {
            PostToUi(() => { if (installedView != null) installedView.Reload(); });
        }

        private void OnGameSettingsChanged()
        {
            gamesStale = true;
        }

        private void ShowInstalledCursor(bool show)
        {
            if (installedView != null) installedView.ShowCursor(show);
        }

        private bool TryInstalled(PadCommand command)
        {
            if (currentTabIndex != InstalledTab) return false;
            InstalledView.Handle(command);
            return true;
        }

        private bool TryInstalledAction(GamepadButtonAction action)
        {
            // Menu opens the support page from any tab.
            if (currentTabIndex != InstalledTab || action == GamepadButtonAction.Menu) return false;
            switch (action)
            {
                case GamepadButtonAction.Select: InstalledView.Handle(PadCommand.Select); break;
                case GamepadButtonAction.ActionX: InstalledView.ToggleBridge(); break;
                case GamepadButtonAction.ActionY: InstalledView.FocusSearch(); break;
                case GamepadButtonAction.Back:
                    if (!InstalledView.ClearSearch() && !InstalledView.Handle(PadCommand.Back)) Close();
                    break;
            }
            return true;
        }

        // True when the key is left to WPF or was used here.
        private bool HandleInstalledKey(KeyEventArgs e, Key key, bool ctrl)
        {
            if (currentTabIndex != InstalledTab) return false;
            if (ctrl)
            {
                if (key == Key.Tab) OnGamepadTabCycle((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                else if (key == Key.F) InstalledView.FocusSearch();
                else return true;
                e.Handled = true;
                return true;
            }
            if (InstalledView.Searching)
            {
                if (key == Key.Escape) InstalledView.ClearSearch();
                else if (key == Key.Enter || key == Key.Down) Focus();
                else return true;
                e.Handled = true;
                return true;
            }
            var command = QuickPanelHost.KeyCommand(key);
            if (!command.HasValue) return true;
            RevealKeyboardFocus();
            if (command.Value == PadCommand.Back) OnGamepadAction(GamepadButtonAction.Back);
            else InstalledView.Handle(command.Value);
            e.Handled = true;
            return true;
        }

        // The page of the game on the Installed tab, else the certified list entry.
        internal void OpenGamePage(string normalized)
        {
            var found = playnite != null ? playnite.MatchAll().FirstOrDefault(
                m => string.Equals(m.Key, normalized, StringComparison.OrdinalIgnoreCase)) : null;
            if (found != null)
            {
                SetCurrentTab(InstalledTab);
                InstalledView.OpenPage(new GameCard { Library = found.Game, Target = found.Target });
                return;
            }
            SetCurrentTab(1);
            var game = filteredGames.FirstOrDefault(
                g => string.Equals(g.Normalized, normalized, StringComparison.OrdinalIgnoreCase));
            if (game != null) SelectGame(filteredGames.IndexOf(game));
        }

        private void OnOpenLearnedGameClick(object sender, RoutedEventArgs e)
        {
            var item = ((FrameworkElement)sender).DataContext as LearnedItemViewModel;
            if (item != null) OpenGamePage(item.Binding.GameNormalized);
        }

        private void CloseInstalled()
        {
            if (playnite != null) playnite.Changed -= OnLibraryChanged;
            if (installedView != null) installedView.Detach();
        }
    }
}
