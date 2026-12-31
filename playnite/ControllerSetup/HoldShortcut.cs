using System;
using System.Threading;
using Playnite.SDK.Events;

namespace ApexSense.ControllerSetup
{
    // Fires once when a button stays down. Playnite repeats "pressed" for stick directions.
    internal sealed class HoldShortcut
    {
        private readonly int holdMs;
        private readonly Action<Action> post;
        private readonly Action fire;
        private readonly object sync = new object();
        private ControllerInput held = ControllerInput.None;
        private Timer timer;
        private int generation;

        public HoldShortcut(int holdMs, Action<Action> post, Action fire)
        {
            this.holdMs = holdMs;
            this.post = post;
            this.fire = fire;
        }

        public void Press(ControllerInput button)
        {
            lock (sync)
            {
                if (held == button)
                {
                    return;
                }

                Clear();
                held = button;
                var current = generation;
                timer = new Timer(_ => Elapsed(current), null, holdMs, Timeout.Infinite);
            }
        }

        public void Release(ControllerInput button)
        {
            lock (sync)
            {
                if (held == button)
                {
                    Clear();
                }
            }
        }

        public void Cancel()
        {
            lock (sync)
            {
                Clear();
            }
        }

        private void Clear()
        {
            generation++;
            held = ControllerInput.None;
            timer?.Dispose();
            timer = null;
        }

        // Checked again where button events arrive, so a release cannot be overtaken.
        private void Elapsed(int expected)
        {
            post(() =>
            {
                lock (sync)
                {
                    if (expected != generation)
                    {
                        return;
                    }
                }

                fire();
            });
        }
    }
}
