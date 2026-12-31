using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The keys as drawn, over a game or inside our own views. Nothing in it takes focus.
    internal sealed class KeyboardView : Border
    {
        internal const double DesignWidth = 1280;

        private static readonly Brush Back = SetupUi.Color("#F2101522");
        private static readonly Brush Cap = SetupUi.Color("#FF2A3350");
        private static readonly Brush Chosen = SetupUi.Color("#FFFFD54A");
        private static readonly Brush Sticky = SetupUi.Color("#FF2563EB");
        private static readonly Brush Light = SetupUi.Color("#FFF4F6FB");
        private static readonly Brush Dark = SetupUi.Color("#FF10131A");
        private static readonly Brush Warning = SetupUi.Color("#FFFFB454");

        private readonly KeyboardModel model;
        private readonly Func<string, string> text;
        private readonly TextBlock preview = Block(28);
        private readonly TextBlock note = Block(24);
        private readonly TextBlock hint = Block(20);
        private readonly StackPanel keys = new StackPanel();

        internal Action<int, int> Clicked = (row, column) => { };
        // Which of the three speeds is in use.
        internal int Speed;

        internal KeyboardView(KeyboardModel model, Func<string, string> text)
        {
            this.model = model;
            this.text = text;
            Width = DesignWidth;
            Background = Back;
            Padding = new Thickness(14, 10, 14, 10);
            CornerRadius = new CornerRadius(12);
            Focusable = false;
            note.Foreground = Warning;
            note.Visibility = Visibility.Collapsed;
            hint.Opacity = 0.85;
            hint.Text = text(model.Editing ? "Loc_Keyboard_EditHint" : "Loc_Keyboard_Hint");
            var stack = new StackPanel();
            stack.Children.Add(preview);
            stack.Children.Add(note);
            stack.Children.Add(keys);
            stack.Children.Add(hint);
            Child = stack;
            Render();
        }

        private static TextBlock Block(double size)
        {
            return new TextBlock
            {
                FontSize = size, Foreground = Light, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 2, 0, 4)
            };
        }

        // A language key, or null to clear.
        internal void SetNote(string key)
        {
            note.Text = key == null ? string.Empty : text(key);
            note.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private string LabelOf(KeyDef key)
        {
            switch (key.Kind)
            {
                case KeyKind.Space: return text("Loc_Keyboard_Space");
                case KeyKind.Enter: return text(model.Editing ? "Loc_Keyboard_Done" : "Loc_Keyboard_Enter");
                case KeyKind.Hide: return text(model.Hidden ? "Loc_Keyboard_Show" : "Loc_Keyboard_Hide");
                case KeyKind.Move: return text("Loc_Keyboard_Move");
                case KeyKind.Speed: return text("Loc_Keyboard_Speed" + Speed);
                case KeyKind.Close: return text("Loc_Keyboard_Close");
                case KeyKind.Page: return key.Page == KeyboardPage.Keys ? text("Loc_Keyboard_Keys") : key.Label;
                default: return model.LabelOf(key);
            }
        }

        internal void Render()
        {
            // The end of a long text stays in view, with the cursor in it.
            var shown = model.Preview.Insert(model.Caret, "|");
            var start = Math.Max(0, Math.Min(model.Caret - 40, shown.Length - 70));
            preview.Text = shown.Substring(start, Math.Min(70, shown.Length - start));
            keys.Children.Clear();
            for (var r = 0; r < model.Rows.Count; r++)
            {
                var row = model.Rows[r];
                var grid = new Grid { Height = 56 };
                for (var c = 0; c < row.Count; c++)
                {
                    grid.ColumnDefinitions.Add(new ColumnDefinition
                    { Width = new GridLength(row[c].Width, GridUnitType.Star) });
                    var key = Draw(row[c], r == model.Row && c == model.Column);
                    int atRow = r, atColumn = c;
                    key.MouseLeftButtonUp += (s, e) =>
                    {
                        e.Handled = true;
                        Clicked(atRow, atColumn);
                    };
                    Grid.SetColumn(key, c);
                    grid.Children.Add(key);
                }
                keys.Children.Add(grid);
            }
        }

        private Border Draw(KeyDef key, bool chosen)
        {
            var sticky = key.Kind == KeyKind.Modifier ? model.StickyState(key.Label) : 0;
            var label = new TextBlock
            {
                Text = LabelOf(key), FontSize = key.Kind == KeyKind.Char ? 28 : 22,
                Foreground = chosen ? Dark : Light, FontWeight = chosen ? FontWeights.Bold : FontWeights.Normal,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                // Locked until pressed again.
                TextDecorations = sticky == 2 ? TextDecorations.Underline : null
            };
            return new Border
            {
                Child = label, Margin = new Thickness(3), CornerRadius = new CornerRadius(6),
                Background = chosen ? Chosen : sticky > 0 ? Sticky : Cap, Cursor = Cursors.Hand, Focusable = false
            };
        }
    }
}
