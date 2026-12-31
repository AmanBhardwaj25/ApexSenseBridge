using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // One key going down or up: a scan code, or a character sent as Unicode.
    internal struct KeyStroke
    {
        internal ushort Scan;
        internal bool Extended;
        internal char Unicode;
        internal bool Up;

        internal static KeyStroke Key(ushort scan, bool extended = false)
        {
            return new KeyStroke { Scan = scan, Extended = extended };
        }

        internal KeyStroke Released()
        {
            var copy = this;
            copy.Up = true;
            return copy;
        }
    }

    // Where key strokes go. Tests use a fake: they never send real input.
    internal interface IKeySink
    {
        // False when Windows did not take it.
        bool Send(KeyStroke stroke);
    }

    internal sealed class KeyTiming
    {
        internal int HoldMs = 30;
        internal int GapMs = 20;
    }

    // Sends presses one at a time, each held and spaced, because some games read
    // the keyboard once a frame. Knows what is down, so that nothing stays down.
    internal sealed class KeyTyper
    {
        private struct Step
        {
            internal KeyStroke Stroke;
            internal int Wait;
        }

        private readonly IKeySink sink;
        private readonly object sync = new object();
        private readonly Queue<Step> steps = new Queue<Step>();
        private readonly List<KeyStroke> down = new List<KeyStroke>();
        private long nextAt;

        // A stroke Windows refused.
        internal event Action Refused;
        // There is something new to send.
        internal event Action Queued;

        internal KeyTyper(IKeySink sink)
        {
            this.sink = sink;
        }

        internal bool Idle { get { lock (sync) return steps.Count == 0; } }
        internal int HeldCount { get { lock (sync) return down.Count; } }

        // modifiers go down first, in order, and come up after the key.
        internal void Press(IList<KeyStroke> modifiers, KeyStroke key, KeyTiming timing)
        {
            lock (sync)
            {
                foreach (var modifier in modifiers) Add(modifier, timing.GapMs);
                Add(key, timing.HoldMs);
                Add(key.Released(), timing.GapMs);
                for (var i = modifiers.Count - 1; i >= 0; i--) Add(modifiers[i].Released(), timing.GapMs);
            }
            var queued = Queued;
            if (queued != null) queued();
        }

        private void Add(KeyStroke stroke, int wait)
        {
            steps.Enqueue(new Step { Stroke = stroke, Wait = wait });
        }

        // Sends at most one stroke, so the waits hold even when called late.
        // Returns the milliseconds until it wants to be called, or -1.
        internal int Pump(long now)
        {
            var refused = false;
            int result;
            lock (sync)
            {
                if (steps.Count == 0) return -1;
                if (now < nextAt) return (int)(nextAt - now);
                var step = steps.Dequeue();
                if (!sink.Send(step.Stroke)) refused = true;
                // Counted as down even when refused: an extra release does no harm.
                if (!step.Stroke.Up) down.Add(step.Stroke);
                else down.RemoveAll(k => Same(k, step.Stroke));
                nextAt = now + step.Wait;
                result = steps.Count == 0 ? -1 : step.Wait;
            }
            var handler = Refused;
            if (refused && handler != null) handler();
            return result;
        }

        private static bool Same(KeyStroke a, KeyStroke b)
        {
            return a.Scan == b.Scan && a.Extended == b.Extended && a.Unicode == b.Unicode;
        }

        // Drops what is waiting and releases what is down, at once.
        internal void Abort()
        {
            lock (sync)
            {
                steps.Clear();
                for (var i = down.Count - 1; i >= 0; i--)
                {
                    try { sink.Send(down[i].Released()); }
                    // The others still have to come up.
                    catch (Exception) { }
                }
                down.Clear();
            }
        }
    }
}
