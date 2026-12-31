using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Typing inside our own views: the same keys for a text field, and a picture of
    // a full keyboard to choose a key or combination from. Sends no input.
    internal sealed class KeyboardTextEntry : ITextEntry
    {
        // Shift, Ctrl, Alt and Win join a combination instead of ending it.
        private static readonly string[] Modifiers = { "10", "11", "12", "5B" };
        private const int MaximumKeys = 6;

        private readonly Func<string, string> text;
        private readonly Func<IKeyLayout> layout;
        private readonly Grid view = new Grid
        { Visibility = Visibility.Collapsed, Background = SetupUi.Color("#FF050A16"), Focusable = true };
        private readonly TextBlock title = new TextBlock();
        private readonly ContentControl content = new ContentControl { Focusable = false };
        private Action<string> finished;
        private Action<PadEvent> handle;
        private KeyboardModel model;
        private KeyboardView keys;
        // Picking a key.
        private readonly List<string> combination = new List<string>();
        private readonly Dictionary<string, Border> caps = new Dictionary<string, Border>();
        private TextBlock chosen;
        private KeyCap cursor;

        internal KeyboardTextEntry(Func<string, string> text, Func<IKeyLayout> layout)
        {
            this.text = text;
            this.layout = layout;
            title.Foreground = SetupUi.Color("#F4F6FB");
            title.FontSize = 32;
            title.TextAlignment = TextAlignment.Center;
            title.TextWrapping = TextWrapping.Wrap;
            title.Margin = new Thickness(0, 0, 0, 16);
            var stack = new StackPanel { Width = KeyboardView.DesignWidth, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(title);
            stack.Children.Add(content);
            // Shrinks to the view it sits in.
            view.Children.Add(new Viewbox { Child = stack, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(16) });
            view.TextInput += OnTextInput;
            view.KeyDown += OnKeyDown;
        }

        public FrameworkElement View { get { return view; } }
        public bool IsOpen { get { return finished != null; } }
        internal KeyboardModel Model { get { return model; } }
        internal IList<string> Combination { get { return combination; } }
        internal string Cursor { get { return cursor == null ? null : cursor.Token; } }

        public void EditText(TextRequest request, Action<string> done)
        {
            Cancel();
            model = new KeyboardModel(null, layout(), true) { Limit = request.MaximumLength };
            model.Edit(request.Text);
            if (request.Hide) model.ToggleHidden();
            var controller = new KeyboardController(model, null);
            keys = new KeyboardView(model, text);
            controller.Changed = keys.Render;
            controller.Done = () => Finish(model.Text);
            controller.Close = () => Finish(null);
            keys.Clicked = controller.Click;
            handle = controller.Handle;
            Open(request.Title, keys, done);
        }

        public void PickKey(string heading, Action<string> done)
        {
            Cancel();
            model = null;
            combination.Clear();
            cursor = KeyboardLayout.Keys.First(k => k.Token == "41");
            chosen = Line(30);
            var hint = Line(22);
            hint.Text = text("Loc_Keyboard_PickHint");
            var stack = new StackPanel();
            stack.Children.Add(chosen);
            stack.Children.Add(Picture());
            stack.Children.Add(hint);
            handle = Pick;
            Highlight();
            Open(heading, stack, done);
        }

        private static TextBlock Line(double size)
        {
            return new TextBlock
            {
                FontSize = size, Foreground = SetupUi.Color("#F4F6FB"), TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6)
            };
        }

        private Canvas Picture()
        {
            const double unit = KeyboardView.DesignWidth / KeyboardLayout.Width;
            var canvas = new Canvas { Width = KeyboardView.DesignWidth, Height = KeyboardLayout.Height * unit };
            caps.Clear();
            foreach (var cap in KeyboardLayout.Keys)
            {
                var label = new TextBlock
                {
                    Text = cap.Label, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (cap.Glyph) label.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                var key = new Border
                {
                    Width = cap.W * unit - 4, Height = cap.H * unit - 4, CornerRadius = new CornerRadius(5),
                    Child = label, Cursor = Cursors.Hand
                };
                var at = cap;
                key.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true;
                    cursor = at;
                    Take();
                };
                Canvas.SetLeft(key, cap.X * unit);
                Canvas.SetTop(key, cap.Y * unit);
                caps[cap.Token + "@" + cap.X] = key;
                canvas.Children.Add(key);
            }
            return canvas;
        }

        private void Highlight()
        {
            foreach (var cap in KeyboardLayout.Keys)
            {
                var key = caps[cap.Token + "@" + cap.X];
                var here = cap == cursor;
                key.Background = SetupUi.Color(here ? "#FFFFD54A"
                    : combination.Contains(cap.Token) ? "#FF2563EB" : "#FF2A3350");
                ((TextBlock)key.Child).Foreground = SetupUi.Color(here ? "#FF10131A" : "#FFF4F6FB");
            }
            chosen.Text = string.Join(" + ", combination.Select(NameOf).ToArray());
        }

        private static string NameOf(string token)
        {
            var cap = KeyboardLayout.Keys.First(k => k.Token == token);
            var info = KeyCatalogue.Keys.FirstOrDefault(k => k.Token == token);
            return info != null ? info.Name : cap.Label;
        }

        private void Pick(PadEvent input)
        {
            if (input.Phase == PadPhase.Release) return;
            switch (input.Button)
            {
                case PadButton.Up: Step(0, -1); break;
                case PadButton.Down: Step(0, 1); break;
                case PadButton.Left: Step(-1, 0); break;
                case PadButton.Right: Step(1, 0); break;
                case PadButton.A: if (input.Phase == PadPhase.Press) Take(); return;
                case PadButton.X:
                    if (combination.Count > 0) combination.RemoveAt(combination.Count - 1);
                    break;
                case PadButton.Menu: if (combination.Count > 0) Finish(Result()); return;
                case PadButton.B: Finish(null); return;
                default: return;
            }
            Highlight();
        }

        // To the nearest key that way, or round to the far side.
        private void Step(int dx, int dy)
        {
            Func<KeyCap, double> x = k => k.X + k.W / 2;
            Func<KeyCap, double> y = k => k.Y + k.H / 2;
            Func<KeyCap, double> along = k => dx != 0 ? (x(k) - x(cursor)) * dx : (y(k) - y(cursor)) * dy;
            Func<KeyCap, double> across = k => Math.Abs(dx != 0 ? y(k) - y(cursor) : x(k) - x(cursor));
            var row = KeyboardLayout.Keys.Where(k => k != cursor && (dx == 0 || across(k) < 0.6)).ToList();
            var ahead = row.Where(k => along(k) > 0.3).ToList();
            var next = ahead.Count > 0
                ? ahead.OrderBy(k => along(k) + across(k) * (dx != 0 ? 4 : 0.6) + (dx == 0 ? along(k) * 3 : 0)).First()
                : row.OrderBy(k => along(k) + across(k) * 0.1).FirstOrDefault();
            if (next != null) cursor = next;
        }

        private void Take()
        {
            var token = cursor.Token;
            if (Modifiers.Contains(token))
            {
                if (!combination.Remove(token) && combination.Count < MaximumKeys) combination.Add(token);
                Highlight();
                return;
            }
            if (!combination.Contains(token) && combination.Count < MaximumKeys) combination.Add(token);
            Finish(Result());
        }

        private string Result()
        {
            return "key:" + string.Join("+", combination.ToArray());
        }

        public void Handle(PadEvent input)
        {
            if (IsOpen) handle(input);
        }

        public void Cancel()
        {
            Finish(null);
        }

        // A real keyboard works too.
        private void OnTextInput(object sender, TextCompositionEventArgs e)
        {
            if (!IsOpen || model == null) return;
            e.Handled = true;
            var typed = new string(e.Text.Where(c => !char.IsControl(c)).ToArray());
            if (typed.Length == 0) return;
            var caret = model.Caret;
            var value = model.Text.Insert(caret, typed);
            if (value.Length > model.Limit) return;
            model.Edit(value);
            for (var back = value.Length - caret - typed.Length; back > 0; back--) model.CursorLeft();
            keys.Render();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsOpen) return;
            if (e.Key == Key.Escape) Finish(null);
            else if (model == null) return;
            else if (e.Key == Key.Enter) Finish(model.Text);
            else if (e.Key == Key.Back) model.Backspace();
            else if (e.Key == Key.Left) model.CursorLeft();
            else if (e.Key == Key.Right) model.CursorRight();
            else if (e.Key == Key.Space) model.Space();
            else return;
            e.Handled = true;
            if (IsOpen) keys.Render();
        }

        private void Open(string heading, FrameworkElement body, Action<string> done)
        {
            title.Text = heading ?? string.Empty;
            content.Content = body;
            finished = done;
            view.Visibility = Visibility.Visible;
            view.Focus();
        }

        private void Finish(string result)
        {
            var done = finished;
            if (done == null) return;
            finished = null;
            content.Content = null;
            if (model != null) model.Forget();
            view.Visibility = Visibility.Collapsed;
            done(result);
        }
    }
}
