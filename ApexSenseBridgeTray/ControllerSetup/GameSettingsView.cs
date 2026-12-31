using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The per-game settings, used by the Installed tab's game page and by the quick
    // settings panel. It keeps its own cursor, so it works in a window that never
    // takes keyboard focus.
    internal sealed class GameSettingsView : UserControl
    {
        private sealed class Row
        {
            internal string Id;
            internal int Section;
            internal string Label;
            internal string Value;
            internal string Badge;
            // Chosen values: Left/Right browse, A keeps, B cancels.
            internal IList<KeyValuePair<string, string>> Choices;
            internal int Current;
            internal Action<string> Commit;
            // Applied at once: Left/Right.
            internal Action<int> Step;
            internal Action Press;
        }

        private readonly GameSettingsModel model;
        private readonly bool large;
        private readonly StackPanel list = new StackPanel();
        private readonly ScrollViewer scroll;
        private readonly List<Row> rows = new List<Row>();
        private readonly List<Border> frames = new List<Border>();
        private int cursor;
        private int choosing = -1;
        private GameCard card;
        private string error;

        // Opens the Controller setup tab for this key (the global key without a game).
        internal Action<string> FullSetup;
        // B with nothing to cancel.
        internal Action Leave;

        internal GameSettingsView(GameSettingsModel model, bool large)
        {
            this.model = model;
            this.large = large;
            Focusable = false;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/ControllerSetup/SetupStyles.xaml", UriKind.Relative) });
            scroll = new ScrollViewer
            {
                Content = list, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Content = scroll;
        }

        internal GameCard Card { get { return card; } }
        internal bool IsChoosing { get { return choosing >= 0; } }
        internal string CursorId { get { return cursor < rows.Count ? rows[cursor].Id : null; } }
        internal IList<string> RowIds { get { return rows.Select(r => r.Id).ToList(); } }

        internal string ValueOf(string id)
        {
            var index = rows.FindIndex(r => r.Id == id);
            return index < 0 ? null : Shown(rows[index], index);
        }

        private string Shown(Row row, int index)
        {
            return index == choosing ? row.Choices[row.Current].Value : row.Value;
        }

        // null: no game in front.
        internal void Show(GameCard game)
        {
            card = game;
            cursor = 0;
            choosing = -1;
            error = null;
            Rebuild();
            scroll.ScrollToTop();
        }

        internal void Refresh()
        {
            var id = CursorId;
            choosing = -1;
            Rebuild();
            var index = rows.FindIndex(r => r.Id == id);
            if (index >= 0) cursor = index;
            Highlight(false);
        }

        internal bool MoveTo(string id)
        {
            var index = rows.FindIndex(r => r.Id == id);
            if (index < 0) return false;
            Cancel();
            cursor = index;
            Highlight(true);
            return true;
        }

        internal void Handle(PadCommand command)
        {
            if (rows.Count == 0)
            {
                if (command == PadCommand.Back && Leave != null) Leave();
                return;
            }
            var row = rows[cursor];
            switch (command)
            {
                case PadCommand.Up:
                case PadCommand.Down:
                    var target = Math.Max(0, Math.Min(rows.Count - 1, cursor + (command == PadCommand.Up ? -1 : 1)));
                    var id = rows[target].Id;
                    Confirm();
                    var found = rows.FindIndex(r => r.Id == id);
                    if (found >= 0) cursor = found;
                    Highlight(true);
                    break;
                case PadCommand.PreviousSection:
                case PadCommand.NextSection:
                    Confirm();
                    Jump(command == PadCommand.NextSection ? 1 : -1);
                    break;
                case PadCommand.Left:
                case PadCommand.Right:
                    var by = command == PadCommand.Left ? -1 : 1;
                    if (row.Choices != null) Browse(by);
                    else if (row.Step != null) row.Step(by);
                    break;
                case PadCommand.Select:
                    if (choosing >= 0) Confirm();
                    else if (row.Choices != null) Browse(1);
                    else if (row.Press != null) row.Press();
                    break;
                case PadCommand.Back:
                    if (choosing >= 0) Cancel();
                    else if (Leave != null) Leave();
                    break;
            }
        }

        private void Jump(int by)
        {
            var sections = rows.Select(r => r.Section).Distinct().ToList();
            var at = sections.IndexOf(rows[cursor].Section);
            var next = sections[(at + by + sections.Count) % sections.Count];
            cursor = rows.FindIndex(r => r.Section == next);
            Highlight(true);
        }

        private void Browse(int by)
        {
            var row = rows[cursor];
            if (choosing != cursor)
            {
                choosing = cursor;
                row.Current = Math.Max(0, row.Choices.ToList().FindIndex(c => c.Value == row.Value));
            }
            row.Current = (row.Current + by + row.Choices.Count) % row.Choices.Count;
            Highlight(false);
        }

        private void Confirm()
        {
            if (choosing < 0) return;
            var row = rows[choosing];
            var chosen = row.Choices[row.Current];
            choosing = -1;
            if (chosen.Value == row.Value) Highlight(false);
            else row.Commit(chosen.Key);
        }

        private void Cancel()
        {
            if (choosing < 0) return;
            choosing = -1;
            Highlight(false);
        }

        // ── Rows ──

        private static string Get(string key) { return LocalizationManager.Get(key); }

        private SetupText Text(string key)
        {
            var mode = model.Settings.GetModeButton();
            return new SetupText(LocalizationManager.Get, key != null ? model.Settings.EffectiveControllerType(key)
                : model.Settings.GetDefaultControllerType(), mode == ControllerTypes.ModeButtonOff ? null : mode);
        }

        private void Rebuild()
        {
            rows.Clear();
            frames.Clear();
            list.Children.Clear();
            var text = Text(card != null ? card.Key : null);
            if (card != null)
            {
                Bridge();
                BackButtons(text);
                Strength();
                Differences(text);
            }
            Header("Loc_Game_Section_More");
            Add(new Row
            {
                Id = "full", Section = 4, Label = Get("Loc_Game_FullSetup"),
                Press = () =>
                {
                    if (FullSetup == null) return;
                    // The full setup edits a key, so an unknown game gets its entry now.
                    var target = card == null ? RemapProfile.GlobalKey
                        : card.Key ?? (model.Library != null ? model.Library.EnsureKey(card.Library) : null);
                    if (target != null) FullSetup(target);
                }
            });
            if (error != null)
            {
                var line = Block(error);
                line.SetResourceReference(TextBlock.ForegroundProperty, "SetupError");
                list.Children.Add(line);
            }
            cursor = Math.Max(0, Math.Min(rows.Count - 1, cursor));
            Highlight(false);
        }

        private void Bridge()
        {
            Header("Loc_Game_Section_Bridge");
            var on = model.BridgeOn(card);
            Add(new Row
            {
                Id = "bridge", Section = 0, Label = Get("Loc_Game_UseBridge"), Value = Get(on ? "Loc_Game_On" : "Loc_Game_Off"),
                Press = () => Do(model.SetBridge(card, !on)),
                Step = by => { if (by > 0 != on) Do(model.SetBridge(card, by > 0)); }
            });
            if (model.NeedsManualFix(card))
            {
                list.Children.Add(Block(Get("Loc_ManualFixHint")));
                Add(new Row
                {
                    Id = "fix", Section = 0, Label = Get("Loc_BtnManualFixAllow"),
                    Press = () =>
                    {
                        model.Settings.SetManualFixAllowed(card.Target.Normalized, true);
                        model.Persist();
                        Refresh();
                    }
                });
            }
            var type = model.ControllerType(card);
            var choices = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(null, LocalizationManager.Format("Loc_ControllerTypeDefault",
                    ControllerTypes.DisplayName(model.Settings.GetDefaultControllerType())))
            };
            choices.AddRange(ControllerTypes.Names.Select(
                name => new KeyValuePair<string, string>(name, ControllerTypes.DisplayName(name))));
            Add(new Row
            {
                Id = "type", Section = 0, Label = Get("Loc_ControllerType"), Choices = choices,
                Value = choices.First(c => c.Key == type).Value,
                Commit = chosen => Do(model.SetControllerType(card, chosen))
            });
        }

        private void BackButtons(SetupText text)
        {
            Header("Loc_Game_Section_Back");
            var global = model.Profiles.Read(RemapProfile.GlobalKey);
            var effective = model.Effective(card);
            foreach (var button in BackButtonMapping.ButtonNames)
            {
                var name = button;
                var shared = global.Mappings.FirstOrDefault(
                    m => m.Sources.Count == 1 && m.Sources[0] == name && m.Activator == "single");
                // The mode button keeps its own job: its tap is added to it, and it
                // cannot switch windows.
                var mode = name == text.ModeButton;
                Func<string, RemapProfile, string> shown = (does, profile) => !mode ? text.ActionText(does, profile)
                    : does == null || does == "none" || does == ProfileText.Switcher ? Get("Loc_Setup_ModeButton")
                    : Get("Loc_Setup_ModeButton") + ": " + text.ActionText(does, profile);
                var choices = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>(null, LocalizationManager.Format("Loc_Game_Global",
                        shown(shared != null ? shared.Action : null, global))),
                    new KeyValuePair<string, string>("none", shown("none", global))
                };
                choices.AddRange(BackButtonMapping.ActionNames.Where(a => a != BackButtonMapping.NoAction)
                    .Select(a => "pad:" + RemapProfile.SourceForBackAction(a))
                    .Select(a => new KeyValuePair<string, string>(a, shown(a, effective))));
                var own = model.IsOwnButton(card, name);
                var action = model.BackButton(card, name);
                var value = choices[0].Value;
                if (own)
                {
                    var listed = mode && action == ProfileText.Switcher ? 1
                        : choices.FindIndex(1, c => c.Key == (action ?? "none"));
                    // A menu, keys or another action made in the full setup.
                    if (listed < 0)
                    {
                        choices.Add(new KeyValuePair<string, string>(action, shown(action, effective)));
                        listed = choices.Count - 1;
                    }
                    value = choices[listed].Value;
                }
                Add(new Row
                {
                    Id = "button:" + name, Section = 1, Label = text.SourceName(name), Value = value, Choices = choices,
                    Badge = own ? Get("Loc_Game_ThisGame") : null,
                    Commit = chosen =>
                    {
                        var result = model.SetBackButton(card, name, chosen);
                        error = result.Success ? null : text.ErrorList(result.Errors);
                        Refresh();
                    }
                });
            }
        }

        private void Strength()
        {
            Header("Loc_Game_Section_Strength");
            var own = model.Tuning(card);
            Add(new Row
            {
                Id = "strength", Section = 2, Label = Get("Loc_Game_OwnStrength"),
                Value = Get(own != null ? "Loc_Game_On" : "Loc_Game_Off"),
                Press = () => Do(model.SetTuning(card, own != null ? null : model.GlobalTuning())),
                Step = by => { if (by > 0 != (own != null)) Do(model.SetTuning(card, by < 0 ? null : model.GlobalTuning())); }
            });
            if (own == null) return;
            Percent("trigger", "Loc_TriggerStrength", own.TriggerStrengthPercent, model.MaximumTrigger,
                (tuning, value) => tuning.TriggerStrengthPercent = value);
            Percent("vibration", "Loc_VibrationStrength", own.VibrationStrengthPercent, model.MaximumVibration,
                (tuning, value) => tuning.VibrationStrengthPercent = value);
        }

        private void Percent(string id, string label, int value, int maximum, Action<GameTuning, int> set)
        {
            Add(new Row
            {
                Id = id, Section = 2, Label = Get(label), Value = value + " %",
                Step = by =>
                {
                    var tuning = model.Tuning(card);
                    if (tuning == null) return;
                    // A value already above the limit stays reachable.
                    set(tuning, Math.Max(0, Math.Min(Math.Max(maximum, value), value + by * 10)));
                    Do(model.SetTuning(card, tuning));
                }
            });
        }

        private void Differences(SetupText text)
        {
            Header("Loc_Game_Section_Differs");
            var items = model.OwnItems(card).ToList();
            var any = items.Count > 0;
            if (model.ControllerType(card) != null)
            {
                any = true;
                Reset("type", Get("Loc_ControllerType"), () => model.SetControllerType(card, null));
            }
            if (model.Tuning(card) != null)
            {
                any = true;
                Reset("strength", Get("Loc_Game_Section_Strength"), () => model.SetTuning(card, null));
            }
            var effective = model.Effective(card);
            var global = model.Profiles.Read(RemapProfile.GlobalKey);
            foreach (var item in items)
            {
                var part = item;
                Reset(part, ItemName(part, text, effective, global), () => model.ResetItem(card, part));
            }
            if (!any)
            {
                list.Children.Add(Block(Get("Loc_Game_NoDifference")));
                return;
            }
            Add(new Row
            {
                Id = "reset-all", Section = 3, Label = Get("Loc_Global_ResetApp"),
                Press = () => { model.ResetAll(card); Refresh(); }
            });
        }

        private void Reset(string item, string name, Func<bool> reset)
        {
            Add(new Row
            {
                Id = "reset:" + item, Section = 3, Label = name, Value = Get("Loc_Global_Reset"),
                Press = () => Do(reset())
            });
        }

        private static string ItemName(string item, SetupText text, RemapProfile effective, RemapProfile global)
        {
            var colon = item.IndexOf(':');
            var kind = colon < 0 ? item : item.Substring(0, colon);
            var value = colon < 0 ? string.Empty : item.Substring(colon + 1);
            if (kind == "map")
            {
                var sources = value.Split('+');
                return sources.Length == 1 ? text.SourceName(sources[0]) : text.ComboName(sources);
            }
            if (kind == "menu")
            {
                var menu = effective.FindMenu(value) ?? global.FindMenu(value);
                return Get("Loc_Setup_Section_Radial") + (menu != null ? ": " + menu.Name : string.Empty);
            }
            if (kind == "swap") return Get("Loc_Setup_Swap");
            if (kind == "gyro") return Get("Loc_Setup_Gyro");
            return Get("Loc_Item_" + item.Replace(':', '_'));
        }

        private void Do(bool done)
        {
            error = done ? null : Get("Loc_Game_SaveFailed");
            Refresh();
        }

        // ── Drawing ──

        private double Size(double value) { return large ? value * 1.3 : value; }

        private TextBlock Block(string text)
        {
            var block = SetupUi.Text(text, Size(11.5), "TextSecondary");
            block.Margin = new Thickness(Size(10), Size(2), Size(10), Size(4));
            return block;
        }

        private void Header(string key)
        {
            var block = SetupUi.Text(Get(key), Size(12), "TextSecondary", FontWeights.SemiBold);
            block.Margin = new Thickness(Size(4), Size(rows.Count == 0 ? 0 : 12), 0, Size(4));
            list.Children.Add(block);
        }

        private void Add(Row row)
        {
            var index = rows.Count;
            rows.Add(row);
            var frame = new Border
            {
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(2),
                Padding = new Thickness(Size(10), Size(5), Size(10), Size(5)), Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand
            };
            frame.SetResourceReference(Border.BackgroundProperty, "SetupCard");
            frame.MouseLeftButtonUp += (s, e) =>
            {
                if (index >= rows.Count) return;
                if (cursor != index)
                {
                    Confirm();
                    if (index >= rows.Count) return;
                    cursor = index;
                    Highlight(false);
                }
                Handle(PadCommand.Select);
            };
            frames.Add(frame);
            list.Children.Add(frame);
        }

        // The label, the badge and the value; arrows where Left and Right work.
        private UIElement Body(Row row, int index)
        {
            var panel = new DockPanel { MinHeight = Size(22) };
            var shown = Shown(row, index);
            if (shown != null)
            {
                var value = new StackPanel { Orientation = Orientation.Horizontal };
                var arrows = index == cursor && (row.Choices != null || row.Step != null);
                if (arrows) value.Children.Add(Arrow("\u25C0", PadCommand.Left, index));
                var label = SetupUi.Text(shown, Size(12.5), "TextPrimary", FontWeights.SemiBold, wrap: false);
                label.MaxWidth = Size(200);
                label.Margin = new Thickness(Size(8), 0, Size(8), 0);
                value.Children.Add(label);
                if (arrows) value.Children.Add(Arrow("\u25B6", PadCommand.Right, index));
                DockPanel.SetDock(value, Dock.Right);
                panel.Children.Add(value);
            }
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(SetupUi.Text(row.Label, Size(12.5)));
            if (row.Badge != null)
            {
                var badge = SetupUi.Text(row.Badge, Size(11), "SetupWarn", FontWeights.SemiBold, wrap: false);
                badge.Margin = new Thickness(Size(8), 0, 0, 0);
                left.Children.Add(badge);
            }
            panel.Children.Add(left);
            if (index != choosing) return panel;
            var stack = new StackPanel();
            stack.Children.Add(panel);
            stack.Children.Add(SetupUi.Text(Get("Loc_Game_Choosing"), Size(11), "SetupWarn"));
            return stack;
        }

        private UIElement Arrow(string glyph, PadCommand command, int index)
        {
            var arrow = SetupUi.Text(glyph, Size(12), "TextSecondary", wrap: false);
            arrow.Padding = new Thickness(Size(4), 0, Size(4), 0);
            arrow.Background = Brushes.Transparent;
            arrow.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                if (cursor == index) Handle(command);
            };
            return arrow;
        }

        private void Highlight(bool bring)
        {
            for (var i = 0; i < frames.Count; i++)
            {
                frames[i].Child = Body(rows[i], i);
                if (i == cursor) frames[i].SetResourceReference(Border.BorderBrushProperty, "PlayStationBlue");
                else frames[i].BorderBrush = Brushes.Transparent;
                AutomationProperties.SetName(frames[i], rows[i].Label + " " + Shown(rows[i], i));
            }
            if (bring && cursor < frames.Count) frames[cursor].BringIntoView();
        }
    }
}
