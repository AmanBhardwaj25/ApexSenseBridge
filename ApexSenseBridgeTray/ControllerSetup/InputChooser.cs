using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // A full keyboard, a mouse and the controller. It only says what was
    // clicked and lights what it is told to, so a macro editor can use it too.
    internal sealed class InputChooser : UserControl
    {
        private const double Unit = 42;
        private const double BottomHeight = 262;

        internal event Action<InputChoice> InputChosen;

        private readonly Dictionary<string, Button> keys = new Dictionary<string, Button>();
        private readonly Dictionary<string, Button> mouse = new Dictionary<string, Button>();
        private readonly PadDrawing pad;

        internal InputChooser(SetupText text)
        {
            var root = new StackPanel { Width = KeyboardLayout.Width * Unit };

            var board = new Canvas { Width = KeyboardLayout.Width * Unit, Height = KeyboardLayout.Height * Unit };
            foreach (var cap in KeyboardLayout.Keys)
            {
                var key = cap;
                var label = new TextBlock
                {
                    Text = key.Label,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = key.Glyph ? 16 : key.Label.Length > 3 ? 12 : 14
                };
                if (key.Glyph) label.FontFamily = new FontFamily("Segoe MDL2 Assets");
                var button = SetupUi.Button(label, () => Choose(InputKind.Key, key.Token), text.KeyName(key.Token));
                button.Padding = new Thickness(1);
                button.Width = key.W * Unit - 3;
                button.Height = key.H * Unit - 3;
                button.MinWidth = button.MinHeight = 0;
                button.ToolTip = text.KeyName(key.Token);
                Canvas.SetLeft(button, key.X * Unit);
                Canvas.SetTop(button, key.Y * Unit);
                board.Children.Add(button);
                keys[key.Token] = button;
            }
            root.Children.Add(board);

            var bottom = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            bottom.Children.Add(Section(text.Get("Loc_Setup_MouseTitle"), BuildMouse(text), 260));
            pad = new PadDrawing(true, text);
            pad.MakeFocusable();
            pad.Clicked += source => Choose(InputKind.Pad, source);
            var viewbox = new Viewbox { Child = pad, Height = BottomHeight - 20 };
            var controller = Section(text.Format("Loc_Setup_ControllerTitle",
                Models.ControllerTypes.DisplayName(text.ControllerType)), viewbox, 460);
            controller.Margin = new Thickness(60, 0, 0, 0);
            bottom.Children.Add(controller);
            root.Children.Add(bottom);

            Content = new Viewbox { Child = root, Stretch = Stretch.Uniform };
        }

        private static StackPanel Section(string title, UIElement content, double width)
        {
            var panel = SetupUi.Stack(SetupUi.Text(title, 14, "TextSecondary", FontWeights.SemiBold), content);
            panel.Width = width;
            ((TextBlock)panel.Children[0]).HorizontalAlignment = HorizontalAlignment.Center;
            return panel;
        }

        private Canvas BuildMouse(SetupText text)
        {
            var canvas = new Canvas { Width = 260, Height = BottomHeight - 20 };
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse("M70 70C70 26 98 6 140 6C182 6 210 26 210 70L210 130C210 176 180 198 140 198C100 198 70 176 70 130Z"),
                Fill = SetupUi.Color("#1C2C5C"),
                Stroke = SetupUi.Color("#6781C9"),
                StrokeThickness = 2
            });
            Action<InputKind, string, string, double, double, double, double> add = (kind, token, cap, x, y, w, h) =>
            {
                var name = text.Get((kind == InputKind.Mouse ? "Loc_Setup_Mouse_" : "Loc_Setup_Wheel_") + token);
                var button = SetupUi.Button(cap, () => Choose(kind, token), name);
                button.Padding = new Thickness(0);
                button.MinWidth = button.MinHeight = 0;
                button.Width = w;
                button.Height = h;
                button.FontSize = 13;
                button.ToolTip = name;
                Canvas.SetLeft(button, x);
                Canvas.SetTop(button, y);
                canvas.Children.Add(button);
                mouse[kind + ":" + token] = button;
            };
            add(InputKind.Mouse, "left", "L", 76, 24, 40, 70);
            add(InputKind.Mouse, "right", "R", 164, 24, 40, 70);
            add(InputKind.Wheel, "up", "\u25B2", 126, 14, 28, 26);
            add(InputKind.Mouse, "middle", "M", 126, 44, 28, 40);
            add(InputKind.Wheel, "down", "\u25BC", 126, 88, 28, 26);
            add(InputKind.Wheel, "left", "\u25C0", 92, 100, 28, 26);
            add(InputKind.Wheel, "right", "\u25B6", 160, 100, 28, 26);
            add(InputKind.Mouse, "x2", "5 \u2191", 20, 82, 48, 30);
            add(InputKind.Mouse, "x1", "4 \u2193", 20, 116, 48, 30);
            return canvas;
        }

        private void Choose(InputKind kind, string token)
        {
            var handler = InputChosen;
            if (handler != null) handler(new InputChoice(kind, token));
        }

        internal void SetLit(Func<InputChoice, bool> lit)
        {
            foreach (var key in keys)
                SetupUi.Selected(key.Value, lit(new InputChoice(InputKind.Key, key.Key)));
            foreach (var item in mouse)
            {
                var parts = item.Key.Split(':');
                SetupUi.Selected(item.Value,
                    lit(new InputChoice((InputKind)Enum.Parse(typeof(InputKind), parts[0]), parts[1])));
            }
            var chosen = new HashSet<string>();
            foreach (var source in pad.Sources)
                if (lit(new InputChoice(InputKind.Pad, source))) chosen.Add(source);
            pad.SetState(chosen, null);
        }
    }
}
