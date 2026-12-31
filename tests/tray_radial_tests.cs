using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// Radial menus without a window: model, profile text, engine lines, geometry and
// the editor's changes. No overlay is made and no real input is sent.
internal static partial class TrayLearningTests
{
    private static void RunRadialTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "ASB.Radial." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            TestRadialTemplatesAndFiles();
            TestRadialText();
            TestRadialLimits();
            TestRadialEditing();
            TestRadialGeometry();
            TestRadialIcons(root);
            TestRadialToolset(root);
            TestRadialCoordinator(root);
        }
        finally { Directory.Delete(root, true); }
    }

    private static RemapProfile GeneralProfile()
    {
        var profile = new RemapProfile { Id = "game", Name = "Game" };
        RadialModel.Add(profile, true, EnglishSetupText().Get);
        return profile;
    }

    private static void TestRadialTemplatesAndFiles()
    {
        var old = RemapProfile.FromJson(
            "{\"Version\":1,\"Id\":\"old\",\"Name\":\"Old\",\"Slot\":1,\"Mappings\":[],\"Actions\":{}}");
        Assert(old.Menus != null && old.Menus.Count == 0 && ProfileText.Validate(old).Count == 0,
            "A profile from before menus did not load.");

        var profile = GeneralProfile();
        var menu = profile.Menus[0];
        Assert(menu.Name == "General" && menu.Items.Count == 6 && ProfileText.Validate(profile).Count == 0,
            "The General menu: " + string.Join(" ", ProfileText.Validate(profile).ToArray()));
        Assert(menu.Items[0].Action == "key:11+10+1B" && menu.Items[2].IsSubmenu && menu.Items[5].Items.Count == 3 &&
               menu.Items[5].Items.Select(i => i.Action).SequenceEqual(
                   new[] { "type:xbox", "type:dualsense", "type:dualshock4" }), "The General menu's entries.");
        Assert(menu.Items[5].Items.Select(i => i.Icon).Distinct().Count() == 3, "The controllers look alike.");
        Assert(profile.Actions.Values.Select(a => a.Command).OrderBy(c => c)
            .SequenceEqual(new[] { "minimiseAll", "screenshot" }), "The General menu's Tray actions.");
        foreach (var item in profile.MenuEntries())
            Assert(string.IsNullOrEmpty(item.Icon) || RadialIcons.PathData(item.Icon) != null, "No icon " + item.Icon);

        var again = RadialModel.Add(profile, true, EnglishSetupText().Get);
        Assert(again.Name == "General 2" && again.Id != menu.Id, "Two menus with one name.");
        var empty = RadialModel.Add(profile, false, EnglishSetupText().Get);
        Assert(empty.Items.Count == 4 && empty.Items.All(i => i.Action == "none"), "The empty menu.");

        var back = RemapProfile.FromJson(profile.ToJson());
        Assert(back.Menus.Count == 3 && back.Menus[0].Items[2].Items.Count == 3 && back.Menus[0].Size == 92 &&
               back.Menus[0].Tint == 35 && back.Menus[0].Monitor == null, "Menus did not round-trip.");
        Assert(back.Menus[0].SubOpen == "button", "A new menu opens submenus with Apply.");
        back.Menus[0].SubOpen = "delay";
        Assert(RemapProfile.FromJson(back.ToJson()).Menus[0].SubOpen == "delay", "The delay was not kept.");
        // Saved before the setting existed.
        var saved = back.ToJson().Replace("\"SubOpen\":\"delay\",", string.Empty);
        Assert(!saved.Contains("\"SubOpen\":\"delay\"") &&
               RemapProfile.FromJson(saved).Menus[0].SubOpen == "button", "An older menu did not become button.");
        while (profile.Menus.Count < RadialMenu.MaximumMenus) RadialModel.Add(profile, false, EnglishSetupText().Get);
        Assert(RadialModel.Add(profile, false, EnglishSetupText().Get) == null, "A seventeenth menu.");
    }

    private static void TestRadialText()
    {
        var profile = new RemapProfile { Id = "game", Name = "Game" };
        var menu = new RadialMenu { Id = "m1", Name = "Quick" };
        menu.Items.Add(new RadialItem { Action = "key:41", Turbo = 100, Label = "Never sent" });
        menu.Items.Add(new RadialItem { Action = "type:xbox" });
        var sub = new RadialItem();
        sub.Items.Add(new RadialItem { Action = "mouse:left", Toggle = true });
        menu.Items.Add(sub);
        profile.Menus.Add(menu);
        profile.Mappings.Add(Map("M1", "single", "menu:m1"));
        profile.Mappings.Add(Map("M2", "single", "type:save"));
        profile.Mappings.Add(Map("M4", "single", "key:42"));
        Assert(ProfileText.Validate(profile).Count == 0, string.Join(" ", ProfileText.Validate(profile).ToArray()));

        var lines = ProfileText.Lines(profile);
        var expected = new[]
        {
            "MENU m1 mode=hold stick=right zone=35 run=release apply=Cross back=Circle close=1 keep=0 subdelay=300 subopen=button",
            "ITEM m1 1 key:41 turbo=100", "ITEM m1 2 type:xbox", "ITEM m1 3 sub", "SUBITEM m1 3 1 mouse:left toggle=1",
            "MAP M1 single menu:m1", "MAP M2 single type:save", "MAP M4 single key:42"
        };
        Assert(lines.SequenceEqual(expected), "Menu lines: " + string.Join(" | ", lines.ToArray()));
        Assert(ProfileText.Lines(profile, null, null, true, true, true, false)[0] ==
               expected[0].Replace(" subopen=button", string.Empty), "An engine without subopen got it.");
        var without = ProfileText.Lines(profile, null, null, false);
        Assert(without.SequenceEqual(new[] { "MAP M4 single key:42" }),
            "An old engine was sent: " + string.Join(" | ", without.ToArray()));

        var text = EnglishSetupText();
        Assert(text.ActionText("menu:m1", profile) == "Open the menu Quick", "Menu action text.");
        Assert(text.ActionText("menu:gone", profile).Length > 0 && text.ActionText("type:xbox", profile).Length > 0,
            "Action texts.");
    }

    private static void TestRadialLimits()
    {
        Action<Action<RemapProfile, RadialMenu>> problem = change =>
        {
            var profile = GeneralProfile();
            change(profile, profile.Menus[0]);
            var errors = ProfileText.Validate(profile);
            Assert(errors.Count > 0, "An invalid menu passed.");
            // Each refusal has words of its own on the screen.
            Assert(!EnglishSetupText().Error(errors[0]).Contains("Loc_"), errors[0]);
        };
        problem((p, m) => m.Items.RemoveRange(2, 4));
        problem((p, m) => { while (m.Items.Count < 17) m.Items.Add(new RadialItem()); });
        problem((p, m) => { while (m.Items[2].Items.Count < 9) m.Items[2].Items.Add(new RadialItem()); });
        problem((p, m) => m.Items[2].Items[0].Items.Add(new RadialItem()));
        problem((p, m) => m.Back = m.Apply);
        problem((p, m) => m.Zone = 95);
        problem((p, m) => m.Size = 59);
        problem((p, m) => m.Items[2].Toggle = true);
        problem((p, m) => m.Items[2].Turbo = 100);
        problem((p, m) => m.Items[0].Label = new string('x', 61));
        problem((p, m) => m.Items[0] = new RadialItem { Action = "menu:" + m.Id });
        problem((p, m) => m.Items[5].Items[0].Turbo = 100);
        problem((p, m) => p.Mappings.Add(Map("M1", "single", "menu:gone")));
        problem((p, m) =>
        {
            var toggled = Map("M1", "single", "menu:" + m.Id);
            toggled.Toggle = true;
            p.Mappings.Add(toggled);
        });

        var chosen = GeneralProfile();
        chosen.Menus[0].Back = "M3";
        chosen.Mappings.Add(Map("M1", "single", "menu:" + chosen.Menus[0].Id));
        chosen.Mappings.Add(Map("M2", "single", "key:41"));
        Assert(ProfileText.Validate(chosen).Count == 0, "No mode button, no conflict.");
        var refused = ProfileText.Validate(chosen, "M3");
        Assert(refused.Count == 1 && !EnglishSetupText().Error(refused[0]).Contains("Loc_"), "Back on the mode button.");
        // Left out like a mapping on the mode button, so the engine takes the rest.
        foreach (var kept in new[] { ProfileText.Lines(chosen, "M3"), ProfileText.Lines(chosen, null, "M3") })
            Assert(kept.SequenceEqual(new[] { "MAP M2 single key:41" }), "Kept: " + string.Join(" | ", kept.ToArray()));
    }

    private static void TestRadialEditing()
    {
        var profile = GeneralProfile();
        var menu = profile.Menus[0];
        RadialModel.SetOpener(profile, menu.Id, new[] { "M4" }, "single", "M3");
        RadialModel.SetOpener(profile, menu.Id, new[] { "M1", "M2" }, "long", "M3");
        Assert(RadialModel.Openers(profile, menu.Id).Count == 2, "Openers.");

        var copy = RadialModel.Duplicate(profile, menu.Id);
        Assert(copy.Id != menu.Id && copy.Name != menu.Name && copy.Items.Count == menu.Items.Count &&
               profile.Actions.Count == 4 && RadialModel.Openers(profile, copy.Id).Count == 0, "Duplicate.");
        var other = new RemapProfile { Id = "other", Name = "Other" };
        var moved = RadialModel.Copy(profile, menu, other);
        Assert(other.Menus.Count == 1 && other.Actions.Count == 2 && other.Mappings.Count == 0 &&
               ProfileText.Validate(other).Count == 0 && moved.Name == menu.Name, "Copy to another app.");

        RadialModel.Delete(profile, menu.Id);
        Assert(profile.Menus.Count == 1 && profile.Mappings.Count == 0 && profile.Actions.Count == 2,
            "Delete left its buttons or actions.");

        menu = profile.Menus[0];
        Assert(RadialModel.AddEntry(menu, 0, 0) == 1 && menu.Items.Count == 7, "Add an entry.");
        Assert(RadialModel.MoveEntry(menu, 0, 0, 6) && menu.Items[6].Action == "key:11+10+1B", "Move an entry.");
        Assert(!RadialModel.MoveEntry(menu, 0, 0, 7), "Moved past the end.");
        while (RadialModel.RemoveEntry(profile, menu, 0, 0)) { }
        Assert(menu.Items.Count == RadialMenu.MinimumItems, "A menu lost its third entry.");
        var item = menu.Items[0];
        item.Items.Clear();
        RadialModel.SetAction(profile, item, ActionChoice.Of("key:41"));
        item.Turbo = 100;
        RadialModel.MakeSubmenu(item);
        Assert(item.IsSubmenu && item.Items[0].Action == "key:41" && item.Items[0].Turbo == 100 && item.Turbo == 0,
            "Make a submenu.");
        Assert(RadialModel.Ring(menu, 1) == item.Items && RadialModel.Ring(menu, 99) == null, "Rings.");
        for (int i = 0; i < 20; i++) RadialModel.AddEntry(menu, 1, 0);
        Assert(item.Items.Count == RadialMenu.MaximumSubItems, "Submenu size.");
        while (RadialModel.RemoveEntry(profile, menu, 1, 0)) { }
        Assert(!item.IsSubmenu, "An empty submenu stayed.");

        RadialModel.SetAction(profile, item, ActionChoice.Run(new TrayAction { Type = "system", Command = "lock" }));
        Assert(item.Action.StartsWith("run:") && ProfileText.Validate(profile).Count == 0, "A Tray action entry.");
        item.Turbo = 100;
        RadialModel.SetAction(profile, item, ActionChoice.Of("type:xbox"));
        Assert(item.Turbo == 0 && profile.Actions.Values.All(a => a.Command != "lock"), "Leftovers of an action.");
    }

    private static void TestRadialGeometry()
    {
        foreach (var count in Enumerable.Range(3, 14))
        {
            var layout = RadialModel.Measure(count);
            var apart = 2 * layout.Ring * Math.Sin(Math.PI / count);
            // Neighbours and the grown bubble stay clear of each other and of the middle.
            Assert(apart > layout.Bubble * (1 + RadialModel.Grow) - 0.5, "Bubbles overlap at " + count);
            Assert(layout.Disc > 0 && layout.Disc < layout.Ring - layout.Bubble, "The middle is covered at " + count);
            for (int i = 0; i < count; i++)
            {
                var angle = RadialModel.Angle(i, count);
                Assert(RadialModel.SectorAt(Math.Sin(angle) * 100, -Math.Cos(angle) * 100, count) == i, "Sector " + i);
            }
        }
        Assert(RadialModel.SectorAt(-1, -100, 8) == 0, "Just left of the top is the first sector.");
        Assert(Math.Abs(RadialModel.Unit(1920, 1080, 100) * 2 * RadialModel.Radius - 756) < 0.001, "Size on a monitor.");
        Assert(RadialModel.Unit(3840, 2160, 60) > RadialModel.Unit(1920, 1080, 60), "A larger monitor.");
        Assert(RadialModel.Unit(600, 1080, 100) * 2 * RadialModel.Radius <= 600, "A narrow monitor.");

        var present = new[] { "A", "B" };
        Assert(RadialModel.ChooseMonitor(present, null, "B") == "B" &&
               RadialModel.ChooseMonitor(present, "A", "B") == "A" &&
               RadialModel.ChooseMonitor(present, "gone", "B") == "B", "Monitor choice.");

        var ds = EnglishSetupText(ControllerTypes.DualSense);
        var xbox = EnglishSetupText(ControllerTypes.Xbox);
        Assert(RadialModel.Glyph("Cross", ControllerTypes.DualSense, ds) == "\u2715" &&
               RadialModel.Glyph("Cross", ControllerTypes.DualShock4, ds) == "\u2715" &&
               RadialModel.Glyph("Cross", ControllerTypes.Xbox, xbox) == "A" &&
               RadialModel.Glyph("Circle", ControllerTypes.Xbox, xbox) == "B" &&
               RadialModel.Glyph("R1", ControllerTypes.DualSense, ds) == "R1", "Button marks.");
    }

    private static void TestRadialIcons(string root)
    {
        var english = SetupLanguage("en");
        foreach (var icon in RadialIcons.All)
            Assert(english.ContainsKey("Loc_Radial_Icon_" + icon[0]), "No name for " + icon[0]);
        var profile = GeneralProfile();
        foreach (var action in new[] { "none", "key:41", "key:AF", "mouse:left", "pad:Cross", "type:save", "run:x" })
            Assert(RadialIcons.PathData(RadialIcons.Automatic(action, profile)) != null, "No icon for " + action);
        foreach (var command in ProfileText.SystemCommands)
        {
            profile.Actions["s"] = new TrayAction { Type = "system", Command = command };
            Assert(RadialIcons.PathData(RadialIcons.Automatic("run:s", profile)) != null, "No icon for " + command);
        }
        profile.Actions["p"] = new TrayAction { Type = "launch", Path = @"C:\Fake\app.exe" };
        Assert(RadialIcons.ProgramPath(new RadialItem { Action = "run:p" }, profile) == @"C:\Fake\app.exe" &&
               RadialIcons.ProgramPath(new RadialItem { Action = "run:p", Icon = "star" }, profile) == null &&
               RadialIcons.ProgramPath(new RadialItem { Action = "key:41" }, profile) == null, "Program icons.");

        var source = Path.Combine(root, "picture.PNG");
        File.WriteAllBytes(source, new byte[] { 1, 2, 3 });
        var value = RadialIcons.Import(root, source);
        Assert(value != null && File.Exists(RadialIcons.ImagePath(root, value)), "An image was not copied.");
        Assert(RadialIcons.ImagePath(root, value).StartsWith(Path.Combine(root, "icons")), "Image folder.");
        foreach (var bad in new[] { "file:..\\x.png", "file:C:\\x.png", "file:../x.png", "file:x.exe", "file:", "star" })
            Assert(RadialIcons.ImagePath(root, bad) == null, "An icon points elsewhere: " + bad);
        var large = Path.Combine(root, "large.png");
        File.WriteAllBytes(large, new byte[RadialIcons.MaximumImageBytes + 1]);
        File.WriteAllText(Path.Combine(root, "no.txt"), "x");
        Assert(RadialIcons.Import(root, large) == null && RadialIcons.Import(root, Path.Combine(root, "no.txt")) == null &&
               RadialIcons.Import(root, Path.Combine(root, "missing.png")) == null, "A bad file was taken.");
    }

    private static void TestRadialToolset(string root)
    {
        var toolset = new ProfileToolset(new TraySettings(),
            new ProfileStore(Path.Combine(root, "toolset")), () => true);
        toolset.Defaults = NoDefaults;
        var profile = toolset.Read("game");
        var menu = RadialModel.Add(profile, true, EnglishSetupText().Get);
        var before = toolset.Read("game");
        Assert(before.Menus.Count == 0, "An unsaved menu was read back.");
        Assert(ProfileToolset.Differences(before, profile).Any(line => line.Contains("radial menu \"General\"")),
            "The preview does not name the menu.");
        Assert(toolset.Apply("game", profile).Success && toolset.Read("game").Menus.Count == 1, "Save.");
        Assert(toolset.Undo("game").Success && toolset.Read("game").Menus.Count == 0, "Undo.");
        Assert(toolset.Redo("game").Success && toolset.Read("game").Menus[0].Id == menu.Id, "Redo.");
    }

    private static void TestRadialCoordinator(string root)
    {
        var settings = new TraySettings();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "coordinator")), () => true);
        toolset.Defaults = NoDefaults;
        var profile = GeneralProfile();
        var id = profile.Menus[0].Id;
        profile.Mappings.Add(Map("M4", "single", "menu:" + id));
        profile.Mappings.Add(Map("M2", "single", "key:41"));
        Assert(toolset.Apply("game", profile).Success, "Save failed.");

        foreach (var menus in new[] { true, false })
        using (var engine = new FakeEngine { Menus = menus })
        {
            var endpoint = new SessionEndpoint { Token = "a", ProcessId = 1, AppKey = "game" };
            var notices = new List<RemapNoticeKind>();
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(new FakePlatform(), a => false), work => work());
            coordinator.Notice += (kind, detail) => { lock (notices) notices.Add(kind); };
            coordinator.SetOverlayReady(true);
            coordinator.SessionChanged();
            Assert(engine.Next() == "HELLO 1", "No connection.");
            if (!menus)
            {
                var plain = engine.NextProfile();
                Assert(plain.SequenceEqual(new[] { "MAP M2 single key:41" }), "Menu lines went to an old engine.");
                engine.Quiet();
                lock (notices)
                    Assert(notices.Count(n => n == RemapNoticeKind.MenusUnsupported) == 1, "No notice.");
                coordinator.Dispose();
                continue;
            }
            Assert(engine.Next() == "OVERLAY ON", "The overlay was not announced.");
            uint rev = 0;
            var body = new List<string>();
            Action readProfile = () =>
            {
                var begin = engine.Next();
                Assert(begin.StartsWith("PROFILE BEGIN "), "Expected a profile, got " + begin);
                rev = uint.Parse(begin.Substring("PROFILE BEGIN ".Length));
                body.Clear();
                string line;
                while (!(line = engine.Next()).StartsWith("PROFILE END")) body.Add(line);
            };
            readProfile();
            Assert(body.Any(l => l.StartsWith("MENU " + id)) && body.Contains("MAP M4 single menu:" + id), "Menu lines.");

            Action<Func<MenuState, bool>, string> becomes = (test, what) =>
                WaitUntil(() => test(coordinator.CurrentMenu), TimeSpan.FromSeconds(5), what);
            Action open = () =>
            {
                engine.Say("MENU OPEN " + id + " " + rev);
                becomes(m => m != null, "The menu did not open.");
            };
            // Another revision, another menu and lines without a menu change nothing.
            engine.Say("MENU OPEN " + id + " " + (rev + 9));
            engine.Say("MENU OPEN gone " + rev);
            engine.Say("MENU AT 2 0");
            open();
            Assert(coordinator.CurrentMenu.Highlight == 0 && coordinator.CurrentMenu.AppKey == "game", "Opened state.");
            engine.Say("MENU AT 3 0");
            becomes(m => m.Highlight == 3, "No highlight.");
            engine.Say("MENU AT 99 0");
            engine.Say("MENU SUB 1");
            engine.Say("MENU SUB 3");
            becomes(m => m.Submenu == 3 && m.Highlight == 0, "No submenu.");
            engine.Say("MENU AT 3 9");
            engine.Say("MENU AT 3 2");
            becomes(m => m.Highlight == 2, "No submenu highlight.");
            engine.Say("MENU FIRED 3 2");
            becomes(m => m.Fired == 1, "Not fired.");
            engine.Say("MENU SUB 0");
            becomes(m => m.Submenu == 0 && m.Highlight == 3, "Not back on the main ring.");
            engine.Say("MENU AT 0 0");
            becomes(m => m.Highlight == 0, "Back did not clear the highlight.");
            engine.Say("MENU CLOSE");
            becomes(m => m == null, "Not closed without an entry run.");

            open();
            var first = coordinator.CurrentMenu.Opened;
            engine.Say("MENU CLOSE");
            open();
            becomes(m => m != null && m.Opened > first, "A new opening is not told apart.");

            // Hiding menus turns them off in the engine and closes the open one.
            settings.HideRadialMenus = true;
            coordinator.Refresh();
            Assert(engine.Next() == "OVERLAY OFF", "The overlay was not turned off.");
            Assert(coordinator.CurrentMenu == null, "A hidden menu stayed.");
            engine.Say("MENU OPEN " + id + " " + rev);
            engine.Quiet();
            Assert(coordinator.CurrentMenu == null, "A hidden menu opened.");
            settings.HideRadialMenus = false;
            coordinator.Refresh();
            Assert(engine.Next() == "OVERLAY ON", "The overlay was not turned on.");

            // None of these waits for MENU CLOSE.
            open();
            coordinator.EmergencyStop();
            Assert(engine.Next() == "STOP" && coordinator.CurrentMenu == null, "A menu outlived the stop.");
            coordinator.Resume();
            Assert(engine.Next() == "RESUME", "No resume.");
            // Nothing changed meanwhile, so the profile is not sent again.
            engine.Quiet();

            open();
            engine.Break();
            becomes(m => m == null, "A menu outlived the connection.");
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "OVERLAY ON", "Not announced after reconnecting.");
            readProfile();

            open();
            endpoint = null;
            coordinator.SessionChanged();
            Assert(coordinator.CurrentMenu == null, "A menu outlived the session.");
            coordinator.Dispose();
        }
    }
}
