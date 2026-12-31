using System;
using System.Collections.Generic;
using System.Diagnostics;
using Playnite.SDK.Events;

namespace ApexSense.ControllerSetup
{
    // Tells presses and releases from Playnite's repeats. Used on the UI thread only.
    internal sealed class PadForwarder
    {
        // Playnite repeats a held direction or trigger after 700 ms, then every 80 ms.
        // A longer gap is a new press whose release never arrived.
        private const int RepeatGapMs = 1500;

        private readonly Dictionary<long, long> held = new Dictionary<long, long>();
        private readonly Func<long> clock;

        public PadForwarder(Func<long> clock = null)
        {
            var watch = Stopwatch.StartNew();
            this.clock = clock ?? (() => watch.ElapsedMilliseconds);
        }

        public bool AnyHeld { get { return held.Count > 0; } }

        // False for a repeat of a press already seen.
        public bool Changed(int controller, ControllerInput button, bool down)
        {
            var key = ((long)controller << 32) | (uint)button;
            if (!down)
            {
                held.Remove(key);
                return true;
            }

            var now = clock();
            long last;
            var repeat = Repeats(button) && held.TryGetValue(key, out last) && now - last < RepeatGapMs;
            held[key] = now;
            return !repeat;
        }

        // The buttons of a controller that went away, now released.
        public List<ControllerInput> Lost(int controller)
        {
            var released = new List<ControllerInput>();
            foreach (var key in new List<long>(held.Keys))
            {
                if ((int)(key >> 32) == controller)
                {
                    released.Add((ControllerInput)(uint)key);
                    held.Remove(key);
                }
            }

            return released;
        }

        private static bool Repeats(ControllerInput button)
        {
            var name = button.ToString();
            return name.StartsWith("DPad", StringComparison.Ordinal) ||
                name.StartsWith("Trigger", StringComparison.Ordinal) ||
                (name.StartsWith("LeftStick", StringComparison.Ordinal) && button != ControllerInput.LeftStick) ||
                (name.StartsWith("RightStick", StringComparison.Ordinal) && button != ControllerInput.RightStick);
        }
    }
}
