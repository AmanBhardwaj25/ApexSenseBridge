using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Windows' exclusive full screen state also shows for games the strip can draw over,
    // so the strip opens anyway and the advice is given once per app.
    internal sealed class FullscreenNotice
    {
        private const int RunningDirect3dFullScreen = 3;
        private readonly HashSet<string> told = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal bool Due(int notificationState, string app)
        {
            return notificationState == RunningDirect3dFullScreen && told.Add(app);
        }
    }

    // Only one view of ours may have the controller at a time. This keeps the strip
    // out of the way of the others. No window in here.
    internal sealed class KeyboardSlot
    {
        private PadSession session;
        private Action next;

        // Another view of ours has the controller.
        internal Func<bool> Busy = () => false;
        // Opens the strip and returns its session, or null when it cannot open.
        internal Func<PadSession> Create;

        internal bool IsOpen { get { return session != null; } }

        internal void Toggle()
        {
            if (session != null)
            {
                session.RequestClose();
                return;
            }
            if (Busy()) return;
            var created = Create();
            if (created == null) return;
            session = created;
            var closed = created.Closed;
            created.Closed = () =>
            {
                session = null;
                if (closed != null) closed();
                var then = next;
                next = null;
                if (then != null) then();
            };
        }

        // For a view that wants the controller: closes the strip first and then calls
        // back. False when the strip is not open and the caller can go ahead itself.
        internal bool CloseThen(Action then)
        {
            if (session == null) return false;
            next = then;
            session.RequestClose();
            return true;
        }

        // Emergency stop or exit: closed at once, and nothing opens in its place.
        internal void End()
        {
            next = null;
            if (session != null) session.End();
        }
    }
}
