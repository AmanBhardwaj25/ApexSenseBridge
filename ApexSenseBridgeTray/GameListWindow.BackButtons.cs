using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray
{
    // The buttons section of the game details page: a summary and the way into
    // the Controller setup tab. Also the focus ring of that page's right side.
    public partial class GameListWindow
    {
        // Focus-ring row: -1 outside the section, then one per control.
        private int backButtonNavIndex = -1;
        private FrameworkElement backButtonNavElement;
        // A dropdown opened from the controller saves only once the choice is confirmed.
        private ComboBox browsingBackButton;
        private int browsingBackButtonStart;
        // The game the summary was written for.
        private string summaryGame;

        private ProfileToolset profiles;

        // The app's own toolset, so that history and live updates are shared.
        internal ProfileToolset Profiles
        {
            get { return profiles ?? (profiles = new ProfileToolset(settings)); }
            set { profiles = value; }
        }

        private void UpdateBackButtonPanel()
        {
            var game = SelectedGame;
            if (TxtBackButtonSummary == null || settings == null || game == null) return;
            if (!string.Equals(summaryGame, game.Normalized, StringComparison.Ordinal)) LeaveBackButtonNavigation(false);
            summaryGame = game.Normalized;
            TxtBackButtonSummary.Text = MappingSummary(game.Normalized);
        }

        // The first mappings in words, and how many there are.
        private string MappingSummary(string appKey)
        {
            var profile = Profiles.HasProfile(appKey) ? Profiles.Read(appKey) : null;
            if (profile == null || profile.Mappings.Count == 0) return LocalizationManager.Get("Loc_Setup_SummaryNone");
            var mode = settings.GetModeButton();
            var text = new SetupText(LocalizationManager.Get, settings.EffectiveControllerType(appKey),
                mode == ControllerTypes.ModeButtonOff ? null : mode);
            var rows = SetupModel.Rows(profile, text).Where(r => !r.BuiltIn).ToList();
            var lines = rows.Take(4).Select(r => r.Control + ": " + r.Does).ToList();
            if (rows.Count > lines.Count) lines.Add(text.Format("Loc_Setup_SummaryMore", rows.Count - lines.Count));
            return string.Join(Environment.NewLine, lines.ToArray());
        }

        private void OnOpenControllerSetupClick(object sender, RoutedEventArgs e)
        {
            var game = SelectedGame;
            if (game != null) OpenControllerSetup(game.Normalized);
        }

        private void OnBackButtonDropDownClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, browsingBackButton)) return;
            browsingBackButton = null;
            SaveControllerType();
        }

        // Off the UI thread: submitting can wait for the tuning writer lock.
        private void PushBackButtons(string game, string title)
        {
            var manager = sessionManager;
            var current = settings;
            if (manager != null) Task.Run(() => manager.ApplyLiveBackButtons(current, game, title));
        }

        // ── Controller and arrow-key navigation ──
        // Right enters the section when it has nothing else to do there: the APEX
        // profile selector is locked, which includes every APEX 4. On a custom
        // entry it always enters, starting with the entry's own controls.

        private List<FrameworkElement> BackButtonNavElements()
        {
            var elements = CustomNavElements().ToList();
            elements.Add(CmbControllerType);
            elements.Add(BtnOpenControllerSetup);
            return elements;
        }

        private void SetBackButtonNav(int index)
        {
            var elements = BackButtonNavElements();
            if (backButtonNavElement != null) ClearElementHighlight(backButtonNavElement);
            backButtonNavIndex = Math.Max(0, Math.Min(elements.Count - 1, index));
            backButtonNavElement = elements[backButtonNavIndex];
            ApplyHighlight(backButtonNavElement);
            ScrollElementIntoView(ScrollDetail, backButtonNavElement);
        }

        // save: keep the value shown in a dropdown the controller still has open.
        private void LeaveBackButtonNavigation(bool save)
        {
            var open = browsingBackButton;
            browsingBackButton = null;
            if (open != null)
            {
                if (save) SaveControllerType();
                open.IsDropDownOpen = false;
            }
            if (backButtonNavIndex < 0) return;
            ClearElementHighlight(backButtonNavElement);
            backButtonNavElement = null;
            backButtonNavIndex = -1;
        }

        private bool InBackButtonSection()
        {
            return currentTabIndex == 1 && backButtonNavIndex >= 0;
        }

        private bool TryMoveBackButtonFocus(int delta)
        {
            if (!InBackButtonSection()) return false;
            var combo = browsingBackButton;
            if (combo == null)
            {
                SetBackButtonNav(backButtonNavIndex + delta);
                return true;
            }
            combo.SelectedIndex = Math.Max(0, Math.Min(combo.Items.Count - 1, combo.SelectedIndex + delta));
            var item = combo.ItemContainerGenerator.ContainerFromIndex(combo.SelectedIndex) as FrameworkElement;
            if (item != null) item.BringIntoView();
            return true;
        }

        private bool TryBackButtonRight()
        {
            if (InBackButtonSection()) return true;
            if (currentTabIndex != 1 || SelectedGame == null ||
                (!SelectedGame.IsCustom && !IsApexProfileLocked()))
                return false;
            SetBackButtonNav(0);
            return true;
        }

        private bool TryBackButtonLeft()
        {
            if (!InBackButtonSection()) return false;
            if (browsingBackButton == null) LeaveBackButtonNavigation(false);
            return true;
        }

        // Cancels an open dropdown, otherwise returns to the game list.
        private bool TryBackButtonBack()
        {
            if (!InBackButtonSection()) return false;
            var combo = browsingBackButton;
            if (combo == null)
            {
                LeaveBackButtonNavigation(false);
                return true;
            }
            combo.SelectedIndex = browsingBackButtonStart;
            // Cleared before closing, so that a cancel is not saved.
            browsingBackButton = null;
            combo.IsDropDownOpen = false;
            return true;
        }

        private bool TryActivateBackButton()
        {
            if (!InBackButtonSection()) return false;
            if (backButtonNavElement == RowCustomBridge)
            {
                ToggleCustomBridge();
                return true;
            }
            if (backButtonNavElement == RowCustomDefault)
            {
                ToggleCustomDefault();
                return true;
            }
            var button = backButtonNavElement as Button;
            if (button != null)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                // Removing swaps in the confirmation and back. The focus starts on
                // "Cancel", so that pressing twice never removes.
                var next = button == BtnCustomRemove ? BtnCustomRemoveNo
                    : button == BtnCustomRemoveNo ? BtnCustomRemove : null;
                if (next != null && backButtonNavIndex >= 0)
                    SetBackButtonNav(BackButtonNavElements().IndexOf(next));
                return true;
            }
            var combo = (ComboBox)backButtonNavElement;
            if (browsingBackButton == null)
            {
                browsingBackButton = combo;
                browsingBackButtonStart = combo.SelectedIndex;
                combo.IsDropDownOpen = true;
            }
            else
            {
                browsingBackButton = null;
                combo.IsDropDownOpen = false;
                SaveControllerType();
            }
            return true;
        }

        private bool BackButtonControlOwnsKey(Key key)
        {
            if (backButtonNavIndex >= 0) return false;
            if (CmbControllerType.IsDropDownOpen) return true;
            return key != Key.Escape && key != Key.Tab && key != Key.F &&
                   (CmbControllerType.IsKeyboardFocusWithin || BtnOpenControllerSetup.IsKeyboardFocused);
        }
    }
}
