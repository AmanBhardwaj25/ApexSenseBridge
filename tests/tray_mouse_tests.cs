using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

internal static partial class TrayLearningTests
{
    private static void RunMouseTests(string testRoot)
    {
        TestMouseDefaults(testRoot);
        TestMouseLayoutStore(testRoot);
        TestMouseWayOut();
        TestMouseFrontApps();
        TestMouseCoordinator(testRoot);
    }

    private static ProfileToolset MouseToolset(string root, string name, TraySettings settings = null)
    {
        return new ProfileToolset(settings ?? new TraySettings(), new ProfileStore(Path.Combine(root, name)), () => true);
    }

    private static void TestMouseDefaults(string root)
    {
        var global = GlobalDefaults.Profile(GlobalDefaults.English);
        var menu = global.Menus.Single();
        Assert(menu.Items.Count == 9 && menu.Items.Last().Action == "mousemode" &&
               menu.Items.Last().Label == "Mouse and keyboard", "The ninth entry.");

        // A saved global profile from before the entry, and never edited, gets it.
        var toolset = MouseToolset(root, "mouse-earlier");
        var earlier = GlobalDefaults.Earlier(GlobalDefaults.English).First();
        Assert(earlier.Menus[0].Items.Count == 8 && toolset.Apply(Global, earlier).Success, "Save failed.");
        Assert(toolset.Read(Global).Menus[0].Items.Count == 9, "An untouched older default did not migrate.");
        earlier.Menus[0].Items.RemoveAt(0);
        Assert(toolset.Apply(Global, earlier).Success && toolset.Read(Global).Menus[0].Items.Count == 7,
            "An edited global profile was altered.");

        Assert(ProfileText.Lines(global).Contains("ITEM general 9 mousemode"), "The entry is not sent.");
        var without = ProfileText.Lines(global, null, null, true, true, false);
        Assert(!without.Any(l => l.Contains("mousemode")) && without.Any(l => l.StartsWith("ITEM general 8 ")),
            "An engine without the mode got it.");
        Assert(global.Menus[0].Items.Count == 9, "Sending changed the profile.");

        var layout = MouseLayouts.Default(GlobalDefaults.English);
        Assert(ProfileText.Validate(layout, "M3").Count == 0,
            string.Join(" ", ProfileText.Validate(layout, "M3").ToArray()));
        var lines = ProfileText.Lines(layout);
        // The whole of reWASD's preset, and nothing else.
        var table = new[]
        {
            "MAP R1 single mouse:left", "MAP L1 single mouse:right",
            "MAP R2 single wheel:up turbo=80", "MAP L2 single wheel:down turbo=80",
            "MAP Triangle single wheel:up turbo=80", "MAP Cross single wheel:down turbo=80",
            "MAP Circle single switcher", "MAP Square single key:12+73", "MAP Create single key:11+10+1B",
            "MAP Options single key:5B+44", "MAP L3 single key:1B", "MAP R3 single key:0D",
            "MAP DpadUp single key:11+43", "MAP DpadDown single key:11+56",
            "MAP DpadLeft single key:11+5A", "MAP DpadRight single key:11+58"
        };
        var maps = lines.Where(l => l.StartsWith("MAP ")).OrderBy(l => l, StringComparer.Ordinal).ToArray();
        Assert(maps.SequenceEqual(table.OrderBy(l => l, StringComparer.Ordinal)),
            "The default layout: " + string.Join("|", maps));
        foreach (var line in new[]
        {
            "STICK left inner=10 outer=0 anti=0 sens=100 curve=20,20,40,40,60,60,80,80 invertx=0 inverty=0 rotate=0 role=arrows speed=50 accel=0",
            "STICK right inner=10 outer=0 anti=0 sens=100 curve=20,20,40,40,60,60,80,80 invertx=0 inverty=0 rotate=0 role=pointer speed=50 accel=50"
        })
            Assert(lines.Contains(line), "Missing layout line " + line + " in " + string.Join("|", lines.ToArray()));
        Assert(layout.Actions.Count == 0 && layout.Menus.Count == 0, "The layout adds nothing of its own.");

        var profile = ProfileWith(Map("M1", "single", "slow"));
        profile.Id = "game";
        Assert(ProfileText.Validate(profile).Count == 1, "The slow pointer outside a layout.");
        profile = ProfileWith(Map("Cross", "single", "mousemode"));
        profile.Id = "game";
        Assert(ProfileText.Validate(profile).Count == 0, "The toggle in a profile.");
        profile.Mappings[0].Turbo = 100;
        Assert(ProfileText.Validate(profile).Count > 0, "Turbo on the toggle.");
        layout.RightStick.Speed = 101;
        Assert(ProfileText.Validate(layout).Count > 0, "A speed over 100.");
        layout.RightStick.Role = "off";
        Assert(ProfileText.Validate(layout).Count == 0 &&
               ProfileText.Lines(layout).Any(l => l.StartsWith("STICK right") && l.EndsWith("role=off")), "Stick off.");
    }

    private static void TestMouseLayoutStore(string root)
    {
        var settings = new TraySettings();
        var toolset = MouseToolset(root, "mouse-store", settings);
        const string game = "@mouse:game";
        Assert(toolset.Read("@mouse").RightStick.Role == "pointer" && toolset.Read(game).RightStick.Speed == 50 &&
               !toolset.HasMouseLayout("game"), "The defaults.");
        Change(toolset, game, p => SetSingle(p, "Cross", "key:41"));
        Assert(toolset.HasMouseLayout("game") && toolset.OwnItems(game).SequenceEqual(new[] { "map:Cross" }) &&
               Does(toolset.Read(game), "Cross") == "key:41" && Does(toolset.Read("@mouse"), "Cross") == "wheel:down",
            "An app's own part.");
        Change(toolset, "@mouse", p => p.RightStick.Speed = 80);
        Assert(toolset.Read(game).RightStick.Speed == 80 && Does(toolset.Read(game), "Cross") == "key:41",
            "The global layout does not show through.");
        Assert(!toolset.HasProfile("game") && !toolset.ListApps().Any(a => a.Key.StartsWith("@")) &&
               !toolset.ListProfiles().Any() && (settings.GameBackButtons == null || settings.GameBackButtons.Count == 0),
            "A layout counted as a profile.");

        Assert(toolset.ResetToGlobal(game).Success && Does(toolset.Read(game), "Cross") == "wheel:down" &&
               !toolset.HasMouseLayout("game"), "Reset to the global layout.");
        Assert(toolset.Undo(game).Success && Does(toolset.Read(game), "Cross") == "key:41", "Undo.");
        Assert(toolset.RestoreDefaults("@mouse").Success && toolset.Read("@mouse").RightStick.Speed == 50 &&
               toolset.Read(Global).Menus[0].Items.Count == 9, "Restore the layout.");
        Assert(toolset.Undo("@mouse").Success && toolset.Read("@mouse").RightStick.Speed == 80, "Undo the restore.");
        // A layout survives a restart.
        var again = MouseToolset(root, "mouse-store", settings);
        Assert(again.Read("@mouse").RightStick.Speed == 80 && Does(again.Read(game), "Cross") == "key:41" &&
               again.Store.Problems.Count == 0, "The files were not read back.");
    }

    private static void TestMouseWayOut()
    {
        var layout = MouseLayouts.Default(GlobalDefaults.English);
        Func<RemapMapping[], RemapProfile> app = mappings => ProfileWith(mappings);
        Assert(MouseLayouts.HasWayOut(layout, GlobalDefaults.Profile(GlobalDefaults.English)), "The radial menu.");
        Assert(!MouseLayouts.HasWayOut(layout, app(new RemapMapping[0])), "No way out was missed.");
        Assert(MouseLayouts.HasWayOut(layout, app(new[] { Map("Cross+L1", "single", "mousemode") })),
            "A toggle of the profile stays.");

        var withMenu = app(new[] { Map("L1+R1", "single", "menu:m") });
        var menu = new RadialMenu { Id = "m" };
        menu.Items.Add(new RadialItem { Action = "mousemode" });
        withMenu.Menus.Add(menu);
        Assert(!MouseLayouts.HasWayOut(layout, withMenu), "A combination without a back button is not kept.");
        withMenu.Mappings[0].Sources = new List<string> { "M1", "R1" };
        Assert(MouseLayouts.HasWayOut(layout, withMenu), "A back-button combination keeps its menu.");

        layout.Mappings.Add(Map("M1", "long", "mousemode"));
        Assert(MouseLayouts.HasWayOut(layout, app(new RemapMapping[0])), "The layout's own toggle.");
        Assert(!MouseLayouts.HasWayOut(layout, app(new[] { Map("M1", "single", "key:41") })),
            "The profile's back button covers the layout's.");
    }

    private static void TestMouseFrontApps()
    {
        Assert(FrontAppWatcher.IsController("Playnite.FullscreenApp.exe", false, false) &&
               FrontAppWatcher.IsController("playnite.desktopapp.exe", false, false) &&
               FrontAppWatcher.IsController("game.exe", true, false) &&
               FrontAppWatcher.IsController("unknown.exe", false, true), "Games and Playnite.");
        Assert(!FrontAppWatcher.IsController("notepad.exe", false, false) &&
               !FrontAppWatcher.IsController("explorer.exe", false, true) &&
               !FrontAppWatcher.IsController(null, false, false), "Everything else.");

        var watcher = new FrontAppWatcher(window => window == new IntPtr(1));
        var now = new DateTime(2026, 1, 1);
        Assert(watcher.Poll(now) == null, "Nothing in front yet.");
        watcher.Observe(new IntPtr(1), now);
        Assert(watcher.Poll(now.AddMilliseconds(499)) == null && watcher.Poll(now.AddMilliseconds(500)) == true &&
               watcher.Poll(now.AddMilliseconds(900)) == null, "Half a second.");
        watcher.Observe(new IntPtr(2), now.AddSeconds(2));
        watcher.Observe(new IntPtr(1), now.AddSeconds(2.4));
        Assert(watcher.Poll(now.AddSeconds(2.6)) == null && watcher.Poll(now.AddSeconds(2.9)) == true,
            "A short change counted.");
    }

    private static void TestMouseCoordinator(string root)
    {
        var settings = new TraySettings();
        var toolset = MouseToolset(root, "mouse-coordinator", settings);
        // A layout may run a Tray action of its own.
        Change(toolset, "@mouse", p =>
        {
            p.Actions["mouse-keyboard"] = new TrayAction { Type = "system", Command = "keyboard" };
            SetSingle(p, "Options", "run:mouse-keyboard");
        });
        using (var engine = new FakeEngine { Menus = true, Switcher = true, Captures = true, Mouse = true })
        {
            var endpoint = new SessionEndpoint
            { Token = "m", ProcessId = 1, AppKey = RemapProfile.GlobalKey, Ready = true };
            var platform = new FakePlatform();
            var runner = new ActionRunner(platform, a => false);
            var keyboard = 0;
            runner.OpenKeyboard = () => keyboard++;
            var changes = new List<bool>();
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()), runner, work => work());
            coordinator.MouseChanged += on => { lock (changes) changes.Add(on); };
            Func<int> changed = () => { lock (changes) return changes.Count; };
            Action<bool> becomes = on => WaitUntil(() => coordinator.MouseOn == on, TimeSpan.FromSeconds(5),
                "Mouse mode did not go " + (on ? "on." : "off."));
            Func<string, ForegroundTarget> front = key => ForegroundTarget.From(
                new CustomGame(key, new CustomApp { Name = key, Executables = new List<string> { @"C:\Fake\x.exe" } }));
            Func<uint> layoutRevision = () => 0;
            Func<string, uint> block = kind =>
            {
                var begin = engine.Next();
                Assert(begin.StartsWith(kind + " BEGIN "), "Expected " + kind + ", got " + begin);
                while (!engine.Next().StartsWith(kind + " END ")) { }
                return uint.Parse(begin.Substring(kind.Length + 7));
            };
            try
            {
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1", "No connection.");
                var first = block("LAYOUT");
                var profile = block("PROFILE");
                Assert(first != profile && coordinator.MouseSupported && !coordinator.MouseOn, "The first exchange.");

                // An action of the layout, by the layout's revision.
                engine.Say("RUN mouse-keyboard " + first);
                WaitUntil(() => keyboard == 1, TimeSpan.FromSeconds(5), "The keyboard did not open.");

                // Off by default: the app in front changes nothing.
                coordinator.SetFrontApp(true);
                coordinator.SetFrontApp(false);
                engine.Quiet();

                // A switch by hand, reported once.
                engine.Say("MOUSE ON");
                becomes(true);
                engine.Say("MOUSE ON");
                engine.Say("MOUSE OFF");
                becomes(false);
                Assert(changed() == 2, "The note is shown per change: " + changed());

                settings.MouseModeAutomatic = true;
                coordinator.ApplyAutomaticMouse();
                Assert(engine.Next() == "MOUSE ON", "Automatic did not apply.");
                becomes(true);
                // By hand off: it lasts while the kind of app stays.
                engine.Say("MOUSE OFF");
                becomes(false);
                coordinator.SetFrontApp(false);
                engine.Quiet();
                coordinator.SetFrontApp(true);
                Assert(engine.Next() == "MOUSE OFF", "A game did not get the controller.");
                coordinator.SetFrontApp(false);
                Assert(engine.Next() == "MOUSE ON", "The desktop did not get the mouse.");
                becomes(true);

                // A game takes the kept session, then ends.
                endpoint = new SessionEndpoint { Token = "m", ProcessId = 1, AppKey = "alphagame" };
                coordinator.SessionChanged();
                block("LAYOUT");
                Assert(engine.Next() == "MOUSE OFF", "A game starting did not end the mode.");
                becomes(false);
                endpoint = new SessionEndpoint
                { Token = "m", ProcessId = 1, AppKey = RemapProfile.GlobalKey, Ready = true };
                coordinator.SessionChanged();
                block("LAYOUT");
                Assert(engine.Next() == "MOUSE ON", "Automatic did not return after the game.");
                becomes(true);

                // By hand, it does not come back.
                settings.MouseModeAutomatic = false;
                endpoint = new SessionEndpoint { Token = "m", ProcessId = 1, AppKey = "alphagame" };
                coordinator.SessionChanged();
                block("LAYOUT");
                Assert(engine.Next() == "MOUSE OFF", "A game starting did not end the mode.");
                becomes(false);
                endpoint = new SessionEndpoint
                { Token = "m", ProcessId = 1, AppKey = RemapProfile.GlobalKey, Ready = true };
                coordinator.SessionChanged();
                block("LAYOUT");
                engine.Quiet();

                // An app with only its own layout, and back.
                Change(toolset, "@mouse:browser", p => p.RightStick.Speed = 90);
                engine.Quiet();
                coordinator.SetForeground(front("browser"));
                var own = block("LAYOUT");
                coordinator.SetForeground(front("other"));
                block("LAYOUT");
                Assert(own > profile, "Revisions of layouts and profiles are one count.");

                // Sent on every connection.
                engine.Say("MOUSE ON");
                becomes(true);
                engine.Break();
                Assert(engine.Next() == "HELLO 1", "No reconnect.");
                block("LAYOUT");
                block("PROFILE");
                Assert(!coordinator.MouseOn, "The mode outlived the connection.");

                // And to a new engine.
                endpoint = new SessionEndpoint
                { Token = "n", ProcessId = 2, AppKey = RemapProfile.GlobalKey, Ready = true };
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1", "No new connection.");
                block("LAYOUT");
                block("PROFILE");

                // An engine without the mode: hidden, and nothing about it is sent.
                engine.Mouse = false;
                engine.Break();
                Assert(engine.Next() == "HELLO 1", "No reconnect.");
                var lines = engine.NextProfile();
                Assert(!coordinator.MouseSupported && !lines.Any(l => l.Contains("mousemode")) &&
                       lines.Any(l => l.StartsWith("ITEM general 8 ")), "An old engine.");
                settings.MouseModeAutomatic = true;
                coordinator.ApplyAutomaticMouse();
                coordinator.SetFrontApp(true);
                engine.Quiet();
            }
            finally { coordinator.Dispose(); }
        }
    }
}
