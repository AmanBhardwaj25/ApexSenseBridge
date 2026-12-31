using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Slider changes are saved once they rest, never while the thumb is held,
    // so that one drag is one step of undo.
    internal sealed class Debouncer
    {
        private readonly TimeSpan delay;
        private DateTime due;
        private bool pending;
        internal bool Held;

        internal Debouncer(TimeSpan delay) { this.delay = delay; }

        internal bool Pending { get { return pending; } }

        internal void Touch(DateTime now)
        {
            pending = true;
            due = now + delay;
        }

        // True once when the change should be saved.
        internal bool Due(DateTime now)
        {
            if (!pending || Held || now < due) return false;
            pending = false;
            return true;
        }

        // True when there was something left to save.
        internal bool Flush()
        {
            var was = pending;
            pending = false;
            Held = false;
            return was;
        }
    }

    // "Press a button to select it": on until turned off or left alone.
    internal sealed class PressSelector
    {
        internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
        private DateTime expires;
        private uint last;
        private readonly List<string> chord = new List<string>();

        internal bool Active { get; private set; }

        // held: the buttons already down, which do not count.
        internal void Start(DateTime now, uint held = 0)
        {
            Active = true;
            expires = now + Timeout;
            last = held;
            chord.Clear();
        }

        internal void Stop() { Active = false; }

        internal int SecondsLeft(DateTime now)
        {
            return Active ? Math.Max(0, (int)Math.Ceiling((expires - now).TotalSeconds)) : 0;
        }

        // True when the time ran out just now.
        internal bool Expire(DateTime now)
        {
            if (!Active || now < expires) return false;
            Active = false;
            return true;
        }

        // Source names of the bits of an INPUT line.
        internal static List<string> Pressed(uint buttons)
        {
            var pressed = new List<string>();
            for (int i = 0; i < ProfileText.Sources.Length; i++)
                if ((buttons & (1u << i)) != 0) pressed.Add(ProfileText.Sources[i]);
            return pressed;
        }

        // The buttons held together since the first of them went down, newest
        // last, or null when nothing new was pressed.
        internal IList<string> Feed(uint buttons, DateTime now)
        {
            if (!Active) return null;
            var fresh = buttons & ~last;
            if (last == 0) chord.Clear();
            last = buttons;
            if (fresh == 0) return null;
            expires = now + Timeout;
            foreach (var source in Pressed(buttons))
                if (!chord.Contains(source)) chord.Add(source);
            return chord.ToList();
        }
    }

    // The response curve's four points and the preview of the engine's tuning.
    internal static class CurveMath
    {
        // "Straight", "Precise aim", "Quick" and "S-curve" as exponents; 0 is the S.
        internal static readonly KeyValuePair<string, double>[] Presets =
        {
            new KeyValuePair<string, double>("Loc_Setup_Curve_Straight", 1),
            new KeyValuePair<string, double>("Loc_Setup_Curve_Precise", 1.8),
            new KeyValuePair<string, double>("Loc_Setup_Curve_Quick", 0.6),
            new KeyValuePair<string, double>("Loc_Setup_Curve_SCurve", 0)
        };

        internal static List<int> Preset(double exponent)
        {
            var points = new List<int>();
            for (int x = 20; x <= 80; x += 20)
            {
                var v = x / 100.0;
                var y = exponent > 0 ? Math.Pow(v, exponent) : v * v * (3 - 2 * v);
                points.Add(x);
                points.Add((int)Math.Round(y * 100));
            }
            return points;
        }

        // Moves one point, kept between its neighbours so that the curve stays valid.
        internal static List<int> Move(IList<int> curve, int point, int x, int y)
        {
            var next = curve.ToList();
            int i = point * 2;
            int minX = point == 0 ? 1 : curve[i - 2] + 1, maxX = point == 3 ? 99 : curve[i + 2] - 1;
            int minY = point == 0 ? 0 : curve[i - 1], maxY = point == 3 ? 100 : curve[i + 3];
            next[i] = Math.Max(minX, Math.Min(maxX, x));
            next[i + 1] = Math.Max(minY, Math.Min(maxY, y));
            return next;
        }

        internal static double Apply(IList<int> curve, double value)
        {
            value = Math.Max(0, Math.Min(1, value));
            double fromX = 0, fromY = 0;
            for (int i = 0; i <= curve.Count; i += 2)
            {
                double toX = i < curve.Count ? curve[i] / 100.0 : 1, toY = i < curve.Count ? curve[i + 1] / 100.0 : 1;
                if (value <= toX) return toX <= fromX ? toY : fromY + (toY - fromY) * (value - fromX) / (toX - fromX);
                fromX = toX;
                fromY = toY;
            }
            return 1;
        }

        // Same order as the engine: dead zones, curve, sensitivity, anti-dead zone.
        internal static double Stick(StickTuning stick, double travel)
        {
            double inner = stick.Inner / 100.0, outer = stick.Outer / 100.0;
            var result = Math.Max(0, Math.Min(1, (travel - inner) / Math.Max(0.01, 1 - inner - outer)));
            result = Math.Min(Apply(stick.Curve, result) * stick.Sensitivity / 100.0, 1);
            if (result <= 0) return 0;
            var anti = stick.Anti / 100.0;
            return anti + (1 - anti) * result;
        }

        internal static double Trigger(TriggerTuning trigger, double travel)
        {
            double start = trigger.Start / 100.0, end = trigger.End / 100.0;
            return Apply(trigger.Curve, Math.Max(0, Math.Min(1, (travel - start) / Math.Max(0.01, end - start))));
        }

        // The two dead zones must leave 5% of travel; the one being moved gives way.
        internal static int LimitDeadZone(int value, int other)
        {
            return Math.Max(0, Math.Min(Math.Min(90, 95 - other), value));
        }
    }
}
