using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ApexSenseBridgeTray.InteropTests
{
    // Does the engine accept exactly what the Tray accepts?
    internal static class AgreementTests
    {
        private const string Mode = "M3";

        internal static void Keys(Client client)
        {
            foreach (var key in KeyCatalogue.Keys)
                Check.That(client.Accepts(new[] { "MAP Cross single key:" + key.Token }),
                    "catalogue key " + key.Name + " " + key.Token, client.Error);

            var tokens = Enumerable.Range(0, 256).Select(i => i.ToString("X2", CultureInfo.InvariantCulture))
                .Concat(new[] { "a", "1", "0a", "0Dn", "0dn", "0DN", "41n", "Dn", "100", "041", "G1", "n" });
            foreach (var token in tokens)
            {
                ushort vk;
                bool numberPad;
                bool tray = KeyCatalogue.TryParse(token, out vk, out numberPad);
                bool engine = client.Accepts(new[] { "MAP Cross single key:" + token });
                Check.That(tray == engine, "key token " + token, "Tray " + tray + ", engine " + engine);
            }
        }

        private static RemapProfile Base()
        {
            var profile = new RemapProfile { Id = "table", Name = "table" };
            profile.Mappings.Add(RemapMapping.Single("Cross", "pad:Circle"));
            return profile;
        }

        private static RemapMapping Map(string sources, string activator, string action)
        {
            return new RemapMapping { Sources = sources.Split('+').ToList(), Activator = activator, Action = action };
        }

        internal static void InvalidTable(Client client)
        {
            var cases = new List<Tuple<string, Action<RemapProfile>>>();
            // Cases where Tray and engine are meant to differ, with the reason.
            var expected = new Dictionary<string, string>();
            Action<string, Action<RemapProfile>> add = (name, change) => cases.Add(Tuple.Create(name, change));
            Action<string, RemapMapping> map = (name, mapping) => add(name, p => p.Mappings.Add(mapping));
            Action<string, string> act = (name, action) => map(name, Map("Square", "single", action));

            map("unknown press type", Map("Square", "quad", "none"));
            add("no source", p => p.Mappings.Add(new RemapMapping()));
            map("five sources", Map("Square+L1+R1+L3+R3", "single", "none"));
            map("repeated source", Map("Square+Square", "single", "none"));
            map("unknown source", Map("Foo", "single", "none"));
            map("Mute as a source", Map("Mute", "single", "none"));
            map("triple shortcut", Map("Square+L1", "triple", "none"));
            map("mapped twice", Map("Cross", "single", "none"));
            add("shortcut twice", p =>
            {
                p.Mappings.Add(Map("Square+L1", "single", "none"));
                p.Mappings.Add(Map("L1+Square", "single", "none"));
            });
            foreach (var action in new[] { "bogus", "bogus:1", "pad:", "pad:M1", "pad:Foo", "pad:L1+R1+Cross", "pad:L1+L1",
                "pad:Mute+Mute", "pad:L1+Mute", "key:", "key:41+41", "key:41+042", "key:41+42+43+44+45+46",
                "key:41+42+43+44+45+46+47", "key:0D+0Dn", "key:41 turbo=50", "mouse:side", "mouse:", "wheel:x",
                "run:", "run:a b", "run:" + new string('a', 33), "none" })
                act("action " + action, action);
            add("run: with no such action", p => p.Mappings.Add(Map("Square", "single", "run:nothing")));
            expected["run: with no such action"] = "the engine only knows the ID";
            foreach (var turbo in new[] { -1, 39, 40, 2000, 2001 })
                add("turbo " + turbo, p => p.Mappings[0].Turbo = turbo);
            foreach (var activator in ProfileText.Activators)
                add("hold on " + activator, p => p.Mappings.Add(
                    new RemapMapping { Sources = { "Square" }, Activator = activator, Action = "none", Hold = true }));
            add("turbo on run:", p =>
            {
                p.Actions["x"] = new TrayAction { Type = "media", Command = "mute" };
                p.Mappings.Add(new RemapMapping { Sources = { "Square" }, Action = "run:x", Turbo = 100, Toggle = true });
            });
            expected["turbo on run:"] = "ProfileText.Lines leaves turbo and toggle out";
            // The Tray refuses the text; on the wire it reads as an action and an option.
            expected["action key:41 turbo=50"] = "the engine sees a valid line";
            map("mode button in a shortcut", Map(Mode + "+Square", "single", "none"));
            map("mode button long press", Map(Mode, "long", "none"));
            add("mode button turbo", p => p.Mappings.Add(
                new RemapMapping { Sources = { Mode }, Action = "key:41", Turbo = 100 }));
            foreach (var name in new[] { "mode button in a shortcut", "mode button long press", "mode button turbo" })
                expected[name] = "ProfileText.Lines leaves it out";

            foreach (var ms in new[] { 0, 1, 10000, 10001 })
            {
                add("long " + ms, p => p.Timings.Long = ms);
                add("multi " + ms, p => p.Timings.Multi = ms);
                add("shortcut " + ms, p => p.Timings.Shortcut = ms);
            }
            Action<string, Action<StickTuning>> stick = (name, change) => add("stick " + name, p => change(p.LeftStick));
            foreach (var v in new[] { -1, 90, 91 }) { stick("inner " + v, s => s.Inner = v); stick("anti " + v, s => s.Anti = v); stick("outer " + v, s => s.Outer = v); }
            stick("dead zones 95", s => { s.Inner = 50; s.Outer = 45; });
            stick("dead zones 96", s => { s.Inner = 50; s.Outer = 46; });
            foreach (var v in new[] { 9, 10, 400, 401 }) stick("sens " + v, s => s.Sensitivity = v);
            foreach (var v in new[] { -181, -180, 180, 181 }) stick("rotate " + v, s => s.Rotate = v);
            var curves = new Dictionary<string, int[]>
            {
                { "x not rising", new[] { 20, 20, 20, 40, 60, 60, 80, 80 } },
                { "y falling", new[] { 20, 50, 40, 40, 60, 60, 80, 80 } },
                { "x1 zero", new[] { 0, 0, 40, 40, 60, 60, 80, 80 } },
                { "x4 hundred", new[] { 20, 20, 40, 40, 60, 60, 100, 80 } },
                { "flat y", new[] { 1, 0, 2, 0, 3, 0, 99, 0 } },
                { "seven values", new[] { 20, 20, 40, 40, 60, 60, 80 } },
                { "over 100", new[] { 20, 20, 40, 40, 60, 60, 80, 101 } }
            };
            foreach (var curve in curves)
            {
                stick("curve " + curve.Key, s => s.Curve = curve.Value.ToList());
                add("trigger curve " + curve.Key, p => p.RightTrigger.Curve = curve.Value.ToList());
            }
            Action<int, int> trigger = (start, end) => add("trigger " + start + " to " + end,
                p => { p.LeftTrigger.Start = start; p.LeftTrigger.End = end; });
            trigger(-1, 100); trigger(90, 100); trigger(91, 100); trigger(0, 9); trigger(0, 10); trigger(0, 101);
            trigger(20, 24); trigger(20, 25);
            foreach (var v in new[] { 24, 25, 400, 401 }) add("gyro " + v, p => p.GyroSensitivity = v);

            foreach (var item in cases)
            {
                var profile = Base();
                item.Item2(profile);
                bool tray = ProfileText.Validate(profile, Mode).Count == 0;
                bool engine = client.Accepts(ProfileText.Lines(profile, Mode, Mode));
                string reason;
                if (expected.TryGetValue(item.Item1, out reason))
                    Check.That(!tray && engine, "table " + item.Item1, "Tray " + tray + ", engine " + engine);
                else if (tray != engine)
                    Check.That(false, "table " + item.Item1,
                        "Tray accepts " + tray + ", engine accepts " + engine + " " + client.Error);
                else Check.That(true, item.Item1);
            }
            Console.WriteLine("Table: " + cases.Count + " cases, " + expected.Count + " intended differences.");
        }

        internal static void Fuzz(Client client)
        {
            const int wanted = 2000, seed = 20261231;
            var random = new Random(seed);
            int valid = 0, tried = 0;
            while (valid < wanted && tried < wanted * 5)
            {
                tried++;
                var profile = RandomProfile(random);
                if (ProfileText.Validate(profile, Mode).Count != 0) continue;
                valid++;
                var lines = ProfileText.Lines(profile, Mode, Mode);
                if (!client.Accepts(lines))
                {
                    Check.That(false, "fuzz seed " + seed + " profile " + valid,
                        client.Error + " | " + string.Join(" / ", lines.ToArray()));
                    return;
                }
            }
            Check.That(valid == wanted, "fuzz reached " + wanted + " valid profiles", valid + " of " + tried);
            Console.WriteLine("Fuzz: " + valid + " valid profiles (of " + tried + " generated), seed " + seed + ".");
        }

        private static T Pick<T>(Random random, IList<T> items) { return items[random.Next(items.Count)]; }

        private static List<string> Some(Random random, IList<string> items, int count)
        {
            return items.OrderBy(i => random.Next()).Take(count).ToList();
        }

        private static List<int> Curve(Random random)
        {
            var x = Enumerable.Range(1, 99).OrderBy(i => random.Next()).Take(4).OrderBy(i => i).ToList();
            var y = Enumerable.Range(0, 4).Select(i => random.Next(101)).OrderBy(i => i).ToList();
            return Enumerable.Range(0, 4).SelectMany(i => new[] { x[i], y[i] }).ToList();
        }

        private static RemapProfile RandomProfile(Random random)
        {
            var profile = new RemapProfile { Id = "fuzz", Name = "fuzz" };
            profile.Actions["a_1"] = new TrayAction { Type = "media", Command = "mute" };
            profile.Actions["Long-Name-000000000000000000000x"] = new TrayAction { Type = "url", Url = "https://example.com/" };
            var targets = ProfileText.Sources.Where(s => !BackButtonMapping.ButtonNames.Contains(s))
                .Concat(new[] { ProfileText.Mute }).ToList();
            var tokens = KeyCatalogue.Keys.Select(k => k.Token).ToList();
            var seen = new HashSet<string>();
            int count = random.Next(0, random.Next(10) == 0 ? 120 : 16);
            for (int i = 0; i < count; i++)
            {
                var mapping = new RemapMapping();
                mapping.Sources = Some(random, ProfileText.Sources, random.Next(3) == 0 ? random.Next(2, 5) : 1);
                mapping.Activator = Pick(random, ProfileText.Activators);
                if (mapping.Sources.Count > 1 && mapping.Activator == "triple") mapping.Activator = "double";
                if (mapping.Sources.Contains(Mode)) { mapping.Sources = new List<string> { Mode }; mapping.Activator = "single"; }
                if (!seen.Add(string.Join("+", mapping.Sources.OrderBy(s => s).ToArray()) + mapping.Activator)) continue;
                switch (random.Next(6))
                {
                    case 0: mapping.Action = "none"; break;
                    case 1: mapping.Action = "pad:" + string.Join("+", Some(random, targets, random.Next(1, 3)).ToArray()); break;
                    case 2: mapping.Action = "key:" + string.Join("+", Some(random, tokens, random.Next(1, 7)).ToArray()); break;
                    case 3: mapping.Action = "mouse:" + Pick(random, ProfileText.MouseButtons); break;
                    case 4: mapping.Action = "wheel:" + Pick(random, ProfileText.WheelDirections); break;
                    default: mapping.Action = "run:" + Pick(random, profile.Actions.Keys.ToList()); break;
                }
                bool plain = mapping.Action.StartsWith("run:", StringComparison.Ordinal) || mapping.Sources.Contains(Mode);
                if (!plain && random.Next(4) == 0) mapping.Turbo = random.Next(40, 2001);
                if (!plain && random.Next(5) == 0) mapping.Toggle = true;
                if (mapping.Activator == "start" && random.Next(2) == 0) mapping.Hold = true;
                profile.Mappings.Add(mapping);
            }
            if (random.Next(2) == 0)
                profile.Timings = new RemapTimings { Long = random.Next(1, 10001), Multi = random.Next(1, 10001), Shortcut = random.Next(1, 10001) };
            foreach (var stick in new[] { profile.LeftStick, profile.RightStick })
            {
                if (random.Next(2) == 0) continue;
                stick.Inner = random.Next(91); stick.Outer = random.Next(Math.Min(90, 95 - stick.Inner) + 1);
                stick.Anti = random.Next(91); stick.Sensitivity = random.Next(10, 401); stick.Curve = Curve(random);
                stick.InvertX = random.Next(2) == 0; stick.InvertY = random.Next(2) == 0; stick.Rotate = random.Next(-180, 181);
            }
            profile.SwapSticks = random.Next(3) == 0;
            foreach (var trigger in new[] { profile.LeftTrigger, profile.RightTrigger })
            {
                if (random.Next(2) == 0) continue;
                trigger.Start = random.Next(91); trigger.End = random.Next(Math.Max(10, trigger.Start + 5), 101);
                trigger.Curve = Curve(random);
            }
            if (random.Next(3) == 0) profile.GyroSensitivity = random.Next(25, 401);
            return profile;
        }
    }
}
