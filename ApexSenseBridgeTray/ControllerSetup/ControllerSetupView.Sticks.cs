using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Sticks, triggers and gyro.
    internal sealed partial class ControllerSetupView
    {
        private const double Plot = 250;
        private static readonly string[] Analog = { "L3", "R3", "L2", "R2" };

        private sealed class StickPage
        {
            internal Polyline Curve, Response;
            internal readonly List<Thumb> Points = new List<Thumb>();
            internal Ellipse Raw, Tuned;
            internal Rectangle RawBar, TunedBar;
            internal TextBlock Live;
            internal TextBlock Problem;
        }

        private StickPage sticks;
        private string analog = "L3";
        // The curve point the controller is moving.
        private int adjusting = -1;

        private bool IsTrigger { get { return analog == "L2" || analog == "R2"; } }
        private int Side { get { return analog == "L3" || analog == "L2" ? 0 : 1; } }

        private StickTuning Stick(RemapProfile p) { return Side == 0 ? p.LeftStick : p.RightStick; }
        private TriggerTuning Trigger(RemapProfile p) { return Side == 0 ? p.LeftTrigger : p.RightTrigger; }
        private List<int> Curve(RemapProfile p) { return IsTrigger ? Trigger(p).Curve : Stick(p).Curve; }

        private void SetCurve(List<int> curve)
        {
            Draft(p => TuningFields.SetCurve(p, analog, curve));
            DrawCurve();
        }

        private string AnalogName(string source)
        {
            return source == "L3" ? text.Get("Loc_Setup_LeftStick") : source == "R3" ? text.Get("Loc_Setup_RightStick")
                : text.ShortName(source);
        }

        private void BuildSticks()
        {
            sticks = new StickPage();
            adjusting = -1;
            if (Mouse && IsTrigger) analog = "L3";
            var panel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            panel.Children.Add(SetupUi.Text(text.Get("Loc_Setup_Section_Sticks"), 18, weight: FontWeights.SemiBold));

            var choose = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
            foreach (var source in Analog)
            {
                if (Mouse && (source == "L2" || source == "R2")) continue;
                var value = source;
                var button = Id(SetupUi.Button(AnalogName(source), () =>
                {
                    FlushPending();
                    analog = value;
                    error = null;
                    Render();
                }), "analog-" + source);
                button.Margin = new Thickness(0, 0, 6, 4);
                SetupUi.Selected(button, source == analog);
                choose.Children.Add(button);
            }
            var reset = Id(SetupUi.Button(text.Format("Loc_Setup_Reset", AnalogName(analog)), () =>
            {
                if (Mouse) Commit(ResetMouseStick);
                else Commit(p => TuningFields.Reset(p, analog));
                Reload();
                Render();
            }), "reset");
            reset.Margin = new Thickness(12, 0, 0, 4);
            choose.Children.Add(reset);
            panel.Children.Add(choose);
            var origin = Origin((IsTrigger ? "trigger:" : "stick:") + (Side == 0 ? "left" : "right"), AnalogName(analog));
            if (origin != null) panel.Children.Add(origin);
            if (!Mouse)
                panel.Children.Add(SetupUi.Text(text.Get("Loc_Setup_SpaceStationSticks"), 11.5, "TextSecondary"));
            sticks.Problem = SetupUi.Text(error ?? string.Empty, 12, "SetupError");
            panel.Children.Add(sticks.Problem);

            var columns = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Plot + 74) });
            columns.ColumnDefinitions.Add(new ColumnDefinition());
            var left = SetupUi.Stack(GraphCard(), LiveCard());
            columns.Children.Add(left);
            var right = SettingsColumn();
            right.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(right, 1);
            columns.Children.Add(right);
            panel.Children.Add(columns);
            page.Content = SetupUi.Scroll(panel);
            DrawCurve();
            if (lastInput != null) UpdateLive(lastInput);
        }

        private Border GraphCard()
        {
            var canvas = new Canvas { Width = Plot, Height = Plot, Background = SetupUi.Color("#0A1230"), Margin = new Thickness(8) };
            for (int i = 1; i < 4; i++)
            {
                canvas.Children.Add(new Line { X1 = i * Plot / 4, X2 = i * Plot / 4, Y2 = Plot, Stroke = SetupUi.Color("#22304F") });
                canvas.Children.Add(new Line { Y1 = i * Plot / 4, Y2 = i * Plot / 4, X2 = Plot, Stroke = SetupUi.Color("#22304F") });
            }
            canvas.Children.Add(new Line
            { Y1 = Plot, X2 = Plot, Stroke = SetupUi.Color("#607E98E0"), StrokeDashArray = new DoubleCollection(new[] { 3.0, 4.0 }) });
            sticks.Response = new Polyline
            { Stroke = SetupUi.Color("#6EE7B7"), StrokeThickness = 2, StrokeDashArray = new DoubleCollection(new[] { 4.0, 2.0 }) };
            sticks.Curve = new Polyline { Stroke = SetupUi.Color("#3B82F6"), StrokeThickness = 3 };
            canvas.Children.Add(sticks.Curve);
            canvas.Children.Add(sticks.Response);
            var bare = new ControlTemplate(typeof(Thumb));
            var ring = new FrameworkElementFactory(typeof(Border), "Ring");
            ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            ring.SetValue(Border.BackgroundProperty, SetupUi.Color("#1E6FE8"));
            ring.SetValue(Border.BorderBrushProperty, Brushes.White);
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            bare.VisualTree = ring;
            var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            focused.Setters.Add(new Setter(Border.BackgroundProperty, SetupUi.Color("#FCD34D"), "Ring"));
            focused.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(4), "Ring"));
            bare.Triggers.Add(focused);
            for (int i = 0; i < 4; i++)
            {
                var index = i;
                var thumb = Id(new Thumb
                { Width = 18, Height = 18, Template = bare, Focusable = true, FocusVisualStyle = null, Cursor = Cursors.SizeAll },
                    "point" + i);
                thumb.DragStarted += (s, e) => { thumb.Focus(); debouncer.Held = true; };
                thumb.DragDelta += (s, e) =>
                {
                    var curve = Curve(profile);
                    var x = Canvas.GetLeft(thumb) + 9 + e.HorizontalChange;
                    var y = Canvas.GetTop(thumb) + 9 + e.VerticalChange;
                    SetCurve(CurveMath.Move(curve, index, (int)Math.Round(x / Plot * 100), (int)Math.Round((1 - y / Plot) * 100)));
                };
                thumb.DragCompleted += (s, e) =>
                {
                    debouncer.Held = false;
                    FlushPending();
                };
                thumb.PreviewKeyDown += (s, e) =>
                {
                    int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 5 : 1;
                    var key = e.Key;
                    if (key != Key.Left && key != Key.Right && key != Key.Up && key != Key.Down) return;
                    Nudge(index, key == Key.Left ? -step : key == Key.Right ? step : 0,
                        key == Key.Up ? step : key == Key.Down ? -step : 0);
                    e.Handled = true;
                };
                sticks.Points.Add(thumb);
                canvas.Children.Add(thumb);
            }
            AutomationProperties.SetName(canvas, text.Get("Loc_Setup_Graph"));

            var presets = new WrapPanel { Margin = new Thickness(4, 2, 0, 0) };
            foreach (var preset in CurveMath.Presets)
            {
                var value = preset.Value;
                var button = Id(SetupUi.Button(text.Get(preset.Key), () =>
                {
                    SetCurve(CurveMath.Preset(value));
                    FlushPending();
                }), preset.Key);
                button.Margin = new Thickness(0, 0, 6, 4);
                button.Padding = new Thickness(9, 2, 9, 2);
                presets.Children.Add(button);
            }
            var axisY = SetupUi.Text(text.Get("Loc_Setup_AxisOut"), 11, "TextSecondary");
            var axisX = SetupUi.Text(text.Get("Loc_Setup_AxisIn"), 11, "TextSecondary");
            axisX.HorizontalAlignment = HorizontalAlignment.Right;
            var legend = SetupUi.Text("\u2501 " + text.Get("Loc_Setup_LegendCurve") + "    \u254C " +
                text.Get("Loc_Setup_LegendResult"), 11, "TextSecondary");
            return SetupUi.Card(SetupUi.Stack(axisY, canvas, axisX, legend,
                SetupUi.Text(text.Get("Loc_Setup_PointsHint"), 11, "TextSecondary"), presets), 8);
        }

        private void Nudge(int index, int dx, int dy)
        {
            var curve = Curve(profile);
            SetCurve(CurveMath.Move(curve, index, curve[index * 2] + dx, curve[index * 2 + 1] + dy));
        }

        private int FocusedPoint()
        {
            var thumb = Keyboard.FocusedElement as Thumb;
            return sticks != null && thumb != null ? sticks.Points.IndexOf(thumb) : -1;
        }

        // A on a point lets the directions move it; A or B ends that.
        private bool ToggleCurveAdjust()
        {
            var point = FocusedPoint();
            if (point < 0) return false;
            adjusting = adjusting == point ? -1 : point;
            if (adjusting < 0) FlushPending();
            return true;
        }

        private bool StopCurveAdjust()
        {
            if (adjusting < 0) return false;
            adjusting = -1;
            FlushPending();
            return true;
        }

        private bool MoveCurvePoint(FocusNavigationDirection direction)
        {
            var point = FocusedPoint();
            if (point < 0 || point != adjusting) return false;
            Nudge(point, direction == FocusNavigationDirection.Left ? -2 : direction == FocusNavigationDirection.Right ? 2 : 0,
                direction == FocusNavigationDirection.Up ? 2 : direction == FocusNavigationDirection.Down ? -2 : 0);
            return true;
        }

        private void DrawCurve()
        {
            if (sticks == null) return;
            var curve = Curve(profile);
            var points = new PointCollection { new Point(0, Plot) };
            for (int i = 0; i < 4; i++)
            {
                var point = new Point(curve[i * 2] / 100.0 * Plot, (1 - curve[i * 2 + 1] / 100.0) * Plot);
                points.Add(point);
                Canvas.SetLeft(sticks.Points[i], point.X - 9);
                Canvas.SetTop(sticks.Points[i], point.Y - 9);
                AutomationProperties.SetName(sticks.Points[i],
                    text.Format("Loc_Setup_Point", i + 1, curve[i * 2], curve[i * 2 + 1]));
                sticks.Points[i].ToolTip = curve[i * 2] + "%, " + curve[i * 2 + 1] + "%";
            }
            points.Add(new Point(Plot, 0));
            sticks.Curve.Points = points;
            var response = new PointCollection();
            for (int n = 0; n <= 100; n++)
            {
                var travel = n / 100.0;
                var value = IsTrigger ? CurveMath.Trigger(Trigger(profile), travel) : CurveMath.Stick(Stick(profile), travel);
                response.Add(new Point(travel * Plot, (1 - value) * Plot));
            }
            sticks.Response.Points = response;
        }

        private Border LiveCard()
        {
            var canvas = new Canvas { Width = 120, Height = 120 };
            if (IsTrigger)
            {
                Func<double, string, Rectangle> bar = (left, colour) =>
                {
                    var track = new Rectangle { Width = 26, Height = 120, Fill = SetupUi.Color("#0A1230"), Stroke = SetupUi.Color("#4A62A6") };
                    Canvas.SetLeft(track, left);
                    canvas.Children.Add(track);
                    var fill = new Rectangle { Width = 22, Height = 0, Fill = SetupUi.Color(colour) };
                    Canvas.SetLeft(fill, left + 2);
                    Canvas.SetBottom(fill, 2);
                    canvas.Children.Add(fill);
                    return fill;
                };
                sticks.RawBar = bar(24, "#94A3B8");
                sticks.TunedBar = bar(70, "#3B82F6");
            }
            else
            {
                canvas.Children.Add(new Ellipse { Width = 120, Height = 120, Fill = SetupUi.Color("#0A1230"), Stroke = SetupUi.Color("#4A62A6") });
                canvas.Children.Add(new Line { X1 = 60, X2 = 60, Y1 = 4, Y2 = 116, Stroke = SetupUi.Color("#22304F") });
                canvas.Children.Add(new Line { X1 = 4, X2 = 116, Y1 = 60, Y2 = 60, Stroke = SetupUi.Color("#22304F") });
                // A ring for the stick as read, a dot for what the game gets.
                sticks.Raw = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2 };
                sticks.Tuned = new Ellipse { Width = 8, Height = 8, Fill = SetupUi.Color("#3B82F6") };
                canvas.Children.Add(sticks.Raw);
                canvas.Children.Add(sticks.Tuned);
                Position(sticks.Raw, 128, 128);
                Position(sticks.Tuned, 128, 128);
            }
            sticks.Live = SetupUi.Text(text.Get("Loc_Setup_LiveNeedsBridge"), 11.5, "TextSecondary");
            var row = new DockPanel();
            DockPanel.SetDock(canvas, Dock.Left);
            row.Children.Add(canvas);
            sticks.Live.Margin = new Thickness(12, 0, 0, 0);
            row.Children.Add(sticks.Live);
            var card = SetupUi.Card(SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_LiveTitle"), 12, weight: FontWeights.SemiBold),
                SetupUi.At(row, 0, 6)), 10);
            card.Margin = new Thickness(0, 10, 0, 0);
            return card;
        }

        private static void Position(Ellipse dot, byte x, byte y)
        {
            Canvas.SetLeft(dot, x / 255.0 * 120 - dot.Width / 2);
            Canvas.SetTop(dot, y / 255.0 * 120 - dot.Height / 2);
        }

        private void UpdateLive(MappingInput input)
        {
            if (sticks == null || input.Raw == null) return;
            if (IsTrigger)
            {
                int raw = input.Raw[4 + Side], tuned = input.Tuned[4 + Side];
                sticks.RawBar.Height = raw / 255.0 * 116;
                sticks.TunedBar.Height = tuned / 255.0 * 116;
                sticks.Live.Text = text.Format("Loc_Setup_LiveValues", raw * 100 / 255 + "%", tuned * 100 / 255 + "%");
            }
            else
            {
                int x = Side * 2;
                Position(sticks.Raw, input.Raw[x], input.Raw[x + 1]);
                Position(sticks.Tuned, input.Tuned[x], input.Tuned[x + 1]);
                Func<byte[], string> pair = v => Axis(v[x]) + ", " + Axis(v[x + 1]);
                sticks.Live.Text = text.Format("Loc_Setup_LiveValues", pair(input.Raw), pair(input.Tuned));
            }
        }

        private static string Axis(byte value)
        {
            return ((value - 128) * 100 / 127).ToString(CultureInfo.CurrentCulture) + "%";
        }

        private FrameworkElement Slider(string key, string name, int value, int minimum, int maximum, string unit,
            Func<RemapProfile, int, int> set, Action changed = null)
        {
            var shown = SetupUi.Text(value + unit, 12.5, weight: FontWeights.SemiBold, wrap: false);
            var slider = Id(new Slider
            {
                Minimum = minimum,
                Maximum = maximum,
                Value = value,
                SmallChange = 1,
                LargeChange = 10,
                TickFrequency = 1,
                IsSnapToTickEnabled = true
            }, "slider-" + key);
            slider.SetResourceReference(FrameworkElement.StyleProperty, "SetupSlider");
            AutomationProperties.SetName(slider, name);
            bool correcting = false;
            slider.ValueChanged += (s, e) =>
            {
                if (correcting) return;
                int wanted = (int)Math.Round(e.NewValue), kept = wanted;
                Draft(p => kept = set(p, wanted));
                shown.Text = kept + unit;
                if (kept != wanted)
                {
                    correcting = true;
                    slider.Value = kept;
                    correcting = false;
                }
                DrawCurve();
                if (changed != null) changed();
            };
            slider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((s, e) => debouncer.Held = true));
            slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((s, e) =>
            {
                debouncer.Held = false;
                debouncer.Touch(DateTime.UtcNow);
            }));
            var head = new DockPanel();
            DockPanel.SetDock(shown, Dock.Right);
            head.Children.Add(shown);
            head.Children.Add(SetupUi.Text(name, 12.5));
            var panel = SetupUi.Stack(head, SetupUi.Frame(slider));
            panel.Margin = new Thickness(0, 0, 0, 6);
            return panel;
        }

        private StackPanel SettingsColumn()
        {
            var own = new StackPanel();
            if (Mouse) AddMouseStick(own);
            foreach (var value in TuningFields.Of(analog))
            {
                var field = value;
                own.Children.Add(Slider(field.Key, text.Get(field.Label), field.Get(profile), field.Minimum, field.Maximum,
                    field.Unit, field.Set));
            }
            if (!IsTrigger)
            {
                var s = Stick(profile);
                Func<string, string, bool, Action<RemapProfile, bool>, CheckBox> flag = (id, label, value, set) =>
                {
                    var box = Id(SetupUi.Switch(label, value, on =>
                    {
                        Commit(p => set(p, on));
                        Reload();
                        Render();
                    }), id);
                    box.Margin = new Thickness(0, 0, 0, 6);
                    return box;
                };
                own.Children.Add(flag("invertx", text.Get("Loc_Setup_InvertX"), s.InvertX, (p, v) => Stick(p).InvertX = v));
                own.Children.Add(flag("inverty", text.Get("Loc_Setup_InvertY"), s.InvertY, (p, v) => Stick(p).InvertY = v));
            }

            var both = new StackPanel();
            both.Children.Add(SetupUi.At(SetupUi.Text(text.Get("Loc_Setup_WholeController"), 12, "TextSecondary",
                FontWeights.SemiBold), 0, 0, 0, 6));
            var swap = Id(SetupUi.Switch(text.Get("Loc_Setup_Swap"), profile.SwapSticks, on =>
            {
                Commit(p => p.SwapSticks = on);
                Reload();
                Render();
            }), "swap");
            swap.Margin = new Thickness(0, 0, 0, 8);
            both.Children.Add(swap);
            var swapOrigin = Origin("swap", text.Get("Loc_Setup_Swap"));
            if (swapOrigin != null) both.Children.Add(swapOrigin);
            var gyro = TuningFields.Gyro;
            both.Children.Add(Slider(gyro.Key, text.Get(gyro.Label), gyro.Get(profile), gyro.Minimum, gyro.Maximum,
                gyro.Unit, gyro.Set));
            var gyroOrigin = Origin("gyro", text.Get("Loc_Setup_Gyro"));
            if (gyroOrigin != null) both.Children.Add(gyroOrigin);
            var card = SetupUi.Card(own, 12);
            if (Mouse) return SetupUi.Stack(card);
            var shared = SetupUi.Card(both, 12);
            shared.Margin = new Thickness(0, 10, 0, 0);
            return SetupUi.Stack(card, shared);
        }

        private void ResetMouseStick(RemapProfile p)
        {
            if (Side == 0) p.LeftStick = MouseLayouts.DefaultStick(true);
            else p.RightStick = MouseLayouts.DefaultStick(false);
        }

        // What the stick drives in mouse mode, and how fast.
        private void AddMouseStick(Panel panel)
        {
            var roles = MouseLayouts.Roles.Select(r => new Option { Value = r, Label = text.Get("Loc_Mouse_Role_" + r) })
                .ToList();
            var role = Stick(profile).Role ?? "off";
            panel.Children.Add(SetupUi.Text(text.Get("Loc_Mouse_Role"), 11.5, "TextSecondary"));
            var choose = Id(Combo(roles, role, text.Get("Loc_Mouse_Role"), value =>
            {
                Commit(p =>
                {
                    var own = Stick(p);
                    own.Role = value;
                    if (own.Speed < 1) own.Speed = MouseLayouts.DefaultSpeed;
                });
                Reload();
                Render();
            }), "role");
            panel.Children.Add(SetupUi.Frame(choose));
            foreach (var value in TuningFields.Mouse(analog, role))
            {
                var field = value;
                panel.Children.Add(Slider(field.Key, text.Get(field.Label), field.Get(profile), field.Minimum,
                    field.Maximum, field.Unit, field.Set));
            }
        }

        private void UpdateSticksAfterSave()
        {
            UpdateHistory();
            if (sticks != null) sticks.Problem.Text = error ?? string.Empty;
        }
    }
}
