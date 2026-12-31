using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The Buttons page: the controller and the panel for the selected control.
    internal sealed partial class ControllerSetupView
    {
        private PadStage stage;
        private Button pressToggle;
        private TextBlock pressHint;

        internal void Select(string source)
        {
            if (picking != null)
            {
                if (!SetupModel.ToggleComboButton(picking, source, ModeButton()))
                    error = text.Get(picking.Count < SetupModel.MaximumComboButtons
                        ? "Loc_Setup_Error_ModeCombo" : "Loc_Setup_ComboFull");
                else error = null;
                Render();
                return;
            }
            FlushPending();
            selected = source;
            error = null;
            // The first press type the control uses, so that its mapping shows.
            var own = SetupModel.ForSource(profile, source);
            if (own.Count > 0 && own.All(m => m.Activator != press)) press = own[0].Activator;
            if (!SetupModel.Activators(new[] { source }, ModeButton()).Contains(press)) press = "single";
            if (!Shows(Section.Buttons))
            {
                if (Mouse) mouseTab = Section.Buttons;
                else section = Section.Buttons;
            }
            Render();
        }

        private FrameworkElement PressBar()
        {
            var enabled = CanPressSelect();
            pressToggle = Id(SetupUi.Button(text.Get("Loc_Setup_PressToSelect"), TogglePressMode), "press-mode");
            pressToggle.IsEnabled = enabled;
            pressToggle.Margin = new Thickness(0, 0, 10, 0);
            SetupUi.Selected(pressToggle, selector.Active);
            pressHint = SetupUi.Text(string.Empty, 11.5, "TextSecondary");
            var row = new DockPanel { Margin = new Thickness(0, 0, 8, 4) };
            DockPanel.SetDock(pressToggle, Dock.Left);
            row.Children.Add(pressToggle);
            row.Children.Add(pressHint);
            UpdatePressHint(DateTime.UtcNow);
            return row;
        }

        private void UpdatePressHint(DateTime now)
        {
            if (pressHint == null) return;
            pressHint.Text = !CanPressSelect() ? text.Get("Loc_Setup_PressNeedsBridge")
                : selector.Active ? text.Format("Loc_Setup_PressActive", selector.SecondsLeft(now))
                : text.Get("Loc_Setup_PressHint");
        }

        private FrameworkElement Stage()
        {
            stage = new PadStage(text, source => text.Summary(profile, source));
            stage.Clicked += Select;
            stage.SetState(Selection(), PressSelector.Pressed(buttons));
            AutomationProperties.SetName(stage, text.Get("Loc_Setup_DrawingName"));
            return stage;
        }

        private void BuildButtons()
        {
            var dock = new DockPanel();
            var top = PressBar();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            dock.Children.Add(Stage());
            page.Content = dock;
            side.Content = SidePanel();
        }

        private TextBlock ErrorText()
        {
            if (error == null) return null;
            var block = SetupUi.Text("\u26A0 " + error, 12, "SetupError");
            block.Margin = new Thickness(0, 6, 0, 0);
            return block;
        }

        private FrameworkElement SidePanel()
        {
            var sources = new[] { selected };
            var allowed = SetupModel.Activators(sources, ModeButton());
            if (!allowed.Contains(press)) press = "single";
            var mapping = SetupModel.Find(profile, sources, press);
            var panel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };

            panel.Children.Add(SetupUi.Text(text.SourceName(selected), 18, weight: FontWeights.SemiBold));
            var origin = Origin(ProfileMerge.MappingItem(sources));
            if (origin != null) panel.Children.Add(origin);
            var heading = SetupUi.Text(text.Get("Loc_Setup_PressType"), 11.5, "TextSecondary", FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 10, 0, 4);
            panel.Children.Add(heading);
            var tabs = new UniformGrid { Columns = 3 };
            foreach (var value in Services.ProfileText.Activators)
            {
                var activator = value;
                bool used = SetupModel.Find(profile, sources, activator) != null;
                var name = text.ActivatorName(activator);
                var label = SetupUi.Text((used ? "\u25CF " : string.Empty) + name, 11.5, wrap: false);
                var tab = Id(SetupUi.Button(label, () => { press = activator; error = null; Render(); },
                    used ? text.Format("Loc_Setup_InUse", name) : name), "press-" + activator);
                tab.Padding = new Thickness(3, 2, 3, 2);
                tab.Margin = new Thickness(0, 0, 4, 4);
                tab.ToolTip = used ? text.Format("Loc_Setup_InUse", name) : name;
                tab.IsEnabled = allowed.Contains(activator);
                SetupUi.Selected(tab, activator == press);
                tabs.Children.Add(tab);
            }
            panel.Children.Add(tabs);
            if (selected == ModeButton()) panel.Children.Add(SetupUi.Text(text.Get("Loc_Setup_ModeSingleOnly"), 11.5, "TextSecondary"));
            else
            {
                var delay = SetupUi.Text(text.Get("Loc_Setup_DelayNote"), 11.5,
                    SetupModel.DelaysSingle(profile, selected) ? "SetupWarn" : "TextSecondary");
                panel.Children.Add(delay);
            }

            var assigned = SetupUi.Stack(
                SetupUi.Text(text.Format("Loc_Setup_PressDoes", text.ActivatorName(press)), 11.5, "TextSecondary"),
                SetupUi.Text(mapping != null ? text.ActionText(mapping.Action, profile)
                    : press == "single" ? text.Unassigned(selected) : text.Get("Loc_Setup_NotSet"), 16, weight: FontWeights.SemiBold),
                SetupUi.Text(text.Get(mapping != null ? "Loc_Setup_SetHere"
                    : press != "single" || Mouse ? "Loc_Setup_NothingForPress"
                    : selected == ModeButton() ? "Loc_Setup_ModeNote"
                    : BackButtonMapping.ButtonNames.Contains(selected) ? "Loc_Setup_NoActionYet" : "Loc_Setup_NormalButton"),
                    11.5, "TextSecondary"));
            var card = SetupUi.Card(assigned, 10);
            card.Margin = new Thickness(0, 10, 0, 8);
            panel.Children.Add(card);

            var buttonsRow = new DockPanel();
            var change = Id(SetupUi.Button(text.Get("Loc_Setup_Change"), ChangeAction), "change");
            SetupUi.Primary(change, true);
            var clear = Id(SetupUi.Button(text.Get("Loc_Setup_Clear"), () =>
            {
                Commit(p => SetupModel.Clear(p, sources, press));
                Reload();
                Render();
            }), "clear");
            clear.IsEnabled = mapping != null;
            clear.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(clear, Dock.Right);
            buttonsRow.Children.Add(clear);
            buttonsRow.Children.Add(change);
            panel.Children.Add(buttonsRow);
            var problem = ErrorText();
            if (problem != null) panel.Children.Add(problem);

            AddOptions(panel, sources, mapping);
            if (selected == ModeButton()) panel.Children.Add(BuiltInCard());
            return SetupUi.Scroll(panel);
        }

        private void ChangeAction()
        {
            var sources = new[] { selected };
            var mapping = SetupModel.Find(profile, sources, press);
            var choice = Pick(text.SourceName(selected) + ", " + text.ActivatorName(press),
                mapping != null ? mapping.Action : null);
            if (choice == null) return;
            Commit(p => SetupModel.SetAction(p, sources, press, choice, ModeButton()));
            Reload();
            Render();
        }

        private void SetOption(IList<string> sources, Action<RemapMapping> change)
        {
            var activator = press;
            Commit(p =>
            {
                var mapping = SetupModel.Find(p, sources, activator);
                if (mapping != null) change(mapping);
            });
            Reload();
            Render();
        }

        // Turbo, toggle and hold, where the contract allows them.
        private void AddOptions(Panel panel, IList<string> sources, RemapMapping mapping)
        {
            bool repeat = SetupModel.CanRepeat(mapping, ModeButton());
            var turbo = Id(SetupUi.Switch(text.Get("Loc_Setup_Turbo"), mapping != null && mapping.Turbo != 0,
                on => SetOption(sources, m => m.Turbo = on ? SetupModel.DefaultTurbo : 0)), "turbo");
            turbo.IsEnabled = repeat;
            turbo.ToolTip = text.Get("Loc_Setup_TurboHint");
            turbo.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(turbo);
            if (repeat && mapping.Turbo != 0)
            {
                var box = Id(SetupUi.Box(mapping.Turbo.ToString(CultureInfo.CurrentCulture),
                    text.Get("Loc_Setup_TurboPeriod")), "turbo-ms");
                box.Width = 80;
                box.MaxLength = 4;
                var current = mapping.Turbo;
                Action save = () =>
                {
                    int value;
                    if (!int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value)) value = -1;
                    if (value != current) SetOption(sources, m => m.Turbo = value == 0 ? -1 : value);
                };
                box.LostKeyboardFocus += (s, e) => { if (box.IsLoaded) Dispatcher.BeginInvoke(save); };
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { save(); e.Handled = true; } };
                var row = new DockPanel { Margin = new Thickness(6, 6, 0, 0) };
                DockPanel.SetDock(box, Dock.Right);
                row.Children.Add(box);
                row.Children.Add(SetupUi.Text(text.Get("Loc_Setup_TurboPeriod"), 12, "TextSecondary"));
                panel.Children.Add(row);
            }
            var toggle = Id(SetupUi.Switch(text.Get("Loc_Setup_Toggle"), mapping != null && mapping.Toggle,
                on => SetOption(sources, m => m.Toggle = on)), "toggle");
            toggle.IsEnabled = repeat;
            toggle.ToolTip = text.Get("Loc_Setup_ToggleHint");
            toggle.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(toggle);
            if (press == "start")
            {
                var hold = Id(SetupUi.Switch(text.Get("Loc_Setup_Hold"), mapping != null && mapping.Hold,
                    on => SetOption(sources, m => m.Hold = on)), "hold");
                hold.IsEnabled = SetupModel.CanHold(mapping);
                hold.ToolTip = text.Get("Loc_Setup_HoldHint");
                hold.Margin = new Thickness(0, 6, 0, 0);
                panel.Children.Add(hold);
            }
        }

        private Border BuiltInCard()
        {
            var panel = SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_BuiltInTitle"), 12, weight: FontWeights.SemiBold));
            foreach (var combo in SetupModel.BuiltInCombos(ModeButton()))
                panel.Children.Add(SetupUi.Text(text.ComboName(combo.Key) + "  \u2192  " + text.Get(combo.Value), 11.5, "TextSecondary"));
            var card = SetupUi.Card(panel, 10);
            card.Margin = new Thickness(0, 12, 0, 0);
            return card;
        }
    }
}
