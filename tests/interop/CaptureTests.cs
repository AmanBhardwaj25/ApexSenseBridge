using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    // Input capture over the real pipe, with raw lines.
    internal static class CaptureTests
    {
        private sealed class Raw : IDisposable
        {
            private readonly NamedPipeClientStream pipe;
            private readonly List<string> lines = new List<string>();
            private readonly Thread reader;

            internal Raw(Host host)
            {
                pipe = new NamedPipeClientStream(".", "ApexSenseBridge.Mapping." + host.Token,
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(5000);
                reader = new Thread(Read) { IsBackground = true };
                reader.Start();
                Send("HELLO 1");
                Check.That(Check.Wait(() => Since(0, "HELLO 1 ").Count == 1), "capture: handshake");
            }

            private void Read()
            {
                var buffer = new byte[4096];
                var line = new MemoryStream();
                try
                {
                    int count;
                    while ((count = pipe.ReadAsync(buffer, 0, buffer.Length).Result) > 0)
                        for (var i = 0; i < count; i++)
                        {
                            if (buffer[i] != (byte)'\n') { line.WriteByte(buffer[i]); continue; }
                            lock (lines) lines.Add(Encoding.UTF8.GetString(line.ToArray()));
                            line.SetLength(0);
                        }
                }
                catch (Exception) { }
            }

            internal void Send(string line)
            {
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                pipe.WriteAsync(bytes, 0, bytes.Length).Wait(2000);
            }

            internal int Mark() { lock (lines) return lines.Count; }

            internal List<string> Since(int mark, string prefix)
            {
                lock (lines) return lines.Skip(mark).Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            }

            internal bool Got(int mark, string line, int milliseconds = 3000)
            {
                return Check.Wait(() => Since(mark, line).Contains(line), milliseconds);
            }

            internal void Load(uint revision, params string[] profile)
            {
                var mark = Mark();
                Send("PROFILE BEGIN " + revision);
                foreach (var line in profile) Send(line);
                Send("PROFILE END " + revision);
                Check.That(Got(mark, "PROFILE OK " + revision), "capture: profile " + revision);
            }

            internal void Capture()
            {
                var mark = Mark();
                Send("CAPTURE ON");
                Check.That(Got(mark, "CAPTURE ON"), "capture: starts");
            }

            public void Dispose()
            {
                pipe.Dispose();
                reader.Join(2000);
            }
        }

        private static bool Neutral(State s)
        {
            return s.Buttons == 0 && s.Dpad == 0 && s.L2 == 0 && s.R2 == 0 && s.Gyro == 0 &&
                   s.Lx == 128 && s.Ly == 128 && s.Rx == 128 && s.Ry == 128;
        }

        // The button field of each INPUT line since the mark.
        private static List<string> Buttons(Raw client, int mark)
        {
            return client.Since(mark, "INPUT ").Select(l => l.Split(' ')[1]).ToList();
        }

        // Capture as the quick panel uses it: the coordinator and the channel of the Tray.
        internal static void Panel(string hostPath)
        {
            using (var rig = new Rig(hostPath, "panel"))
            {
                var host = rig.Host;
                var app = rig.Toolset.Read(Rig.App);
                app.Mappings.Add(new RemapMapping
                    { Sources = new List<string> { "M1" }, Activator = "single", Action = "key:41" });
                rig.Apply(Rig.App, app, false);
                rig.Connect();
                var coordinator = rig.Coordinator;
                var commands = new List<PadCommand>();
                Func<List<PadCommand>> seen = () => { lock (commands) return commands.ToList(); };
                var closed = false;
                var blocked = false;
                var panel = new PadSession(e => { if (e.Command.HasValue) lock (commands) commands.Add(e.Command.Value); }, coordinator, true, work => work());
                panel.Closed = () => closed = true;
                panel.BlockedChanged = value => blocked = value;
                panel.Start();
                rig.That(coordinator.Capture == HeldBack.Engine && !blocked, "the engine holds the input back");
                rig.That(Check.Wait(() => Neutral(host.Latest())), "neutral controller");

                int sent = host.Mark();
                Thread.Sleep(100);
                host.Tap("Cross");
                rig.That(Check.Wait(() => seen().Contains(PadCommand.Select)), "a tap reaches the panel",
                    string.Join(",", seen().Select(c => c.ToString()).ToArray()));
                host.Press("M1");
                Thread.Sleep(150);
                rig.That(host.Since(sent, "SEND ").Count == 0 && Neutral(host.Latest()), "nothing reaches the game");
                host.Release("M1");

                // Longer than the engine's timeout: the keep-alive holds it.
                Thread.Sleep(7000);
                host.Press("Triangle");
                Thread.Sleep(100);
                rig.That(coordinator.Capture == HeldBack.Engine && Neutral(host.Latest()), "kept alive");
                host.Release("Triangle");

                Thread.Sleep(100);
                host.Press("Circle");
                rig.That(Check.Wait(() => seen().Contains(PadCommand.Back)), "B reaches the panel");
                panel.RequestClose();
                rig.That(!closed, "stays open until the button is up");
                host.Release("Circle");
                rig.That(Check.Wait(() => { panel.Tick(DateTime.UtcNow); return closed; }), "closes on release");
                rig.That(coordinator.Capture == HeldBack.None, "capture released");
                // A button pressed before the engine has read the line stays hidden.
                Thread.Sleep(150);
                host.Press("Triangle");
                rig.That(Check.Wait(() => host.Latest().Buttons == 0x80), "the game has the controller again");
                host.Release("Triangle");

                // A type switch keeps the panel; the emergency stop closes it.
                closed = false;
                var again = new PadSession(e => { }, coordinator, true, work => work());
                again.Closed = () => closed = true;
                again.Start();
                rig.That(Check.Wait(() => Neutral(host.Latest())), "captured again");
                host.Press("Create Options L1 R1");
                rig.That(Check.Wait(() => closed, 6000), "closed by the emergency stop");
                host.Release("Create Options L1 R1");
                rig.NoRejections();
            }
        }

        internal static void Run(string hostPath)
        {
            using (var host = new Host(hostPath, "M3"))
            {
                using (var client = new Raw(host))
                {
                    var hello = client.Since(0, "HELLO 1 ").Single().Substring(8).Split(',');
                    Check.That(hello.Contains("capture"), "capture: listed in HELLO");
                    client.Load(1, "MAP M1 single key:41", "MAP Square single pad:L1", "MAP M3 single key:42",
                        "STICK left invertx=1");
                    client.Send("INPUT ON");

                    int sent = host.Mark();
                    host.Press("M1 Cross");
                    host.Send("sticks 250 128 128 10");
                    host.Send("gyro 500");
                    Check.That(host.Sent(sent, "K +41"), "capture: key held before");
                    int mark = client.Mark();
                    client.Capture();
                    Check.That(host.Sent(sent, "K +41", "K -41"), "capture: held key released");
                    Check.That(Check.Wait(() => Neutral(host.Latest())), "capture: neutral controller");
                    Check.That(Check.Wait(() => client.Since(mark, "INPUT ").Any(l =>
                            l == "INPUT 40001 250 128 128 10 0 0 128 128 128 128 0 0")),
                        "capture: physical input with neutral tuned values",
                        string.Join(" / ", client.Since(mark, "INPUT ").ToArray()));

                    // Keep-alive: no second line; nothing is mapped, not even the mode button.
                    mark = client.Mark();
                    sent = host.Mark();
                    client.Send("CAPTURE ON");
                    host.Press("Square M3");
                    host.Press("L1");
                    host.Release("Square M3 L1");
                    Thread.Sleep(150);
                    Check.That(client.Since(mark, "CAPTURE").Count == 0, "capture: keep-alive is silent");
                    Check.That(host.Since(sent, "SEND ").Count == 0 && host.Since(sent, "TYPE").Count == 0,
                        "capture: nothing acts");
                    Check.That(Neutral(host.Latest()), "capture: still neutral");

                    // A tap shorter than the INPUT interval is still seen.
                    host.Release("M1 Cross");
                    Thread.Sleep(150);
                    for (var i = 0; i < 5; i++)
                    {
                        mark = client.Mark();
                        host.Press("Circle");
                        host.Release("Circle");
                        Check.That(Check.Wait(() => { var b = Buttons(client, mark); return b.Contains("2") && b.Last() == "0"; }),
                            "capture: short tap reported", string.Join(",", Buttons(client, mark).ToArray()));
                        Thread.Sleep(50);
                    }

                    // Held through the end: hidden until let go.
                    host.Send("triggers 200 0");
                    host.Press("Circle");
                    host.Send("sticks 128 128 250 128");
                    host.Send("gyro 0");
                    mark = client.Mark();
                    client.Send("CAPTURE OFF");
                    Check.That(client.Got(mark, "CAPTURE OFF"), "capture: ends");
                    Thread.Sleep(100);
                    Check.That(Neutral(host.Latest()), "capture: held input stays hidden");
                    host.Release("Circle");
                    host.Send("triggers 0 0");
                    host.Send("sticks 128 128 128 128");
                    host.Press("Circle");
                    Check.That(Check.Wait(() => host.Latest().Buttons == 0x40), "capture: works again after release");
                    host.Release("Circle");

                    // Six seconds without a keep-alive.
                    mark = client.Mark();
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    client.Capture();
                    Check.That(client.Got(mark, "CAPTURE OFF", 8000), "capture: times out");
                    Check.That(watch.ElapsedMilliseconds >= 5800 && watch.ElapsedMilliseconds < 7500,
                        "capture: after six seconds", watch.ElapsedMilliseconds + " ms");

                    // STOP ends and refuses capture.
                    client.Capture();
                    mark = client.Mark();
                    client.Send("STOP");
                    Check.That(client.Got(mark, "CAPTURE OFF") && client.Got(mark, "STOPPED"), "capture: STOP ends it");
                    mark = client.Mark();
                    client.Send("CAPTURE ON");
                    Check.That(client.Got(mark, "CAPTURE OFF") && client.Since(mark, "CAPTURE ON").Count == 0,
                        "capture: refused while stopped");
                    client.Send("RESUME");
                    Check.That(client.Got(mark, "RESUMED"), "capture: resumed");

                    // The controller's own emergency stop.
                    client.Capture();
                    mark = client.Mark();
                    host.Press("Create Options L1 R1");
                    Check.That(client.Got(mark, "CAPTURE OFF") && client.Got(mark, "STOPPED"),
                        "capture: emergency stop combo");
                    host.Release("Create Options L1 R1");
                    client.Load(2);

                    client.Capture();
                    host.Press("Cross");
                    Thread.Sleep(100);
                    Check.That(Neutral(host.Latest()), "capture: on before the client leaves");
                    host.Release("Cross");
                }

                // A gone client ends capture; the next one starts without it.
                Thread.Sleep(100);
                host.Press("Triangle");
                Check.That(Check.Wait(() => host.Latest().Buttons == 0x80), "capture: disconnect ends it");
                using (var client = new Raw(host))
                {
                    Thread.Sleep(100);
                    Check.That(client.Since(0, "CAPTURE").Count == 0, "capture: off on a new connection");
                }
                host.Release("Triangle");
            }
        }
    }
}
