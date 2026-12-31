using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // What the quick panel does with a controller.
    internal enum PadCommand { Up, Down, Left, Right, Select, Back, PreviousSection, NextSection }

    // Every control a view can react to. Up to Right are the D-pad or the left stick.
    internal enum PadButton
    {
        Up, Down, Left, Right, A, B, X, Y, LB, RB, LT, RT, Menu, View, LS, RS,
        RightUp, RightDown, RightLeft, RightRight, Home, Touchpad, M1, M2, M3, M4
    }

    internal enum PadPhase { Press, Repeat, Release }

    internal struct PadEvent
    {
        internal PadButton Button;
        internal PadPhase Phase;

        internal PadEvent(PadButton button, PadPhase phase)
        {
            Button = button;
            Phase = phase;
        }

        // The panel's meaning of the event, or null.
        internal PadCommand? Command
        {
            get
            {
                if (Phase == PadPhase.Release) return null;
                switch (Button)
                {
                    case PadButton.Up: return PadCommand.Up;
                    case PadButton.Down: return PadCommand.Down;
                    case PadButton.Left: return PadCommand.Left;
                    case PadButton.Right: return PadCommand.Right;
                }
                if (Phase == PadPhase.Repeat) return null;
                switch (Button)
                {
                    case PadButton.A: return PadCommand.Select;
                    case PadButton.B: return PadCommand.Back;
                    case PadButton.LB: return PadCommand.PreviousSection;
                    case PadButton.RB: return PadCommand.NextSection;
                    default: return null;
                }
            }
        }

        public override string ToString() { return Button + " " + Phase; }
    }

    // Turns states of the controller into press, repeat and release events. Whatever is
    // held when it starts is ignored until everything is let go and both sticks are centred.
    // A state is the engine's: buttons in the order of its source names, then
    // lx ly rx ry lt rt from 0 to 255.
    internal sealed class PadReader
    {
        private const int StickOn = 70;
        private const int StickRest = 32;
        private const int TriggerOn = 64;
        private const int TriggerRest = 30;
        private static readonly TimeSpan FirstRepeat = TimeSpan.FromMilliseconds(320);
        private static readonly TimeSpan NextRepeat = TimeSpan.FromMilliseconds(120);

        // The bit of each plain button.
        private static readonly KeyValuePair<PadButton, int>[] Plain =
        {
            Pair(PadButton.A, 0), Pair(PadButton.B, 1), Pair(PadButton.X, 2), Pair(PadButton.Y, 3),
            Pair(PadButton.LB, 4), Pair(PadButton.RB, 5), Pair(PadButton.LS, 8), Pair(PadButton.RS, 9),
            Pair(PadButton.View, 10), Pair(PadButton.Menu, 11), Pair(PadButton.Home, 12), Pair(PadButton.Touchpad, 13),
            Pair(PadButton.M1, 18), Pair(PadButton.M2, 19), Pair(PadButton.M3, 20), Pair(PadButton.M4, 21)
        };

        // These repeat while held, as do the directions.
        private static readonly HashSet<PadButton> Repeating = new HashSet<PadButton>
        {
            PadButton.A, PadButton.X, PadButton.Y, PadButton.LB, PadButton.RB
        };

        private readonly Dictionary<PadButton, DateTime> down = new Dictionary<PadButton, DateTime>();
        private bool armed;
        private PadButton? direction, look;
        private uint buttons;
        private byte[] raw = Rest();

        internal bool IsNeutral { get; private set; }
        // Set once everything has been let go.
        internal bool Armed { get { return armed; } }

        internal PadReader()
        {
            IsNeutral = true;
        }

        internal static byte[] Rest() { return new byte[] { 128, 128, 128, 128, 0, 0 }; }

        // Where the sticks and triggers are, for live graphs.
        internal byte[] Raw { get { return (byte[])raw.Clone(); } }

        // The names of the buttons held now, as profiles spell them.
        internal IList<string> HeldSources
        {
            get
            {
                var result = new List<string>();
                if (!armed) return result;
                for (var i = 0; i < ProfileText.Sources.Length; i++)
                    if ((buttons & (1u << i)) != 0 || (i == 6 && raw[4] > TriggerOn) || (i == 7 && raw[5] > TriggerOn))
                        result.Add(ProfileText.Sources[i]);
                return result;
            }
        }

        private static KeyValuePair<PadButton, int> Pair(PadButton button, int bit)
        {
            return new KeyValuePair<PadButton, int>(button, bit);
        }

        internal IList<PadEvent> Feed(uint state, byte[] sticks, DateTime now)
        {
            var result = new List<PadEvent>();
            buttons = state;
            raw = (byte[])sticks.Clone();
            IsNeutral = state == 0 && Near(raw[0]) && Near(raw[1]) && Near(raw[2]) && Near(raw[3]) &&
                        raw[4] <= TriggerRest && raw[5] <= TriggerRest;
            if (!armed)
            {
                armed = IsNeutral;
                return result;
            }
            foreach (var item in Plain) Set(item.Key, (state & (1u << item.Value)) != 0, now, result);
            Set(PadButton.LT, (state & (1u << 6)) != 0 || raw[4] > TriggerOn, now, result);
            Set(PadButton.RT, (state & (1u << 7)) != 0 || raw[5] > TriggerOn, now, result);
            Turn(ref direction, DpadDirection(state) ?? StickDirection(raw[0] - 128, raw[1] - 128,
                PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right), now, result);
            Turn(ref look, StickDirection(raw[2] - 128, raw[3] - 128, PadButton.RightUp, PadButton.RightDown,
                PadButton.RightLeft, PadButton.RightRight), now, result);
            return result;
        }

        // States only arrive on change, so what is held repeats from a timer.
        internal IList<PadEvent> Tick(DateTime now)
        {
            var result = new List<PadEvent>();
            foreach (var item in new List<KeyValuePair<PadButton, DateTime>>(down))
            {
                if (now < item.Value) continue;
                down[item.Key] = now + NextRepeat;
                result.Add(new PadEvent(item.Key, PadPhase.Repeat));
            }
            return result;
        }

        // Releases for everything reported as pressed, when this reader is given up.
        internal IList<PadEvent> ReleaseAll()
        {
            var result = new List<PadEvent>();
            foreach (var button in down.Keys) result.Add(new PadEvent(button, PadPhase.Release));
            down.Clear();
            direction = look = null;
            return result;
        }

        private void Set(PadButton button, bool held, DateTime now, List<PadEvent> result)
        {
            if (held == down.ContainsKey(button)) return;
            if (held)
            {
                var repeats = Repeating.Contains(button) || button <= PadButton.Right ||
                              (button >= PadButton.RightUp && button <= PadButton.RightRight);
                down[button] = repeats ? now + FirstRepeat : DateTime.MaxValue;
                result.Add(new PadEvent(button, PadPhase.Press));
            }
            else
            {
                down.Remove(button);
                result.Add(new PadEvent(button, PadPhase.Release));
            }
        }

        private void Turn(ref PadButton? current, PadButton? next, DateTime now, List<PadEvent> result)
        {
            if (next == current) return;
            if (current.HasValue) Set(current.Value, false, now, result);
            current = next;
            if (next.HasValue) Set(next.Value, true, now, result);
        }

        private static bool Near(byte value) { return Math.Abs(value - 128) <= StickRest; }

        private static PadButton? DpadDirection(uint state)
        {
            if ((state & (1u << 14)) != 0) return PadButton.Up;
            if ((state & (1u << 15)) != 0) return PadButton.Down;
            if ((state & (1u << 16)) != 0) return PadButton.Left;
            if ((state & (1u << 17)) != 0) return PadButton.Right;
            return null;
        }

        private static PadButton? StickDirection(int x, int y, PadButton up, PadButton downward, PadButton left,
            PadButton right)
        {
            if (Math.Abs(x) < StickOn && Math.Abs(y) < StickOn) return null;
            if (Math.Abs(x) > Math.Abs(y)) return x < 0 ? left : right;
            return y < 0 ? up : downward;
        }
    }

    // The buttons the Playnite add-on reports as down, in the shape PadReader takes.
    internal sealed class PlaynitePad
    {
        // Playnite's ControllerInput names with the bit each one sets.
        private static readonly Dictionary<string, int> Bits = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "A", 0 }, { "B", 1 }, { "X", 2 }, { "Y", 3 }, { "LeftShoulder", 4 }, { "RightShoulder", 5 },
            { "LeftStick", 8 }, { "RightStick", 9 }, { "Back", 10 }, { "Start", 11 }, { "Guide", 12 },
            { "DPadUp", 14 }, { "DPadDown", 15 }, { "DPadLeft", 16 }, { "DPadRight", 17 }
        };
        // Sticks and triggers: the place in lx ly rx ry lt rt and the value there.
        private static readonly Dictionary<string, int[]> Axes = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            { "LeftStickLeft", new[] { 0, 0 } }, { "LeftStickRight", new[] { 0, 255 } },
            { "LeftStickUp", new[] { 1, 0 } }, { "LeftStickDown", new[] { 1, 255 } },
            { "RightStickLeft", new[] { 2, 0 } }, { "RightStickRight", new[] { 2, 255 } },
            { "RightStickUp", new[] { 3, 0 } }, { "RightStickDown", new[] { 3, 255 } },
            { "TriggerLeft", new[] { 4, 255 } }, { "TriggerRight", new[] { 5, 255 } }
        };
        private static readonly TimeSpan Silence = TimeSpan.FromSeconds(10);

        private readonly HashSet<string> held = new HashSet<string>(StringComparer.Ordinal);
        private DateTime heard;

        // False for a name that says nothing.
        internal bool Set(string button, bool down, DateTime now)
        {
            if (button == null || !(Bits.ContainsKey(button) || Axes.ContainsKey(button))) return false;
            heard = now;
            if (down) held.Add(button);
            else held.Remove(button);
            return true;
        }

        internal void Release()
        {
            held.Clear();
        }

        // A lost release must not hold a button down for ever.
        internal bool Expire(DateTime now)
        {
            if (held.Count == 0 || now - heard < Silence) return false;
            held.Clear();
            return true;
        }

        internal IList<PadEvent> Feed(PadReader reader, DateTime now)
        {
            uint buttons = 0;
            var raw = PadReader.Rest();
            foreach (var name in held)
            {
                int bit;
                if (Bits.TryGetValue(name, out bit)) buttons |= 1u << bit;
                else raw[Axes[name][0]] = (byte)Axes[name][1];
            }
            return reader.Feed(buttons, raw, now);
        }
    }
}
