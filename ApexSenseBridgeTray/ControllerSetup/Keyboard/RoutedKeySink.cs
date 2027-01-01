using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Sends a key on the engine's virtual keyboard when it has one, and through
    // Windows otherwise. A key is released the way it was pressed, never both.
    // Characters without a key always go through Windows.
    internal sealed class RoutedKeySink : IKeySink
    {
        private readonly Func<IEngineKeys> engine;
        private readonly IKeySink windows;
        // Who took each key that is down on an engine.
        private readonly Dictionary<ushort, IEngineKeys> taken = new Dictionary<ushort, IEngineKeys>();

        internal RoutedKeySink(Func<IEngineKeys> engine, IKeySink windows)
        {
            this.engine = engine;
            this.windows = windows;
        }

        public bool Send(KeyStroke stroke)
        {
            if (stroke.Unicode != '\0') return windows.Send(stroke);
            var scan = (ushort)(stroke.Scan | (stroke.Extended ? 0xE000 : 0));
            lock (taken)
            {
                IEngineKeys target;
                if (stroke.Up)
                {
                    if (!taken.TryGetValue(scan, out target)) return windows.Send(stroke);
                    taken.Remove(scan);
                    target.Up(scan);
                    return true;
                }
                target = engine();
                if (target == null || !target.TryDown(scan)) return windows.Send(stroke);
                taken[scan] = target;
                return true;
            }
        }
    }
}
