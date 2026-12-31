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
    // The APEX 4 seen from the front, 600 by 440 units, with the four back
    // buttons dashed where the fingers find them.
    internal sealed class PadDrawing : Canvas
    {
        private const string Body = "M300 100C262 100 244 96 222 84C192 70 140 70 110 92C78 118 56 186 40 262C24 338 18 402 54 420C90 437 122 404 148 366C168 336 188 320 220 320L380 320C412 320 432 336 452 366C478 404 510 437 546 420C582 402 576 338 560 262C544 186 522 118 490 92C460 70 408 70 378 84C356 96 338 100 300 100Z";
        private const string Trigger = "M134 72C132 36 148 16 172 16C194 16 206 32 206 70C184 62 156 62 134 72Z";
        private const string Bumper = "M108 94C112 66 150 56 190 62C212 65 228 73 236 85L232 95C196 80 144 79 108 94Z";
        private const string Arrow = "M217 214q0-4 4-4h14q4 0 4 4v25l-11 11-11-11z";

        private static readonly Brush Stroke = SetupUi.Color("#7891D6");
        private static readonly Brush Surface = SetupUi.Color("#23356C");
        private static readonly Brush SelectedFill = SetupUi.Color("#1E6FE8");
        private static readonly Brush PressedFill = SetupUi.Color("#F4F6FB");
        private static readonly Brush PressedInk = SetupUi.Color("#081128");
        private static readonly Brush FocusStroke = SetupUi.Color("#FCD34D");

        private sealed class Part
        {
            internal Button Button;
            internal readonly List<Shape> Shapes = new List<Shape>();
            internal readonly List<Brush> Fills = new List<Brush>();
            internal readonly List<Brush> Strokes = new List<Brush>();
            internal readonly List<double> Widths = new List<double>();
            internal readonly List<TextBlock> Labels = new List<TextBlock>();
            internal readonly List<Brush> Inks = new List<Brush>();
        }

        private readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();
        // A control was clicked.
        internal event Action<string> Clicked;

        // output: the virtual controller of this type, without the back buttons.
        internal PadDrawing(bool output, SetupText text)
        {
            Width = 600;
            Height = 440;
            bool playStation = output && text.ControllerType != ControllerTypes.Xbox;

            Shoulder("L2", Trigger, false, text, playStation ? "L2" : "LT", 169, 39);
            Shoulder("R2", Trigger, true, text, playStation ? "R2" : "RT", 431, 39);
            Decor(Body, "#66030716", null, 0, 9);
            Decor(Body, "#1C2C5C", "#6781C9", 2, 0);
            Decor("M110 108C84 140 68 198 56 262C45 320 38 384 56 401C76 419 106 392 130 357C146 332 162 315 182 307C142 290 126 232 128 196C129 164 126 128 110 108Z", "#800D1839", null, 0, 0);
            Decor("M490 108C516 140 532 198 544 262C555 320 562 384 544 401C524 419 494 392 470 357C454 332 438 315 418 307C458 290 474 232 472 196C471 164 474 128 490 108Z", "#800D1839", null, 0, 0);
            if (!output)
            {
                Decor("M270 125q0-7 7-7h46q7 0 7 7v22q0 7-7 7h-46q-7 0-7-7z", "#070D24", "#4A62A6", 1, 0);
                Label(this, "APEX 4", 300, 136, 11, SetupUi.Color("#93B4FF"));
            }
            Shoulder("L1", Bumper, false, text, playStation ? "L1" : "LB", 172, 74);
            Shoulder("R1", Bumper, true, text, playStation ? "R1" : "RB", 428, 74);

            Stick("L3", 166, 168, playStation ? "L3" : "LS", text);
            Stick("R3", 372, 250, playStation ? "R3" : "RS", text);

            Circle(this, 228, 250, 43, SetupUi.Color("#0A1230"), SetupUi.Color("#4A62A6"), 1);
            foreach (var pair in new[] { Tuple.Create("DpadUp", 0), Tuple.Create("DpadRight", 90),
                Tuple.Create("DpadDown", 180), Tuple.Create("DpadLeft", 270) })
            {
                var centre = Rotated(new Point(228, 228), pair.Item2, new Point(228, 250));
                var part = Add(pair.Item1, text, output, new Rect(centre.X - 15, centre.Y - 17, 30, 34));
                var canvas = (Canvas)part.Button.Content;
                Shape(part, canvas, Geometry.Parse(Arrow), SetupUi.Color("#30447F"), Stroke, 1.2)
                    .RenderTransform = new RotateTransform(pair.Item2, 228, 250);
                var mark = Shape(part, canvas, Geometry.Parse("M223 224l5-6 5 6z"), Brushes.White, null, 0);
                mark.RenderTransform = new RotateTransform(pair.Item2, 228, 250);
            }

            Circle(this, 434, 168, 55, SetupUi.Color("#B30E1A40"), null, 0);
            Face("Triangle", 434, 134, playStation ? "\u25B3" : "Y", "#FCD34D", text, output);
            Face("Square", 400, 168, playStation ? "\u25A1" : "X", "#7DB2FF", text, output);
            Face("Circle", 468, 168, playStation ? "\u25CB" : "B", "#FF8A8A", text, output);
            Face("Cross", 434, 202, playStation ? "\u2715" : "A", "#6EE7B7", text, output);

            Small("Create", 256, 178, 12, "M251 174h7v6h-7zM255 180v3h7v-6h-4", text, output);
            Small("Options", 344, 178, 12, "M339 174h10M339 178h10M339 182h10", text, output);
            Small("PS", 300, output ? 210 : 190, 15, output
                ? "M293 210l7-7 7 7M295 209v8h10v-8" : "M293 190l7-7 7 7M295 189v8h10v-8", text, output);

            if (output)
            {
                if (playStation)
                {
                    Pill("TouchpadClick", new Rect(262, 116, 76, 42), text.Get("Loc_Setup_Touchpad"), text);
                    if (text.ControllerType == ControllerTypes.DualSense)
                        Pill("Mute", new Rect(276, 232, 48, 24), text.Get("Loc_Setup_Output_Mute"), text);
                }
            }
            else
            {
                Back("M4", 94, 240, 16, "#9DB4F5", text);
                Back("M2", 82, 314, 12, "#9DB4F5", text);
                Back("M3", 506, 240, -16, text.ModeButton == "M3" ? "#FCD34D" : "#9DB4F5", text);
                Back("M1", 518, 314, -12, "#9DB4F5", text);
            }
        }

        internal IEnumerable<string> Sources { get { return parts.Keys; } }

        internal Button this[string source] { get { return parts[source].Button; } }

        // Where a control sits, in drawing units.
        internal Point Centre(string source)
        {
            var button = parts[source].Button;
            return new Point(GetLeft(button) + button.Width / 2, GetTop(button) + button.Height / 2);
        }

        private ICollection<string> lastSelected, lastPressed;

        // For the picker, where the controls are reached with the keyboard too.
        internal void MakeFocusable()
        {
            foreach (var part in parts.Values)
            {
                part.Button.Focusable = true;
                part.Button.FocusVisualStyle = null;
                part.Button.IsKeyboardFocusedChanged += (s, e) => SetState(lastSelected, lastPressed);
            }
        }

        // Selected: filled and thickly outlined. Pressed: turned white.
        internal void SetState(ICollection<string> selected, ICollection<string> pressed)
        {
            lastSelected = selected;
            lastPressed = pressed;
            foreach (var item in parts)
            {
                bool focused = item.Value.Button.IsKeyboardFocused;
                bool on = selected != null && selected.Contains(item.Key);
                bool down = pressed != null && pressed.Contains(item.Key);
                var part = item.Value;
                for (int i = 0; i < part.Shapes.Count; i++)
                {
                    var shape = part.Shapes[i];
                    bool mark = part.Fills[i] == Brushes.White;
                    shape.Fill = down ? (mark ? PressedInk : PressedFill) : on && !mark ? SelectedFill : part.Fills[i];
                    shape.Stroke = focused && !mark ? FocusStroke : on ? Brushes.White : down ? PressedInk : part.Strokes[i];
                    shape.StrokeThickness = focused && !mark ? 5 : on && part.Strokes[i] != null ? 3.5 : part.Widths[i];
                }
                for (int i = 0; i < part.Labels.Count; i++)
                    part.Labels[i].Foreground = down ? PressedInk : on ? Brushes.White : part.Inks[i];
                AutomationProperties.SetItemStatus(part.Button, down ? "pressed" : on ? "selected" : string.Empty);
            }
        }

        private static Point Rotated(Point point, double degrees, Point about)
        {
            var matrix = Matrix.Identity;
            matrix.RotateAt(degrees, about.X, about.Y);
            return matrix.Transform(point);
        }

        // A button over the given rectangle whose content uses drawing units.
        private Part Add(string source, SetupText text, bool output, Rect bounds)
        {
            var canvas = new Canvas
            {
                Width = bounds.Width,
                Height = bounds.Height,
                RenderTransform = new TranslateTransform(-bounds.X, -bounds.Y)
            };
            var name = source == "Mute" || output ? text.OutputName(source) : text.SourceName(source);
            var button = new Button
            {
                Content = canvas,
                Width = bounds.Width,
                Height = bounds.Height,
                Focusable = false,
                ToolTip = name,
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = Bare()
            };
            AutomationProperties.SetName(button, name);
            button.Click += (s, e) => { if (Clicked != null) Clicked(source); };
            SetLeft(button, bounds.X);
            SetTop(button, bounds.Y);
            Children.Add(button);
            var part = new Part { Button = button };
            parts[source] = part;
            return part;
        }

        private static ControlTemplate bare;

        // Only what is drawn can be hit.
        private static ControlTemplate Bare()
        {
            if (bare == null)
                bare = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
                };
            return bare;
        }

        private static Shape Shape(Part part, Canvas canvas, Geometry geometry, Brush fill, Brush stroke, double width)
        {
            var path = new Path
            {
                Data = geometry,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = width,
                StrokeLineJoin = PenLineJoin.Round
            };
            canvas.Children.Add(path);
            part.Shapes.Add(path);
            part.Fills.Add(fill);
            part.Strokes.Add(stroke);
            part.Widths.Add(width);
            return path;
        }

        private static TextBlock Label(Canvas canvas, string text, double x, double y, double size, Brush ink)
        {
            var label = new TextBlock
            {
                Text = text,
                Width = 80,
                TextAlignment = TextAlignment.Center,
                FontSize = size,
                FontWeight = FontWeights.Bold,
                Foreground = ink,
                IsHitTestVisible = false
            };
            SetLeft(label, x - 40);
            SetTop(label, y - size * 0.67);
            canvas.Children.Add(label);
            return label;
        }

        private static void Ink(Part part, string text, double x, double y, double size, Brush ink)
        {
            var label = Label((Canvas)part.Button.Content, text, x, y, size, ink);
            label.IsHitTestVisible = true;
            part.Labels.Add(label);
            part.Inks.Add(ink);
        }

        private void Decor(string data, string fill, string stroke, double width, double down)
        {
            var path = new Path
            {
                Data = Geometry.Parse(data),
                Fill = SetupUi.Color(fill),
                Stroke = stroke == null ? null : SetupUi.Color(stroke),
                StrokeThickness = width,
                IsHitTestVisible = false
            };
            SetTop(path, down);
            Children.Add(path);
        }

        private static void Circle(Canvas canvas, double x, double y, double r, Brush fill, Brush stroke, double width)
        {
            canvas.Children.Add(new Path
            {
                Data = new EllipseGeometry(new Point(x, y), r, r),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = width,
                IsHitTestVisible = false
            });
        }

        private void Shoulder(string source, string data, bool mirrored, SetupText text, string cap, double x, double y)
        {
            var geometry = Geometry.Parse(data).Clone();
            if (mirrored) geometry.Transform = new MatrixTransform(-1, 0, 0, 1, 600, 0);
            var flat = geometry.GetFlattenedPathGeometry();
            var bounds = flat.Bounds;
            var part = Add(source, text, false, new Rect(bounds.X - 2, bounds.Y - 2, bounds.Width + 4, bounds.Height + 4));
            Shape(part, (Canvas)part.Button.Content, geometry, SetupUi.Color("#2F437F"), Stroke, 1.5);
            Ink(part, cap, x, y, 14, Brushes.White);
        }

        private void Stick(string source, double x, double y, string cap, SetupText text)
        {
            Circle(this, x, y, 42, SetupUi.Color("#0A1230"), SetupUi.Color("#4A62A6"), 1);
            Circle(this, x, y + 4, 31, SetupUi.Color("#040918"), null, 0);
            var part = Add(source, text, false, new Rect(x - 33, y - 33, 66, 66));
            var canvas = (Canvas)part.Button.Content;
            Shape(part, canvas, new EllipseGeometry(new Point(x, y), 31, 31), SetupUi.Color("#2A3D77"), Stroke, 1.5);
            Shape(part, canvas, new EllipseGeometry(new Point(x, y), 21, 21), SetupUi.Color("#1F2F63"), null, 0);
            Ink(part, cap, x, y, 12, SetupUi.Color("#C9D5F5"));
        }

        private void Face(string source, double x, double y, string cap, string ink, SetupText text, bool output)
        {
            Circle(this, x, y + 3, 17, SetupUi.Color("#040918"), null, 0);
            var part = Add(source, text, output, new Rect(x - 18, y - 18, 36, 36));
            Shape(part, (Canvas)part.Button.Content, new EllipseGeometry(new Point(x, y), 17, 17), Surface, Stroke, 1.5);
            Ink(part, cap, x, y, 17, SetupUi.Color(ink));
        }

        private void Small(string source, double x, double y, double r, string icon, SetupText text, bool output)
        {
            var part = Add(source, text, output, new Rect(x - r - 2, y - r - 2, 2 * r + 4, 2 * r + 4));
            var canvas = (Canvas)part.Button.Content;
            Shape(part, canvas, new EllipseGeometry(new Point(x, y), r, r), Surface, Stroke, 1.5);
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(icon),
                Stroke = SetupUi.Color("#C9D5F5"),
                StrokeThickness = 1.8,
                IsHitTestVisible = false
            });
        }

        private void Pill(string source, Rect area, string cap, SetupText text)
        {
            var part = Add(source, text, true, area);
            Shape(part, (Canvas)part.Button.Content, new RectangleGeometry(area, 7, 7), Surface, Stroke, 1.5);
            Ink(part, cap, area.X + area.Width / 2, area.Y + area.Height / 2, 10, Brushes.White);
        }

        private void Back(string source, double x, double y, double angle, string stroke, SetupText text)
        {
            var geometry = new RectangleGeometry(new Rect(x - 19, y - 30, 38, 60), 17, 17)
            { Transform = new RotateTransform(angle, x, y) };
            var part = Add(source, text, false, new Rect(x - 28, y - 34, 56, 68));
            var shape = Shape(part, (Canvas)part.Button.Content, geometry, SetupUi.Color("#8C0A1230"), SetupUi.Color(stroke), 1.8);
            shape.StrokeDashArray = new DoubleCollection(new[] { 3.0, 2.0 });
            Ink(part, source, x, y, 13, SetupUi.Color(stroke == "#FCD34D" ? stroke : "#FFFFFF"));
        }
    }
}
