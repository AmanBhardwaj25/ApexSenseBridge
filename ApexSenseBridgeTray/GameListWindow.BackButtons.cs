using ApexSenseBridgeTray.Common;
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
    // "Back buttons" section of the game details page.
    public partial class GameListWindow
    {
        // Rows as the buttons sit on an APEX 4 held normally, back facing away:
        // top left, top right, bottom left, bottom right.
        private static readonly string[] BackButtonRowOrder = { "M4", "M3", "M2", "M1" };
        private ComboBox[] backButtonCombos;
        private TextBlock[] backButtonLabels;
        // The game the dropdowns were filled for; edits are saved to this one.
        private string backButtonGame;
        private string backButtonTitle;
        private bool updatingBackButtons;
        // Focus-ring row: -1 outside the section, then one per button, then "Clear all".
        private int backButtonNavIndex = -1;
        private FrameworkElement backButtonNavElement;
        // A dropdown opened from the controller saves only once the choice is confirmed.
        private ComboBox browsingBackButton;
        private int browsingBackButtonStart;

        private ProfileToolset profiles;

        // The app's own toolset, so that history and live updates are shared.
        internal ProfileToolset Profiles
        {
            get { return profiles ?? (profiles = new ProfileToolset(settings)); }
            set { profiles = value; }
        }

        private sealed class BackButtonOption
        {
            public string Action { get; set; }
            public string Label { get; set; }
        }

        // The one place that names a row: physical position, then M-number.
        private static string BackButtonRowLabel(string button)
        {
            return LocalizationManager.Get("Loc_BackButtonPosition_" + button);
        }

        private void EnsureBackButtonRows()
        {
            if (backButtonCombos != null) return;
            backButtonCombos = new ComboBox[BackButtonRowOrder.Length];
            backButtonLabels = new TextBlock[BackButtonRowOrder.Length];
            for (int i = 0; i < backButtonCombos.Length; i++)
            {
                // The label sits above its dropdown: translated positions are long.
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                var label = new TextBlock
                {
                    Style = (Style)FindResource("RowLabel"),
                    FontSize = 12,
                    Margin = new Thickness(2, 0, 0, 4)
                };
                var combo = new ComboBox
                {
                    Style = (Style)FindResource("ExecutableCombo"),
                    DisplayMemberPath = "Label",
                    Tag = BackButtonRowOrder[i]
                };
                combo.SelectionChanged += OnBackButtonSelectionChanged;
                combo.DropDownClosed += OnBackButtonDropDownClosed;
                row.Children.Add(label);
                row.Children.Add(combo);
                PnlBackButtonRows.Children.Add(row);
                backButtonLabels[i] = label;
                backButtonCombos[i] = combo;
            }
        }

        private void UpdateBackButtonPanel()
        {
            var game = SelectedGame;
            if (PnlBackButtonRows == null || settings == null || game == null) return;
            EnsureBackButtonRows();
            bool sameGame = string.Equals(backButtonGame, game.Normalized, StringComparison.Ordinal);
            // Do not replace the items under an open dropdown.
            if (sameGame && backButtonCombos.Any(combo => combo.IsDropDownOpen)) return;
            if (!sameGame) LeaveBackButtonNavigation(false);
            backButtonGame = game.Normalized;
            backButtonTitle = game.SettingsTitle;

            var mapping = Profiles.GetBackButtons(game.Normalized);
            var options = BackButtonMapping.ActionNames.Select(action => new BackButtonOption
            {
                Action = action,
                Label = LocalizationManager.Get("Loc_BackButtonAction_" + action)
            }).ToArray();
            for (int i = 0; i < backButtonCombos.Length; i++)
            {
                backButtonLabels[i].Text = BackButtonRowLabel(BackButtonRowOrder[i]);
                System.Windows.Automation.AutomationProperties.SetName(backButtonCombos[i], backButtonLabels[i].Text);
            }
            updatingBackButtons = true;
            try
            {
                foreach (var combo in backButtonCombos)
                {
                    combo.ItemsSource = options;
                    combo.SelectedIndex = Array.IndexOf(
                        BackButtonMapping.ActionNames, mapping.GetAction((string)combo.Tag));
                }
            }
            finally { updatingBackButtons = false; }
        }

        private void OnBackButtonSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (updatingBackButtons || ReferenceEquals(sender, browsingBackButton)) return;
            SaveBackButtons();
        }

        private void OnBackButtonDropDownClosed(object sender, EventArgs e)
        {
            if (!ReferenceEquals(sender, browsingBackButton)) return;
            browsingBackButton = null;
            CommitCombo((ComboBox)sender);
        }

        // The controller type dropdown shares this section's navigation.
        private void CommitCombo(ComboBox combo)
        {
            if (combo == CmbControllerType) SaveControllerType();
            else SaveBackButtons();
        }

        private void SaveBackButtons(bool clearAll = false)
        {
            if (settings == null || backButtonGame == null) return;
            var mapping = new BackButtonMapping();
            foreach (var combo in backButtonCombos)
            {
                var option = combo.SelectedItem as BackButtonOption;
                if (option != null) mapping.SetAction((string)combo.Tag, option.Action);
            }
            var result = Profiles.SetBackButtons(backButtonGame, backButtonTitle, mapping, clearAll);
            if (result.Errors.Count > 0)
                AppLog.WriteLine("tray_remap.log", "Back buttons: " + string.Join(" ", result.Errors.ToArray()));
            PushBackButtons(backButtonGame, backButtonTitle);
        }

        // Off the UI thread: submitting can wait for the tuning writer lock.
        private void PushBackButtons(string game, string title)
        {
            var manager = sessionManager;
            var current = settings;
            if (manager != null) Task.Run(() => manager.ApplyLiveBackButtons(current, game, title));
        }

        private void OnClearBackButtonsClick(object sender, RoutedEventArgs e)
        {
            if (settings == null || backButtonGame == null) return;
            updatingBackButtons = true;
            try
            {
                foreach (var combo in backButtonCombos) combo.SelectedIndex = 0;
            }
            finally { updatingBackButtons = false; }
            SaveBackButtons(true);
        }

        // ── Controller and arrow-key navigation ──
        // Right enters the section when it has nothing else to do there: the APEX
        // profile selector is locked, which includes every APEX 4. On a custom
        // entry it always enters, starting with the entry's own controls.

        private List<FrameworkElement> BackButtonNavElements()
        {
            var elements = CustomNavElements().ToList();
            elements.Add(CmbControllerType);
            elements.AddRange(backButtonCombos);
            elements.Add(BtnClearBackButtons);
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
                if (save) CommitCombo(open);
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
            if (currentTabIndex != 1 || SelectedGame == null || backButtonCombos == null ||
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
            if (backButtonNavElement == BtnClearBackButtons)
            {
                OnClearBackButtonsClick(BtnClearBackButtons, null);
                return true;
            }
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
                CommitCombo(combo);
            }
            return true;
        }

        private bool BackButtonControlOwnsKey(Key key)
        {
            if (backButtonCombos == null || backButtonNavIndex >= 0) return false;
            if (CmbControllerType.IsDropDownOpen || backButtonCombos.Any(combo => combo.IsDropDownOpen)) return true;
            return key != Key.Escape && key != Key.Tab && key != Key.F &&
                   (CmbControllerType.IsKeyboardFocusWithin ||
                    backButtonCombos.Any(combo => combo.IsKeyboardFocusWithin) || BtnClearBackButtons.IsKeyboardFocused);
        }
    }
}
