using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The controller picture, combinations, what a control does and the list of actions.
    internal sealed partial class FullSetupView
    {
        private enum Recording { None, Select, Buttons }

        private static readonly TimeSpan CancelHold = TimeSpan.FromSeconds(1);
        // Recently chosen first, for as long as the app runs.
        private static readonly List<ActionChoice> recent = new List<ActionChoice>();

        private readonly PressSelector selector = new PressSelector();
        private Recording recording;
        private Action<IList<string>> recorded;
        private IList<string> chord;
        private HashSet<string> heldBefore;
        private PadSource recordingSource;
        private DateTime? cancelAt;
        private TextBlock countdown;

        // Programs that can be opened, as name and path; replaced in tests.
        internal Func<IList<KeyValuePair<string, string>>> Programs = StartMenuPrograms;

        internal bool IsRecording { get { return recording != Recording.None; } }

        // ── Recording ──

        private void StartRecording(Recording kind, Action<IList<string>> done)
        {
            FlushPending();
            recording = kind;
            recorded = done;
            chord = null;
            cancelAt = null;
            holding = null;
            heldBefore = new HashSet<string>(Held());
            recordingSource = Source();
            selector.Start(Now());
            message = null;
            Push(Get(kind == Recording.Select ? "Loc_Full_PickByPressing" : "Loc_Full_Record"), () =>
            {
                var column = Column(1600);
                countdown = Line(string.Empty, 56, "#FFD54A", FontWeights.Bold);
                column.Children.Add(countdown);
                column.Children.Add(Line(Get(kind == Recording.Select ? "Loc_Full_PressNow" : "Loc_Full_HoldNow"), 32, "#F4F6FB"));
                column.Children.Add(Line(Get("Loc_Full_CancelHint"), BodyText, "#C7D0E6"));
                if (Source() != PadSource.Stream)
                    column.Children.Add(Line(Get("Loc_Full_NoBackButtons"), BodyText, "#FCD34D"));
                ShowCountdown(Now());
                return column;
            }, "Loc_Full_CancelHint");
        }

        private void ShowCountdown(DateTime now)
        {
            if (countdown == null) return;
            var held = chord != null && chord.Count > 0 ? text.ComboName(chord) + "   " : string.Empty;
            countdown.Text = held + Format("Loc_Full_Seconds", selector.SecondsLeft(now));
        }

        private static uint Bits(IEnumerable<string> sources)
        {
            uint bits = 0;
            foreach (var source in sources) bits |= 1u << Array.IndexOf(ProfileText.Sources, source);
            return bits;
        }

        private void Record(PadEvent input)
        {
            var now = Now();
            // Buttons read elsewhere now would say something else.
            if (Source() != recordingSource)
            {
                CancelRecording(true);
                return;
            }
            if (input.Button == PadButton.B)
            {
                if (input.Phase == PadPhase.Press) cancelAt = now + CancelHold;
                else if (input.Phase == PadPhase.Release) cancelAt = null;
            }
            if (input.Phase == PadPhase.Repeat) return;
            var held = Held();
            // What was down when recording began counts once it has been let go.
            heldBefore.IntersectWith(held);
            var bits = Bits(held.Where(s => !heldBefore.Contains(s)));
            var seen = selector.Feed(bits, now);
            if (seen != null) chord = seen;
            ShowCountdown(now);
            if (bits != 0 || chord == null) return;
            var done = recorded;
            var result = chord;
            StopRecording();
            done(result);
        }

        private void TickRecording(DateTime now)
        {
            if (recording == Recording.None) return;
            if (Source() != recordingSource || (cancelAt.HasValue && now >= cancelAt.Value))
            {
                if (cancelAt.HasValue && now >= cancelAt.Value) swallowed = PadButton.B;
                CancelRecording(true);
            }
            else if (selector.Expire(now)) CancelRecording(true);
            else ShowCountdown(now);
        }

        private void StopRecording()
        {
            recording = Recording.None;
            recorded = null;
            cancelAt = null;
            selector.Stop();
            layers.RemoveAt(layers.Count - 1);
            Render();
        }

        internal void CancelRecording(bool render = false)
        {
            if (recording == Recording.None) return;
            recording = Recording.None;
            recorded = null;
            cancelAt = null;
            selector.Stop();
            layers.RemoveAt(layers.Count - 1);
            if (render) Render();
        }

        // The controller can no longer be kept from the game.
        internal void Interrupted()
        {
            CancelRecording();
            moving = false;
            holding = null;
            message = Get("Loc_Panel_NotBlocked");
            Render();
        }

        // ── The picture ──

        // Every control of a drawing as items, with the cursor shown on the drawing.
        private Viewbox Picture(PadDrawing drawing, ICollection<string> chosen, double width,
            Action<string> focused, Action<string> press, Action<string> extra)
        {
            foreach (var source in drawing.Sources.ToList())
            {
                var name = source;
                var centre = drawing.Centre(name);
                var item = new Item
                {
                    Id = "pad:" + name, X = centre.X, Y = centre.Y,
                    Mark = on =>
                    {
                        if (!on) return;
                        var selected = new List<string>(chosen) { name };
                        drawing.SetState(selected, chosen);
                        if (focused != null) focused(name);
                    },
                    Press = () => press(name)
                };
                if (extra != null) item.Extra = () => extra(name);
                // Clicks come from the drawing, which knows its shapes.
                items.Add(item);
            }
            drawing.Clicked += source =>
            {
                if (entry.IsOpen || recording != Recording.None || !MoveTo("pad:" + source)) return;
                Activate();
            };
            drawing.SetState(chosen, chosen);
            return new Viewbox { Child = drawing, Width = width, VerticalAlignment = VerticalAlignment.Top };
        }

        private UIElement BuildButtons()
        {
            var panel = new DockPanel();
            var side = new StackPanel { Width = 660 };
            DockPanel.SetDock(side, Dock.Right);
            panel.Children.Add(side);

            var pick = Frame(Get("Loc_Full_PickByPressing"), "Y");
            side.Children.Add(pick);
            Action start = () => StartRecording(Recording.Select, chosen =>
            {
                var source = chosen.LastOrDefault(SetupModel.Controls.Contains);
                if (source != null) MoveTo("pad:" + source);
            });
            var about = new StackPanel { Margin = new Thickness(6, 16, 0, 0) };
            side.Children.Add(about);
            var drawing = new PadDrawing(false, text);
            panel.Children.Add(Picture(drawing, new string[0], Mouse ? 920 : 1040, source =>
            {
                about.Children.Clear();
                Describe(about, source);
            }, source => EditControl(new[] { source }), null));
            foreach (var item in items.Where(i => i.Id.StartsWith("pad:", StringComparison.Ordinal))) item.Add = start;
            Add(new Item { Id = "pick", X = 900, Y = 0, Press = start, Add = start }, pick);
            return panel;
        }

        private void Describe(Panel panel, string source)
        {
            panel.Children.Add(Line(text.SourceName(source), 40, "#F4F6FB", FontWeights.SemiBold));
            var own = SetupModel.ForSource(profile, source);
            if (own.Count == 0) panel.Children.Add(Line(text.Unassigned(source), BodyText, "#C7D0E6"));
            foreach (var mapping in own)
                panel.Children.Add(Line(text.ActivatorName(mapping.Activator) + ": " +
                    text.ActionText(mapping.Action, profile), BodyText, "#F4F6FB"));
            if (!global && model.Profiles.OwnItems(Key).Contains(ProfileMerge.MappingItem(new[] { source })))
                panel.Children.Add(Line(Get("Loc_Global_ThisApp"), SmallText, "#FCD34D", FontWeights.SemiBold));
        }

        // ── Combinations ──

        private UIElement BuildCombos()
        {
            var column = Column();
            Row(column, "record", Get("Loc_Full_Record"), null, () => StartRecording(Recording.Buttons, Combine));
            Row(column, "choose", Get("Loc_Full_ChooseOnPicture"), null, () => ChooseButtons(2, Combine));
            foreach (var mapping in SetupModel.Combos(profile))
            {
                var sources = mapping.Sources.ToList();
                var activator = mapping.Activator;
                var row = Row(column, "combo:" + string.Join("+", sources.ToArray()) + ":" + activator,
                    text.ComboName(sources) + ", " + text.ActivatorName(activator),
                    text.ActionText(mapping.Action, profile), () => EditControl(sources));
                row.Extra = () =>
                {
                    Commit(p => SetupModel.Clear(p, sources, activator));
                    Render();
                };
            }
            foreach (var builtIn in SetupModel.BuiltInCombos(ModeButton))
                column.Children.Add(Frame(text.ComboName(builtIn.Key), Get(builtIn.Value), Get("Loc_Setup_BuiltIn"), true));
            return Scroller(column);
        }

        // Two to four buttons, by the same rules as the desktop view.
        private void Combine(IList<string> chosen)
        {
            var picked = new List<string>();
            var refused = false;
            foreach (var source in chosen.Where(SetupModel.Controls.Contains))
                refused |= !SetupModel.ToggleComboButton(picked, source, ModeButton);
            if (refused || picked.Count < 2)
            {
                message = Get(refused ? "Loc_Full_ComboRefused" : "Loc_Full_ComboShort");
                Render();
            }
            else EditControl(picked);
        }

        // For buttons that cannot be pressed, or by preference.
        private void ChooseButtons(int minimum, Action<IList<string>> done)
        {
            var picked = new List<string>();
            var depth = layers.Count;
            Action accept = () =>
            {
                if (picked.Count < minimum) return;
                PopTo(depth);
                done(picked);
            };
            Layer layer = null;
            layer = Push(Get("Loc_Full_ChooseOnPicture"), () =>
            {
                var panel = new DockPanel();
                var side = new StackPanel { Width = 660 };
                DockPanel.SetDock(side, Dock.Right);
                panel.Children.Add(side);
                var use = Frame(Get("Loc_Setup_Use"), null, null, picked.Count < minimum);
                side.Children.Add(use);
                side.Children.Add(Line(picked.Count > 0 ? text.ComboName(picked) : Get("Loc_Setup_NothingChosen"),
                    40, "#F4F6FB", FontWeights.SemiBold));
                panel.Children.Add(Picture(new PadDrawing(false, text), picked, 960, null, source =>
                {
                    if (!SetupModel.ToggleComboButton(picked, source, ModeButton)) message = Get("Loc_Full_ComboRefused");
                    Render();
                }, null));
                Add(new Item { Id = "use", X = 900, Y = 0, Press = accept }, use);
                return panel;
            }, "Loc_Full_HintToggle");
            layer.Confirm = accept;
            Render();
        }

        // ── What a control or combination does ──

        private void EditControl(IList<string> sources)
        {
            var name = sources.Count == 1 ? text.SourceName(sources[0]) : text.ComboName(sources);
            Push(name, () =>
            {
                var column = Column();
                var activators = SetupModel.Activators(sources, ModeButton);
                if (activators.Count == 0)
                    column.Children.Add(Line(Get("Loc_Full_ComboRefused"), BodyText, "#FCD34D"));
                foreach (var value in activators)
                {
                    var activator = value;
                    var mapping = SetupModel.Find(profile, sources, activator);
                    var does = mapping != null ? text.ActionText(mapping.Action, profile)
                        : activator == "single" && sources.Count == 1 ? text.Unassigned(sources[0]) : "\u2014";
                    var options = mapping != null ? text.Options(mapping) : string.Empty;
                    var row = Row(column, "press:" + activator, text.ActivatorName(activator), does,
                        () => ChooseAction(name + ", " + text.ActivatorName(activator),
                            mapping != null ? mapping.Action : null, false,
                            choice => Commit(p => SetupModel.SetAction(p, sources, activator, choice, ModeButton))),
                        badge: options.Length > 0 ? options : null, dim: mapping == null);
                    if (mapping == null) continue;
                    row.Extra = () =>
                    {
                        Commit(p => SetupModel.Clear(p, sources, activator));
                        Render();
                    };
                    row.Add = () => Options(sources, activator, name);
                }
                var item = ProfileMerge.MappingItem(sources);
                if (!global && model.Profiles.OwnItems(Key).Contains(item))
                    Row(column, "reset", Get("Loc_Global_Reset"), null, () =>
                    {
                        Saved(() => model.Profiles.ResetToGlobal(Key, item));
                        Render();
                    }, badge: Get("Loc_Global_ThisApp"));
                return Scroller(column);
            }, "Loc_Full_HintControl");
        }

        // Turbo, toggle, hold and the press type of one mapping.
        private void Options(IList<string> sources, string from, string name)
        {
            var activator = from;
            var depth = layers.Count;
            Push(name, () =>
            {
                var column = Column();
                var mapping = SetupModel.Find(profile, sources, activator);
                if (mapping == null) return column;
                Action<Action<RemapMapping>> change = edit =>
                {
                    var at = activator;
                    Commit(p =>
                    {
                        var own = SetupModel.Find(p, sources, at);
                        if (own != null) edit(own);
                    });
                    Render();
                };
                var choices = SetupModel.Activators(sources, ModeButton);
                var press = Row(column, "activator", Get("Loc_Setup_PressType"), text.ActivatorName(activator), null);
                press.Step = by =>
                {
                    var to = choices[((choices.IndexOf(activator) + Math.Sign(by)) % choices.Count + choices.Count) % choices.Count];
                    var at = activator;
                    var moved = false;
                    Commit(p => moved = SetupModel.ChangeActivator(p, sources, at, to));
                    if (moved && SetupModel.Find(profile, sources, to) != null) activator = to;
                    else message = Get("Loc_Setup_Error_Duplicate");
                    Render();
                };
                press.Press = () => press.Step(1);
                var repeat = SetupModel.CanRepeat(mapping, ModeButton);
                var turbo = Row(column, "turbo", Get("Loc_Setup_Turbo"), OnOff(mapping.Turbo != 0),
                    () => { if (repeat) change(m => m.Turbo = m.Turbo == 0 ? SetupModel.DefaultTurbo : 0); }, dim: !repeat);
                if (mapping.Turbo != 0)
                    Row(column, "period", Get("Loc_Setup_TurboPeriod"), mapping.Turbo.ToString(), null).Step =
                        by => change(m => m.Turbo = Math.Max(40, Math.Min(2000, m.Turbo + by * 10)));
                Row(column, "toggle", Get("Loc_Setup_Toggle"), OnOff(mapping.Toggle),
                    () => { if (repeat) change(m => m.Toggle = !m.Toggle); }, dim: !repeat);
                if (SetupModel.CanHold(mapping))
                    Row(column, "hold", Get("Loc_Setup_Hold"), OnOff(mapping.Hold), () => change(m => m.Hold = !m.Hold));
                Row(column, "clear", Get("Loc_Full_Clear"), null, () =>
                {
                    var at = activator;
                    Commit(p => SetupModel.Clear(p, sources, at));
                    PopTo(depth);
                });
                return Scroller(column);
            });
        }

        private static string OnOff(bool on) { return Get(on ? "Loc_Game_On" : "Loc_Game_Off"); }

        // ── Actions ──

        private string ChoiceText(ActionChoice choice)
        {
            return choice.Tray != null ? text.TrayText(choice.Tray) : text.ActionText(choice.Action, profile);
        }

        private static ActionChoice SystemAction(string command)
        {
            return command == "taskManager" ? ActionChoice.Of("key:11+10+1B")
                : ActionChoice.Run(new TrayAction { Type = "system", Command = command });
        }

        // action: what is assigned now. done saves the choice.
        private void ChooseAction(string title, string action, bool forMenu, Action<ActionChoice> done)
        {
            var depth = layers.Count;
            Action<ActionChoice> take = choice =>
            {
                var shown = ChoiceText(choice);
                recent.RemoveAll(r => ChoiceText(r) == shown);
                recent.Insert(0, choice);
                if (recent.Count > 6) recent.RemoveAt(6);
                done(choice);
                PopTo(depth);
            };
            Push(title, () =>
            {
                var panel = new DockPanel();
                var quick = Column(720);
                quick.Margin = new Thickness(40, 0, 0, 0);
                DockPanel.SetDock(quick, Dock.Right);
                panel.Children.Add(quick);
                quick.Children.Add(Line(Get("Loc_Full_Recent"), SmallText, "#C7D0E6", FontWeights.SemiBold));
                var offered = recent.Where(r => (!forMenu || r.Action != ProfileText.Switcher) &&
                        (r.Action != MouseLayouts.Slow || (text.Layout && !forMenu)) &&
                        (r.Action != MouseLayouts.Toggle || MouseLayouts.Supported()) &&
                        (r.Action == null || !r.Action.StartsWith(RadialModel.MenuAction, StringComparison.Ordinal)))
                    .Concat(new[] { "keyboard", "taskManager", "screenshot", "closeApp" }.Select(SystemAction))
                    .GroupBy(ChoiceText).Select(g => g.First()).Take(8).ToList();
                for (var i = 0; i < offered.Count; i++)
                {
                    var choice = offered[i];
                    Row(quick, "quick:" + i, ChoiceText(choice), null, () => take(choice), 1);
                }
                foreach (var item in items.Where(i => i.X == 1)) item.X = 1000;

                var column = Column(760);
                panel.Children.Add(column);
                Row(column, "kind:pad", Get("Loc_Full_KindPad"), "\u203A", () => ChooseOutput(take));
                Row(column, "kind:key", Get("Loc_Full_KindKey"), "\u203A", () =>
                {
                    swallowed = PadButton.A;
                    entry.PickKey(Get("Loc_Full_KindKey"), value =>
                    {
                        if (value != null) take(ActionChoice.Of(value));
                        else Render();
                    });
                });
                Row(column, "kind:mouse", Get("Loc_Setup_MouseTitle"), "\u203A", () => ChooseFrom(Get("Loc_Setup_MouseTitle"),
                    new[] { "left", "right", "middle", "x1", "x2" }
                        .Select(t => Pair(Get("Loc_Setup_Mouse_" + t), ActionChoice.Of("mouse:" + t)))
                        .Concat(new[] { "up", "down", "left", "right" }
                            .Select(t => Pair(Get("Loc_Setup_Wheel_" + t), ActionChoice.Of("wheel:" + t))))
                        .Concat(MouseActions(forMenu)), take));
                Row(column, "kind:media", Get("Loc_Setup_Page_Media"), "\u203A", () => ChooseFrom(Get("Loc_Setup_Page_Media"),
                    SetupModel.MediaKeys.Select(k => Pair(Get("Loc_Setup_Media_" + k[1]), ActionChoice.Of("key:" + k[0]))), take));
                Row(column, "kind:system", Get("Loc_Setup_Page_System"), "\u203A", () => ChooseFrom(Get("Loc_Setup_Page_System"),
                    ProfileText.SystemCommands.Select(c => Pair(Get("Loc_Setup_System_" + c), SystemAction(c))), take));
                Row(column, "kind:app", Get("Loc_Setup_Page_App"), "\u203A", () => ChooseProgram(take, false));
                Row(column, "kind:focus", Get("Loc_Setup_Page_Focus"), "\u203A", () => ChooseProgram(take, true));
                if (!forMenu && !text.Layout)
                    Row(column, "kind:menu", Get("Loc_Setup_Section_Radial"), "\u203A", () => ChooseFrom(
                        Get("Loc_Setup_Section_Radial"),
                        profile.Menus.Select(m => Pair(m.Name, ActionChoice.Of(RadialModel.MenuAction + m.Id))), take));
                if (!forMenu)
                    Row(column, "kind:switch", Get("Loc_Setup_Switcher"), null,
                        () => take(ActionChoice.Of(ProfileText.Switcher)));
                Row(column, "kind:type", Get("Loc_Setup_Page_Controller"), "\u203A", () => ChooseFrom(
                    Get("Loc_Setup_Page_Controller"), new[] { "xbox", "dualsense", "dualshock4", "save" }.Select(t =>
                        Pair(Get("Loc_Setup_BuiltIn_" + SetupText.TypeKey(t)), ActionChoice.Of("type:" + t))), take));
                Row(column, "kind:none", Get("Loc_Setup_DoNothing"), null, () => take(ActionChoice.Of("none")));
                if (action != null)
                    column.Children.Add(Line(Get("Loc_Setup_Chosen") + " " + text.ActionText(action, profile),
                        SmallText, "#C7D0E6"));
                return panel;
            });
        }

        private IEnumerable<KeyValuePair<string, ActionChoice>> MouseActions(bool forMenu)
        {
            if (!MouseLayouts.Supported()) yield break;
            yield return Pair(Get("Loc_Mouse_Toggle"), ActionChoice.Of(MouseLayouts.Toggle));
            if (text.Layout && !forMenu) yield return Pair(Get("Loc_Mouse_Slow"), ActionChoice.Of(MouseLayouts.Slow));
        }

        private static KeyValuePair<string, ActionChoice> Pair(string label, ActionChoice choice)
        {
            return new KeyValuePair<string, ActionChoice>(label, choice);
        }

        private void ChooseFrom(string title, IEnumerable<KeyValuePair<string, ActionChoice>> choices,
            Action<ActionChoice> take)
        {
            var list = choices.ToList();
            Push(title, () =>
            {
                var panel = new DockPanel();
                var columns = new[] { Column(880), Column(880) };
                columns[1].Margin = new Thickness(24, 0, 0, 0);
                for (var i = 0; i < list.Count; i++)
                {
                    var choice = list[i];
                    Row(columns[i % 2], "choice:" + i, choice.Key, null, () => take(choice.Value), i % 2 * 1000);
                }
                if (list.Count == 0)
                    columns[0].Children.Add(Line(Get("Loc_Radial_PickerNoMenus"), BodyText, "#FCD34D"));
                foreach (var column in columns) panel.Children.Add(column);
                return Scroller(panel);
            });
        }

        private void ChooseProgram(Action<ActionChoice> take, bool focus)
        {
            var programs = Programs();
            Func<string, string, ActionChoice> launch = (name, path) => ActionChoice.Run(
                new TrayAction { Type = "launch", Name = name, Path = path, FocusIfRunning = true, OpenOrFocus = focus });
            Push(Get(focus ? "Loc_Setup_Page_Focus" : "Loc_Setup_Page_App"), () =>
            {
                var column = Column();
                Row(column, "path", Get("Loc_Full_TypePath"), "\u203A", () =>
                {
                    swallowed = PadButton.A;
                    entry.EditText(new TextRequest { Title = Get("Loc_Full_TypePath"), MaximumLength = 260 }, value =>
                    {
                        if (string.IsNullOrWhiteSpace(value))
                        {
                            Render();
                            return;
                        }
                        var choice = launch(null, value.Trim().Trim('"'));
                        var problem = ProfileText.CheckTrayAction(choice.Tray);
                        if (problem == null) take(choice);
                        else
                        {
                            message = text.Error(problem);
                            Render();
                        }
                    });
                });
                for (var i = 0; i < programs.Count; i++)
                {
                    var program = programs[i];
                    Row(column, "program:" + i, program.Key, null, () => take(launch(program.Key, program.Value)));
                }
                return Scroller(column);
            });
        }

        // The Start menu's shortcuts: what can be opened without typing a path.
        private static IList<KeyValuePair<string, string>> StartMenuPrograms()
        {
            var found = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var folder in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs })
            {
                try
                {
                    foreach (var path in System.IO.Directory.EnumerateFiles(Environment.GetFolderPath(folder),
                                 "*.lnk", System.IO.SearchOption.AllDirectories))
                        found[System.IO.Path.GetFileNameWithoutExtension(path)] = path;
                }
                catch (System.IO.IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
            }
            return found.ToList();
        }

        // A button of the virtual controller, or two together.
        private void ChooseOutput(Action<ActionChoice> take)
        {
            var state = new PickerState();
            Func<IList<string>> chosen = () => state.Chosen.Select(c => c.Token).ToList();
            Action accept = () => { if (state.Result() != null) take(state.Result()); };
            Action<string> toggle = source =>
            {
                state.Toggle(new InputChoice(InputKind.Pad, source));
                if (state.Notice == PickerNotice.TooManyButtons) message = Get("Loc_Setup_TooManyButtons");
                Render();
            };
            var layer = Push(Get("Loc_Full_KindPad"), () =>
            {
                var panel = new DockPanel();
                var side = new StackPanel { Width = 660 };
                DockPanel.SetDock(side, Dock.Right);
                panel.Children.Add(side);
                side.Children.Add(Line(state.IsEmpty ? Get("Loc_Setup_NothingChosen")
                    : ChoiceText(state.Result()), 40, "#F4F6FB", FontWeights.SemiBold));
                panel.Children.Add(Picture(new PadDrawing(true, text), chosen(), 960, null, source =>
                {
                    if (state.IsEmpty) take(ActionChoice.Of("pad:" + source));
                    else toggle(source);
                }, toggle));
                return panel;
            }, "Loc_Full_HintOutput");
            layer.Confirm = accept;
        }

        // ── Everything changed ──

        private UIElement BuildChanged()
        {
            var column = Column();
            if (global)
            {
                foreach (var mapping in profile.Mappings.Where(m => m != null && m.Sources.Count > 0))
                {
                    var sources = mapping.Sources.ToList();
                    Row(column, "map:" + string.Join("+", sources.ToArray()) + ":" + mapping.Activator,
                        (sources.Count == 1 ? text.SourceName(sources[0]) : text.ComboName(sources)) + ", " +
                        text.ActivatorName(mapping.Activator), text.ActionText(mapping.Action, profile),
                        () => EditControl(sources));
                }
                Row(column, "restore", Get("Loc_Global_Restore"), null, () => Confirm(Get("Loc_Global_Restore"),
                    () => Saved(() => model.Profiles.RestoreDefaults()), 1));
                return Scroller(column);
            }
            var changed = model.Profiles.OwnItems(Key);
            Action<string, string, Func<bool>> reset = (id, name, action) =>
                Row(column, "reset:" + id, name, Get("Loc_Global_Reset"), () =>
                {
                    applying = true;
                    bool done;
                    try { done = action(); }
                    finally { applying = false; }
                    if (done) model.ProfileSaved(card);
                    message = done ? null : Get("Loc_Game_SaveFailed");
                    Reload();
                    Render();
                });
            if (model.ControllerType(card) != null)
                reset("type", Get("Loc_ControllerType"), () => model.SetControllerType(card, null));
            if (model.Tuning(card) != null)
                reset("strength", Get("Loc_Game_Section_Strength"), () => model.SetTuning(card, null));
            var shared = model.Profiles.Read(RemapProfile.GlobalKey);
            foreach (var value in changed)
            {
                var item = value;
                reset(item, text.ItemName(item, profile, shared), () => model.ResetItem(card, item));
            }
            if (items.All(i => i.Y < 0))
                column.Children.Add(Line(Get("Loc_Game_NoDifference"), BodyText, "#C7D0E6"));
            else
                Row(column, "reset-all", Get("Loc_Global_ResetApp"), null, () =>
                    Confirm(Get("Loc_Global_ResetApp"), ResetGame, 1));
            return Scroller(column);
        }
    }
}
