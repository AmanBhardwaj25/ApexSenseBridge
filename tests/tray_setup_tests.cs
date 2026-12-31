using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

// The logic behind the Controller setup screen. No window and no real input.
internal static partial class TrayLearningTests
{
    private static void RunSetupTests()
    {
        TestSetupLanguages();
        TestSetupTexts();
        TestSetupModel();
        TestPickerState();
        TestKeyCapture();
        TestKeyboardLayout();
        TestPressSelector();
        TestDebouncer();
        TestCurveMath();
        RunRadialTests();
    }

    private static Dictionary<string, object> SetupLanguage(string language)
    {
        var root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));
        var path = Path.Combine(root, "ApexSenseBridgeTray", "Resources", "Languages", language + ".json");
        return new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue }
            .Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
    }

    // Fails on any key the screen asks for and English does not have.
    private static SetupText EnglishSetupText(string controllerType = null, string modeButton = null)
    {
        var english = SetupLanguage("en");
        return new SetupText(key =>
        {
            object value;
            Assert(english.TryGetValue(key, out value), "No text for " + key);
            return (string)value;
        }, controllerType, modeButton);
    }

    private static void TestSetupLanguages()
    {
        var english = SetupLanguage("en");
        var keys = english.Keys.Where(k => k.StartsWith("Loc_Setup_", StringComparison.Ordinal) ||
                                           k.StartsWith("Loc_Radial_", StringComparison.Ordinal))
            .Concat(new[] { "Loc_NavControllerSetup", "Loc_SpaceStationRunning", "Loc_BackButtonsHint" }).ToList();
        Assert(keys.Count > 200, "The setup texts are missing.");
        foreach (var language in new[] { "es", "fr", "ja", "ko", "pt", "ru", "vi", "zh" })
        {
            var entries = SetupLanguage(language);
            Assert(entries.Keys.Count == english.Keys.Count && english.Keys.All(entries.ContainsKey),
                language + " does not have the English keys.");
            foreach (var key in keys)
            {
                var text = entries[key] as string;
                Assert(!string.IsNullOrWhiteSpace(text), language + " is empty: " + key);
                foreach (var slot in new[] { "{0}", "{1}" })
                    Assert(text.Contains(slot) == ((string)english[key]).Contains(slot),
                        language + " changed a placeholder of " + key);
            }
        }
    }

    private static void TestSetupTexts()
    {
        var text = EnglishSetupText(ControllerTypes.DualSense, "Create");
        foreach (var source in ProfileText.Sources)
        {
            Assert(text.SourceName(source).Length > 0 && text.ShortName(source).Length > 0, "A control has no name.");
            Assert(text.Unassigned(source).Length > 0, "An unmapped control says nothing.");
        }
        foreach (var type in new[] { ControllerTypes.DualSense, ControllerTypes.DualShock4, ControllerTypes.Xbox })
        {
            var typed = EnglishSetupText(type);
            foreach (var source in ProfileText.Sources.Except(BackButtonMapping.ButtonNames))
                Assert(typed.OutputName(source).Length > 0, "An output has no name.");
        }
        Assert(EnglishSetupText(ControllerTypes.Xbox).OutputName("Cross") == "A", "Xbox names are not used.");
        foreach (var key in KeyCatalogue.Keys) Assert(text.KeyName(key.Token).Length > 0, "A key has no name.");
        foreach (var activator in ProfileText.Activators) Assert(text.ActivatorName(activator).Length > 0, "Press name.");

        var profile = new RemapProfile();
        foreach (var command in ProfileText.MediaCommands)
            Assert(text.TrayText(new TrayAction { Type = "media", Command = command }).Length > 0, "Media name.");
        foreach (var command in ProfileText.SystemCommands)
            Assert(text.TrayText(new TrayAction { Type = "system", Command = command }).Length > 0, "System name.");
        foreach (var value in ProfileText.MouseButtons) Assert(text.ActionText("mouse:" + value, profile).Length > 0, value);
        foreach (var value in ProfileText.WheelDirections) Assert(text.ActionText("wheel:" + value, profile).Length > 0, value);
        Assert(text.ActionText("key:11+10+1B", profile) == "Ctrl + Shift + Esc (Task Manager)", "Task Manager is not named.");
        Assert(text.ActionText("none", profile) == "Nothing", "Nothing is not named.");
        Assert(text.ActionText("run:gone", profile) == "Missing action", "A missing action is not reported.");
        Assert(text.TrayText(new TrayAction { Type = "launch", Path = @"C:\Tools\a.exe" }) == "Open a.exe", "Launch text.");
        Assert(text.Options(new RemapMapping { Turbo = 80, Toggle = true }) == "Turbo 80 ms, Toggle", "Options text.");
        Assert(text.Unassigned("M1") == "Not set" && text.Unassigned("Create") == "Mode button", "Unassigned text.");

        profile.Mappings.Add(RemapMapping.Single("M1", "key:41"));
        profile.Mappings.Add(new RemapMapping { Sources = new List<string> { "M1" }, Activator = "long", Action = "none" });
        profile.Mappings.Add(new RemapMapping { Sources = new List<string> { "M2" }, Activator = "double", Action = "key:42" });
        var summary = text.Summary(profile, "M1");
        Assert(summary.Assigned && summary.Text == "A" && summary.More == 1, "The single press is not summarised.");
        Assert(text.Summary(profile, "M2").Text == "Double: B", "A back button without a single press.");
        Assert(!text.Summary(profile, "M3").Assigned, "An unmapped button reads as mapped.");

        // Every message the validator can give for what the screen sends is explained.
        Action<RemapProfile> explained = bad =>
        {
            var errors = ProfileText.Validate(bad, "Create");
            Assert(errors.Count > 0, "The profile was accepted.");
            Assert(!text.ErrorList(errors).Contains("could not be applied"), "Unexplained: " + string.Join(" ", errors.ToArray()));
        };
        explained(ProfileWith(Map("M1", "single", "key:41"), Map("M1", "single", "key:42")));
        explained(ProfileWith(Map("Create", "long", "key:41")));
        explained(ProfileWith(new RemapMapping { Sources = new List<string> { "M1" }, Action = "key:41", Turbo = 5 }));
        explained(ProfileWith(new RemapMapping { Sources = new List<string> { "M1", "M2" }, Activator = "triple" }));
        explained(ProfileWith(new RemapMapping { Sources = new List<string> { "M1" }, Hold = true }));
        explained(ProfileWith(Map("M1", "single", "key:41+41")));
        var curve = new RemapProfile();
        curve.LeftStick.Inner = 60;
        curve.LeftStick.Outer = 60;
        explained(curve);
        var trigger = new RemapProfile();
        trigger.LeftTrigger.Start = 50;
        trigger.LeftTrigger.End = 50;
        explained(trigger);
        foreach (var action in new[]
        {
            new TrayAction { Type = "launch", Path = "a.exe" },
            new TrayAction { Type = "launch", Path = @"C:\a.txt" },
            new TrayAction { Type = "script", Path = @"C:\a.exe" },
            new TrayAction { Type = "script", Path = @"C:\a%.bat" },
            new TrayAction { Type = "launch", Path = @"C:\a.exe", WorkingDirectory = "here" },
            new TrayAction { Type = "url", Url = "file:///c:/a" }
        })
        {
            var tray = new RemapProfile();
            SetupModel.SetAction(tray, new[] { "M1" }, "single", ActionChoice.Run(action), null);
            explained(tray);
        }
        Assert(text.Error("M1+M2 (single): mapped twice.").StartsWith("M1 + M2, Single: ", StringComparison.Ordinal),
            "The mapping at fault is not named.");
    }

    private static void TestSetupModel()
    {
        var profile = new RemapProfile();
        var back = new[] { "M1" };
        var first = SetupModel.SetAction(profile, back, "single", ActionChoice.Of("key:41"), null);
        first.Turbo = SetupModel.DefaultTurbo;
        Assert(profile.Mappings.Count == 1 && SetupModel.Find(profile, back, "single") == first, "Not mapped.");
        SetupModel.SetAction(profile, back, "single",
            ActionChoice.Run(new TrayAction { Type = "url", Url = "https://example.invalid/" }), null);
        Assert(profile.Actions.Count == 1 && first.Turbo == 0 && ProfileText.Validate(profile).Count == 0,
            "A Tray action was not stored cleanly.");
        SetupModel.SetAction(profile, back, "single", ActionChoice.Of("mouse:left"), null);
        Assert(profile.Actions.Count == 0 && profile.Mappings.Count == 1, "An unused action was kept.");

        SetupModel.SetAction(profile, back, "start", ActionChoice.Of("key:42"), null).Hold = true;
        Assert(SetupModel.ChangeActivator(profile, back, "start", "double") &&
               !SetupModel.Find(profile, back, "double").Hold, "Hold survived leaving the start press.");
        Assert(!SetupModel.ChangeActivator(profile, back, "double", "single"), "Two mappings of one press type.");
        Assert(SetupModel.DelaysSingle(profile, "M1") && !SetupModel.DelaysSingle(profile, "M2"), "Delay note.");
        Assert(SetupModel.ForSource(profile, "M1").Select(m => m.Activator).SequenceEqual(new[] { "single", "double" }),
            "Press types are out of order.");
        SetupModel.Clear(profile, back, "double");
        Assert(profile.Mappings.Count == 1, "Clear did not clear.");

        Assert(SetupModel.Activators(new[] { "Create" }, "Create").SequenceEqual(new[] { "single" }) &&
               SetupModel.Activators(new[] { "Create", "Cross" }, "Create").Count == 0 &&
               !SetupModel.Activators(new[] { "M1", "M2" }, null).Contains("triple") &&
               SetupModel.Activators(back, null).Count == ProfileText.Activators.Length, "Press types offered.");

        var picked = new List<string>();
        Assert(SetupModel.ToggleComboButton(picked, "Create", "Create") &&
               !SetupModel.ToggleComboButton(picked, "Cross", "Create") &&
               SetupModel.ToggleComboButton(picked, "Create", "Create") && picked.Count == 0 &&
               SetupModel.ToggleComboButton(picked, "Cross", "Create") &&
               !SetupModel.ToggleComboButton(picked, "Create", "Create"), "The mode button and a face button.");
        picked.Clear();
        foreach (var source in new[] { "M1", "M2", "M3", "M4" }) SetupModel.ToggleComboButton(picked, source, null);
        Assert(!SetupModel.ToggleComboButton(picked, "L1", null) && picked.Count == 4, "A fifth button was taken.");
        Assert(SetupModel.ToggleComboButton(picked, "M1", null) && picked.Count == 3, "A button could not be removed.");

        var text = EnglishSetupText(null, "Create");
        SetupModel.SetAction(profile, new[] { "M2", "L1" }, "single", ActionChoice.Of("key:42"), "Create");
        var rows = SetupModel.Rows(profile, text);
        Assert(rows.Count == 6 && rows.Count(r => r.BuiltIn) == 4 && rows[0].Control == text.SourceName("M1") &&
               rows[1].Control == "M2 + LB", "Rows are wrong.");
        Assert(SetupModel.Combos(profile).Count == 1 && SetupModel.Filter(rows, "xbox built").Count == 1,
            "The list cannot be searched.");
        Assert(SetupModel.BuiltInCombos(null).Count == 0, "Built-in combos without a mode button.");

        Assert(SetupModel.SearchHit("keyboard", "A", "a") && !SetupModel.SearchHit("keyboard", "B", "a") &&
               SetupModel.SearchHit("keyboard", "B", "keyboard"), "Search is too wide or too narrow.");

        var apps = new[]
        {
            new AppChoice { Key = "beta", Name = "Beta" },
            new AppChoice { Key = "alpha", Name = "Alpha" },
            new AppChoice { Key = "zeta", Name = "Zeta", HasProfile = true }
        };
        Assert(SetupModel.FilterApps(apps, null).Select(a => a.Key).SequenceEqual(new[] { "zeta", "alpha", "beta" }),
            "Apps are out of order.");
        Assert(SetupModel.Initial(apps, null, "missing", "Beta").Key == "beta" &&
               SetupModel.Initial(apps).Key == "zeta", "The wrong app opens.");
        Assert(SetupModel.Arguments("-a\r\nb c\n\n").SequenceEqual(new[] { "-a", "b c" }), "Arguments.");
        Assert(SetupModel.IsSpaceStation("SpaceStation") && SetupModel.IsSpaceStation("SpaceStationService") &&
               SetupModel.IsSpaceStation("Space Station") && !SetupModel.IsSpaceStation("Steam") &&
               !SetupModel.IsSpaceStation(null), "Space Station is not recognised.");
    }

    private static void TestPickerState()
    {
        var state = new PickerState();
        Assert(state.IsEmpty && state.Result() == null, "A new picker chose something.");
        foreach (var token in new[] { "1B", "10", "11" }) state.Toggle(new InputChoice(InputKind.Key, token));
        Assert(state.Result().Action == "key:11+10+1B", "Modifiers do not lead: " + state.Result().Action);
        state.Toggle(new InputChoice(InputKind.Key, "10"));
        Assert(state.Result().Action == "key:11+1B", "A key could not be unpicked.");
        foreach (var token in new[] { "41", "42", "43", "44", "45" }) state.Toggle(new InputChoice(InputKind.Key, token));
        Assert(state.Notice == PickerNotice.TooManyKeys && state.Chosen.Count == 6, "More than six keys.");

        state.Toggle(new InputChoice(InputKind.Mouse, "left"));
        Assert(state.Notice == PickerNotice.Replaced && state.Replaced == InputKind.Key &&
               state.Result().Action == "mouse:left", "Kinds were mixed.");
        state.Toggle(new InputChoice(InputKind.Mouse, "right"));
        Assert(state.Result().Action == "mouse:right", "Two mouse buttons.");
        state.Toggle(new InputChoice(InputKind.Wheel, "up"));
        Assert(state.Result().Action == "wheel:up", "Wheel.");

        foreach (var token in new[] { "L1", "R1", "Cross" }) state.Toggle(new InputChoice(InputKind.Pad, token));
        Assert(state.Notice == PickerNotice.TooManyButtons && state.Result().Action == "pad:L1+R1", "Controller buttons.");
        state.Toggle(new InputChoice(InputKind.Pad, "L1"));
        state.Toggle(new InputChoice(InputKind.Pad, "R1"));
        state.Toggle(new InputChoice(InputKind.Pad, ProfileText.Mute));
        state.Toggle(new InputChoice(InputKind.Pad, ProfileText.Mute));
        Assert(state.IsEmpty, "A controller button could be picked twice.");

        var profile = new RemapProfile();
        foreach (var repeated in new[] { "pad:L1+L1", "pad:Mute+Mute" })
        {
            Assert(ProfileText.CheckAction(repeated, profile) != null, "Accepted: " + repeated);
            state.Load(repeated, profile);
            Assert(ProfileText.CheckAction(state.Result().Action, profile) == null, "The picker kept " + repeated);
        }

        state.SetKeys(new[] { "41", "41", "11" });
        Assert(state.Result().Action == "key:11+41", "Typed keys.");
        state.SetOther(ActionChoice.Of("none"));
        Assert(state.Result().Action == "none" && state.Chosen.Count == 0 && state.Notice == PickerNotice.Replaced,
            "Nothing does not replace the keys.");
        state.Load("key:A2+0Dn", profile);
        Assert(state.IsSelected(new InputChoice(InputKind.Key, "11")) &&
               state.IsSelected(new InputChoice(InputKind.Key, "0Dn")), "A loaded action does not light its keys.");
        profile.Actions["x"] = new TrayAction { Type = "system", Command = "lock" };
        state.Load("run:x", profile);
        Assert(state.Result().Tray.Command == "lock", "A Tray action was not loaded.");
        state.Clear();
        Assert(state.IsEmpty, "Clear.");
    }

    private static void TestKeyCapture()
    {
        Assert(KeyCapture.Token(0xA2, false) == "11" && KeyCapture.Token(0xA3, true) == "A3" &&
               KeyCapture.Token(0xA0, false) == "10" && KeyCapture.Token(0xA1, false) == "A1" &&
               KeyCapture.Token(0xA5, true) == "A5" && KeyCapture.Token(0x0D, true) == "0Dn" &&
               KeyCapture.Token(0x0D, false) == "0D" && KeyCapture.Token(0x09, false) == "09" &&
               KeyCapture.Token(0x1B, false) == "1B" && KeyCapture.Token(0x5B, true) == "5B" &&
               KeyCapture.Token(0x01, false) == null, "Key tokens are wrong.");
        var capture = new KeyCapture();
        capture.Down("11");
        capture.Down("10");
        Assert(capture.Down("1B").SequenceEqual(new[] { "11", "10", "1B" }), "A chord was not collected.");
        capture.Up("1B");
        Assert(capture.Down("41").Count == 4, "A chord ended while keys were held.");
        foreach (var token in new[] { "11", "10", "41" }) capture.Up(token);
        Assert(capture.Down("42").SequenceEqual(new[] { "42" }), "A new chord did not start.");
        capture.Reset();
    }

    private static void TestKeyboardLayout()
    {
        ushort vk;
        bool pad;
        var tokens = KeyboardLayout.Keys.Select(k => k.Token).ToList();
        Assert(tokens.Distinct().Count() == tokens.Count, "A key is drawn twice.");
        Assert(tokens.All(t => KeyCatalogue.TryParse(t, out vk, out pad)), "A drawn key does not parse.");
        for (int code = 0x70; code <= 0x87; code++) Assert(tokens.Contains(code.ToString("X2")), "F1-F24.");
        foreach (var token in new[] { "0D", "0Dn", "10", "A1", "11", "A3", "12", "A5", "5B", "5C", "AD", "B3", "A6", "AC", "25" })
            Assert(tokens.Contains(token), "Not on the keyboard: " + token);
        foreach (var key in KeyboardLayout.Keys)
        {
            Assert(key.X >= 0 && key.Y >= 0 && key.X + key.W <= KeyboardLayout.Width + 0.001 &&
                   key.Y + key.H <= KeyboardLayout.Height + 0.001, "Off the keyboard: " + key.Token);
            Assert(!KeyboardLayout.Keys.Any(o => o != key && o.X < key.X + key.W - 0.001 && key.X < o.X + o.W - 0.001 &&
                                               o.Y < key.Y + key.H - 0.001 && key.Y < o.Y + o.H - 0.001),
                "Keys overlap: " + key.Token);
        }
    }

    private static void TestPressSelector()
    {
        Func<string, uint> bit = source => 1u << Array.IndexOf(ProfileText.Sources, source);
        var now = new DateTime(2000, 1, 1);
        var selector = new PressSelector();
        Assert(selector.Feed(bit("M1"), now) == null, "A press was taken while off.");
        selector.Start(now, bit("Cross"));
        Assert(selector.Feed(bit("Cross"), now) == null, "The button already held counted.");
        Assert(selector.Feed(0, now) == null, "A release selected something.");
        Assert(selector.Feed(bit("M2"), now).SequenceEqual(new[] { "M2" }), "A press was missed.");
        Assert(selector.Feed(bit("M2") | bit("L1"), now).SequenceEqual(new[] { "M2", "L1" }), "A chord was missed.");
        Assert(selector.Feed(bit("L1"), now) == null, "Letting go of one selected again.");
        selector.Feed(0, now);
        Assert(selector.Feed(bit("R1"), now).SequenceEqual(new[] { "R1" }), "The old chord was kept.");
        Assert(selector.SecondsLeft(now) == (int)PressSelector.Timeout.TotalSeconds, "Countdown.");
        Assert(!selector.Expire(now) && selector.Expire(now + PressSelector.Timeout) && !selector.Active &&
               !selector.Expire(now + PressSelector.Timeout), "It did not time out once.");
        selector.Start(now);
        selector.Stop();
        Assert(!selector.Active && selector.SecondsLeft(now) == 0, "It did not stop.");
        Assert(PressSelector.Pressed(bit("M4") | bit("Cross")).SequenceEqual(new[] { "Cross", "M4" }), "Bit order.");
    }

    private static void TestDebouncer()
    {
        var now = new DateTime(2000, 1, 1);
        var debounce = new Debouncer(TimeSpan.FromMilliseconds(150));
        Assert(!debounce.Due(now) && !debounce.Flush(), "Something was pending at the start.");
        debounce.Touch(now);
        debounce.Touch(now.AddMilliseconds(100));
        Assert(!debounce.Due(now.AddMilliseconds(200)), "Saved before it rested.");
        debounce.Held = true;
        Assert(!debounce.Due(now.AddSeconds(5)), "Saved while the thumb was held.");
        debounce.Held = false;
        Assert(debounce.Due(now.AddSeconds(5)) && !debounce.Due(now.AddSeconds(6)), "Not saved exactly once.");
        debounce.Touch(now);
        Assert(debounce.Flush() && !debounce.Pending, "Flush.");
    }

    private static void TestCurveMath()
    {
        foreach (var preset in CurveMath.Presets)
        {
            var profile = new RemapProfile();
            profile.LeftStick.Curve = CurveMath.Preset(preset.Value);
            Assert(ProfileText.Validate(profile).Count == 0, "A preset is not a valid curve: " + preset.Key);
        }
        var straight = CurveMath.Preset(1);
        Assert(straight.SequenceEqual(new StickTuning().Curve), "Straight is not the default.");
        Assert(CurveMath.Move(straight, 1, 0, 0).SequenceEqual(new[] { 20, 20, 21, 20, 60, 60, 80, 80 }),
            "A point passed its neighbour.");
        Assert(CurveMath.Move(straight, 3, 500, 500).SequenceEqual(new[] { 20, 20, 40, 40, 60, 60, 99, 100 }),
            "A point left the graph.");
        Assert(Math.Abs(CurveMath.Apply(straight, 0.33) - 0.33) < 0.001 && CurveMath.Apply(straight, 2) == 1,
            "A straight curve changes the value.");
        var stick = new StickTuning { Inner = 10, Outer = 10, Anti = 20 };
        Assert(CurveMath.Stick(stick, 0.1) == 0 && Math.Abs(CurveMath.Stick(stick, 0.9) - 1) < 0.001 &&
               Math.Abs(CurveMath.Stick(stick, 0.5) - 0.6) < 0.001, "Stick preview.");
        var trigger = new TriggerTuning { Start = 20, End = 80 };
        Assert(CurveMath.Trigger(trigger, 0.2) == 0 && CurveMath.Trigger(trigger, 0.8) == 1, "Trigger preview.");
        Assert(CurveMath.LimitDeadZone(90, 40) == 55 && CurveMath.LimitDeadZone(-1, 0) == 0, "Dead zone limit.");
    }
}
