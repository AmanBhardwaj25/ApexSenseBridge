using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Dead zones, sensitivity and curve of the sticks and triggers, with a live graph.
    internal sealed partial class FullSetupView
    {
        private const double Plot = 500;
        private static readonly string[] Analog = { "L3", "R3", "L2", "R2" };

        private sealed class Graph
        {
            internal Polyline Curve, Response;
            internal Ellipse Dot;
            internal TextBlock Live;
        }

        private Graph sticks;
        private string analog = "L3";
        // Changes wait here until they rest, so that a held direction is one step of undo.
        private RemapProfile draft;
        private readonly Debouncer debouncer = new Debouncer(TimeSpan.FromMilliseconds(400));

        private bool IsTrigger { get { return analog == "L2" || analog == "R2"; } }
        private bool LeftSide { get { return analog == "L3" || analog == "L2"; } }

        private void Draft(Action<RemapProfile> change)
        {
            if (draft == null) draft = model.Profiles.Edit(Key, global ? null : card.Title);
            change(draft);
            profile = draft;
            debouncer.Touch(Now());
        }

        internal void FlushPending()
        {
            if (!debouncer.Flush() || draft == null) return;
            SaveDraft();
        }

        private void SaveDraft()
        {
            var next = draft;
            draft = null;
            // A refused value is put back.
            if (!Apply(next)) Render();
        }

        private string AnalogName(string source)
        {
            return source == "L3" ? Get("Loc_Setup_LeftStick") : source == "R3" ? Get("Loc_Setup_RightStick")
                : text.ShortName(source);
        }

        private List<int> CurveOf(RemapProfile p)
        {
            return IsTrigger ? (LeftSide ? p.LeftTrigger : p.RightTrigger).Curve : (LeftSide ? p.LeftStick : p.RightStick).Curve;
        }

        private UIElement BuildSticks()
        {
            if (Mouse && IsTrigger) analog = "L3";
            var panel = new DockPanel();
            var graph = new StackPanel { Width = Plot + 40, Margin = new Thickness(0, 0, 36, 0) };
            DockPanel.SetDock(graph, Dock.Left);
            panel.Children.Add(graph);
            var column = Column(1100);

            var tabs = new WrapPanel();
            column.Children.Add(tabs);
            for (var i = 0; i < Analog.Length; i++)
            {
                var source = Analog[i];
                if (Mouse && (source == "L2" || source == "R2")) continue;
                var tab = Chip(AnalogName(source), source == analog);
                tabs.Children.Add(tab);
                Add(new Item
                {
                    Id = "analog:" + source, X = i * 100, Y = 0,
                    Press = () => { FlushPending(); analog = source; Render(); }
                }, tab);
            }
            var presets = new WrapPanel();
            column.Children.Add(presets);
            var number = 0;
            foreach (var preset in CurveMath.Presets)
            {
                var exponent = preset.Value;
                var chip = Chip(Get(preset.Key));
                presets.Children.Add(chip);
                Add(new Item
                {
                    Id = "preset:" + number, X = number * 100, Y = 50,
                    Press = () =>
                    {
                        Commit(p => TuningFields.SetCurve(p, analog, CurveMath.Preset(exponent)));
                        Render();
                    }
                }, chip);
                number++;
            }

            if (Mouse) MouseRole(column);
            var fields = Mouse ? TuningFields.Mouse(analog, Stick(profile).Role ?? "off").Concat(TuningFields.Of(analog))
                : TuningFields.Of(analog);
            foreach (var value in fields)
            {
                var field = value;
                var item = Row(column, "value:" + field.Key, Get(field.Label), field.Get(profile) + field.Unit, null);
                item.Step = by =>
                {
                    Draft(p => field.Set(p, Math.Max(field.Minimum, Math.Min(field.Maximum, field.Get(p) + by))));
                    Render();
                };
            }
            if (!IsTrigger)
            {
                Switch(column, "invertx", Get("Loc_Setup_InvertX"), p => Stick(p).InvertX, (p, on) => Stick(p).InvertX = on);
                Switch(column, "inverty", Get("Loc_Setup_InvertY"), p => Stick(p).InvertY, (p, on) => Stick(p).InvertY = on);
            }
            Row(column, "reset-analog", Format("Loc_Setup_Reset", AnalogName(analog)), null, () =>
            {
                if (Mouse) Commit(ResetMouseStick);
                else Commit(p => TuningFields.Reset(p, analog));
                Render();
            });
            if (Mouse)
            {
                panel.Children.Add(Scroller(column));
                DrawGraph(graph);
                return panel;
            }
            column.Children.Add(Line(Get("Loc_Setup_WholeController"), SmallText, "#C7D0E6", FontWeights.SemiBold));
            Switch(column, "swap", Get("Loc_Setup_Swap"), p => p.SwapSticks, (p, on) => p.SwapSticks = on);
            var gyro = TuningFields.Gyro;
            Row(column, "value:gyro", Get(gyro.Label), gyro.Get(profile) + gyro.Unit, null).Step = by =>
            {
                Draft(p => gyro.Set(p, Math.Max(gyro.Minimum, Math.Min(gyro.Maximum, gyro.Get(p) + by))));
                Render();
            };
            panel.Children.Add(Scroller(column));
            DrawGraph(graph);
            return panel;
        }

        private StickTuning Stick(RemapProfile p) { return LeftSide ? p.LeftStick : p.RightStick; }

        private void Switch(Panel column, string id, string label, Func<RemapProfile, bool> get,
            Action<RemapProfile, bool> set)
        {
            var on = get(profile);
            Row(column, id, label, OnOff(on), () =>
            {
                Commit(p => set(p, !on));
                Render();
            });
        }

        private void DrawGraph(Panel panel)
        {
            var canvas = new Canvas { Width = Plot, Height = Plot, Background = SetupUi.Color("#FF050A18") };
            for (var i = 1; i < 4; i++)
            {
                canvas.Children.Add(new Line
                { X1 = i * Plot / 4, X2 = i * Plot / 4, Y2 = Plot, Stroke = SetupUi.Color("#FF33456F"), StrokeThickness = 2 });
                canvas.Children.Add(new Line
                { Y1 = i * Plot / 4, Y2 = i * Plot / 4, X2 = Plot, Stroke = SetupUi.Color("#FF33456F"), StrokeThickness = 2 });
            }
            sticks = new Graph
            {
                Curve = new Polyline { Stroke = SetupUi.Color("#FF60A5FA"), StrokeThickness = 6 },
                Response = new Polyline
                {
                    Stroke = SetupUi.Color("#FF6EE7B7"), StrokeThickness = 5,
                    StrokeDashArray = new DoubleCollection(new[] { 3.0, 1.5 })
                },
                Dot = new Ellipse { Width = 26, Height = 26, Fill = SetupUi.Color("#FFFFD54A") },
                Live = Line(string.Empty, SmallText, "#F4F6FB")
            };
            var curve = CurveOf(profile);
            Func<double, double, Point> at = (x, y) => new Point(x * Plot, (1 - y) * Plot);
            var line = new PointCollection { at(0, 0) };
            for (var i = 0; i < curve.Count; i += 2) line.Add(at(curve[i] / 100.0, curve[i + 1] / 100.0));
            line.Add(at(1, 1));
            sticks.Curve.Points = line;
            var response = new PointCollection();
            for (var i = 0; i <= 100; i++) response.Add(at(i / 100.0, Tuned(i / 100.0)));
            sticks.Response.Points = response;
            canvas.Children.Add(sticks.Curve);
            canvas.Children.Add(sticks.Response);
            canvas.Children.Add(sticks.Dot);
            panel.Children.Add(Line(Get("Loc_Setup_AxisOut"), SmallText, "#C7D0E6"));
            panel.Children.Add(canvas);
            panel.Children.Add(Line(Get("Loc_Setup_AxisIn"), SmallText, "#C7D0E6"));
            panel.Children.Add(Line("\u2501 " + Get("Loc_Setup_LegendCurve") + "    \u254C " + Get("Loc_Setup_LegendResult"),
                SmallText, "#C7D0E6"));
            panel.Children.Add(sticks.Live);
            UpdateLive();
        }

        private double Tuned(double travel)
        {
            return IsTrigger ? CurveMath.Trigger(LeftSide ? profile.LeftTrigger : profile.RightTrigger, travel)
                : CurveMath.Stick(Stick(profile), travel);
        }

        private void UpdateLive()
        {
            if (sticks == null) return;
            var raw = Raw();
            double travel;
            if (IsTrigger) travel = raw[LeftSide ? 4 : 5] / 255.0;
            else
            {
                int at = LeftSide ? 0 : 2;
                double x = (raw[at] - 128) / 127.0, y = (raw[at + 1] - 128) / 127.0;
                travel = Math.Min(1, Math.Sqrt(x * x + y * y));
            }
            var output = Tuned(travel);
            Canvas.SetLeft(sticks.Dot, travel * Plot - 13);
            Canvas.SetTop(sticks.Dot, (1 - output) * Plot - 13);
            var value = Math.Round(travel * 100) + " % \u2192 " + Math.Round(output * 100) + " %";
            if (sticks.Live.Text != value) sticks.Live.Text = value;
        }
    }
}
