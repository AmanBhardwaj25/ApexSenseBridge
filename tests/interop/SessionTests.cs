using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    // The whole path: toolset, coordinator, channel, pipe, engine.
    internal static class SessionTests
    {
        private const string App = "Interop Game";
        private const int Ps = 0x0001, Mute = 0x0004, Square = 0x0010, Cross = 0x0020, Circle = 0x0040,
            L1 = 0x0100, R1 = 0x0200;

        private static RemapMapping Map(string sources, string activator, string action,
            int turbo = 0, bool toggle = false, bool hold = false)
        {
            return new RemapMapping
            {
                Sources = sources.Split('+').ToList(), Activator = activator, Action = action,
                Turbo = turbo, Toggle = toggle, Hold = hold
            };
        }

        private static RemapProfile Everything()
        {
            var p = new RemapProfile { Name = "everything" };
            p.Mappings.AddRange(new[]
            {
                Map("Cross", "single", "key:11+41"), Map("Circle", "single", "pad:Square"),
                Map("Square", "single", "mouse:left"), Map("Triangle", "single", "wheel:up"),
                Map("L1", "single", "none"), Map("R1", "single", "run:web"),
                Map("L3", "start", "key:42"), Map("L3", "release", "key:43"),
                Map("R3", "start", "key:44", hold: true), Map("Create", "long", "key:45"),
                Map("Options", "double", "key:46"), Map("PS", "triple", "key:47"),
                Map("TouchpadClick", "single", "pad:Mute"), Map("DpadUp", "single", "key:0Dn"),
                Map("DpadDown", "single", "key:48", turbo: 100), Map("DpadLeft", "single", "key:49", toggle: true),
                Map("M1", "single", "mouse:x1"), Map("M2", "single", "pad:L1+R1"), Map("M3", "single", "key:4A"),
                Map("M4", "single", "run:louder"), Map("DpadRight+Circle", "single", "key:4B")
            });
            p.Actions["web"] = new TrayAction { Type = "url", Url = "https://example.com/" };
            p.Actions["louder"] = new TrayAction { Type = "media", Command = "volumeUp" };
            p.Timings = new RemapTimings { Long = 200, Multi = 200, Shortcut = 80 };
            p.LeftStick.Inner = 10; p.LeftStick.Outer = 5; p.LeftStick.Anti = 5; p.LeftStick.Sensitivity = 120;
            p.LeftStick.Curve = new List<int> { 10, 5, 40, 30, 60, 55, 90, 90 };
            p.LeftStick.Rotate = 10;
            p.RightStick.InvertX = true; p.RightStick.InvertY = true;
            p.SwapSticks = true;
            p.LeftTrigger.Start = 10; p.LeftTrigger.End = 80;
            p.RightTrigger.Curve = new List<int> { 20, 10, 40, 20, 60, 40, 80, 70 };
            p.GyroSensitivity = 200;
            return p;
        }

        internal static void Run(string hostPath)
        {
            using (var host = new Host(hostPath, "M3"))
            {
                var settings = new TraySettings();
                var toolset = new ProfileToolset(settings, new ProfileStore(), () => true);
                var applied = toolset.Apply(App, Everything());
                Check.That(applied.Success, "profile saved", string.Join(" ", applied.Errors.ToArray()));

                var releaser = new FakeReleaser();
                var platform = new FakePlatform();
                var notices = new List<string>();
                var inputs = new List<MappingInput>();
                SessionEndpoint endpoint = null;
                MappingChannel channel = null;
                var appKey = RemapProfile.AppKey(App);
                var live = new SessionEndpoint { Token = host.Token, ProcessId = host.Id, AppKey = appKey, ModeButton = "M3" };
                using (var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                    s => channel = new MappingChannel(MappingChannel.PipeName(s.Token), () => host.Exited, releaser),
                    new ActionRunner(platform, a => true), work => work()))
                {
                    coordinator.Notice += (kind, detail) => { lock (notices) notices.Add(kind + " " + detail); };
                    coordinator.InputReceived += input => { lock (inputs) inputs.Add(input); };
                    Func<uint> loaded = () => coordinator.LoadedRevision;

                    endpoint = live;
                    coordinator.SessionChanged();
                    Check.That(Check.Wait(() => coordinator.ChannelReady, 5000), "handshake");
                    Check.That(Check.Wait(() => loaded() > 0), "profile with every feature accepted",
                        string.Join(" ", notices.ToArray()));

                    Actions(host, platform, channel);
                    Tuning(host);
                    Input(host, coordinator, inputs);
                    Stops(host, coordinator, live, e => endpoint = e, notices);
                    Reconnect(host, coordinator, live, e => endpoint = e, releaser);
                    ProfileChange(host, coordinator, toolset, () => channel);

                    Check.That(releaser.Released.Count == 0, "nothing released while the engine lived");
                    Kill(host, () => channel, releaser);
                    Check.That(!notices.Any(n => n.StartsWith("ProfileRejected") || n.StartsWith("ActionFailed")),
                        "no rejection or action failure", string.Join(" ", notices.ToArray()));
                }
            }
        }

        private static void Actions(Host host, FakePlatform platform, MappingChannel channel)
        {
            int m = host.Mark();
            host.Press("Cross");
            Check.That(host.Sent(m, "K +11", "K +41"), "keys pressed in order");
            Check.That(Check.Wait(() => channel.Held.SequenceEqual(new[] { "k:11", "k:41" })), "HELD reaches the Tray",
                string.Join(",", channel.Held.ToArray()));
            host.Release("Cross");
            Check.That(host.Sent(m, "K +11", "K +41", "K -41", "K -11"), "keys released in reverse");
            Check.That(Check.Wait(() => channel.Held.Count == 0), "HELD empty after release");

            host.Press("Circle");
            Check.That(Check.Wait(() => (host.Latest().Buttons & (Square | Circle)) == Square), "pad:Square");
            host.Release("Circle");
            Check.That(Check.Wait(() => host.Latest().Buttons == 0), "pad released");

            m = host.Mark();
            host.Tap("Square");
            Check.That(host.Sent(m, "M +0", "M -0"), "mouse:left");
            m = host.Mark();
            host.Tap("Triangle");
            Check.That(host.Sent(m, "W +0"), "wheel:up");
            m = host.Mark();
            host.Tap("L1", 100);
            Thread.Sleep(50);
            Check.That(host.Since(m, "SEND ").Count == 0 && host.Since(m, "STATE ").All(l => l.Split(' ')[1] == "0"), "none");

            host.Tap("R1");
            Check.That(Check.Wait(() => platform.Calls.Contains("url https://example.com/")), "RUN opens the url");
            host.Tap("M4");
            Check.That(Check.Wait(() => platform.Calls.Contains("keys AF")), "RUN taps the media key");

            m = host.Mark();
            host.Press("L3");
            Check.That(host.Sent(m, "K +42", "K -42"), "start fires on press");
            host.Release("L3");
            Check.That(host.Sent(m, "K +43", "K -43"), "release fires on release");
            m = host.Mark();
            host.Press("R3");
            Thread.Sleep(150);
            Check.That(host.Sent(m, "K +44") && !host.Since(m, "SEND ").Contains("SEND K -44"), "start hold=1 holds");
            host.Release("R3");
            Check.That(host.Sent(m, "K -44"), "start hold=1 releases");
            m = host.Mark();
            host.Press("Create");
            Thread.Sleep(350);
            Check.That(host.Sent(m, "K +45"), "long press");
            host.Release("Create");
            Check.That(host.Sent(m, "K -45"), "long press released");
            m = host.Mark();
            host.Tap("Options");
            Thread.Sleep(30);
            host.Tap("Options");
            Check.That(host.Sent(m, "K +46", "K -46"), "double press");
            Thread.Sleep(300);
            m = host.Mark();
            for (int i = 0; i < 3; i++) { host.Tap("PS"); Thread.Sleep(30); }
            Check.That(host.Sent(m, "K +47", "K -47"), "triple press");

            host.Press("TouchpadClick");
            Check.That(Check.Wait(() => host.Latest().Buttons == Mute), "pad:Mute");
            host.Release("TouchpadClick");
            Check.Wait(() => host.Latest().Buttons == 0);

            m = host.Mark();
            host.Press("DpadUp");
            Check.That(host.Sent(m, "K +10D"), "number pad Enter");
            Check.That(Check.Wait(() => channel.Held.SequenceEqual(new[] { "k:0Dn" })), "HELD writes 0Dn",
                string.Join(",", channel.Held.ToArray()));
            host.Release("DpadUp");
            Check.That(host.Sent(m, "K -10D"), "number pad Enter released");

            m = host.Mark();
            host.Press("DpadDown");
            Thread.Sleep(500);
            host.Release("DpadDown");
            Thread.Sleep(100);
            var turbo = host.Since(m, "SEND ");
            Check.That(turbo.Count(l => l == "SEND K +48") >= 3 &&
                       turbo.Count(l => l == "SEND K +48") == turbo.Count(l => l == "SEND K -48"),
                "turbo repeats and ends released", turbo.Count.ToString());

            m = host.Mark();
            host.Tap("DpadLeft");
            Thread.Sleep(100);
            Check.That(host.Sent(m, "K +49") && !host.Since(m, "SEND ").Contains("SEND K -49"), "toggle on");
            host.Tap("DpadLeft");
            Check.That(host.Sent(m, "K -49"), "toggle off");

            m = host.Mark();
            host.Tap("M1");
            Check.That(host.Sent(m, "M +3", "M -3"), "mouse:x1");
            host.Press("M2");
            Check.That(Check.Wait(() => host.Latest().Buttons == (L1 | R1)), "pad:L1+R1");
            host.Release("M2");
            Check.Wait(() => host.Latest().Buttons == 0);
            m = host.Mark();
            host.Tap("M3");
            Check.That(host.Sent(m, "K +4A", "K -4A"), "mode button tap");

            m = host.Mark();
            host.Press("DpadRight Circle");
            Check.That(host.Sent(m, "K +4B"), "shortcut");
            Thread.Sleep(50);
            Check.That(host.Latest().Buttons == 0 && host.Latest().Dpad == 0, "shortcut hides its members");
            host.Release("DpadRight Circle");
            Check.That(host.Sent(m, "K -4B"), "shortcut released");
        }

        private static void Tuning(Host host)
        {
            host.Send("sticks 255 128 128 128");
            Check.That(Check.Wait(() => host.Latest().Lx != 255 && host.Latest().Rx < 56), "swapped and tuned",
                host.Latest().Lx + " " + host.Latest().Rx);
            host.Send("sticks 128 128 128 128");
            host.Send("triggers 100 100");
            Check.That(Check.Wait(() => host.Latest().L2 != 100 && host.Latest().R2 != 100 && host.Latest().L2 > 0),
                "trigger tuning", host.Latest().L2 + " " + host.Latest().R2);
            host.Send("triggers 0 0");
            host.Send("gyro 1000");
            Check.That(Check.Wait(() => host.Latest().Gyro == 2000), "gyro sensitivity", host.Latest().Gyro.ToString());
            host.Send("gyro 0");
        }

        private static void Input(Host host, RemappingCoordinator coordinator, List<MappingInput> inputs)
        {
            Func<MappingInput> last = () => { lock (inputs) return inputs.LastOrDefault(); };
            coordinator.SetInputStreaming(true);
            Thread.Sleep(100);
            host.Press("Cross M1");
            host.Send("sticks 200 128 128 128");
            Check.That(Check.Wait(() => last() != null && last().Buttons == (1u | 1u << 18) && last().Raw[0] == 200 &&
                                        last().Tuned[2] != 128), "live input line");
            host.Release("Cross M1");
            host.Send("sticks 128 128 128 128");
            Check.That(Check.Wait(() => last() != null && last().Buttons == 0 && last().Raw[0] == 128),
                "live input returns to rest");
            coordinator.SetInputStreaming(false);
            Thread.Sleep(100);
            int count;
            lock (inputs) count = inputs.Count;
            host.Tap("Cross", 100);
            Thread.Sleep(100);
            lock (inputs) Check.That(inputs.Count == count, "no input lines after INPUT OFF");
        }

        private static void Stops(Host host, RemappingCoordinator coordinator, SessionEndpoint live,
            Action<SessionEndpoint> setEndpoint, List<string> notices)
        {
            host.Press("Square");
            int m = host.Mark();
            host.Press("Create Options L1 R1");
            Check.That(Check.Wait(() => coordinator.IsStopped), "controller combo stops");
            Check.That(Check.Wait(() => host.Since(m, "PULSE").Count == 1), "rumble pulse");
            Check.That(host.Sent(m, "M -0"), "stop releases what was held");
            host.Release("Create Options L1 R1 Square");
            m = host.Mark();
            host.Press("Cross");
            Check.That(Check.Wait(() => host.Latest().Buttons == Cross), "stopped passes plain input");
            host.Release("Cross");
            Check.That(host.Since(m, "SEND ").Count == 0, "stopped sends nothing");

            // Reconnect while stopped: the new channel learns it and sends no profile.
            setEndpoint(null);
            coordinator.SessionChanged();
            Check.That(!coordinator.IsStopped, "no session, not stopped");
            setEndpoint(live);
            coordinator.SessionChanged();
            Check.That(Check.Wait(() => coordinator.ChannelReady && coordinator.IsStopped), "HELLO says stopped");
            Thread.Sleep(200);
            Check.That(coordinator.LoadedRevision == 0, "no profile while stopped");
            host.Press("Cross");
            Check.That(Check.Wait(() => host.Latest().Buttons == Cross), "still stopped after reconnect");
            host.Release("Cross");

            coordinator.Resume();
            Check.That(!coordinator.IsStopped && Check.Wait(() => coordinator.LoadedRevision > 0), "resume loads the profile");
            Thread.Sleep(50);
            m = host.Mark();
            host.Tap("Cross");
            Check.That(host.Sent(m, "K +11", "K +41", "K -41", "K -11"), "mappings work after resume");

            host.Press("Cross");
            host.Sent(m, "K +11");
            m = host.Mark();
            coordinator.EmergencyStop();
            Check.That(coordinator.IsStopped && host.Sent(m, "K -41", "K -11"), "Tray stop releases keys");
            host.Release("Cross");
            coordinator.Resume();
            uint before = coordinator.LoadedRevision;
            Check.That(Check.Wait(() => !coordinator.IsStopped && coordinator.LoadedRevision >= before), "resumed again");
            Thread.Sleep(100);
            Check.That(!coordinator.IsStopped, "stays resumed");
        }

        private static void Reconnect(Host host, RemappingCoordinator coordinator, SessionEndpoint live,
            Action<SessionEndpoint> setEndpoint, FakeReleaser releaser)
        {
            setEndpoint(null);
            coordinator.SessionChanged();
            int m = host.Mark();
            host.Tap("Cross");
            Check.That(host.Sent(m, "K +11", "K -11"), "engine keeps the profile without a client");
            host.Tap("R1");
            setEndpoint(live);
            coordinator.SessionChanged();
            Check.That(Check.Wait(() => coordinator.ChannelReady && coordinator.LoadedRevision > 0), "reconnected");
            Check.That(releaser.Released.Count == 0, "a disconnect releases nothing");
        }

        private static void ProfileChange(Host host, RemappingCoordinator coordinator, ProfileToolset toolset,
            Func<MappingChannel> channel)
        {
            Thread.Sleep(50);
            int m = host.Mark();
            host.Press("Cross");
            Check.That(host.Sent(m, "K +11", "K +41"), "held before the change");
            uint before = coordinator.LoadedRevision;
            var next = toolset.Read(App);
            next.Mappings.First(x => x.Sources[0] == "Cross").Action = "key:11+50";
            next.Actions["web"].Url = "https://example.org/";
            Check.That(toolset.Apply(App, next).Success, "changed profile saved");
            Check.That(Check.Wait(() => coordinator.LoadedRevision > before), "new revision loaded");
            Check.That(host.Sent(m, "K +11", "K +41", "K -41", "K -11"), "profile change releases held keys");
            Thread.Sleep(400);
            Check.That(!host.Since(m, "SEND ").Contains("SEND K +50") && channel().Held.Count == 0,
                "a button held over the change does nothing");
            host.Release("Cross");
            Thread.Sleep(30);
            host.Press("Cross");
            Check.That(host.Sent(m, "K +11", "K +50"), "new mapping after a fresh press");
            host.Release("Cross");
            Check.That(host.Sent(m, "K -50", "K -11"), "new mapping released");
        }

        private static void Kill(Host host, Func<MappingChannel> channel, FakeReleaser releaser)
        {
            host.Press("Cross");
            Check.That(Check.Wait(() => channel().Held.Count == 2), "two keys held");
            host.Press("DpadUp");
            host.Press("Square");
            var expected = new[] { "k:11", "k:50", "k:0Dn", "m:left" };
            Check.That(Check.Wait(() => channel().Held.SequenceEqual(expected)), "held before the kill",
                string.Join(",", channel().Held.ToArray()));
            host.Kill();
            Check.That(Check.Wait(() => releaser.Released.Count >= 4, 8000), "releaser called after the kill");
            Thread.Sleep(200);
            Check.That(releaser.Released.SequenceEqual(expected.Reverse()), "exactly the held keys, last first",
                string.Join(",", releaser.Released.ToArray()));
        }

        // RUN names the revision of the profile that triggered it.
        internal static void Revisions(Host host, Client client)
        {
            foreach (var id in new[] { "first", "second" })
            {
                Check.That(client.Accepts(new[] { "MAP Cross single run:" + id }), "run profile", client.Error);
                Thread.Sleep(30);
                host.Tap("Cross");
                Check.That(Check.Wait(() => client.Runs.LastOrDefault() == id + " " + client.Revision),
                    "RUN " + id + " with its revision", string.Join(";", client.Runs.ToArray()));
            }
        }
    }
}
