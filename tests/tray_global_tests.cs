using ApexSenseBridgeTray;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

// The global profile, what apps inherit from it, and the window switcher.
internal static partial class TrayLearningTests
{
    private const string Global = "@global";

    private static void RunGlobalTests(string root)
    {
        TestOriginalDefaults(root);
        TestInheritance(root);
        TestResetAndUndo(root);
        TestOlderProfiles(root);
        TestSwitcherRules();
        TestGlobalCoordinator(root);
        TestNothingBeforeReady(root);
        TestComparisonIgnoresKeyOrder(root);
    }

    // The same object with every JSON object's keys the other way round.
    private static object Reversed(object value)
    {
        var map = value as IDictionary<string, object>;
        if (map != null) return map.Reverse().ToDictionary(p => p.Key, p => Reversed(p.Value));
        var list = value as object[];
        return list != null ? list.Select(Reversed).ToArray() : value;
    }

    private static void TestComparisonIgnoresKeyOrder(string root)
    {
        var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
        var profile = GlobalDefaults.Profile(GlobalDefaults.English);
        var json = profile.ToJson();
        var turned = serializer.Serialize(Reversed(serializer.DeserializeObject(json)));
        Assert(turned != json && ComparableJson.OfText(turned) == ComparableJson.OfText(json),
            "Key order made a difference.");
        profile.Menus[0].Items[0].Label += "!";
        Assert(ComparableJson.Of(profile) != ComparableJson.OfText(json), "A real difference was lost.");
        profile = GlobalDefaults.Profile(GlobalDefaults.English);
        profile.Menus[0].Items.Reverse();
        Assert(ComparableJson.Of(profile) != ComparableJson.OfText(json), "The order of a list was lost.");

        // An untouched older default whose actions were read in another order is still untouched.
        var older = GlobalDefaults.Earlier(GlobalDefaults.English).First();
        older.Actions = older.Actions.Reverse().ToDictionary(p => p.Key, p => p.Value);
        var toolset = GlobalToolset(root, "key-order");
        Assert(toolset.Apply(Global, older).Success, "Save failed.");
        Assert(toolset.Read(Global).Menus[0].Items.Count == GlobalDefaults.Profile(GlobalDefaults.English)
            .Menus[0].Items.Count, "An untouched older default did not migrate.");
    }

    // A change on another thread while the handshake is being handled must not
    // send a profile that OnReady then sends again: each one releases what is held.
    private static void TestNothingBeforeReady(string root)
    {
        var settings = new TraySettings();
        var toolset = GlobalToolset(root, "ready", settings);
        using (var engine = new FakeEngine { Switcher = true })
        {
            var endpoint = new SessionEndpoint { Token = "r", ProcessId = 8 };
            RemappingCoordinator coordinator = null;
            var early = 0;
            using (coordinator = new RemappingCoordinator(toolset, settings, () => endpoint, e =>
                {
                    var channel = new MappingChannel(engine.Name, () => false, new FakeReleaser());
                    // Subscribed first, so it runs in that window on every connection.
                    channel.Ready += () => { coordinator.Refresh(); Interlocked.Increment(ref early); };
                    return channel;
                }, new ActionRunner(new FakePlatform(), a => false), work => work()))
            {
                coordinator.SessionChanged();
                for (var connection = 0; connection < 2; connection++)
                {
                    Assert(engine.Next() == "HELLO 1", "No connection.");
                    Assert(engine.NextProfile().SequenceEqual(new[] { "MAP M2 single switcher" }), "No profile.");
                    engine.Quiet();
                    Assert(early == connection + 1, "The window was not exercised.");
                    if (connection == 0) engine.Break();
                }
            }
        }
    }

    private static ProfileToolset GlobalToolset(string root, string folder, TraySettings settings = null)
    {
        return new ProfileToolset(settings ?? new TraySettings(), new ProfileStore(Path.Combine(root, folder)), () => true);
    }

    private static RemapMapping Single(RemapProfile profile, string sources)
    {
        var wanted = sources.Split('+');
        return profile.Mappings.SingleOrDefault(m => m.Sources.Count == wanted.Length &&
                                                     wanted.All(m.Sources.Contains) && m.Activator == "single");
    }

    private static string Does(RemapProfile profile, string sources)
    {
        var mapping = Single(profile, sources);
        return mapping != null ? mapping.Action : null;
    }

    private static void Change(ProfileToolset toolset, string key, Action<RemapProfile> change)
    {
        var profile = toolset.Read(key);
        change(profile);
        var result = toolset.Apply(key, profile);
        Assert(result.Success, "Not saved: " + string.Join(" ", result.Errors.ToArray()));
    }

    private static void SetSingle(RemapProfile profile, string sources, string action)
    {
        var mapping = Single(profile, sources);
        if (mapping == null) profile.Mappings.Add(Map(sources, "single", action));
        else mapping.Action = action;
    }

    private static void TestOriginalDefaults(string root)
    {
        var toolset = GlobalToolset(root, "defaults");
        var global = toolset.Read(Global);
        Assert(global.Mappings.Count == 2 && Does(global, "M4") == "menu:general" && Does(global, "M2") == "switcher" &&
               global.Menus.Single().Mode == "hold" && global.Menus[0].Items.Count == 9 &&
               global.Actions.Count == 4, "The original defaults are wrong.");
        Assert(ProfileText.Validate(global.Clone(), "M3").Count == 0, "The defaults are not valid.");
        Assert(ComparableJson.Of(global) == ComparableJson.Of(toolset.Read(Global)), "The defaults change between reads.");
        var app = toolset.Read("Some Game");
        Assert(app.Id != Global && Does(app, "M4") == "menu:general" && Does(app, "M2") == "switcher" &&
               !toolset.HasProfile("Some Game") && toolset.OwnItems("Some Game").Count == 0 &&
               toolset.IsInherited("Some Game", "map:M4"), "An app does not get the defaults.");
        Assert(!Directory.Exists(Path.Combine(root, "defaults")), "Reading wrote something.");
        var lines = ProfileText.Lines(global, "M3", "M3");
        Assert(lines.Contains("MAP M4 single menu:general") && lines.Contains("MAP M2 single switcher") &&
               lines[0].StartsWith("MENU general mode=hold "), "Default lines: " + string.Join("|", lines.ToArray()));
        var old = ProfileText.Lines(global, "M3", "M3", false, false);
        Assert(old.Count == 0, "An old engine got: " + string.Join("|", old.ToArray()));
        Assert(GlobalDefaults.Profile(k => "x " + k).Name == "x Loc_Global_Name", "Names are not translated.");
    }

    private static void TestInheritance(string root)
    {
        var toolset = GlobalToolset(root, "inherit");
        var changed = new List<string>();
        toolset.ProfileChanged += changed.Add;

        Change(toolset, "game", p => SetSingle(p, "M1", "key:41"));
        Assert(toolset.OwnItems("game").SequenceEqual(new[] { "map:M1" }) && toolset.HasProfile("game") &&
               Does(toolset.Read("game"), "M4") == "menu:general", "Only the change is the app's.");
        var stored = new ProfileStore(Path.Combine(root, "inherit")).ForApp("game");
        Assert(stored.Mappings.Count == 1 && stored.Menus.Count == 0 && stored.Actions.Count == 0, "More than the change was kept.");

        // Global changes reach the app, except where it has its own.
        Change(toolset, Global, p =>
        {
            SetSingle(p, "M1", "key:42");
            SetSingle(p, "L3", "key:43");
            p.LeftStick.Inner = 8;
            p.GyroSensitivity = 150;
        });
        var game = toolset.Read("game");
        Assert(Does(game, "M1") == "key:41" && Does(game, "L3") == "key:43" && game.LeftStick.Inner == 8 &&
               game.GyroSensitivity == 150 && changed.Last() == Global, "Inheritance is wrong.");

        // "Nothing" is the app's choice too, and so is taking an inherited mapping away.
        Change(toolset, "game", p =>
        {
            SetSingle(p, "M2", "none");
            p.Mappings.RemoveAll(m => m.Sources.Contains("L3"));
            p.LeftStick.Inner = 0;
        });
        Change(toolset, Global, p => { SetSingle(p, "L3", "key:44"); p.LeftStick.Inner = 9; });
        game = toolset.Read("game");
        Assert(Does(game, "M2") == "none" && Does(game, "L3") == null && game.LeftStick.Inner == 0 &&
               toolset.OwnItems("game").Contains("stick:left"), "An own neutral value was lost.");

        // Matching global again gives the part back.
        Change(toolset, "game", p => p.LeftStick.Inner = 9);
        Assert(toolset.IsInherited("game", "stick:left"), "Matching global is still marked own.");

        // All press types of a button travel together.
        Change(toolset, "game", p => p.Mappings.Add(Map("L1", "long", "key:45")));
        Change(toolset, Global, p => SetSingle(p, "L1", "key:46"));
        game = toolset.Read("game");
        Assert(game.Mappings.Count(m => m.Sources.SequenceEqual(new[] { "L1" })) == 1 && Does(game, "L1") == null,
            "A button was merged half and half.");

        // A menu the app changed is its own; its button still follows global.
        Change(toolset, "game", p => p.Menus[0].Name = "Mine");
        Change(toolset, Global, p => p.Menus[0].Name = "Theirs");
        Assert(toolset.Read("game").Menus.Single().Name == "Mine" && toolset.IsInherited("game", "map:M4") &&
               toolset.Read("other").Menus.Single().Name == "Theirs", "The menu was not kept.");

        // An app button whose menu is removed from global keeps a copy of it.
        Change(toolset, "third", p => p.Mappings.Add(Map("M1+M2", "single", "menu:general")));
        Change(toolset, Global, p => RadialModel.Delete(p, "general"));
        var third = toolset.Read("third");
        Assert(Does(third, "M1+M2") == "menu:general" && third.FindMenu("general") != null &&
               Does(third, "M4") == null && ProfileText.Validate(third.Clone(), "M3").Count == 0 &&
               toolset.Read("other").Menus.Count == 0, "A reference was left dangling.");

        // Removing the menu in an app takes the inherited button with it.
        Assert(toolset.RestoreDefaults().Success, "Not restored.");
        Change(toolset, "fourth", p => RadialModel.Delete(p, "general"));
        var fourth = toolset.Read("fourth");
        Assert(fourth.Menus.Count == 0 && Does(fourth, "M4") == null && toolset.OwnItems("fourth").Contains("menu:general"),
            "The removed menu stayed.");
        Assert(toolset.ResetToGlobal("fourth", "map:M4").Success && Does(toolset.Read("fourth"), "M4") == "menu:general" &&
               toolset.Read("fourth").Menus.Count == 1, "Giving the button back did not bring its menu.");

        // The same action ID means the app's own action for the app.
        var saved = ProfileWith(Map("M1", "double", "run:general-screenshot"));
        saved.Id = "fifth";
        saved.Apps.Add("fifth");
        saved.Own = new List<string> { "map:M1" };
        saved.Actions["general-screenshot"] = new TrayAction { Type = "media", Command = "next" };
        string error;
        Assert(new ProfileStore(Path.Combine(root, "inherit")).Save(saved, out error), error);
        // A new toolset: the file was written behind the first one.
        var fifth = GlobalToolset(root, "inherit").Read("fifth");
        var id = fifth.Mappings.Single(m => m.Activator == "double").Action.Substring(4);
        Assert(fifth.Actions[id].Command == "next" &&
               fifth.Actions[fifth.Menus[0].Items[1].Action.Substring(4)].Command == "screenshot", "Action IDs clashed.");

        var preview = toolset.Preview(Global, toolset.Read(Global));
        Assert(preview.Errors.Count == 0 && preview.Changes.Count == 0, "Global cannot be previewed.");
        Assert(toolset.ListActions().Actions.Contains("switcher"), "The switcher is not listed.");
        Assert(!toolset.ListApps().Any(a => a.Key == Global) && !toolset.ListProfiles().Any(p => p.Id == Global),
            "Global is listed as an app.");
    }

    private static void TestResetAndUndo(string root)
    {
        var toolset = GlobalToolset(root, "reset");
        Change(toolset, "game", p => { SetSingle(p, "M4", "key:12+09"); SetSingle(p, "M1", "key:41"); p.SwapSticks = true; });

        var preview = toolset.PreviewReset("game", "map:M4");
        Assert(preview.Changes.Count == 1 && Does(toolset.Read("game"), "M4") == "key:12+09", "Reset preview.");
        Assert(toolset.ResetToGlobal("game", "map:M4").Success && Does(toolset.Read("game"), "M4") == "menu:general" &&
               Does(toolset.Read("game"), "M1") == "key:41", "Reset of one item.");
        Assert(toolset.Undo("game").Success && Does(toolset.Read("game"), "M4") == "key:12+09" &&
               !toolset.IsInherited("game", "map:M4"), "Undo of a reset.");
        Assert(toolset.Redo("game").Success && toolset.IsInherited("game", "map:M4"), "Redo of a reset.");

        Assert(toolset.ResetToGlobal("game").Success && toolset.OwnItems("game").Count == 0 && !toolset.HasProfile("game") &&
               Does(toolset.Read("game"), "M1") == null && !toolset.Read("game").SwapSticks, "Reset of the app.");
        Assert(toolset.Undo("game").Success && Does(toolset.Read("game"), "M1") == "key:41" &&
               toolset.Read("game").SwapSticks, "Undo of the app reset.");
        Assert(!toolset.ResetToGlobal(Global).Success, "Global was reset to itself.");

        Change(toolset, Global, p => SetSingle(p, "M2", "key:42"));
        Assert(toolset.PreviewReset(Global).Changes.Count == 1, "Restore preview.");
        Assert(toolset.RestoreDefaults().Success && Does(toolset.Read(Global), "M2") == "switcher", "Restore.");
        Assert(toolset.Undo(Global).Success && Does(toolset.Read(Global), "M2") == "key:42", "Undo of the restore.");
    }

    // A file as saved before there was a global profile, with Alt+Tab on the top left button.
    private static void TestOlderProfiles(string root)
    {
        var folder = Path.Combine(root, "older");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "p-cyberpunk2077.json");
        var original = "{\"Version\":1,\"Id\":\"cyberpunk2077\",\"Name\":\"Cyberpunk 2077\",\"Slot\":1," +
            "\"Apps\":[\"cyberpunk2077\"],\"Executables\":[],\"Mappings\":[{\"Sources\":[\"M4\"],\"Activator\":\"single\"," +
            "\"Action\":\"key:12+09\",\"Turbo\":0,\"Toggle\":false,\"Hold\":false}],\"Timings\":{\"Long\":300,\"Multi\":250," +
            "\"Shortcut\":60},\"SwapSticks\":false,\"GyroSensitivity\":100,\"Actions\":{}}";
        File.WriteAllText(path, original);
        var toolset = new ProfileToolset(new TraySettings(), new ProfileStore(folder), () => true);

        var read = toolset.Read("cyberpunk2077");
        Assert(Does(read, "M4") == "key:12+09" && Does(read, "M2") == "switcher" && read.Menus.Count == 1 &&
               toolset.OwnItems("cyberpunk2077").SequenceEqual(new[] { "map:M4" }), "An older profile is read wrongly.");
        Assert(File.ReadAllText(path) == original && !File.Exists(path + ".before-global"), "Reading rewrote the file.");

        Change(toolset, "cyberpunk2077", p => SetSingle(p, "M1", "key:41"));
        Assert(File.ReadAllText(path + ".before-global") == original, "No copy of the older file.");
        Change(toolset, "cyberpunk2077", p => SetSingle(p, "M1", "key:42"));
        Assert(File.ReadAllText(path + ".before-global") == original, "The copy was overwritten.");
        Assert(toolset.ResetToGlobal("cyberpunk2077", "map:M4").Success &&
               Does(toolset.Read("cyberpunk2077"), "M4") == "menu:general", "The old value could not be reset.");

        var settings = new TraySettings();
        var buttons = new BackButtonMapping();
        buttons.SetAction("M2", "Cross");
        settings.SetBackButtonMapping("oldgame", "Old Game", buttons);
        var legacy = GlobalToolset(root, "older-buttons", settings);
        Assert(legacy.OwnItems("oldgame").SequenceEqual(new[] { "map:M2" }) &&
               Does(legacy.Read("oldgame"), "M2") == "pad:Cross" && Does(legacy.Read("oldgame"), "M4") == "menu:general",
            "Old back-button settings are not differences.");
    }

    private static void TestSwitcherRules()
    {
        Func<RemapMapping[], int> errors = mappings => ProfileText.Validate(ProfileWith(mappings), "M3").Count;
        Assert(errors(new[] { Map("M2", "single", "switcher") }) == 0 &&
               errors(new[] { Map("M1+M2", "single", "switcher") }) == 0 &&
               errors(new[] { Map("M3+L1", "single", "switcher") }) == 0 &&
               errors(new[] { Map("M3+M1", "long", "key:41") }) == 0 &&
               errors(new[] { Map("M3", "single", "menu:general") }) == 1, "Refused what is allowed.");
        foreach (var bad in new[]
        {
            new[] { Map("M2", "long", "switcher") },
            new[] { Map("M2", "single", "switcher"), Map("M2", "long", "key:41") },
            new[] { Map("M3", "single", "switcher") },
            new[] { new RemapMapping { Sources = new List<string> { "M2" }, Action = "switcher", Turbo = 100 } },
            new[] { new RemapMapping { Sources = new List<string> { "M2" }, Action = "switcher", Toggle = true } },
            new[] { Map("M3+Circle", "single", "key:41") }
        })
        {
            var found = ProfileText.Validate(ProfileWith(bad), "M3");
            Assert(found.Count == 1, "Switcher rules: " + bad[0].Action + " " + string.Join("|", found.ToArray()));
            Assert(!EnglishSetupText().Error(found[0]).Contains("Loc_"), found[0]);
        }
        var menu = GlobalDefaults.Profile(GlobalDefaults.English);
        menu.Menus[0].Items[0].Action = "switcher";
        Assert(ProfileText.Validate(menu).Count == 1, "A menu entry opened the switcher.");

        var profile = ProfileWith(Map("M2", "single", "switcher"), Map("M3+L1", "single", "key:41"),
            Map("M1", "single", "key:42"));
        Assert(ProfileText.Lines(profile, "M3", "M3").Count == 3, "Switcher lines.");
        Assert(ProfileText.Lines(profile, "M3", "M3", true, false).SequenceEqual(new[] { "MAP M1 single key:42" }),
            "An engine without the switcher got more than it knows.");
        Assert(SetupModel.Activators(new[] { "M3", "L1" }, "M3").Contains("long") &&
               SetupModel.Activators(new[] { "M3", "Cross" }, "M3").Count == 0, "Mode button press types.");
        Assert(!SetupModel.CanRepeat(Map("M2", "single", "switcher"), "M3") &&
               SetupModel.CanRepeat(Map("M3+L1", "single", "key:41"), "M3"), "Turbo offered wrongly.");
        var picker = new PickerState();
        picker.Load("switcher", profile);
        Assert(picker.Other != null && picker.Other.Action == "switcher" && picker.Result().Action == "switcher",
            "The picker lost the switcher.");
        Assert(EnglishSetupText().ActionText("switcher", profile) == "Switch windows (Alt+Tab)", "Switcher name.");

        var apps = SetupModel.FilterApps(new[]
        {
            new AppChoice { Key = "a", Name = "Alpha", HasProfile = true },
            new AppChoice { Key = Global, Name = "Zz" }
        }, null);
        Assert(apps[0].Key == Global && SetupModel.Initial(apps).Key == "a", "Global is not listed first.");
    }

    private static void TestGlobalCoordinator(string root)
    {
        var settings = new TraySettings();
        var toolset = GlobalToolset(root, "live", settings);
        Change(toolset, "own", p => SetSingle(p, "M4", "key:12+09"));
        using (var engine = new FakeEngine { Switcher = true })
        {
            var endpoint = new SessionEndpoint { Token = "g", ProcessId = 7 };
            using (var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(new FakePlatform(), a => false), work => work()))
            {
                Func<string, ForegroundTarget> front = key => ForegroundTarget.From(
                    new CustomGame(key, new CustomApp { Name = key, Executables = new List<string> { @"C:\Fake\x.exe" } }));
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1", "No connection.");
                // A session for no known app still gets the global profile.
                Assert(engine.NextProfile().SequenceEqual(new[] { "MAP M2 single switcher" }), "No global profile.");
                coordinator.SetForeground(front("unknown"));
                coordinator.SetForeground(front("another"));
                engine.Quiet();
                coordinator.SetForeground(front("own"));
                Assert(engine.NextProfile().SequenceEqual(new[] { "MAP M4 single key:12+09", "MAP M2 single switcher" }) ||
                       false, "The app's own profile.");

                Change(toolset, Global, p => SetSingle(p, "M1", "key:41"));
                Assert(engine.NextProfile().Contains("MAP M1 single key:41"), "Global did not update the running app.");
                Change(toolset, Global, p => SetSingle(p, "M4", "key:42"));
                engine.Quiet();
                Assert(toolset.ResetToGlobal("own", "map:M4").Success &&
                       engine.NextProfile().Contains("MAP M4 single key:42"), "Reset did not reach the engine.");
            }
        }
    }
}
