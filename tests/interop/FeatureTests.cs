using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.InteropTests
{
    // One engine host with the whole Tray side over it, and its own profiles.
    internal sealed class Rig : IDisposable
    {
        internal const string App = "Interop Game";
        internal readonly Host Host;
        internal readonly TraySettings Settings = new TraySettings();
        internal readonly ProfileToolset Toolset;
        internal readonly RemappingCoordinator Coordinator;
        internal readonly FakePlatform Platform = new FakePlatform();
        internal readonly FakeReleaser Releaser = new FakeReleaser();
        internal MappingChannel Channel;
        private readonly string name;
        private readonly SessionEndpoint live;
        private SessionEndpoint endpoint;
        private readonly List<string> notices = new List<string>();
        private readonly List<string> menuLines = new List<string>();
        private readonly List<string> runs = new List<string>();

        internal Rig(string hostPath, string name, string mode = "M3")
        {
            this.name = name;
            Host = new Host(hostPath, mode);
            var store = new ProfileStore(Path.Combine(Common.DataFolder.Root, "interop-" + name));
            Toolset = new ProfileToolset(Settings, store, () => true);
            live = new SessionEndpoint
            { Token = Host.Token, ProcessId = Host.Id, AppKey = RemapProfile.AppKey(App), ModeButton = mode };
            Coordinator = new RemappingCoordinator(Toolset, Settings, () => endpoint, s =>
            {
                var channel = new MappingChannel(MappingChannel.PipeName(s.Token), () => Host.Exited, Releaser);
                channel.MenuReported += line => { lock (menuLines) menuLines.Add(Text(line)); };
                channel.RunRequested += (id, rev) => { lock (runs) runs.Add(id + " " + rev); };
                channel.ErrorReported += text => { lock (notices) notices.Add("Error " + text); };
                return Channel = channel;
            }, new ActionRunner(Platform, a => true), work => work());
            Coordinator.Notice += (kind, detail) => { lock (notices) notices.Add(kind + " " + detail); };
        }

        private static string Text(MenuLine line)
        {
            switch (line.Kind)
            {
                case MenuLineKind.Open: return "OPEN " + line.MenuId + " " + line.Revision;
                case MenuLineKind.At: return "AT " + line.Item + " " + line.SubItem;
                case MenuLineKind.Fired: return "FIRED " + line.Item + " " + line.SubItem;
                case MenuLineKind.Sub: return "SUB " + line.Item;
                default: return "CLOSE";
            }
        }

        internal List<string> Notices { get { lock (notices) return notices.ToList(); } }
        internal List<string> Runs { get { lock (runs) return runs.ToList(); } }
        internal int MenuMark { get { lock (menuLines) return menuLines.Count; } }
        internal List<string> Menus(int mark) { lock (menuLines) return menuLines.Skip(mark).ToList(); }

        internal void That(bool condition, string what, string detail = null)
        {
            Check.That(condition, name + ": " + what, detail);
        }

        internal bool Menu(int mark, string line)
        {
            bool seen = Check.Wait(() => Menus(mark).Contains(line));
            That(seen, "MENU " + line, "got " + string.Join("; ", Menus(mark).ToArray()));
            return seen;
        }

        // Exactly these sends since the mark, in this order.
        internal void Sends(int mark, string what, params string[] expected)
        {
            var wanted = expected.Select(e => "SEND " + e).ToList();
            Check.Wait(() => Host.Since(mark, "SEND ").Count >= wanted.Count);
            Thread.Sleep(80);
            var got = Host.Since(mark, "SEND ");
            That(got.SequenceEqual(wanted), what,
                "expected " + string.Join(", ", expected) + " got " + string.Join(", ", got.Select(l => l.Substring(5)).ToArray()));
        }

        internal void Connect()
        {
            uint before = Coordinator.LoadedRevision;
            endpoint = live;
            Coordinator.SessionChanged();
            That(Check.Wait(() => Coordinator.ChannelReady && Coordinator.LoadedRevision > before, 5000),
                "connected and profile accepted", string.Join(" | ", Notices.ToArray()));
            // OVERLAY is queued before the profile; this lets the engine loop take both.
            Thread.Sleep(30);
        }

        internal void Disconnect()
        {
            endpoint = null;
            Coordinator.SessionChanged();
        }

        internal void Apply(string key, RemapProfile profile, bool expectSend = true)
        {
            uint before = Coordinator.LoadedRevision;
            var result = Toolset.Apply(key, profile);
            That(result.Success, "apply " + key, string.Join(" ", result.Errors.ToArray()));
            if (expectSend && Coordinator.ChannelReady) Loaded(before, "after apply " + key);
        }

        internal void Loaded(uint before, string what)
        {
            That(Check.Wait(() => Coordinator.LoadedRevision > before), "new revision " + what,
                string.Join(" | ", Notices.ToArray()));
        }

        internal void Aim(bool right, int sector, int count)
        {
            var angle = (sector - 1) * 2 * Math.PI / count;
            var x = 128 + (int)Math.Round(Math.Sin(angle) * 127);
            var y = 128 - (int)Math.Round(Math.Cos(angle) * 127);
            Host.Send(right ? "sticks 128 128 " + x + " " + y : "sticks " + x + " " + y + " 128 128");
        }

        internal void Centre() { Host.Send("sticks 128 128 128 128"); }

        // Every press the engine sent was released again.
        internal void Balanced()
        {
            Thread.Sleep(100);
            var down = new List<string>();
            foreach (var line in Host.Since(0, "SEND "))
            {
                var parts = line.Split(' ');
                if (parts[1] == "W") continue;
                var id = parts[1] + parts[2].Substring(1);
                if (parts[2][0] == '+') down.Add(id);
                else That(down.Remove(id), "release of something pressed", line);
            }
            That(down.Count == 0, "nothing left down", string.Join(",", down.ToArray()));
        }

        internal void NoRejections()
        {
            var bad = Notices.Where(n => n.StartsWith("ProfileRejected") || n.StartsWith("ActionFailed") ||
                                         n.StartsWith("Error")).ToList();
            That(bad.Count == 0, "no rejection or error", string.Join(" | ", bad.ToArray()));
        }

        public void Dispose()
        {
            Coordinator.Dispose();
            Host.Dispose();
        }
    }

    internal static class FeatureTests
    {
        private const int L1 = 0x0100, Square = 0x0010, Triangle = 0x0080, Cross = 0x0020;
        private const string Global = RemapProfile.GlobalKey;

        private static RemapMapping Map(string sources, string action, string activator = "single")
        {
            return new RemapMapping { Sources = sources.Split('+').ToList(), Activator = activator, Action = action };
        }

        private static RadialItem Item(string action, string label = null, string icon = null, int turbo = 0,
            bool toggle = false, params RadialItem[] sub)
        {
            return new RadialItem
            { Action = action, Label = label, Icon = icon, Turbo = turbo, Toggle = toggle, Items = sub.ToList() };
        }

        private static RadialMenu Menu(string id, params RadialItem[] items)
        {
            return new RadialMenu { Id = id, Name = id, Items = items.ToList() };
        }

        private static TrayAction Web() { return new TrayAction { Type = "url", Url = "https://example.com/" }; }

        // 1. The untouched global defaults.
        internal static void Defaults(string hostPath)
        {
            var defaults = GlobalDefaults.Profile(GlobalDefaults.English);
            var errors = ProfileText.Validate(defaults, "M3");
            Check.That(errors.Count == 0, "defaults: Tray validates them", string.Join(" ", errors.ToArray()));
            foreach (var mode in new[] { "M1", "M2", "M4" })
                using (var host = new Host(hostPath, mode))
                using (var client = new Client(host))
                    Check.That(client.Accepts(ProfileText.Lines(defaults, mode, mode)),
                        "defaults: accepted with mode button " + mode, client.Error);
            using (var rig = new Rig(hostPath, "defaults"))
            {
                Check.That(rig.Settings.GetModeButton() == "M3", "defaults: M3 is the default mode button");
                var lines = ProfileText.Lines(rig.Toolset.Read(Rig.App), "M3", "M3");
                rig.That(lines.Contains("MAP M4 single menu:general") && lines.Contains("MAP M2 single switcher"),
                    "M4 menu and M2 switcher are sent", string.Join(" / ", lines.ToArray()));
                rig.Coordinator.SetOverlayReady(true);
                rig.Connect();
                var host = rig.Host;

                int m = host.Mark(), menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 1, 9);
                rig.Menu(menu, "AT 1 0");
                host.Release("M4");
                rig.Menu(menu, "FIRED 1 0");
                rig.Menu(menu, "CLOSE");
                rig.Sends(m, "Task Manager keys", "K +11", "K +10", "K +1B", "K -1B", "K -10", "K -11");
                rig.Centre();

                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 2, 9);
                rig.Menu(menu, "AT 2 0");
                host.Release("M4");
                rig.That(Check.Wait(() => rig.Runs.Contains("general-screenshot " + rig.Coordinator.LoadedRevision)),
                    "screenshot RUN with revision", string.Join(";", rig.Runs.ToArray()));
                rig.Centre();

                menu = rig.MenuMark;
                m = host.Mark();
                host.Press("M4");
                rig.Aim(true, 6, 9);
                rig.Menu(menu, "AT 6 0");
                // Resting there opens nothing; the entry stays lit for A once the stick is back.
                Thread.Sleep(500);
                rig.Centre();
                rig.That(rig.MenuMark == menu + 2, "a submenu opens by A only");
                host.Tap("Cross");
                rig.Menu(menu, "SUB 6");
                rig.Aim(true, 2, 3);
                rig.Menu(menu, "AT 6 2");
                host.Release("M4");
                rig.That(Check.Wait(() => host.Since(m, "TYPE ").Count == 1), "type: entry reaches the switcher");
                rig.Centre();

                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 7, 9);
                rig.Menu(menu, "AT 7 0");
                host.Release("M4");
                rig.That(Check.Wait(() => rig.Runs.Contains("general-controllerSettings " + rig.Coordinator.LoadedRevision)),
                    "controller settings RUN", string.Join(";", rig.Runs.ToArray()));
                rig.Centre();

                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 8, 9);
                rig.Menu(menu, "AT 8 0");
                host.Release("M4");
                rig.That(Check.Wait(() => rig.Runs.Contains("general-keyboard " + rig.Coordinator.LoadedRevision)),
                    "keyboard RUN", string.Join(";", rig.Runs.ToArray()));
                rig.Centre();

                // The ninth entry switches to the mouse layout, which the real engine took.
                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 9, 9);
                rig.Menu(menu, "AT 9 0");
                host.Release("M4");
                rig.That(Check.Wait(() => rig.Coordinator.MouseOn), "mouse mode on from the radial menu");
                rig.Centre();

                m = host.Mark();
                host.Tap("R3");
                rig.Sends(m, "R3 is Enter in mouse mode", "K +D", "K -D");
                m = host.Mark();
                host.Press("Circle");
                rig.Sends(m, "a held B is the switcher", "K +12", "K +9", "K -9");
                Thread.Sleep(300);
                m = host.Mark();
                host.Release("Circle");
                rig.Sends(m, "letting go of B chooses", "K -12");

                // The radial menu is the way out.
                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                rig.Aim(true, 9, 9);
                rig.Menu(menu, "AT 9 0");
                host.Release("M4");
                rig.That(Check.Wait(() => !rig.Coordinator.MouseOn), "mouse mode off from the radial menu");
                rig.Centre();

                m = host.Mark();
                host.Tap("M2");
                rig.Sends(m, "M2 tap is Alt+Tab", "K +12", "K +9", "K -9", "K -12");
                rig.NoRejections();
                rig.Balanced();
            }
        }

        // 2. An app's own parts over the global profile.
        internal static void Merge(string hostPath)
        {
            using (var rig = new Rig(hostPath, "merge"))
            {
                var host = rig.Host;
                var global = rig.Toolset.Read(Global);
                global.Mappings.AddRange(new[] { Map("Cross", "key:41"), Map("Circle", "key:42"), Map("Square", "key:43") });
                rig.Apply(Global, global, false);
                var app = rig.Toolset.Read(Rig.App);
                app.Mappings.First(x => x.Sources[0] == "Circle").Action = "key:44";
                app.Mappings.First(x => x.Sources[0] == "Square").Action = "none";
                app.Mappings.First(x => x.Sources[0] == "M4").Action = "none";
                app.Mappings.Add(Map("Triangle", "key:45"));
                rig.Apply(Rig.App, app, false);
                rig.Coordinator.SetOverlayReady(true);
                rig.Connect();

                Action<string, string, string[]> tap = (what, button, expected) =>
                {
                    int at = host.Mark();
                    host.Tap(button);
                    rig.Sends(at, what, expected);
                };
                tap("inherited", "Cross", new[] { "K +41", "K -41" });
                tap("changed", "Circle", new[] { "K +44", "K -44" });
                tap("set to Nothing sends nothing", "Square", new string[0]);
                tap("app only", "Triangle", new[] { "K +45", "K -45" });
                tap("inherited switcher", "M2", new[] { "K +12", "K +9", "K -9", "K -12" });
                host.Press("Square");
                Thread.Sleep(80);
                rig.That(host.Latest().Buttons == 0, "set to Nothing hides the button", host.Latest().Buttons.ToString("X"));
                host.Release("Square");
                int menu = rig.MenuMark;
                host.Tap("M4", 100);
                Thread.Sleep(80);
                rig.That(rig.Menus(menu).Count == 0, "menu button set to Nothing opens nothing");

                // A change to global reaches the app where it inherits.
                uint before = rig.Coordinator.LoadedRevision;
                global = rig.Toolset.Read(Global);
                global.Mappings.First(x => x.Sources[0] == "Cross").Action = "key:51";
                global.Mappings.First(x => x.Sources[0] == "Circle").Action = "key:52";
                rig.Apply(Global, global);
                tap("new global value", "Cross", new[] { "K +51", "K -51" });
                tap("own value stays", "Circle", new[] { "K +44", "K -44" });

                before = rig.Coordinator.LoadedRevision;
                rig.That(rig.Toolset.ResetToGlobal(Rig.App, "map:Circle").Success, "reset one item");
                rig.Loaded(before, "after reset item");
                tap("reset item", "Circle", new[] { "K +52", "K -52" });
                tap("other own item kept", "Triangle", new[] { "K +45", "K -45" });

                before = rig.Coordinator.LoadedRevision;
                rig.That(rig.Toolset.ResetToGlobal(Rig.App).Success, "reset all");
                rig.Loaded(before, "after reset all");
                tap("reset all: Square", "Square", new[] { "K +43", "K -43" });
                tap("reset all: Triangle is plain again", "Triangle", new string[0]);
                host.Press("Triangle");
                rig.That(Check.Wait(() => host.Latest().Buttons == Triangle), "Triangle passes through");
                host.Release("Triangle");
                menu = rig.MenuMark;
                host.Press("M4");
                rig.Menu(menu, "OPEN general " + rig.Coordinator.LoadedRevision);
                host.Release("M4");
                rig.Menu(menu, "CLOSE");
                rig.NoRejections();
                rig.Balanced();
            }
        }

        private static RemapProfile Menus()
        {
            var p = new RemapProfile { Name = "menus" };
            var main = Menu("main",
                Item("key:41", "Open the map \u2615 \u00fcn\u00ef", "map marked"),
                Item("pad:L1", "\u30b8\u30e3\u30f3\u30d7 now", "\ud83c\udfae pad"),
                Item("run:web", "Web page \"quoted\" = x", "globe"),
                Item("type:dualshock4", "DualShock 4", "dualshock4"),
                Item("key:42", "Sticky key", null, 0, true),
                Item("none", "More \u25b6 stuff", "more", 0, false,
                    Item("key:43", "Turbo key", null, 100), Item("none", "Nothing here"),
                    Item("type:save", "Save type"), Item("run:web", "Web again")));
            main.Name = "Main menu \u00e9\u00e8";
            main.Mode = "toggle"; main.Stick = "left"; main.Zone = 60; main.Run = "button"; main.Apply = "Square";
            main.Back = "Triangle"; main.Close = false; main.Keep = true; main.SubDelay = 500; main.SubOpen = "delay";
            p.Menus.Add(main);
            p.Menus.Add(Menu("quick", Item("key:51"), Item("key:52"), Item("key:53")));
            p.Actions["web"] = Web();
            p.Mappings.AddRange(new[] { Map("M4", "menu:main"), Map("M1", "menu:quick"), Map("Cross", "key:54") });
            return p;
        }

        // 3 and 4. Menus, the overlay and a client that goes away.
        internal static void RadialMenus(string hostPath)
        {
            using (var rig = new Rig(hostPath, "menus"))
            {
                var host = rig.Host;
                rig.Apply(Rig.App, Menus(), false);
                var lines = ProfileText.Lines(rig.Toolset.Read(Rig.App), "M3", "M3");
                rig.That(lines.Contains("MENU main mode=toggle stick=left zone=60 run=button apply=Square back=Triangle " +
                    "close=0 keep=1 subdelay=500 subopen=delay"), "option line", string.Join(" / ", lines.ToArray()));
                rig.That(lines.All(l => l.All(c => c >= ' ' && c < 127)), "no labels or icons on the wire");
                rig.Coordinator.SetOverlayReady(true);
                rig.Connect();
                uint revision = rig.Coordinator.LoadedRevision;
                Func<MenuState> state = () => rig.Coordinator.CurrentMenu;

                int menu = rig.MenuMark, m;
                host.Tap("M4");
                rig.Menu(menu, "OPEN main " + revision);
                rig.That(Check.Wait(() => state() != null && state().Menu.Id == "main" &&
                    state().Menu.Name == "Main menu \u00e9\u00e8" &&
                    state().Menu.Items[0].Label == "Open the map \u2615 \u00fcn\u00ef" &&
                    state().Menu.Items[1].Icon == "\ud83c\udfae pad" &&
                    state().Menu.Items[5].Items[0].Label == "Turbo key"), "Tray has the menu with its texts");

                rig.Aim(false, 1, 6);
                rig.Menu(menu, "AT 1 0");
                rig.That(Check.Wait(() => state().Highlight == 1), "highlight 1");
                rig.That(host.Latest().Lx == 128 && host.Latest().Ly == 128, "menu stick reads centre to the game");
                m = host.Mark();
                host.Press("Square");
                rig.Menu(menu, "FIRED 1 0");
                rig.That(Check.Wait(() => rig.Channel.Held.SequenceEqual(new[] { "k:41" })), "HELD while Apply is down",
                    string.Join(",", rig.Channel.Held.ToArray()));
                rig.That(Check.Wait(() => state() != null && state().Fired == 1), "Tray counts the fired entry");
                host.Release("Square");
                rig.Sends(m, "Apply holds the key", "K +41", "K -41");

                rig.Aim(false, 2, 6);
                rig.Menu(menu, "AT 2 0");
                host.Press("Square");
                rig.That(Check.Wait(() => host.Latest().Buttons == L1), "pad entry", host.Latest().Buttons.ToString("X"));
                host.Release("Square");

                rig.Aim(false, 3, 6);
                rig.Menu(menu, "AT 3 0");
                host.Tap("Square");
                rig.Menu(menu, "FIRED 3 0");
                rig.That(Check.Wait(() => rig.Runs.Contains("web " + revision) &&
                    rig.Platform.Calls.Contains("url https://example.com/")), "run entry", string.Join(";", rig.Runs.ToArray()));

                rig.Aim(false, 4, 6);
                rig.Menu(menu, "AT 4 0");
                m = host.Mark();
                host.Tap("Square");
                rig.That(Check.Wait(() => host.Since(m, "TYPE ").Count == 1), "type entry");

                rig.Aim(false, 5, 6);
                rig.Menu(menu, "AT 5 0");
                m = host.Mark();
                host.Tap("Square");
                rig.Sends(m, "toggle entry on", "K +42");
                rig.That(rig.Channel.Held.SequenceEqual(new[] { "k:42" }), "HELD for the toggle");
                m = host.Mark();
                host.Tap("Square");
                rig.Sends(m, "toggle entry off", "K -42");

                // keep=1: the highlight survives a centred stick.
                rig.Aim(false, 1, 6);
                rig.Menu(menu, "AT 1 0");
                rig.Centre();
                m = host.Mark();
                host.Tap("Square");
                rig.Sends(m, "kept highlight", "K +41", "K -41");

                rig.Aim(false, 6, 6);
                rig.Menu(menu, "SUB 6");
                rig.That(Check.Wait(() => state().Submenu == 6 && state().Highlight == 0), "Tray shows the submenu");
                rig.Aim(false, 1, 4);
                rig.Menu(menu, "AT 6 1");
                rig.That(Check.Wait(() => state().Highlight == 1 && state().Submenu == 6), "submenu highlight");
                m = host.Mark();
                host.Press("Square");
                Thread.Sleep(350);
                host.Release("Square");
                Thread.Sleep(80);
                var turbo = host.Since(m, "SEND ");
                rig.That(turbo.Count(l => l == "SEND K +43") >= 3 &&
                    turbo.Count(l => l == "SEND K +43") == turbo.Count(l => l == "SEND K -43"),
                    "turbo entry", string.Join(",", turbo.ToArray()));
                rig.Aim(false, 3, 4);
                rig.Menu(menu, "AT 6 3");
                m = host.Mark();
                host.Tap("Square");
                rig.Menu(menu, "FIRED 6 3");
                rig.That(Check.Wait(() => host.Since(m, "TYPE save").Count == 1), "type:save entry");
                host.Tap("Triangle");
                rig.Menu(menu, "SUB 0");
                rig.That(Check.Wait(() => state() != null && state().Submenu == 0), "back to the main ring");
                host.Tap("Triangle");
                rig.Menu(menu, "CLOSE");
                rig.That(Check.Wait(() => state() == null), "Tray hides the menu");
                rig.Centre();

                menu = rig.MenuMark;
                m = host.Mark();
                host.Press("M1");
                rig.Menu(menu, "OPEN quick " + revision);
                rig.Aim(true, 2, 3);
                rig.Menu(menu, "AT 2 0");
                host.Release("M1");
                rig.Menu(menu, "FIRED 2 0");
                rig.Menu(menu, "CLOSE");
                rig.Sends(m, "held menu runs on release", "K +52", "K -52");
                rig.Centre();

                // Overlay off: nothing opens and the stick is the game's.
                rig.Coordinator.SetOverlayReady(false);
                Thread.Sleep(50);
                menu = rig.MenuMark;
                m = host.Mark();
                host.Press("M1");
                rig.Aim(true, 2, 3);
                Thread.Sleep(100);
                rig.That(rig.Menus(menu).Count == 0 && state() == null, "no menu while off",
                    string.Join(";", rig.Menus(menu).ToArray()));
                rig.That(host.Latest().Rx != 128, "stick passes while off");
                host.Release("M1");
                rig.Sends(m, "nothing runs while off");
                rig.Centre();

                // Turned off while open.
                rig.Coordinator.SetOverlayReady(true);
                Thread.Sleep(50);
                menu = rig.MenuMark;
                m = host.Mark();
                host.Press("M1");
                rig.Aim(true, 2, 3);
                rig.Menu(menu, "AT 2 0");
                rig.Coordinator.SetOverlayReady(false);
                rig.Menu(menu, "CLOSE");
                host.Release("M1");
                rig.Sends(m, "a menu closed by OVERLAY OFF runs nothing");
                rig.Centre();

                // The client goes away while Apply holds an entry.
                rig.Coordinator.SetOverlayReady(true);
                Thread.Sleep(50);
                menu = rig.MenuMark;
                host.Tap("M4");
                rig.Aim(false, 1, 6);
                rig.Menu(menu, "AT 1 0");
                m = host.Mark();
                host.Press("Square");
                rig.That(Check.Wait(() => rig.Channel.Held.Count == 1), "held before the client goes");
                rig.Disconnect();
                rig.Sends(m, "released when the client goes", "K +41", "K -41");
                rig.That(state() == null, "no menu left in the Tray");
                rig.That(rig.Releaser.Released.Count == 0, "the engine released it, not the Tray");
                rig.That(host.Latest().Buttons == 0, "Apply stays hidden until released", host.Latest().Buttons.ToString("X"));
                host.Release("Square");
                rig.Centre();
                rig.Aim(false, 2, 6);
                rig.That(Check.Wait(() => host.Latest().Lx != 128), "stick back to the game");
                rig.Centre();
                host.Press("Square");
                rig.That(Check.Wait(() => host.Latest().Buttons == Square), "Square is plain again");
                host.Release("Square");
                m = host.Mark();
                menu = rig.MenuMark;
                host.Tap("M4", 100);
                Thread.Sleep(80);
                rig.Sends(m, "no menu without a client");

                rig.Connect();
                menu = rig.MenuMark;
                host.Tap("M4");
                rig.Menu(menu, "OPEN main " + rig.Coordinator.LoadedRevision);
                host.Tap("Triangle");
                rig.Menu(menu, "CLOSE");
                rig.NoRejections();
                rig.Balanced();
            }
        }

        // 5. The window switcher.
        internal static void Switcher(string hostPath)
        {
            using (var rig = new Rig(hostPath, "switcher"))
            {
                var host = rig.Host;
                var p = new RemapProfile { Name = "switcher" };
                p.Mappings.AddRange(new[] { Map("M2", "switcher"), Map("Cross", "key:41") });
                rig.Apply(Rig.App, p, false);
                // Never told OVERLAY ON: Windows draws the switcher.
                rig.Connect();

                int m = host.Mark();
                host.Tap("M2", 50);
                rig.Sends(m, "tap", "K +12", "K +9", "K -9", "K -12");

                Action open = () =>
                {
                    int at = host.Mark();
                    host.Press("M2");
                    rig.Sends(at, "hold opens", "K +12", "K +9", "K -9");
                };
                open();
                m = host.Mark();
                host.Tap("DpadRight", 50);
                rig.Sends(m, "D-pad right", "K +27", "K -27");
                m = host.Mark();
                host.Tap("DpadLeft", 50);
                rig.Sends(m, "D-pad left", "K +25", "K -25");
                m = host.Mark();
                rig.Aim(true, 1, 4);
                Thread.Sleep(80);
                rig.Centre();
                rig.Sends(m, "stick up", "K +26", "K -26");
                m = host.Mark();
                host.Release("M2");
                rig.Sends(m, "letting go picks", "K -12");

                open();
                m = host.Mark();
                host.Tap("Circle", 50);
                rig.Sends(m, "Circle cancels", "K +1B", "K -1B", "K -12");
                m = host.Mark();
                host.Release("M2");
                rig.Sends(m, "nothing after a cancel");

                open();
                m = host.Mark();
                uint before = rig.Coordinator.LoadedRevision;
                var next = rig.Toolset.Read(Rig.App);
                next.Mappings.First(x => x.Sources[0] == "Cross").Action = "key:42";
                rig.Apply(Rig.App, next);
                rig.Sends(m, "profile change: Esc before Alt up", "K +1B", "K -1B", "K -12");
                m = host.Mark();
                host.Release("M2");
                rig.Sends(m, "nothing after the profile change");

                open();
                m = host.Mark();
                rig.Disconnect();
                rig.Sends(m, "disconnect: Esc before Alt up", "K +1B", "K -1B", "K -12");
                m = host.Mark();
                host.Release("M2");
                rig.Sends(m, "nothing after the disconnect");
                m = host.Mark();
                host.Tap("M2", 50);
                rig.Sends(m, "tap works without a client", "K +12", "K +9", "K -9", "K -12");

                rig.Connect();
                rig.Coordinator.SetOverlayReady(true);
                Thread.Sleep(50);
                open();
                m = host.Mark();
                rig.Coordinator.SetOverlayReady(false);
                rig.Sends(m, "OVERLAY OFF also ends it", "K +1B", "K -1B", "K -12");
                host.Release("M2");
                rig.NoRejections();
                rig.Balanced();
            }
        }

        // 6, behaviour. Mode button and back button shortcuts.
        internal static void Shortcuts(string hostPath)
        {
            using (var rig = new Rig(hostPath, "shortcuts"))
            {
                var host = rig.Host;
                var p = new RemapProfile { Name = "shortcuts" };
                p.Mappings.AddRange(new[]
                {
                    Map("M3+L1", "key:61"), Map("M3+DpadRight", "switcher"), Map("M3", "key:4A"),
                    Map("M1+Triangle", "key:63")
                });
                rig.Apply(Rig.App, p, false);
                rig.Connect();

                int m = host.Mark();
                host.Press("M3");
                Thread.Sleep(500);
                host.Press("L1");
                rig.Sends(m, "M3 held long, then L1", "K +61");
                rig.That(host.Latest().Buttons == 0, "L1 hidden");
                host.Release("L1");
                host.Release("M3");
                rig.Sends(m, "no M3 tap after its shortcut", "K +61", "K -61");
                m = host.Mark();
                host.Tap("M3");
                rig.Sends(m, "M3 alone taps", "K +4A", "K -4A");
                m = host.Mark();
                host.Press("M3");
                Thread.Sleep(100);
                host.Press("DpadRight");
                Thread.Sleep(400);
                host.Release("M3 DpadRight");
                rig.Sends(m, "switcher on a mode shortcut", "K +12", "K +9", "K -9", "K -12");
                m = host.Mark();
                host.Press("M3");
                host.Tap("Square");
                host.Release("M3");
                rig.That(Check.Wait(() => host.Since(m, "SWITCH").Count == 1), "M3+face button changes type");
                rig.Sends(m, "and sends no keys");

                m = host.Mark();
                host.Press("M1");
                Thread.Sleep(1500);
                host.Press("Triangle");
                rig.Sends(m, "M1 held long, then Triangle", "K +63");
                rig.That(host.Latest().Buttons == 0, "Triangle hidden");
                host.Release("Triangle");
                host.Press("Triangle");
                rig.Sends(m, "and again", "K +63", "K -63", "K +63");
                host.Release("Triangle M1");
                rig.Sends(m, "released", "K +63", "K -63", "K +63", "K -63");
                m = host.Mark();
                host.Press("Triangle");
                rig.That(Check.Wait(() => host.Latest().Buttons == Triangle, 500), "Triangle alone is plain");
                host.Press("M1");
                rig.Sends(m, "Triangle first is no shortcut");
                host.Release("Triangle M1");
                rig.NoRejections();
                rig.Balanced();
            }
        }

        // 6, agreement. What the Tray's validation says against what the engine
        // says about the same profile written out unfiltered.
        internal static void Table(string hostPath)
        {
            var cases = new List<Tuple<string, bool, Action<RemapProfile>>>();
            var differences = new Dictionary<string, string>();
            Action<string, bool, Action<RemapProfile>> add = (n, ok, change) => cases.Add(Tuple.Create(n, ok, change));
            Action<string, bool, RemapMapping> map = (n, ok, mapping) => add(n, ok, p => p.Mappings.Add(mapping));
            Action<string, bool, Action<RadialMenu>> menu = (n, ok, change) => add(n, ok, p => change(p.Menus[0]));

            map("M3+L1", true, Map("M3+L1", "key:41"));
            map("L1+M3 in that order", true, Map("L1+M3", "key:41"));
            map("M3+L1+R1", true, Map("M3+L1+R1", "key:41"));
            map("M3+M1", true, Map("M3+M1", "key:41"));
            map("M3+DpadUp menu", true, Map("M3+DpadUp", "menu:m"));
            map("M3+Options switcher", true, Map("M3+Options", "switcher"));
            map("M3+L1 long", true, Map("M3+L1", "key:41", "long"));
            map("M3+L1 double", true, Map("M3+L1", "key:41", "double"));
            map("M3+L1 triple", false, Map("M3+L1", "key:41", "triple"));
            foreach (var face in ProfileText.FaceButtons)
                map("M3+" + face, false, Map("M3+" + face, "key:41"));
            map("M3+L1+Cross", false, Map("M3+L1+Cross", "key:41"));
            map("M3 single menu", true, Map("M3", "menu:m"));
            map("M3 single switcher", false, Map("M3", "switcher"));
            map("M3 long", false, Map("M3", "key:41", "long"));
            map("M3 start", false, Map("M3", "key:41", "start"));
            map("M1+Triangle", true, Map("M1+Triangle", "key:41"));
            map("M1+Triangle long", true, Map("M1+Triangle", "key:41", "long"));
            map("M1+M2+Triangle", true, Map("M1+M2+Triangle", "key:41"));
            map("switcher single", true, Map("L1", "switcher"));
            map("switcher on a shortcut", true, Map("L1+R1", "switcher"));
            map("switcher long", false, Map("L1", "switcher", "long"));
            map("switcher double", false, Map("L1", "switcher", "double"));
            add("switcher with another press type", false, p =>
            {
                p.Mappings.Add(Map("L1", "switcher"));
                p.Mappings.Add(Map("L1", "key:41", "long"));
            });
            map("menu on long", true, Map("L1", "menu:m", "long"));
            map("menu on shortcut", true, Map("L1+R1", "menu:m"));
            map("unknown menu", false, Map("L1", "menu:nothing"));
            map("type:xbox", true, Map("L1", "type:xbox"));
            map("type:bogus", false, Map("L1", "type:bogus"));
            foreach (var action in new[] { "switcher", "menu:m", "type:xbox" })
            {
                var name = action + " with turbo";
                map(name, false, new RemapMapping { Sources = { "L1" }, Action = action, Turbo = 100 });
                differences[name] = "ProfileText.Lines leaves turbo out";
                name = action + " with toggle";
                map(name, false, new RemapMapping { Sources = { "L1" }, Action = action, Toggle = true });
                differences[name] = "ProfileText.Lines leaves toggle out";
            }
            map("switcher with hold", false, new RemapMapping
            { Sources = { "L1" }, Activator = "start", Action = "switcher", Hold = true });

            menu("zone 9", false, x => x.Zone = 9);
            menu("zone 10", true, x => x.Zone = 10);
            menu("zone 90", true, x => x.Zone = 90);
            menu("zone 91", false, x => x.Zone = 91);
            menu("subdelay -1", false, x => x.SubDelay = -1);
            menu("subdelay 0", true, x => x.SubDelay = 0);
            menu("subdelay 2000", true, x => x.SubDelay = 2000);
            menu("subdelay 2001", false, x => x.SubDelay = 2001);
            menu("subopen delay", true, x => x.SubOpen = "delay");
            menu("subopen unknown", false, x => x.SubOpen = "hover");
            menu("bad mode", false, x => x.Mode = "press");
            menu("bad stick", false, x => x.Stick = "both");
            menu("bad run", false, x => x.Run = "never");
            menu("apply is back", false, x => x.Back = "Cross");
            menu("apply unknown", false, x => x.Apply = "Start");
            menu("apply Mute", false, x => x.Apply = "Mute");
            menu("apply is M3", false, x => x.Apply = "M3");
            menu("back is M3", false, x => x.Back = "M3");
            menu("apply M1", true, x => x.Apply = "M1");
            menu("2 entries", false, x => x.Items.RemoveAt(0));
            menu("16 entries", true, x => { while (x.Items.Count < 16) x.Items.Add(Item("none")); });
            menu("17 entries", false, x => { while (x.Items.Count < 17) x.Items.Add(Item("none")); });
            menu("8 in a submenu", true, x => x.Items[0] = Item("none", null, null, 0, false,
                Enumerable.Range(0, 8).Select(i => Item("none")).ToArray()));
            menu("9 in a submenu", false, x => x.Items[0] = Item("none", null, null, 0, false,
                Enumerable.Range(0, 9).Select(i => Item("none")).ToArray()));
            menu("1 in a submenu", true, x => x.Items[0] = Item("none", null, null, 0, false, Item("key:41")));
            menu("submenu in a submenu", false, x => x.Items[0] = Item("none", null, null, 0, false,
                Item("none", null, null, 0, false, Item("key:41"))));
            menu("menu entry opens a menu", false, x => x.Items[0].Action = "menu:m");
            menu("menu entry switcher", false, x => x.Items[0].Action = "switcher");
            menu("entry type:", true, x => x.Items[0].Action = "type:save");
            menu("entry turbo 40", true, x => x.Items[0].Turbo = 40);
            menu("entry turbo 39", false, x => x.Items[0].Turbo = 39);
            menu("entry toggle", true, x => x.Items[0].Toggle = true);
            menu("entry type: turbo", false, x => { x.Items[0].Action = "type:xbox"; x.Items[0].Turbo = 100; });
            differences["entry type: turbo"] = "ProfileText.Lines leaves turbo out";
            menu("submenu entry turbo", false, x => x.Items[0] = Item("none", null, null, 100, false, Item("key:41")));
            differences["submenu entry turbo"] = "ProfileText.Lines writes sub without options";
            add("menu id with a space", false, p => p.Menus.Add(Menu("a b", Item("none"), Item("none"), Item("none"))));
            add("menu id of 33", false, p => p.Menus.Add(Menu(new string('a', 33), Item("none"), Item("none"), Item("none"))));
            add("two menus with one id", false, p => p.Menus.Add(Menu("m", Item("none"), Item("none"), Item("none"))));
            Action<int> menus = count => add(count + " menus", count <= 16, p =>
            {
                while (p.Menus.Count < count) p.Menus.Add(Menu("m" + p.Menus.Count, Item("none"), Item("none"), Item("none")));
            });
            menus(16);
            menus(17);

            var problems = 0;
            using (var host = new Host(hostPath, "M3"))
            using (var client = new Client(host))
            {
                foreach (var item in cases)
                {
                    var profile = new RemapProfile { Id = "table", Name = "table" };
                    profile.Menus.Add(Menu("m", Item("key:41"), Item("key:42"), Item("key:43")));
                    item.Item3(profile);
                    bool tray = ProfileText.Validate(profile, "M3").Count == 0;
                    bool engine = client.Accepts(ProfileText.Lines(profile));
                    bool expected = differences.ContainsKey(item.Item1) ? !item.Item2 && engine : engine == item.Item2;
                    Check.That(tray == item.Item2 && expected, "table " + item.Item1,
                        "expected " + item.Item2 + ", Tray " + tray + ", engine " + engine + " " + client.Error);
                    if (tray != engine) problems++;
                }
                // The same forbidden options written out by hand: the engine refuses them too.
                var items = new[] { "MENU m", "ITEM m 1 key:41", "ITEM m 2 key:42", "ITEM m 3 key:43" };
                foreach (var line in new[]
                {
                    "MAP L1 single switcher turbo=100", "MAP L1 single switcher toggle=1", "MAP L1 single menu:m turbo=100",
                    "MAP L1 single menu:m toggle=1"
                })
                    Check.That(!client.Accepts(items.Concat(new[] { line }).ToList()), "engine refuses " + line);
            }
            Console.WriteLine("Feature table: " + cases.Count + " cases, " + problems + " where only the written lines differ.");
        }

        // 7. Real older engines: one without menus or the switcher, one with menus only.
        internal static void Fallback(string hostPath, bool hasMenu)
        {
            using (var rig = new Rig(hostPath, hasMenu ? "engine without switcher" : "engine without menus"))
            {
                var host = rig.Host;
                var p = rig.Toolset.Read(Rig.App);
                p.Mappings.AddRange(new[] { Map("Cross", "key:41"), Map("M3+L1", "key:42"), Map("L1", "type:xbox", "long") });
                rig.Apply(Rig.App, p, false);
                rig.Coordinator.SetOverlayReady(true);
                rig.Connect();
                rig.That(rig.Channel.HasMenu == hasMenu && !rig.Channel.HasSwitcher, "capabilities");
                int m = host.Mark(), menu = rig.MenuMark;
                host.Tap("Cross");
                rig.Sends(m, "plain mapping works", "K +41", "K -41");
                m = host.Mark();
                host.Tap("M2", 100);
                rig.Sends(m, "no switcher");
                host.Press("M4");
                Thread.Sleep(100);
                rig.That(rig.Menus(menu).Any(l => l.StartsWith("OPEN")) == hasMenu, "menu only where known",
                    string.Join(";", rig.Menus(menu).ToArray()));
                host.Release("M4");
                rig.That(rig.Notices.Count(n => n.StartsWith("MenusUnsupported")) == (hasMenu ? 0 : 1),
                    "told once that menus are missing", string.Join(" | ", rig.Notices.ToArray()));
                rig.NoRejections();
                rig.Balanced();
            }
        }
    }
}
