using System;
using System.Threading.Tasks;

namespace ApexSenseBridgeTray.Services
{
    // For windows that need the real controller: the session kept with no game
    // stands back until the handle is disposed. A game's session is left alone.
    internal static class KeptSession
    {
        // Set by the app; without one there is nothing to pause.
        internal static Func<KeptSessionPause> Pause = () => new KeptSessionPause(Task.FromResult(true), null);
    }

    internal sealed class KeptSessionPause : IDisposable
    {
        private Action release;

        // Completes once the session is gone.
        internal readonly Task Stopped;

        internal KeptSessionPause(Task stopped, Action release)
        {
            Stopped = stopped;
            this.release = release;
        }

        public void Dispose()
        {
            var action = System.Threading.Interlocked.Exchange(ref release, null);
            if (action != null) action();
        }
    }
}
