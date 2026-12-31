using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray
{
    // The Controller setup tab: hooks between the window and ControllerSetupView.
    public partial class GameListWindow : ISetupHost
    {
        private const int SetupTab = 4;
        // Tab numbers in the order they are shown.
        private static readonly int[] TabOrder = { 0, 1, InstalledTab, SetupTab, 3 };
        private ControllerSetupView setupView;
        private int tabBeforeSetup = 1;
        private int previousTab;
        private int spaceStationTicks;

        // Set by the app; null in tests.
        internal RemappingCoordinator Remapping { get; set; }
        internal RadialPresenter RadialMenus { get; set; }

        private void InitializeControllerSetup()
        {
            Activated += (s, e) => UpdateSetupLive();
            Deactivated += (s, e) => UpdateSetupLive();
            StateChanged += (s, e) => UpdateSetupLive();
            IsVisibleChanged += (s, e) => UpdateSetupLive();
            statusTimer.Tick += (s, e) => CheckSpaceStation();
        }

        private ControllerSetupView SetupView
        {
            get
            {
                if (setupView == null)
                {
                    setupView = new ControllerSetupView(this);
                    PanelControllerSetup.Children.Add(setupView);
                }
                return setupView;
            }
        }

        internal void OpenControllerSetup(string appKey)
        {
            SetCurrentTab(SetupTab);
            SetupView.Open(appKey);
        }

        private void UpdateControllerSetupTab(bool changed)
        {
            bool shown = currentTabIndex == SetupTab;
            if (PanelControllerSetup != null)
                PanelControllerSetup.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (shown && changed)
            {
                tabBeforeSetup = previousTab;
                SetupView.Open();
            }
            previousTab = currentTabIndex;
            UpdateSetupLive();
        }

        private void UpdateSetupLive()
        {
            if (setupView != null)
                setupView.SetActive(currentTabIndex == SetupTab && IsVisible && IsActive &&
                                    WindowState != WindowState.Minimized);
        }

        private void RefreshControllerSetup()
        {
            if (setupView != null && currentTabIndex == SetupTab) setupView.Open(setupView.AppKey);
        }

        private void FocusControllerSetup()
        {
            if (!SetupView.IsKeyboardFocusWithin) SetupView.FocusFirst();
        }

        private void CloseControllerSetup()
        {
            if (setupView != null) setupView.Close();
        }

        private bool TryMoveSetupFocus(FocusNavigationDirection direction)
        {
            if (currentTabIndex != SetupTab) return false;
            SetupView.Move(direction);
            return true;
        }

        private bool TrySetupAction(GamepadButtonAction action)
        {
            // Menu opens the support page from any tab.
            if (currentTabIndex != SetupTab || action == GamepadButtonAction.Menu) return false;
            if (action == GamepadButtonAction.Select) SetupView.Activate();
            else if (action == GamepadButtonAction.ActionY) SetupView.ToggleApps();
            else if (action == GamepadButtonAction.Back && !SetupView.Back()) SetCurrentTab(tabBeforeSetup);
            return true;
        }

        // True when the key is left to WPF or was used here.
        private bool HandleSetupKey(KeyEventArgs e, Key key, bool ctrl, bool shift)
        {
            if (currentTabIndex != SetupTab) return false;
            bool typing = Keyboard.FocusedElement is TextBox;
            if (key == Key.Tab && ctrl) { OnGamepadTabCycle(shift ? -1 : 1); e.Handled = true; }
            else if (key == Key.F && ctrl) { SetupView.ToggleApps(); e.Handled = true; }
            else if (ctrl && !typing && (key == Key.Z || key == Key.Y))
            {
                if (key == Key.Z && !shift) SetupView.Undo();
                else SetupView.Redo();
                e.Handled = true;
            }
            else if (key == Key.Escape)
            {
                if (!SetupView.Back()) SetCurrentTab(tabBeforeSetup);
                e.Handled = true;
            }
            return true;
        }

        // ── What the setup screen needs ──

        TraySettings ISetupHost.Settings { get { return settings; } }
        ProfileToolset ISetupHost.Profiles { get { return Profiles; } }
        RemappingCoordinator ISetupHost.Remapping { get { return Remapping; } }
        string ISetupHost.SelectedAppKey { get { return SelectedGame != null ? SelectedGame.Normalized : null; } }

        IList<AppChoice> ISetupHost.Apps()
        {
            var known = Profiles.ListApps();
            var withProfile = new HashSet<string>(known.Where(a => Profiles.HasProfile(a.Key)).Select(a => a.Key));
            var defaultKey = RemapProfile.AppKey(settings.DefaultCustomAppId);
            var apps = new Dictionary<string, AppChoice>(StringComparer.Ordinal);
            Action<string, string, string> add = (key, name, title) =>
            {
                if (key == null || apps.ContainsKey(key)) return;
                apps[key] = new AppChoice
                {
                    Key = key,
                    Name = name,
                    Title = title,
                    HasProfile = withProfile.Contains(key),
                    IsDefault = key == defaultKey
                };
            };
            foreach (var game in allGameViewModels) add(RemapProfile.AppKey(game.Normalized), game.Title, game.SettingsTitle);
            foreach (var entry in known) add(entry.Key, entry.Name, entry.Name);
            return apps.Values.ToList();
        }

        void ISetupHost.SetControllerType(AppChoice app, string type)
        {
            if (type == settings.GetControllerType(app.Key)) return;
            settings.SetControllerType(app.Key, app.Title, type);
            settings.Save();
            PushControllerType(app.Key, app.Title);
            UpdateControllerTypePanel();
        }

        bool ISetupHost.PreviewMenu(RemapProfile profile, RadialMenu menu, SetupText text)
        {
            return RadialMenus != null && RadialMenus.Preview(profile, menu, text);
        }

        void ISetupHost.ProfileSaved(AppChoice app)
        {
            PushBackButtons(app.Key, app.Title);
            UpdateBackButtonPanel();
        }

        // ── Space Station warning: it is only detected, never closed ──

        private void CheckSpaceStation()
        {
            if (sessionManager == null || !sessionManager.IsSessionActive)
            {
                PnlSpaceStation.Visibility = Visibility.Collapsed;
                spaceStationTicks = 0;
                return;
            }
            if (spaceStationTicks++ % 5 != 0) return;
            Task.Run(() =>
            {
                bool running = false;
                foreach (var process in Process.GetProcesses())
                    using (process) running |= SetupModel.IsSpaceStation(process.ProcessName);
                PostToUi(() => PnlSpaceStation.Visibility = running ? Visibility.Visible : Visibility.Collapsed);
            });
        }
    }
}
