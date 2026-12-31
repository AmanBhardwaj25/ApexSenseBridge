using System;
using System.Diagnostics;
using System.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Pumps a KeyTyper off the UI thread, so a busy window cannot stretch or lose
    // a press. Disposing releases whatever is down.
    internal sealed class KeyTyperThread : IDisposable
    {
        private readonly KeyTyper typer;
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Thread thread;
        private volatile bool stopping;

        internal KeyTyperThread(KeyTyper typer)
        {
            this.typer = typer;
            typer.Queued += () => wake.Set();
            thread = new Thread(Run)
            { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "On-screen keyboard" };
            thread.Start();
        }

        private void Run()
        {
            var clock = Stopwatch.StartNew();
            while (!stopping)
            {
                try
                {
                    var wait = typer.Pump(clock.ElapsedMilliseconds);
                    wake.WaitOne(wait < 0 ? Timeout.Infinite : Math.Max(1, wait));
                }
                // A failing send must not leave the rest of a press down.
                catch (Exception) { typer.Abort(); }
            }
        }

        public void Dispose()
        {
            if (stopping) return;
            stopping = true;
            wake.Set();
            thread.Join(500);
            typer.Abort();
        }
    }
}
