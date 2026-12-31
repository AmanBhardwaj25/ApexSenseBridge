using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The drawing with a row per control around it, each joined by a line.
    // The rows are the keyboard and controller way to every button.
    internal sealed class PadStage : Canvas
    {
        private sealed class Group
        {
            internal string[] Ids;
            internal double X, Y;
        }

        private static readonly Group[] Left =
        {
            G(150, 30, "L2"), G(128, 75, "L1"), G(127, 168, "L3"), G(75, 240, "M4"), G(63, 314, "M2"),
            G(214, 282, "DpadUp", "DpadLeft", "DpadRight", "DpadDown")
        };
        private static readonly Group[] Right =
        {
            G(450, 30, "R2"), G(472, 75, "R1"), G(488, 168, "Triangle", "Square", "Circle", "Cross"),
            G(525, 240, "M3"), G(537, 314, "M1"), G(397, 276, "R3")
        };

        private static Group G(double x, double y, params string[] ids) { return new Group { X = x, Y = y, Ids = ids }; }

        private readonly SetupText text;
        private readonly Func<string, ControlSummary> summary;
        private readonly PadDrawing drawing;
        private readonly Dictionary<string, Button> rows = new Dictionary<string, Button>();
        private ICollection<string> selected = new string[0];
        private ICollection<string> pressed = new string[0];

        internal event Action<string> Clicked;

        internal PadStage(SetupText text, Func<string, ControlSummary> summary)
        {
            this.text = text;
            this.summary = summary;
            drawing = new PadDrawing(false, text);
            drawing.Clicked += Raise;
            ClipToBounds = true;
            SizeChanged += (s, e) => Arrange(e.NewSize);
        }

        private void Raise(string source)
        {
            if (Clicked != null) Clicked(source);
        }

        internal void SetState(ICollection<string> selectedSources, ICollection<string> pressedSources)
        {
            selected = selectedSources ?? new string[0];
            pressed = pressedSources ?? new string[0];
            drawing.SetState(selected, pressed);
            foreach (var row in rows) Mark(row.Key, row.Value);
        }

        private void Mark(string source, Button row)
        {
            bool on = selected.Contains(source), down = pressed.Contains(source);
            SetupUi.Selected(row, on);
            if (down) row.BorderBrush = Brushes.White;
            else row.ClearValue(Control.BorderBrushProperty);
            // A dot marks a held button, whatever the colours.
            var dot = (TextBlock)((Panel)row.Content).Children[0];
            dot.Visibility = down ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(row, down ? "pressed" : on ? "selected" : string.Empty);
        }

        private Button Row(string source, double width, double height, bool two)
        {
            var value = summary(source);
            var more = value.More > 0 ? "  +" + value.More : string.Empty;
            var panel = new DockPanel();
            var dot = SetupUi.Text("\u25CF", 10, wrap: false);
            DockPanel.SetDock(dot, Dock.Right);
            panel.Children.Add(dot);
            var ink = value.Assigned ? "TextPrimary" : "TextSecondary";
            var action = SetupUi.Text(value.Text, two ? 12.5 : 12, ink, value.Assigned ? FontWeights.SemiBold : (FontWeight?)null, false);
            var name = SetupUi.Text(two ? text.SourceName(source) : text.ShortName(source), 11, "TextSecondary", wrap: false);
            TextBlock extra = more.Length > 0 ? SetupUi.Text(more, 11, "SetupWarn", wrap: false) : null;
            var line = new DockPanel();
            if (extra != null)
            {
                DockPanel.SetDock(extra, Dock.Right);
                line.Children.Add(extra);
            }
            if (two)
            {
                line.Children.Add(action);
                panel.Children.Add(SetupUi.Stack(name, line));
            }
            else
            {
                name.Width = 40;
                DockPanel.SetDock(name, Dock.Left);
                line.Children.Add(name);
                line.Children.Add(action);
                panel.Children.Add(line);
            }
            var row = SetupUi.Button(panel, () => Raise(source),
                text.SourceName(source) + ": " + value.Text + (value.More > 0 ? " +" + value.More : string.Empty));
            row.Width = width;
            row.Height = height;
            row.MinHeight = 0;
            row.Padding = new Thickness(6, 0, 4, 0);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.ToolTip = text.SourceName(source) + ": " + value.Text;
            row.Background = Brushes.Transparent;
            AutomationProperties.SetAutomationId(row, "row-" + source);
            rows[source] = row;
            return row;
        }

        private void Card(double x, double y, double width, double height)
        {
            var card = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(10), IsHitTestVisible = false };
            card.SetResourceReference(Border.BackgroundProperty, "SetupCard");
            SetLeft(card, x);
            SetTop(card, y);
            Children.Add(card);
        }

        private void Place(Button row, double x, double y)
        {
            SetLeft(row, x);
            SetTop(row, y);
            Children.Add(row);
        }

        private void Line(Point from, Point via, Point to)
        {
            Children.Add(new Polyline
            {
                Points = new PointCollection(new[] { from, via, to }),
                Stroke = SetupUi.Color("#8C7E98E0"),
                StrokeThickness = 1.2,
                IsHitTestVisible = false
            });
            var dot = new Ellipse { Width = 6, Height = 6, Fill = SetupUi.Color("#93B4FF"), IsHitTestVisible = false };
            SetLeft(dot, to.X - 3);
            SetTop(dot, to.Y - 3);
            Children.Add(dot);
        }

        private void Arrange(Size size)
        {
            Children.Clear();
            rows.Clear();
            double w = size.Width, h = size.Height;
            if (w < 200 || h < 200) return;
            bool narrow = w < 700;
            double cw = narrow ? Math.Min(146, w * .25) : Math.Min(196, w * .22), pad = 2, gap = narrow ? 8 : 16;
            double k = Math.Max(0.2, Math.Min(Math.Min((w - 2 * (cw + pad + gap)) / 540, (h - 150) / 440), 1.4));
            double ox = w / 2 - 300 * k, oy = Math.Max(62, (h - 440 * k) / 2);
            Func<double, double, Point> at = (x, y) => new Point(ox + x * k, oy + y * k);

            drawing.RenderTransform = new ScaleTransform(k, k);
            SetLeft(drawing, ox);
            SetTop(drawing, oy);
            Children.Add(drawing);

            double rowHeight = h < 420 ? 40 : 44, small = h < 420 ? 23 : 26;
            var cards = new List<Action>();
            foreach (var side in new[] { Left, Right })
            {
                bool left = side == Left;
                var heights = side.Select(g => g.Ids.Length > 1 ? g.Ids.Length * small + 6 : rowHeight).ToList();
                double total = heights.Sum();
                double space = Math.Max(3, Math.Min(34, (Math.Min(h - 8, 440 * k + 150) - total) / (side.Length - 1)));
                double y0 = Math.Max(2, Math.Min(h - total - space * (side.Length - 1) - 2,
                    oy + 220 * k - (total + space * (side.Length - 1)) / 2));
                double x0 = left ? pad : w - pad - cw;
                for (int i = 0; i < side.Length; i++)
                {
                    var group = side[i];
                    double height = heights[i], y = y0;
                    var edge = new Point(left ? x0 + cw : x0, y + height / 2);
                    Line(edge, new Point(edge.X + (left ? 8 : -8), edge.Y), at(group.X, group.Y));
                    cards.Add(() =>
                    {
                        Card(x0, y, cw, height);
                        for (int j = 0; j < group.Ids.Length; j++)
                            if (group.Ids.Length > 1)
                                Place(Row(group.Ids[j], cw, small, false), x0, y + 3 + j * small);
                            else Place(Row(group.Ids[0], cw, height, true), x0, y);
                    });
                    y0 += height + space;
                }
            }
            double tw = Math.Max(100, Math.Min(170, 220 * k));
            double top = Math.Max(2, oy - 54);
            foreach (var item in new[] { Tuple.Create("Create", w / 2 - tw - 4, 256.0), Tuple.Create("Options", w / 2 + 4, 344.0) })
            {
                var entry = item;
                Line(new Point(entry.Item2 + tw / 2, top + rowHeight), new Point(entry.Item2 + tw / 2, top + rowHeight + 6), at(entry.Item3, 168));
                cards.Add(() => { Card(entry.Item2, top, tw, rowHeight); Place(Row(entry.Item1, tw, rowHeight, true), entry.Item2, top); });
            }
            double bottom = Math.Min(h - rowHeight - 20, oy + 366 * k);
            Line(new Point(w / 2, bottom), new Point(w / 2, bottom - 6), at(300, 204));
            cards.Add(() => { Card(w / 2 - tw / 2, bottom, tw, rowHeight); Place(Row("PS", tw, rowHeight, true), w / 2 - tw / 2, bottom); });
            foreach (var card in cards) card();

            var note = SetupUi.Text(text.Get("Loc_Setup_DashedNote"), 11, "TextSecondary");
            note.TextAlignment = TextAlignment.Center;
            note.Width = Math.Max(120, w - 2 * cw - 24);
            SetLeft(note, (w - note.Width) / 2);
            SetTop(note, Math.Min(h - 16, bottom + rowHeight + 4));
            Children.Add(note);
            SetState(selected, pressed);
        }
    }
}
