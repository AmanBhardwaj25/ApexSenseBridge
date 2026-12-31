using ApexSenseBridgeTray.Services;
using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Gives a PadSession the two sources that do not come through the engine: the
    // add-on's pad messages and XInput, which is read whether or not we have focus.
    // Made on the UI thread; dispose it when the view closes.
    internal sealed class PadFeed : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Gamepad
        {
            public ushort Buttons;
            public byte LeftTrigger, RightTrigger;
            public short LeftX, LeftY, RightX, RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint Packet;
            public Gamepad Pad;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState(uint index, out State state);

        // XInput's button masks in the order of the engine's source names; 0 for none.
        private static readonly ushort[] Masks =
        {
            0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0, 0, 0x0040, 0x0080, 0x0020, 0x0010,
            0, 0, 0x0001, 0x0002, 0x0004, 0x0008
        };

        private readonly PadSession session;
        private readonly PlayniteServer server;
        private readonly Dispatcher dispatcher;
        private readonly DispatcherTimer timer;
        private readonly Action<string, bool> button;
        private readonly Action connection;
        private int user = -1;
        private int idle;

        internal PadFeed(PadSession session, PlayniteServer server, Dispatcher dispatcher)
        {
            this.session = session;
            this.server = server;
            this.dispatcher = dispatcher;
            if (server != null)
            {
                session.PlayniteConnected = () => server.IsConnected;
                // The add-on's events arrive on worker threads.
                button = (name, down) => dispatcher.BeginInvoke(new Action(() => session.Playnite(name, down, DateTime.UtcNow)));
                connection = () =>
                {
                    if (!server.IsConnected)
                        dispatcher.BeginInvoke(new Action(() => session.PlayniteGone(DateTime.UtcNow)));
                };
                server.PadButton += button;
                server.ConnectionChanged += connection;
            }
            timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += (s, e) => Poll();
            timer.Start();
        }

        private void Poll()
        {
            var now = DateTime.UtcNow;
            try
            {
                State state;
                if (user >= 0 && XInputGetState((uint)user, out state) != 0) user = -1;
                // Looking for a controller is slow, so it is not done on every tick.
                if (user < 0 && idle-- <= 0)
                {
                    idle = 60;
                    for (var i = 0; i < 4 && user < 0; i++)
                        if (XInputGetState((uint)i, out state) == 0) user = i;
                }
                if (user >= 0 && XInputGetState((uint)user, out state) == 0) Report(state.Pad, now);
                else session.XInput(0, PadReader.Rest(), now);
            }
            catch (DllNotFoundException) { session.XInput(0, PadReader.Rest(), now); }
            session.Tick(now);
        }

        private void Report(Gamepad pad, DateTime now)
        {
            uint buttons = 0;
            for (var i = 0; i < Masks.Length; i++)
                if ((pad.Buttons & Masks[i]) != 0) buttons |= 1u << i;
            session.XInput(buttons, new[]
            {
                Axis(pad.LeftX), (byte)(255 - Axis(pad.LeftY)), Axis(pad.RightX), (byte)(255 - Axis(pad.RightY)),
                pad.LeftTrigger, pad.RightTrigger
            }, now);
        }

        private static byte Axis(short value) { return (byte)((value + 32768) >> 8); }

        public void Dispose()
        {
            timer.Stop();
            if (server == null) return;
            server.PadButton -= button;
            server.ConnectionChanged -= connection;
        }
    }
}
