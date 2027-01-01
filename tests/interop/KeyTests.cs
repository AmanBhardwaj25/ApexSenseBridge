using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    // The Tray's own keys through the real pipe and runtime. The host only prints.
    internal static class KeyTests
    {
        private static int Sends(Host host, int mark, string prefix)
        {
            return host.Since(mark, "SEND T " + prefix).Count;
        }

        internal static void Run(string hostPath)
        {
            using (var host = new Host(hostPath, "M3"))
            {
                using (var client = new Client(host))
                {
                    var channel = client.Channel;
                    Check.That(!channel.Available && !channel.TryDown(0x1E), "keys: not without a keyboard");
                    host.Send("keyboard on");
                    Check.That(Check.Wait(() => channel.Available), "keys: told when the keyboard is there");

                    // Every key the Tray counts as a USB key is one for the engine.
                    int mark = host.Mark();
                    var all = Enumerable.Range(0, 0x100).Concat(Enumerable.Range(0xE000, 0x100))
                        .Select(s => (ushort)s).Where(EngineKeyCodes.OnUsb).ToList();
                    foreach (var scan in all)
                    {
                        Check.That(channel.TryDown(scan) && channel.Up(scan), "keys: taken " + scan.ToString("X"));
                        Thread.Sleep(1);
                    }
                    Check.That(Check.Wait(() => Sends(host, mark, "-") == all.Count && Sends(host, mark, "+") == all.Count),
                        "keys: every one played",
                        Sends(host, mark, "+") + " of " + all.Count);

                    Check.That(client.Accepts(new[] { "MAP M1 single key:A0" }), "keys: profile");
                    mark = host.Mark();
                    channel.TryDown(0x2A);
                    host.Press("M1");
                    Check.That(host.Sent(mark, "T +2A", "K +A0"), "keys: beside a mapping's key");
                    Check.That(Check.Wait(() => channel.Held.SequenceEqual(new[] { "k:A0" })),
                        "keys: not named in HELD", string.Join(",", channel.Held.ToArray()));
                    host.Release("M1");
                    Check.That(host.Sent(mark, "K -A0"), "keys: mapping let go");
                    Thread.Sleep(100);
                    Check.That(Sends(host, mark, "-") == 0, "keys: the Tray's key stays");

                    host.Send("keyboard off");
                    Check.That(Check.Wait(() => !channel.Available), "keys: told when it is gone");
                    Check.That(channel.Up(0x2A) && host.Sent(mark, "T -2A"), "keys: still released there");
                    host.Send("keyboard on");
                    Check.That(Check.Wait(() => channel.Available), "keys: back");

                    mark = host.Mark();
                    channel.TryDown(0x1D);
                    Check.That(host.Sent(mark, "T +1D"), "keys: down");
                    channel.Stop();
                    Check.That(host.Sent(mark, "T +1D", "T -1D"), "keys: released by the emergency stop");
                    Check.That(Check.Wait(() => !channel.Available), "keys: none while stopped");
                    channel.Resume();
                    Check.That(Check.Wait(() => channel.Available), "keys: again after resume");

                    mark = host.Mark();
                    channel.TryDown(0x38);
                    channel.TryTap(new ushort[] { 0x0F });
                    Check.That(host.Sent(mark, "T +38", "T +F", "T -F"), "keys: tap under a held key");
                }
                // The Tray is gone.
                Check.That(host.Sent(0, "T +38", "T -38"), "keys: released when the pipe closes");
            }
        }
    }
}
