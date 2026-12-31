using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    // Mouse and keyboard mode over the real pipe, with raw lines.
    internal static class MouseModeTests
    {
        private sealed class Raw : IDisposable
        {
            private readonly NamedPipeClientStream pipe;
            private readonly List<string> lines = new List<string>();

            internal Raw(Host host)
            {
                pipe = new NamedPipeClientStream(".", "ApexSenseBridge.Mapping." + host.Token,
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(5000);
                new Thread(Read) { IsBackground = true }.Start();
                Send("HELLO 1");
                Check.That(Check.Wait(() => Since(0, "HELLO 1 ").Count == 1), "mouse: handshake");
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

            internal bool Answer(string command, string expected)
            {
                var mark = Mark();
                Send(command);
                return Got(mark, expected);
            }

            internal bool Got(int mark, string line)
            {
                return Check.Wait(() => Since(mark, line).Contains(line));
            }

            internal bool Block(string name, uint revision, params string[] body)
            {
                var mark = Mark();
                Send(name + " BEGIN " + revision);
                foreach (var line in body) Send(line);
                Send(name + " END " + revision);
                return Got(mark, name + " OK " + revision);
            }

            public void Dispose() { pipe.Dispose(); }
        }

        private static readonly string[] Layout =
        {
            "STICK right role=pointer speed=50", "STICK left role=scroll speed=40",
            "MAP R2 single mouse:left", "MAP Cross single key:0D", "MAP Triangle single run:keyboard"
        };

        private static bool Moved(Host host, string kind, Func<int, int, bool> direction)
        {
            var mark = host.Mark();
            return Check.Wait(() => host.Since(mark, kind + " ").Any(line =>
            {
                var parts = line.Split(' ');
                return direction(int.Parse(parts[1]), int.Parse(parts[2]));
            }));
        }

        private static bool Still(Host host)
        {
            Thread.Sleep(100);
            var mark = host.Mark();
            Thread.Sleep(150);
            return host.Since(mark, "MOVE ").Count == 0 && host.Since(mark, "SCROLL ").Count == 0;
        }

        private static bool Neutral(Host host)
        {
            return Check.Wait(() =>
            {
                var state = host.Latest();
                return state.Buttons == 0 && state.Dpad == 0 && state.L2 == 0 && state.R2 == 0 &&
                    state.Lx == 128 && state.Ly == 128 && state.Rx == 128 && state.Ry == 128;
            });
        }

        internal static void Run(string hostPath)
        {
            using (var host = new Host(hostPath, "M3"))
            {
                using (var client = new Raw(host))
                {
                    var hello = client.Since(0, "HELLO 1 ").Single();
                    Check.That(hello.Substring(8).Split(',').Contains("mouse"), "mouse: capability", hello);
                    Check.That(client.Answer("MOUSE ON", "MOUSE OFF"), "mouse: refused without a layout");
                    Check.That(client.Block("LAYOUT", 1, Layout), "mouse: layout");
                    Check.That(client.Block("PROFILE", 2, "MAP M1 single mousemode", "MAP Cross single key:41"),
                        "mouse: profile");

                    var sends = host.Mark();
                    var lines = client.Mark();
                    host.Tap("M1", 60);
                    Check.That(client.Got(lines, "MOUSE ON"), "mouse: switched by a button");
                    Check.That(Check.Wait(() => host.Since(sends, "BUZZ 1").Count == 1), "mouse: one pulse");
                    host.Press("Cross");
                    Check.That(host.Sent(sends, "K +D"), "mouse: the layout's key");
                    Check.That(Neutral(host), "mouse: neutral with a button down");
                    host.Release("Cross");
                    Check.That(host.Sent(sends, "K +D", "K -D"), "mouse: key released");

                    host.Send("sticks 128 128 255 128");
                    Check.That(Moved(host, "MOVE", (x, y) => x > 0 && y == 0), "mouse: pointer moves right");
                    Check.That(Neutral(host), "mouse: neutral while pointing");
                    host.Send("sticks 128 0 128 128");
                    Check.That(Moved(host, "SCROLL", (x, y) => x == 0 && y > 0), "mouse: scrolls up");
                    host.Send("sticks 128 128 128 128");
                    Check.That(Still(host), "mouse: centred sticks stop it");

                    sends = host.Mark();
                    lines = client.Mark();
                    host.Tap("Triangle");
                    Check.That(client.Got(lines, "RUN keyboard 1"), "mouse: run carries the layout's revision");

                    host.Send("triggers 0 255");
                    host.Send("sticks 128 128 255 128");
                    Check.That(host.Sent(sends, "M +0"), "mouse: left click held");
                    Check.That(client.Answer("CAPTURE ON", "CAPTURE ON"), "mouse: captured");
                    Check.That(host.Sent(sends, "M +0", "M -0") && Still(host), "mouse: capture suspends it");
                    Check.That(client.Since(lines, "MOUSE ").Count == 0, "mouse: capture keeps the mode");
                    host.Send("triggers 0 0");
                    host.Send("sticks 128 128 128 128");
                    Check.That(client.Answer("CAPTURE OFF", "CAPTURE OFF"), "mouse: capture ended");
                    host.Send("sticks 128 128 255 128");
                    Check.That(Moved(host, "MOVE", (x, y) => x > 0), "mouse: back after capture");

                    lines = client.Mark();
                    client.Send("MOUSE OFF");
                    Check.That(client.Got(lines, "MOUSE OFF"), "mouse: off");
                    Check.That(Still(host) && Neutral(host), "mouse: the held stick waits for release");
                    host.Send("sticks 128 128 128 128");
                    host.Send("sticks 128 128 255 128");
                    Check.That(Check.Wait(() => host.Latest().Rx == 255), "mouse: the pad is back");
                    host.Send("sticks 128 128 128 128");

                    Check.That(client.Answer("MOUSE ON", "MOUSE ON"), "mouse: on by the client");
                    lines = client.Mark();
                    client.Send("STOP");
                    Check.That(client.Got(lines, "MOUSE OFF") && client.Got(lines, "STOPPED"),
                        "mouse: the emergency stop ends it");
                    Check.That(client.Answer("MOUSE ON", "MOUSE OFF"), "mouse: refused while stopped");
                    Check.That(client.Answer("RESUME", "RESUMED"), "mouse: resumed");
                    Check.That(client.Answer("MOUSE ON", "MOUSE ON"), "mouse: on again");
                    Check.That(client.Answer("LAYOUT", "LAYOUT CLEARED"), "mouse: layout removed");
                    Check.That(client.Block("LAYOUT", 3, Layout), "mouse: layout again");
                    Check.That(client.Answer("MOUSE ON", "MOUSE ON"), "mouse: on for the disconnect");
                    host.Send("triggers 0 0");
                    sends = host.Mark();
                    host.Send("triggers 0 255");
                    host.Send("sticks 128 128 255 128");
                    Check.That(host.Sent(sends, "M +0"), "mouse: click before the disconnect");
                }
                Check.That(host.Sent(0, "M -0") && Still(host), "mouse: the disconnect releases everything");
                host.Send("triggers 0 0");
                host.Send("sticks 128 128 128 128");
                using (var client = new Raw(host))
                    Check.That(client.Answer("MOUSE ON", "MOUSE OFF"), "mouse: the layout went with the client");
            }
        }
    }
}
