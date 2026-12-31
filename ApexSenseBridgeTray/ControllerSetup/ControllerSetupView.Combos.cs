using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The Combos page: two to four buttons pressed together.
    internal sealed partial class ControllerSetupView
    {
        // The buttons of a new combo; null when none is being made.
        private List<string> picking;
        private string comboPress = "single";

        internal void StartCombo()
        {
            picking = new List<string>();
            comboPress = "single";
            error = null;
            Render();
        }

        private FrameworkElement ComboChips(IEnumerable<string> sources)
        {
            var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            bool first = true;
            foreach (var source in sources)
            {
                if (!first) panel.Children.Add(SetupUi.At(SetupUi.Text("+", 12, "TextSecondary"), 5, 0, 5));
                first = false;
                var chip = new Border
                {
                    Child = SetupUi.Text(text.ShortName(source), 12.5, weight: FontWeights.SemiBold, wrap: false),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 2, 8, 2),
                    ToolTip = text.SourceName(source)
                };
                chip.SetResourceReference(Border.BackgroundProperty, "SetupLine");
                panel.Children.Add(chip);
            }
            return panel;
        }

        private IList<Option> Presses(IList<string> sources)
        {
            return SetupModel.Activators(sources, ModeButton()).Where(a => a != "triple")
                .Select(a => new Option { Value = a, Label = text.ActivatorName(a) }).ToList();
        }

        private void BuildCombos()
        {
            if (picking != null) { BuildNewCombo(); return; }
            var panel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            var head = new DockPanel();
            var add = Id(SetupUi.Button(text.Get("Loc_Setup_NewCombo"), StartCombo), "new-combo");
            SetupUi.Primary(add, true);
            DockPanel.SetDock(add, Dock.Right);
            head.Children.Add(add);
            head.Children.Add(SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_Section_Combos"), 18, weight: FontWeights.SemiBold),
                SetupUi.Text(text.Get("Loc_Setup_ComboHint"), 12, "TextSecondary")));
            panel.Children.Add(head);
            var problem = ErrorText();
            if (problem != null) panel.Children.Add(problem);

            var cards = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var combos = SetupModel.Combos(profile);
            for (int i = 0; i < combos.Count; i++) cards.Children.Add(ComboCard(combos[i], i));
            if (combos.Count == 0)
                cards.Children.Add(SetupUi.Card(SetupUi.Text(text.Get("Loc_Setup_NoCombos"), 13, "TextSecondary")));
            panel.Children.Add(cards);
            foreach (var removed in RemovedCombos()) panel.Children.Add(removed);

            var builtIn = SetupModel.BuiltInCombos(ModeButton());
            if (builtIn.Count > 0)
            {
                panel.Children.Add(SetupUi.At(SetupUi.Text(text.Get("Loc_Setup_BuiltInTitle"), 13, "TextSecondary",
                    FontWeights.SemiBold), 0, 8, 0, 8));
                var fixedCards = new WrapPanel();
                foreach (var combo in builtIn)
                {
                    var card = SetupUi.Card(SetupUi.Stack(ComboChips(combo.Key),
                        SetupUi.At(SetupUi.Text(text.Get(combo.Value), 13, weight: FontWeights.SemiBold), 0, 8),
                        SetupUi.At(SetupUi.Text(text.Get("Loc_Setup_BuiltIn"), 11, "TextSecondary"), 0, 4)));
                    card.Width = 250;
                    card.Margin = new Thickness(0, 0, 10, 10);
                    fixedCards.Children.Add(card);
                }
                panel.Children.Add(fixedCards);
            }
            page.Content = SetupUi.Scroll(panel);
        }

        private Border ComboCard(RemapMapping combo, int index)
        {
            var sources = combo.Sources.ToList();
            var activator = combo.Activator;
            var name = text.ComboName(sources) + ", " + text.ActivatorName(activator);
            var presses = Id(Combo(Presses(sources), activator, text.Get("Loc_Setup_PressType") + ": " + name, value =>
            {
                if (value == activator) return;
                bool moved = true;
                Commit(p => moved = SetupModel.ChangeActivator(p, sources, activator, value));
                if (!moved) error = text.Get("Loc_Setup_Error_Duplicate");
                Reload();
                Render();
            }), "combo-press-" + index);
            var change = Id(SetupUi.Button(text.Get("Loc_Setup_Change"), () =>
            {
                var choice = Pick(name, combo.Action);
                if (choice == null) return;
                Commit(p => SetupModel.SetAction(p, sources, activator, choice, ModeButton()));
                Reload();
                Render();
            }, text.Get("Loc_Setup_Change") + ": " + name), "combo-change-" + index);
            var delete = Id(SetupUi.Button(text.Get("Loc_Setup_Delete"), () =>
            {
                Commit(p => SetupModel.Clear(p, sources, activator));
                Reload();
                Render();
            }, text.Get("Loc_Setup_Delete") + ": " + name), "combo-delete-" + index);
            delete.Margin = new Thickness(8, 0, 0, 0);
            var actions = SetupUi.Wrap(change, delete);
            actions.Margin = new Thickness(0, 8, 0, 0);
            var frame = SetupUi.Frame(presses);
            frame.Margin = new Thickness(-2, 6, -2, 0);
            var panel = SetupUi.Stack(ComboChips(sources),
                SetupUi.At(SetupUi.Text(text.ActionText(combo.Action, profile), 14, weight: FontWeights.SemiBold), 0, 8),
                text.Options(combo).Length > 0 ? SetupUi.Text(text.Options(combo), 11.5, "TextSecondary") : null,
                Services.ProfileText.Switcher == combo.Action
                    ? SetupUi.Text(text.Get("Loc_Setup_SwitcherHint"), 11.5, "TextSecondary") : null,
                Origin(Models.ProfileMerge.MappingItem(sources), text.ComboName(sources)),
                frame, actions);
            var card = SetupUi.Card(panel);
            card.Width = 250;
            card.Margin = new Thickness(0, 0, 10, 10);
            return card;
        }

        private void BuildNewCombo()
        {
            var sources = picking.ToList();
            var presses = Presses(sources.Count > 0 ? sources : new List<string> { "M1", "M2" });
            var frame = SetupUi.Frame(Id(Combo(presses, comboPress, text.Get("Loc_Setup_PressType"), value =>
            {
                comboPress = value;
                Render();
            }), "new-press"));
            ((ComboBox)frame.Child).Width = 150;
            frame.Margin = new Thickness(0, 0, 8, 4);
            var next = Id(SetupUi.Button(text.Get("Loc_Setup_ChooseActionButton"), FinishCombo), "combo-next");
            SetupUi.Primary(next, true);
            next.IsEnabled = sources.Count >= 2;
            next.Margin = new Thickness(0, 0, 8, 4);
            var cancel = Id(SetupUi.Button(text.Get("Loc_Cancel"), () => { picking = null; error = null; Render(); }), "combo-cancel");
            cancel.Margin = new Thickness(0, 0, 8, 4);

            bool exists = sources.Count >= 2 && SetupModel.Find(profile, sources, comboPress) != null;
            var message = sources.Count < 2 ? text.Get("Loc_Setup_ComboPick")
                : exists ? text.Get("Loc_Setup_ComboExists")
                : sources.Count == SetupModel.MaximumComboButtons ? text.Get("Loc_Setup_ComboFull")
                : text.Get("Loc_Setup_ComboReady");
            var head = SetupUi.Stack(
                SetupUi.Text(text.Get("Loc_Setup_NewCombo"), 18, weight: FontWeights.SemiBold),
                SetupUi.At(SetupUi.Wrap(SetupUi.At((FrameworkElement)ComboChips(sources), 0, 0, 10, 4), frame, next, cancel), 0, 4),
                SetupUi.Text(message, 12, "TextSecondary"), ErrorText(), PressBar());

            var dock = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            dock.Children.Add(Stage());
            page.Content = dock;
        }

        private void FinishCombo()
        {
            var sources = picking.ToList();
            if (sources.Count < 2) return;
            var activator = comboPress;
            var existing = SetupModel.Find(profile, sources, activator);
            var choice = Pick(text.ComboName(sources) + ", " + text.ActivatorName(activator),
                existing != null ? existing.Action : null);
            if (choice == null) return;
            var saved = Commit(p => SetupModel.SetAction(p, sources, activator, choice, ModeButton()));
            if (saved) picking = null;
            Reload();
            Render();
        }
    }
}
