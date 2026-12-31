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
    // The whole setup of one game for a controller and a television. Like the panel it
    // keeps its own cursor, so it works in a window that never takes keyboard focus.
    // It is laid out at 1920x1080 and scaled to whatever it is given.
    internal sealed partial class FullSetupView : UserControl
    {
        internal const double DesignWidth = 1920, DesignHeight = 1080;
        private const double BodyText = 28, SmallText = 24;

        internal enum Page { Buttons, Combos, Sticks, Radial, Changed, Mouse }

        // Something the cursor can be on. X and Y only say what lies where.
        private sealed class Item
        {
            internal string Id;
            internal double X, Y;
            internal FrameworkElement Element;
            internal Action<bool> Mark;
            internal Action Press, Extra, Add, Hold;
            internal Action<int> Step;
        }

        // A page, or what is opened over one.
        private sealed class Layer
        {
            internal string Title;
            internal Func<UIElement> Build;
            internal string Cursor;
            internal string Hint;
            // Menu on the controller, where a choice has to be confirmed.
            internal Action Confirm;
        }

        private readonly GameSettingsModel model;
        private readonly GameCard card;
        private readonly List<Layer> layers = new List<Layer>();
        private readonly List<Item> items = new List<Item>();
        private readonly Grid surface = new Grid { Width = DesignWidth, Height = DesignHeight };
        private readonly Border headerBox = new Border();
        private readonly ContentControl body = new ContentControl { Focusable = false };
        private readonly TextBlock hintLine, messageLine;
        private readonly ITextEntry entry;
        private readonly CoverLoader covers = new CoverLoader();
        private readonly Image cover = new Image { Width = 90, Height = 120, Stretch = Stretch.UniformToFill };
        private Item current;
        private Page page = Page.Buttons;
        private bool global;
        private SetupText text;
        private RemapProfile profile;
        private string message;
        private bool applying;
        // The button whose events are not ours until it is up.
        private PadButton? swallowed;
        private string holding;

        // B on a page.
        internal Action Leave;
        // Now, replaced in tests.
        internal Func<DateTime> Now = () => DateTime.UtcNow;
        // The buttons held, where the sticks are, and which source says so.
        internal Func<IList<string>> Held = () => new string[0];
        internal Func<byte[]> Raw = PadReader.Rest;
        internal Func<PadSource> Source = () => PadSource.None;

        internal FullSetupView(GameSettingsModel model, GameCard card, ITextEntry entry = null)
        {
            this.model = model;
            this.card = card;
            this.entry = entry ?? TextEntries.Create();
            // An unknown game gets its settings entry now.
            if (card != null && card.Key == null && card.Library != null && model.Library != null)
            {
                var key = model.Library.EnsureKey(card.Library);
                if (key != null) card.Target = model.Library.Match(card.Library).Target;
            }
            global = card == null || card.Key == null;
            Focusable = false;
            foreach (var path in new[] { "Themes/ConsoleTheme.xaml", "ControllerSetup/SetupStyles.xaml" })
                Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri("/ApexSenseBridgeTray;component/" + path, UriKind.Relative) });
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, sans-serif");

            var dock = new DockPanel { Margin = new Thickness(48, 28, 48, 22) };
            DockPanel.SetDock(headerBox, Dock.Top);
            dock.Children.Add(headerBox);
            var foot = new StackPanel();
            messageLine = Line(string.Empty, SmallText, "#FCD34D");
            hintLine = Line(string.Empty, SmallText, "#C7D0E6");
            foot.Children.Add(messageLine);
            foot.Children.Add(hintLine);
            DockPanel.SetDock(foot, Dock.Bottom);
            dock.Children.Add(foot);
            body.Margin = new Thickness(0, 18, 0, 12);
            dock.Children.Add(body);
            // Opaque, so that it reads the same over any picture.
            surface.Background = SetupUi.Color("#FF0B1226");
            surface.Children.Add(dock);
            surface.Children.Add(this.entry.View);
            Content = new Viewbox { Child = surface };

            if (card != null)
                covers.Load(card.Cover, 180, Dispatcher, () => true, image => cover.Source = image);
            model.Profiles.ProfileChanged += OnProfileChanged;
            Reload();
            layers.Add(PageLayer(page));
            Render();
        }

        internal Page CurrentPage { get { return page; } }
        internal bool EditingGlobal { get { return global; } }
        internal int Depth { get { return layers.Count; } }
        internal string CursorId { get { return current != null ? current.Id : null; } }
        internal IList<string> ItemIds { get { return items.Select(i => i.Id).ToList(); } }
        internal string Message { get { return messageLine.Text; } }
        internal ITextEntry Entry { get { return entry; } }
        internal RemapProfile Profile { get { return profile; } }

        // What is read and written: the profile, or the mouse layout on its page.
        private string Key { get { return Mouse ? MouseLayouts.For(BaseKey) : BaseKey; } }
        private string ModeButton { get { return text.ModeButton; } }

        private static string Get(string key) { return LocalizationManager.Get(key); }

        private static string Format(string key, params object[] values)
        {
            return LocalizationManager.Format(key, values);
        }

        private void Reload()
        {
            if (Mouse && !MouseLayouts.Supported())
            {
                page = Page.Buttons;
                if (layers.Count > 0) { layers.Clear(); layers.Add(PageLayer(page)); }
            }
            profile = model.Profiles.Read(Key);
            var mode = model.Settings.GetModeButton();
            text = new SetupText(LocalizationManager.Get,
                global ? model.Settings.GetDefaultControllerType() : model.Settings.EffectiveControllerType(BaseKey),
                mode == ControllerTypes.ModeButtonOff ? null : mode) { Layout = Mouse };
        }

        internal void Close()
        {
            CancelRecording();
            entry.Cancel();
            FlushPending();
            model.Profiles.ProfileChanged -= OnProfileChanged;
        }

        // A change made elsewhere, such as by the desktop window.
        private void OnProfileChanged(string key)
        {
            if (applying) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (draft != null || (key != Key && key != BaseKey && key != RemapProfile.GlobalKey &&
                                      !(Mouse && key == MouseLayouts.Key))) return;
                Reload();
                Render();
            }));
        }

        // ── Layers ──

        private Layer PageLayer(Page value)
        {
            switch (value)
            {
                case Page.Mouse: return MouseLayer();
                case Page.Buttons: return new Layer { Build = BuildButtons, Hint = "Loc_Full_HintButtons" };
                case Page.Combos: return new Layer { Build = BuildCombos, Hint = "Loc_Full_HintList" };
                case Page.Sticks: return new Layer { Build = BuildSticks, Hint = "Loc_Full_HintSticks" };
                case Page.Radial: return new Layer { Build = () => BuildRadial(0), Hint = "Loc_Full_HintRadial" };
                default: return new Layer { Build = BuildChanged, Hint = "Loc_Full_HintList" };
            }
        }

        private Layer Push(string title, Func<UIElement> build, string hint = "Loc_Full_HintChoose")
        {
            FlushPending();
            var layer = new Layer { Title = title, Build = build, Hint = hint };
            layers.Add(layer);
            message = null;
            Render();
            return layer;
        }

        private void PopTo(int depth)
        {
            FlushPending();
            if (layers.Count > depth) layers.RemoveRange(depth, layers.Count - depth);
            Render();
        }

        internal void Show(Page value)
        {
            CancelRecording();
            FlushPending();
            page = value;
            moving = false;
            message = null;
            layers.Clear();
            layers.Add(PageLayer(value));
            Reload();
            Render();
        }

        private void Back()
        {
            message = null;
            if (moving) { moving = false; Render(); }
            else if (layers.Count > 1) PopTo(layers.Count - 1);
            else
            {
                FlushPending();
                if (Leave != null) Leave();
            }
        }

        // ── Drawing ──

        internal void Render()
        {
            var layer = layers[layers.Count - 1];
            var wanted = layer.Cursor;
            var index = current != null ? items.IndexOf(current) : 0;
            items.Clear();
            current = null;
            sticks = null;
            countdown = null;
            headerBox.Child = BuildHeader(layers.Count == 1);
            var content = layer.Build();
            if (layer.Title != null)
            {
                var dock = new DockPanel();
                var title = Line(layer.Title, 36, "#F4F6FB", FontWeights.SemiBold);
                title.Margin = new Thickness(0, 0, 0, 14);
                DockPanel.SetDock(title, Dock.Top);
                dock.Children.Add(title);
                dock.Children.Add(content);
                content = dock;
            }
            body.Content = content;
            hintLine.Text = Get(layer.Hint);
            messageLine.Text = message ?? string.Empty;
            messageLine.Visibility = message != null ? Visibility.Visible : Visibility.Collapsed;
            var next = items.FirstOrDefault(i => i.Id == wanted);
            if (next == null)
            {
                // Where the cursor was, or the first thing under the header.
                var own = items.Where(i => i.Y >= 0).ToList();
                if (wanted == null) next = own.FirstOrDefault() ?? items.FirstOrDefault();
                else if (items.Count > 0) next = items[Math.Max(0, Math.Min(items.Count - 1, index))];
            }
            foreach (var item in items) item.Mark(false);
            SetCursor(next);
        }

        private void SetCursor(Item item)
        {
            if (current != null) current.Mark(false);
            current = item;
            if (item == null) return;
            layers[layers.Count - 1].Cursor = item.Id;
            item.Mark(true);
            if (item.Element != null) item.Element.BringIntoView();
        }

        internal bool MoveTo(string id)
        {
            var item = items.FirstOrDefault(i => i.Id == id);
            if (item == null) return false;
            if (item != current) FlushPending();
            SetCursor(item);
            return true;
        }

        private void Move(int dx, int dy)
        {
            if (current == null) return;
            Item best = null;
            var cost = double.MaxValue;
            foreach (var item in items)
            {
                if (item == current) continue;
                var along = (item.X - current.X) * dx + (item.Y - current.Y) * dy;
                if (along <= 1) continue;
                var across = Math.Abs(dx != 0 ? item.Y - current.Y : item.X - current.X);
                var value = along + across * (dx != 0 ? 4 : 0.5) + (dx == 0 ? along * 3 : 0);
                if (value >= cost) continue;
                best = item;
                cost = value;
            }
            if (best == null) return;
            FlushPending();
            SetCursor(best);
        }

        private Item Add(Item item, FrameworkElement element)
        {
            item.Element = element;
            if (item.Mark == null)
            {
                var frame = (Border)element;
                var rest = frame.Background;
                item.Mark = on =>
                {
                    frame.BorderBrush = on ? SetupUi.Color("#FFFFD54A") : Brushes.Transparent;
                    frame.Background = on ? SetupUi.Color("#FF2B4C8C") : rest;
                    AutomationProperties.SetItemStatus(frame, on ? "selected" : string.Empty);
                };
            }
            if (element != null)
            {
                element.Cursor = Cursors.Hand;
                element.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    if (entry.IsOpen || recording != Recording.None || !items.Contains(item)) return;
                    MoveTo(item.Id);
                    Activate();
                };
            }
            items.Add(item);
            return item;
        }

        // A framed line: a label on the left and a value on the right.
        private Border Frame(string label, string value = null, string badge = null, bool dim = false)
        {
            var panel = new DockPanel();
            if (value != null)
            {
                var right = Line(value, BodyText, dim ? "#8F9BB8" : "#F4F6FB", FontWeights.SemiBold);
                right.TextAlignment = TextAlignment.Right;
                right.Margin = new Thickness(18, 0, 0, 0);
                right.MaxWidth = 620;
                right.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(right, Dock.Right);
                panel.Children.Add(right);
            }
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(Line(label, BodyText, dim ? "#8F9BB8" : "#F4F6FB"));
            if (badge != null)
            {
                var mark = Line(badge, SmallText, "#FCD34D", FontWeights.SemiBold);
                mark.Margin = new Thickness(14, 0, 0, 0);
                left.Children.Add(mark);
            }
            panel.Children.Add(left);
            var frame = new Border
            {
                Child = panel, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(4),
                BorderBrush = Brushes.Transparent, Background = SetupUi.Color("#FF172243"),
                Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 3, 0, 3), MinHeight = 58
            };
            AutomationProperties.SetName(frame, value != null ? label + " " + value : label);
            return frame;
        }

        // A short framed label, for tabs and grids.
        private Border Chip(string label, bool chosen = false)
        {
            var frame = new Border
            {
                Child = Line(label, BodyText, "#F4F6FB", chosen ? FontWeights.Bold : FontWeights.Normal),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(4), BorderBrush = Brushes.Transparent,
                Background = SetupUi.Color(chosen ? "#FF1E6FE8" : "#FF172243"),
                Padding = new Thickness(20, 6, 20, 6), Margin = new Thickness(0, 0, 10, 8)
            };
            AutomationProperties.SetName(frame, label);
            return frame;
        }

        private static TextBlock Line(string value, double size, string colour, FontWeight? weight = null)
        {
            var block = new TextBlock
            {
                Text = value, FontSize = size, Foreground = SetupUi.Color(colour), TextWrapping = TextWrapping.Wrap
            };
            if (weight.HasValue) block.FontWeight = weight.Value;
            return block;
        }

        private static ScrollViewer Scroller(UIElement content)
        {
            return new ScrollViewer
            {
                Content = content, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
        }

        // One row of a list, added under the ones before it.
        private Item Row(Panel panel, string id, string label, string value, Action press, double x = 0,
            string badge = null, bool dim = false)
        {
            var frame = Frame(label, value, badge, dim);
            panel.Children.Add(frame);
            return Add(new Item { Id = id, X = x, Y = panel.Children.Count * 100, Press = press }, frame);
        }

        private static StackPanel Column(double width = 1200)
        {
            return new StackPanel { Width = width, HorizontalAlignment = HorizontalAlignment.Left };
        }

        private UIElement BuildHeader(bool reachable)
        {
            var panel = new DockPanel();
            // Long names wrap onto a second line rather than squeezing the title.
            var right = new WrapPanel
            { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            if (card != null && card.Key != null)
            {
                var toggle = Chip(Get("Loc_Global_Name") + ": " + Get(global ? "Loc_Game_On" : "Loc_Game_Off"), global);
                right.Children.Add(toggle);
                if (reachable) Add(new Item { Id = "global", X = 1500, Y = -100, Press = ToggleGlobal }, toggle);
            }
            if (card != null && card.Key != null)
            {
                var never = model.Blocked(card);
                var chip = Chip(Get("Loc_Block_Chip") + ": " + Get(never ? "Loc_Game_On" : "Loc_Game_Off"), never);
                right.Children.Add(chip);
                if (reachable)
                    Add(new Item
                    {
                        Id = "block", X = 1200, Y = -100, Press = () =>
                        {
                            model.SetBlocked(card, !never);
                            Render();
                        }
                    }, chip);
            }
            var type = global ? model.Settings.GetDefaultControllerType() : model.Settings.EffectiveControllerType(BaseKey);
            var shown = Get("Loc_ControllerType") + ": " + ControllerTypes.DisplayName(type);
            if (global) right.Children.Add(Line(shown, SmallText, "#C7D0E6"));
            else
            {
                var chip = Chip(shown);
                right.Children.Add(chip);
                if (reachable) Add(new Item { Id = "type", X = 1800, Y = -100, Press = ChooseType }, chip);
            }
            DockPanel.SetDock(right, Dock.Right);
            panel.Children.Add(right);

            var parent = cover.Parent as Border;
            if (parent != null) parent.Child = null;
            if (card != null && card.Cover != null)
            {
                var picture = new Border { Child = cover, Margin = new Thickness(0, 0, 22, 0) };
                DockPanel.SetDock(picture, Dock.Left);
                panel.Children.Add(picture);
            }
            var names = new StackPanel();
            names.Children.Add(Line(card != null ? card.Title : Get("Loc_Global_Name"), 44, "#F4F6FB", FontWeights.SemiBold));
            names.Children.Add(Line(global ? Get("Loc_Global_EditingGlobal") : Format("Loc_Global_EditingApp", card.Title),
                SmallText, global ? "#FFD54A" : "#C7D0E6", global ? FontWeights.Bold : FontWeights.Normal));
            var tabs = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (Page value in Enum.GetValues(typeof(Page)))
            {
                var target = value;
                if (value == Page.Mouse && !MouseLayouts.Supported()) continue;
                var tab = Chip(PageName(value), value == page);
                tab.Cursor = Cursors.Hand;
                tab.MouseLeftButtonUp += (s, e) => { if (!entry.IsOpen && recording == Recording.None) Show(target); };
                tabs.Children.Add(tab);
            }
            panel.Children.Add(names);
            return new Border
            {
                Child = new StackPanel { Children = { panel, tabs } }, BorderThickness = new Thickness(0, 0, 0, global ? 6 : 2),
                BorderBrush = SetupUi.Color(global ? "#FFFFD54A" : "#FF33456F"), Padding = new Thickness(0, 0, 0, 6)
            };
        }

        private static string PageName(Page value)
        {
            return Get(value == Page.Changed ? "Loc_Full_Changed" : "Loc_Setup_Section_" + value);
        }

        private void ToggleGlobal()
        {
            FlushPending();
            global = !global;
            menuId = null;
            message = null;
            Reload();
            Render();
        }

        private void ChooseType()
        {
            var depth = layers.Count;
            Push(Get("Loc_ControllerType"), () =>
            {
                var column = Column();
                var own = model.ControllerType(card);
                foreach (var name in new string[] { null }.Concat(ControllerTypes.Names))
                {
                    var value = name;
                    var label = value != null ? ControllerTypes.DisplayName(value) : Format("Loc_ControllerTypeDefault",
                        ControllerTypes.DisplayName(model.Settings.GetDefaultControllerType()));
                    Row(column, "type:" + value, label, value == own ? "\u2713" : null, () =>
                    {
                        model.SetControllerType(card, value);
                        Reload();
                        PopTo(depth);
                    });
                }
                return column;
            });
        }

        // ── Input ──

        internal void Handle(PadEvent input)
        {
            if (swallowed.HasValue && input.Button == swallowed.Value)
            {
                if (input.Phase != PadPhase.Press)
                {
                    if (input.Phase == PadPhase.Release) swallowed = null;
                    return;
                }
                // Pressed anew, so it was let go unseen: after a click or a real key.
                swallowed = null;
            }
            if (entry.IsOpen)
            {
                entry.Handle(input);
                return;
            }
            if (recording != Recording.None)
            {
                Record(input);
                return;
            }
            if (input.Phase == PadPhase.Release)
            {
                if (input.Button == PadButton.A && holding != null)
                {
                    var released = holding;
                    holding = null;
                    if (current != null && current.Id == released && current.Press != null) current.Press();
                }
                return;
            }
            var repeat = input.Phase == PadPhase.Repeat;
            repeats = repeat && input.Button == repeated ? repeats + 1 : 0;
            repeated = input.Button;
            switch (input.Button)
            {
                case PadButton.Up: Direction(0, -1); break;
                case PadButton.Down: Direction(0, 1); break;
                case PadButton.Left: Direction(-1, 0); break;
                case PadButton.Right: Direction(1, 0); break;
                case PadButton.A:
                    if (!repeat) Activate(true);
                    else if (holding != null && current != null && current.Id == holding)
                    {
                        holding = null;
                        swallowed = PadButton.A;
                        current.Hold();
                    }
                    break;
                case PadButton.B: if (!repeat) Back(); break;
                case PadButton.LB: if (!repeat) Turn(-1); break;
                case PadButton.RB: if (!repeat) Turn(1); break;
                case PadButton.X:
                    if (!repeat && !moving && current != null && current.Extra != null) current.Extra();
                    break;
                case PadButton.Y:
                    if (!repeat && !moving && current != null && current.Add != null) current.Add();
                    break;
                case PadButton.View: if (!repeat && !moving) History(); break;
                case PadButton.Menu:
                    var confirm = layers[layers.Count - 1].Confirm;
                    if (!repeat && confirm != null) confirm();
                    break;
            }
        }

        private PadButton repeated;
        private int repeats;

        private void Direction(int dx, int dy)
        {
            if (moving) MoveEntry(dx + dy > 0 ? 1 : -1);
            else if (dx != 0 && current != null && current.Step != null)
                current.Step(dx * (repeats > 5 ? 5 : 1));
            else Move(dx, dy);
        }

        private void Turn(int by)
        {
            if (layers.Count > 1 || moving) return;
            // The mouse page is last, and absent for an engine without the mode.
            var count = Enum.GetValues(typeof(Page)).Length - (MouseLayouts.Supported() ? 0 : 1);
            Show((Page)(((int)page + by + count) % count));
        }

        // byPad: an item that can also be held acts on release.
        private void Activate(bool byPad = false)
        {
            if (moving)
            {
                moving = false;
                Render();
                return;
            }
            if (current == null) return;
            message = null;
            messageLine.Visibility = Visibility.Collapsed;
            if (byPad && current.Hold != null) holding = current.Id;
            else if (current.Press != null) current.Press();
        }

        // A real keyboard and mouse.
        internal static PadButton? KeyButton(System.Windows.Input.Key key)
        {
            switch (key)
            {
                case System.Windows.Input.Key.Up: return PadButton.Up;
                case System.Windows.Input.Key.Down: return PadButton.Down;
                case System.Windows.Input.Key.Left: return PadButton.Left;
                case System.Windows.Input.Key.Right: return PadButton.Right;
                case System.Windows.Input.Key.Enter:
                case System.Windows.Input.Key.Space: return PadButton.A;
                case System.Windows.Input.Key.Escape: return PadButton.B;
                case System.Windows.Input.Key.PageUp: return PadButton.LB;
                case System.Windows.Input.Key.PageDown: return PadButton.RB;
                case System.Windows.Input.Key.Delete: return PadButton.X;
                case System.Windows.Input.Key.Insert: return PadButton.Y;
                case System.Windows.Input.Key.Tab: return PadButton.View;
                case System.Windows.Input.Key.Apps: return PadButton.Menu;
                default: return null;
            }
        }

        // False when the key is left to whatever has it, such as a text field.
        internal bool HandleKey(System.Windows.Input.Key key)
        {
            if (entry.IsOpen) return false;
            var button = KeyButton(key);
            if (!button.HasValue) return false;
            if (recording != Recording.None)
            {
                if (button == PadButton.B) CancelRecording(true);
                return true;
            }
            if (button == PadButton.A) Activate();
            else Handle(new PadEvent(button.Value, PadPhase.Press));
            return true;
        }

        // Called from a timer.
        internal void Tick()
        {
            var now = Now();
            if (debouncer.Due(now) && draft != null) SaveDraft();
            TickRecording(now);
            UpdateLive();
        }

        // ── Saving ──

        private bool Commit(Action<RemapProfile> change)
        {
            FlushPending();
            var next = model.Profiles.Edit(Key, global ? null : card.Title);
            change(next);
            return Apply(next);
        }

        private bool Apply(RemapProfile next)
        {
            return Saved(() => model.Profiles.Apply(Key, next));
        }

        private bool Saved(Func<ProfileResult> change)
        {
            applying = true;
            ProfileResult result;
            try { result = change(); }
            finally { applying = false; }
            message = result.Errors.Count > 0 ? text.ErrorList(result.Errors) : null;
            if (result.Success && !global && !Mouse) model.ProfileSaved(card);
            Reload();
            messageLine.Text = message ?? string.Empty;
            messageLine.Visibility = message != null ? Visibility.Visible : Visibility.Collapsed;
            return result.Success;
        }

        // Undo, redo and the ways back to the global settings.
        private void History()
        {
            if (layers[layers.Count - 1].Title == Get("Loc_Full_History")) return;
            FlushPending();
            var depth = layers.Count;
            Push(Get("Loc_Full_History"), () =>
            {
                var column = Column();
                var canUndo = model.Profiles.CanUndo(Key);
                var canRedo = model.Profiles.CanRedo(Key);
                Row(column, "undo", Get("Loc_Setup_Undo"), null, () => Step(true), dim: !canUndo);
                Row(column, "redo", Get("Loc_Setup_Redo"), null, () => Step(false), dim: !canRedo);
                if (global)
                    Row(column, "restore", Get("Loc_Global_Restore"), null, () =>
                        Confirm(Get("Loc_Global_Restore"), () => Saved(() => model.Profiles.RestoreDefaults(Key)), depth));
                else
                    Row(column, "reset-all", Get("Loc_Global_ResetApp"), null, () =>
                        Confirm(Get("Loc_Global_ResetApp"), Mouse
                            ? () => Saved(() => model.Profiles.ResetToGlobal(Key)) : (Action)ResetGame, depth));
                return column;
            });
        }

        private void Step(bool back)
        {
            if (back ? model.Profiles.CanUndo(Key) : model.Profiles.CanRedo(Key))
                Saved(() => back ? model.Profiles.Undo(Key) : model.Profiles.Redo(Key));
            Render();
        }

        private void ResetGame()
        {
            applying = true;
            try { model.ResetAll(card); }
            finally { applying = false; }
            model.ProfileSaved(card);
            Reload();
        }

        private void Confirm(string question, Action action, int depth)
        {
            Push(question + "?", () =>
            {
                var column = Column();
                Row(column, "no", Get("Loc_Cancel"), null, Back);
                Row(column, "yes", question, null, () =>
                {
                    action();
                    PopTo(depth);
                });
                return column;
            });
        }
    }
}
