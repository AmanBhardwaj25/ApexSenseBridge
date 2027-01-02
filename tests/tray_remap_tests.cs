using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// Profiles, the mapping channel, actions and switching. Nothing here starts a
// program, presses a key or runs a system command: those are behind fakes.
internal static partial class TrayLearningTests
{
    private static void RunRemappingTests(string root)
    {
        TestDataFolderIsolation();
        TestKeyCatalogue();
        TestProfileValidationAndText();
        TestProfileStore(root);
        TestProfileMigrationAndToolset(root);
        TestCommandLineQuoting();
        TestActionRunner();
        TestOpenOrFocus();
        TestPlayniteShortcut(root);
        TestMappingChannel();
        TestMappingChannelHeldRelease();
        TestMappingChannelKeys();
        TestRemappingCoordinator(root);
        TestFocusDebounce();
        RunSetupTests();
        RunGlobalTests(root);
    }

    private static void TestDataFolderIsolation()
    {
        Assert(!string.Equals(DataFolder.Root, DataFolder.RealRoot, StringComparison.OrdinalIgnoreCase),
            "The tests use the real data folder.");
        Assert(AppLog.DefaultDirectory.StartsWith(DataFolder.Root, StringComparison.OrdinalIgnoreCase),
            "Logs are written outside the test folder.");
        bool refused = false;
        try { DataFolder.Override(DataFolder.RealRoot); }
        catch (InvalidOperationException) { refused = true; }
        Assert(refused, "The data folder could be moved after first use.");
        new TraySettings().Save();
        Assert(File.Exists(Path.Combine(DataFolder.Root, "tray_settings.json")), "Settings did not follow the override.");
    }

    private static void TestKeyCatalogue()
    {
        ushort vk;
        bool pad;
        for (int code = 0x7C; code <= 0x87; code++)
            Assert(KeyCatalogue.TryParse(code.ToString("X2"), out vk, out pad), "F13-F24 refused.");
        foreach (var token in new[] { "60", "69", "6F", "A0", "A1", "A2", "A3", "A4", "A5", "AD", "AF", "B3", "A6", "AC", "5B", "d" })
            Assert(KeyCatalogue.TryParse(token, out vk, out pad) && !pad, "A keyboard key was refused: " + token);
        foreach (var token in new[] { "01", "02", "04", "05", "06", "00", "07", "FF", "100", "0En", "0D0", "n", "", "GG", " D" })
            Assert(!KeyCatalogue.TryParse(token, out vk, out pad), "Not a keyboard key: " + token);
        Assert(KeyCatalogue.TryParse("0Dn", out vk, out pad) && vk == 0x0D && pad, "Number pad Enter was not read.");
        Assert(KeyCatalogue.TryParse("0D", out vk, out pad) && vk == 0x0D && !pad, "Enter was read as number pad Enter.");
        Assert(KeyCatalogue.Name("0D") == "Enter" && KeyCatalogue.Name("0Dn") == "Num Enter", "Enter keys share a name.");
        Assert(KeyCatalogue.FormatKeys("key:11+10+1B") == "Ctrl + Shift + Esc", "A combination is not readable.");
        Assert(KeyCatalogue.FormatKeys("A3+7C") == "Right Ctrl + F13" &&
               KeyCatalogue.FormatAction("mouse:left") == "Mouse left" && KeyCatalogue.FormatAction("none") == "Nothing",
            "Formatting is wrong.");
        Assert(KeyCatalogue.Keys.Select(k => k.Token).Distinct().Count() == KeyCatalogue.Keys.Count,
            "A key is listed twice.");
        Assert(KeyCatalogue.Keys.All(k => KeyCatalogue.TryParse(k.Token, out vk, out pad) && k.Name.Length > 0),
            "A listed key does not parse.");
        foreach (var group in new[] { "main", "function", "navigation", "arrows", "number pad", "media/browser" })
            Assert(KeyCatalogue.Keys.Any(k => k.Group == group), "Empty group " + group);
        Assert(KeyCatalogue.Keys.Count(k => k.Group == "function") == 24, "F1-F24 are not all listed.");
        var held = HeldInput.Parse("k:0Dn");
        Assert(held != null && held.NumberPadEnter && held.VirtualKey == 0x0D && !HeldInput.Parse("k:0D").NumberPadEnter,
            "HELD does not tell the Enter keys apart.");
        Assert(HeldInput.Parse("m:x2").MouseButton == "x2" && HeldInput.Parse("k:01") == null &&
               HeldInput.Parse("m:up") == null && HeldInput.Parse("zz") == null, "HELD tokens are read loosely.");
    }

    private static RemapProfile ProfileWith(params RemapMapping[] mappings)
    {
        var profile = new RemapProfile { Id = "test", Name = "Test" };
        profile.Apps.Add("test");
        profile.Mappings.AddRange(mappings);
        return profile;
    }

    private static RemapMapping Map(string sources, string activator, string action)
    {
        return new RemapMapping { Sources = sources.Split('+').ToList(), Activator = activator, Action = action };
    }

    private static void TestProfileValidationAndText()
    {
        var profile = ProfileWith(Map("M1", "single", "key:11+10+1B"), Map("M1+M2", "long", "run:notes"),
            new RemapMapping { Sources = new List<string> { "Cross" }, Activator = "start", Action = "pad:Circle+L1", Turbo = 100, Toggle = true, Hold = true },
            Map("M4", "double", "key:0Dn+AF"));
        profile.Actions["notes"] = new TrayAction { Type = "url", Url = "https://example.com" };
        Assert(ProfileText.Validate(profile, "M3").Count == 0, string.Join(" ", ProfileText.Validate(profile, "M3").ToArray()));
        Assert(ProfileText.Lines(profile, "M3").SequenceEqual(new[]
        {
            "MAP M1 single key:11+10+1B",
            "MAP M1+M2 long run:notes",
            "MAP Cross start pad:Circle+L1 turbo=100 toggle=1 hold=1",
            "MAP M4 double key:0Dn+AF"
        }), "Lines: " + string.Join("|", ProfileText.Lines(profile, "M3").ToArray()));

        Assert(ProfileText.Validate(ProfileWith(Map("M1", "single", "key:0D+0Dn"))).Count == 0, "The two Enter keys differ.");

        var tuned = ProfileWith();
        Assert(ProfileText.Lines(tuned).Count == 0, "A neutral profile sends tuning.");
        tuned.Timings.Long = 400;
        tuned.LeftStick.Inner = 10;
        tuned.LeftStick.InvertY = true;
        tuned.RightStick.Rotate = -90;
        tuned.SwapSticks = true;
        tuned.RightTrigger.End = 80;
        tuned.GyroSensitivity = 150;
        Assert(ProfileText.Validate(tuned).Count == 0 && ProfileText.Lines(tuned).SequenceEqual(new[]
        {
            "TIMING long=400 multi=250 shortcut=60",
            "STICK left inner=10 outer=0 anti=0 sens=100 curve=20,20,40,40,60,60,80,80 invertx=0 inverty=1 rotate=0",
            "STICK right inner=0 outer=0 anti=0 sens=100 curve=20,20,40,40,60,60,80,80 invertx=0 inverty=0 rotate=-90",
            "STICKSWAP 1",
            "TRIGGER right start=0 end=80 curve=20,20,40,40,60,60,80,80",
            "GYRO sens=150"
        }), "Tuning lines: " + string.Join("|", ProfileText.Lines(tuned).ToArray()));

        Action<Action<RemapProfile>, string> refused = (change, what) =>
        {
            var bad = ProfileWith();
            change(bad);
            Assert(ProfileText.Validate(bad, "M3").Count > 0, "Accepted: " + what);
        };
        foreach (var action in new[] { "key:01", "key:41+41", "key:41+42+43+44+45+46+47", "key:", "pad:M1", "pad:Cross+Circle+L1",
            "pad:Nope", "mouse:side", "wheel:in", "run:missing", "run:bad id", "type:hello", "" })
        {
            var text = action;
            refused(p => p.Mappings.Add(Map("M1", "single", text)), text);
        }
        refused(p => p.Mappings.Add(Map("M9", "single", "none")), "unknown source");
        refused(p => p.Mappings.Add(Map("M1+M2+M4+L1+R1", "single", "none")), "five sources");
        refused(p => p.Mappings.Add(Map("M1+M1", "single", "none")), "repeated source");
        refused(p => p.Mappings.Add(Map("M1+M2", "triple", "none")), "triple shortcut");
        refused(p => p.Mappings.Add(Map("M1", "sometimes", "none")), "unknown activator");
        refused(p => { p.Mappings.Add(Map("M1+M2", "single", "none")); p.Mappings.Add(Map("M2+M1", "single", "none")); }, "duplicate");
        refused(p => p.Mappings.Add(Map("M3", "long", "none")), "long press on the mode button");
        refused(p => p.Mappings.Add(Map("M3+Cross", "single", "none")), "face button with the mode button");
        refused(p => p.Mappings.Add(new RemapMapping { Sources = new List<string> { "M1" }, Turbo = 39 }), "turbo");
        refused(p => p.Mappings.Add(new RemapMapping { Sources = new List<string> { "M1" }, Hold = true }), "hold without start");
        refused(p => { p.LeftStick.Inner = 60; p.LeftStick.Outer = 36; }, "dead zones");
        refused(p => p.LeftStick.Sensitivity = 401, "sensitivity");
        refused(p => p.RightStick.Rotate = 181, "rotation");
        refused(p => p.LeftStick.Curve = new List<int> { 20, 20, 20, 40, 60, 60, 80, 80 }, "curve x");
        refused(p => p.LeftStick.Curve = new List<int> { 20, 40, 40, 20, 60, 60, 80, 80 }, "curve y");
        refused(p => { p.LeftTrigger.Start = 50; p.LeftTrigger.End = 54; }, "trigger span");
        refused(p => p.GyroSensitivity = 24, "gyro");
        refused(p => p.Timings.Multi = 0, "timing");
        refused(p => p.Timings.Long = 10001, "long timing");
        refused(p => p.Mappings.Add(new RemapMapping { Sources = new List<string> { "M3" }, Toggle = true }), "toggle on the mode button");
        foreach (var turbo in new[] { true, false })
        {
            var run = ProfileWith(new RemapMapping { Sources = new List<string> { "M1" }, Action = "run:a", Turbo = turbo ? 100 : 0, Toggle = !turbo });
            run.Actions["a"] = new TrayAction { Type = "media", Command = "next" };
            Assert(ProfileText.Validate(run).Count > 0 && ProfileText.Lines(run).Single() == "MAP M1 single run:a",
                "Turbo or toggle on a Tray action.");
        }
        var slow = ProfileWith();
        slow.Timings.Long = 10000;
        slow.Timings.Shortcut = 1;
        Assert(ProfileText.Validate(slow).Count == 0, "The timing limits are 1 to 10000.");
        refused(p => p.Slot = 5, "slot");
        refused(p => p.Actions["a"] = new TrayAction { Type = "url", Url = "file:///c:/windows" }, "file address");
        refused(p => p.Actions["a"] = new TrayAction { Type = "launch", Path = "notepad.exe" }, "relative path");
        refused(p => p.Actions["a"] = new TrayAction { Type = "script", Path = @"C:\a.vbs" }, "script kind");
        refused(p => p.Actions["a"] = new TrayAction { Type = "script", Path = @"C:\a.bat", Arguments = new List<string> { "%x%" } }, "batch %");
        refused(p => p.Actions["a"] = new TrayAction { Type = "system", Command = "format" }, "system command");

        // A mode button chosen later than the mapping is left out, not sent.
        var later = ProfileWith(Map("M3", "long", "none"), Map("M1", "single", "none"));
        Assert(ProfileText.Lines(later, "M3").SequenceEqual(new[] { "MAP M1 single none" }), "A forbidden mode mapping is sent.");
        var mixed = ProfileWith(Map("M1", "single", "pad:Mute"), Map("M2", "long", "pad:Mute+Cross"));
        mixed.LeftStick.Inner = 5;
        Assert(ProfileText.Validate(mixed).Count == 0 && ProfileText.Lines(mixed)[0] == "MAP M1 single pad:Mute",
            "Mute is an ordinary output.");
        Assert(ProfileText.Validate(ProfileWith(Map("Mute", "single", "none"))).Count > 0, "Mute is not a source.");
    }

    private static void TestProfileStore(string root)
    {
        var folder = Path.Combine(root, "store");
        var store = new ProfileStore(folder);
        string error;
        var profile = ProfileWith(Map("M1", "single", "key:41"));
        Assert(store.Save(profile, out error) && store.Save(profile, out error), "Save failed: " + error);
        Assert(Directory.GetFiles(folder).Length == 1, "A temporary file was left behind.");
        Assert(new ProfileStore(folder).ForApp("test").Mappings[0].Action == "key:41", "The profile did not come back.");

        File.WriteAllText(store.PathFor("test"), "{ not json");
        var again = new ProfileStore(folder);
        var reported = new List<string>();
        again.ProblemFound += reported.Add;
        Assert(again.ForApp("test") == null && reported.Count == 1, "A corrupt profile was not reported.");
        var aside = Directory.GetFiles(folder, "*.corrupt-*");
        Assert(aside.Length == 1 && File.ReadAllText(aside[0]) == "{ not json" && !File.Exists(store.PathFor("test")),
            "The corrupt file was not kept aside.");
        Assert(again.Save(profile, out error) && Directory.GetFiles(folder, "*.corrupt-*").Length == 1,
            "Saving after a corrupt file failed.");

        var newer = profile.ToJson().Replace("\"Version\":1", "\"Version\":2");
        File.WriteAllText(store.PathFor("test"), newer);
        var third = new ProfileStore(folder);
        Assert(third.ForApp("test") == null && !third.Save(profile, out error) &&
               File.ReadAllText(store.PathFor("test")) == newer, "A newer version's profile was overwritten.");
        Assert(ProfileStore.FileId("custom-ab") == "p-custom-ab" && ProfileStore.FileId(@"..\a") != ProfileStore.FileId("a") &&
               ProfileStore.FileId(@"..\a").IndexOf('\\') < 0, "Unsafe file name.");
    }

    private static RemapProfile NoDefaults(Func<string, string> get)
    {
        return new RemapProfile { Id = "@global" };
    }

    private static void TestProfileMigrationAndToolset(string root)
    {
        var settings = new TraySettings();
        var buttons = new BackButtonMapping();
        buttons.SetAction("M1", "Touchpad");
        buttons.SetAction("M2", "Cross");
        settings.SetBackButtonMapping("alphagame", "Alpha Game", buttons);
        var folder = Path.Combine(root, "toolset");
        var saves = 0;
        var toolset = new ProfileToolset(settings, new ProfileStore(folder), () => { saves++; return true; });
        // These check an app's own profile; tray_global_tests.cs covers inheritance.
        toolset.Defaults = NoDefaults;
        var changed = new List<string>();
        toolset.ProfileChanged += changed.Add;

        var profile = toolset.Read("Alpha Game");
        Assert(profile.Id == "alphagame" && profile.Name == "Alpha Game" && profile.Mappings.Count == 2 &&
               profile.Mappings[0].Action == "pad:TouchpadClick", "Migration is wrong.");
        Assert(toolset.HasProfile("alphagame") && !toolset.HasProfile("betagame") &&
               toolset.ListApps().Single().Key == "alphagame" && !toolset.ListApps().Single().Saved, "Listing is wrong.");
        Assert(!Directory.Exists(folder) && saves == 0, "Reading wrote something.");

        var proposed = profile.Clone();
        proposed.Mappings.Add(Map("M4", "long", "key:11+10+1B"));
        var preview = toolset.Preview("alphagame", proposed);
        Assert(preview.Errors.Count == 0 && preview.Changes.Count == 1 &&
               preview.Changes[0] == "M4 long press: add Ctrl + Shift + Esc.", "Preview: " + string.Join("|", preview.Changes.ToArray()));
        Assert(!Directory.Exists(folder), "Preview saved.");

        var bad = profile.Clone();
        bad.GyroSensitivity = 1;
        Assert(!toolset.Apply("alphagame", bad).Success && !Directory.Exists(folder) && changed.Count == 0,
            "An invalid profile was saved.");

        Assert(toolset.Apply("alphagame", proposed).Success && changed.Count == 1 && saves == 1, "Apply failed.");
        Assert(settings.GetBackButtonMapping("alphagame").GetAction("M1") == "Touchpad", "Old settings were lost.");

        // The file wins over settings replaced behind it.
        var other = new BackButtonMapping();
        other.SetAction("M1", "R1");
        settings.SetBackButtonMapping("alphagame", "Alpha Game", other);
        Assert(toolset.Read("alphagame").Mappings.Count == 3 &&
               toolset.GetBackButtons("alphagame").GetAction("M1") == "Touchpad", "The saved profile did not win.");

        // The dropdowns change what differs and keep the rest.
        var shown = toolset.GetBackButtons("alphagame");
        shown.SetAction("M2", "Circle");
        Assert(toolset.SetBackButtons("alphagame", "Alpha Game", shown).Success, "Dropdown save failed.");
        var after = toolset.Read("alphagame");
        Assert(after.Mappings.Any(m => m.Activator == "long") && after.Mappings.Any(m => m.Action == "pad:Circle") &&
               settings.GetBackButtonMapping("Alpha Game").GetAction("M2") == "Circle", "A dropdown dropped a mapping.");

        Assert(toolset.CanUndo("alphagame") && toolset.Undo("alphagame").Success &&
               toolset.GetBackButtons("alphagame").GetAction("M2") == "Cross" &&
               settings.GetBackButtonMapping("alphagame").GetAction("M2") == "Cross", "Undo failed.");
        Assert(toolset.CanRedo("alphagame") && toolset.Redo("alphagame").Success &&
               toolset.GetBackButtons("alphagame").GetAction("M2") == "Circle", "Redo failed.");
        Assert(toolset.Undo("alphagame").Success && toolset.Undo("alphagame").Success && !toolset.CanUndo("alphagame") &&
               toolset.Read("alphagame").Mappings.Count == 2 && !toolset.Undo("alphagame").Success, "Undo history is wrong.");

        Assert(toolset.SetBackButtons("alphagame", "Alpha Game", new BackButtonMapping(), true).Success &&
               !toolset.CanRedo("alphagame") && toolset.Read("alphagame").Mappings.Count == 0 &&
               settings.GetBackButtonMapping("alphagame") == null, "Clear all failed.");

        for (int i = 0; i < ProfileToolset.HistoryLimit + 5; i++)
        {
            var next = toolset.Read("alphagame");
            next.Timings.Long = 400 + i;
            toolset.Apply("alphagame", next);
        }
        int steps = 0;
        while (toolset.Undo("alphagame").Success) steps++;
        Assert(steps == ProfileToolset.HistoryLimit, "History is not bounded: " + steps);
        var muted = new BackButtonMapping();
        muted.SetAction("M2", "Mute");
        settings.SetBackButtonMapping("mutedgame", null, muted);
        Assert(toolset.Read("mutedgame").Mappings.Single().Action == "pad:Mute" &&
               toolset.GetBackButtons("mutedgame").GetAction("M2") == "Mute", "Mute did not migrate.");
        var actions = toolset.ListActions();
        Assert(actions.Actions.Contains("pad:Mute") && actions.DualSenseOnly.Single() == "pad:Mute", "Mute is not listed.");
        Assert(actions.Keys.Count == KeyCatalogue.Keys.Count && actions.Actions.Contains("mouse:x1") &&
               toolset.ListSources().Count == 22, "The lists are incomplete.");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static string[] SplitCommandLine(string line)
    {
        int count;
        var array = CommandLineToArgvW(line, out count);
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(array, i * IntPtr.Size))).ToArray();
        }
        finally { LocalFree(array); }
    }

    private static void TestCommandLineQuoting()
    {
        var arguments = new[] { "plain", "two words", "", "say \"hi\"", @"C:\dir with space\", @"a\\""b", "& | > %PATH%", "tab\there" };
        var parsed = SplitCommandLine("x.exe " + CommandLine.Join(arguments));
        Assert(parsed.Skip(1).SequenceEqual(arguments), "Quoting does not round-trip: " + CommandLine.Join(arguments));
        Assert(CommandLine.Quote("plain") == "plain" && CommandLine.Quote("") == "\"\"", "Quoting is wrong.");
        Assert(!CommandLine.IsSafeForBatch("a\"b") && !CommandLine.IsSafeForBatch("%x%") &&
               !CommandLine.IsSafeForBatch("!x!") && CommandLine.IsSafeForBatch("a & b"), "Batch safety is wrong.");
    }

    private sealed class FakePlatform : IActionPlatform
    {
        internal readonly List<string> Calls = new List<string>();
        internal ProgramStart Last;
        internal bool Elevated, Missing, Running;
        internal Action<ProgramStart> Started;

        public bool IsElevated { get { return Elevated; } }
        public bool FileExists(string path) { return !Missing; }
        public string FindPython() { return @"C:\Fake\py.exe"; }
        public string SystemDirectory { get { return @"C:\Fake\System32"; } }
        public void Start(ProgramStart start) { Last = start; Calls.Add("start " + Path.GetFileName(start.FileName)); if (Started != null) Started(start); }
        public bool TryFocus(string path) { if (Running) Calls.Add("focus"); return Running; }
        public void OpenUrl(string url) { Calls.Add("url " + url); }
        public void TapKeys(params ushort[] keys) { Calls.Add("keys " + string.Join("+", keys.Select(k => k.ToString("X2")).ToArray())); }
        public void Lock() { Calls.Add("lock"); }
        public void Suspend(bool hibernate) { Calls.Add(hibernate ? "hibernate" : "sleep"); }
        public void LogOff() { Calls.Add("logoff"); }
        public void CloseForegroundWindow() { Calls.Add("close"); }
    }

    private static void TestActionRunner()
    {
        var platform = new FakePlatform();
        var asked = new List<string>();
        bool answer = false;
        var runner = new ActionRunner(platform, action => { asked.Add(action.Command); return answer; });
        string error;
        Func<string, TrayAction> system = command => new TrayAction { Type = "system", Command = command };

        foreach (var command in ProfileText.SystemCommands) Assert(runner.Run(system(command), out error), command + ": " + error);
        Assert(asked.SequenceEqual(new[] { "hibernate", "logOut", "shutDown" }), "Confirmation defaults: " + string.Join(",", asked.ToArray()));
        Assert(!platform.Calls.Contains("hibernate") && !platform.Calls.Contains("logoff") &&
               !platform.Calls.Any(c => c.Contains("shutdown")), "A declined command ran.");
        Assert(platform.Calls.SequenceEqual(new[] { "lock", "sleep", "keys 5B+4D", "keys AD", "keys 5B+2C", "close", "keys 11+10+1B" }),
            "System commands: " + string.Join(",", platform.Calls.ToArray()));
        platform.Calls.Clear();
        answer = true;
        Assert(runner.Run(system("shutDown"), out error) && platform.Last.Arguments == "/s /t 0", "Shut down is wrong.");
        var unasked = system("logOut");
        unasked.Confirm = false;
        asked.Clear();
        Assert(runner.Run(unasked, out error) && asked.Count == 0, "Confirmation cannot be turned off.");

        platform.Calls.Clear();
        foreach (var command in ProfileText.MediaCommands)
            runner.Run(new TrayAction { Type = "media", Command = command }, out error);
        Assert(platform.Calls.SequenceEqual(new[] { "keys AF", "keys AE", "keys AD", "keys B3", "keys B0", "keys B1" }), "Media keys.");

        var launch = new TrayAction { Type = "launch", Path = @"C:\Apps\My App\a.exe", Arguments = new List<string> { "-x", "two words" }, FocusIfRunning = true, Hidden = true };
        Assert(runner.Run(launch, out error) && platform.Last.FileName == launch.Path && platform.Last.Arguments == "-x \"two words\"" &&
               platform.Last.WorkingDirectory == @"C:\Apps\My App" && platform.Last.Hidden, "Launch is wrong.");
        platform.Running = true;
        platform.Calls.Clear();
        Assert(runner.Run(launch, out error) && platform.Calls.SequenceEqual(new[] { "focus" }), "A running app was started again.");
        platform.Running = false;

        Func<string, TrayAction> script = name => new TrayAction { Type = "script", Path = @"C:\s c\" + name, Arguments = new List<string> { "a b", "&" } };
        Assert(runner.Run(script("x.ps1"), out error) && platform.Last.FileName.EndsWith("powershell.exe") &&
               platform.Last.Arguments == "-NoProfile -ExecutionPolicy RemoteSigned -File \"C:\\s c\\x.ps1\" \"a b\" &", "ps1: " + platform.Last.Arguments);
        Assert(runner.Run(script("x.cmd"), out error) && platform.Last.FileName.EndsWith("cmd.exe") &&
               platform.Last.Arguments == "/d /v:off /s /c \"\"C:\\s c\\x.cmd\" \"a b\" \"&\"\"", "cmd: " + platform.Last.Arguments);
        Assert(runner.Run(script("x.py"), out error) && platform.Last.FileName == @"C:\Fake\py.exe", "py.");
        Assert(runner.Run(script("x.ahk"), out error) && platform.Last.FileName == @"C:\s c\x.ahk", "ahk.");
        var injected = script("x.bat");
        injected.Arguments = new List<string> { "\" & calc" };
        Assert(!runner.Run(injected, out error) && error == "invalid", "A batch injection was accepted.");

        platform.Calls.Clear();
        Assert(runner.Run(new TrayAction { Type = "url", Url = "https://example.com/a b" }, out error) &&
               platform.Calls.Single() == "url https://example.com/a%20b", "URL.");
        Assert(!runner.Run(new TrayAction { Type = "url", Url = "ftp://example.com" }, out error) && error == "invalid", "ftp opened.");
        platform.Missing = true;
        Assert(!runner.Run(launch, out error) && error == "missing", "A missing file started.");
        platform.Missing = false;
        platform.Elevated = true;
        platform.Calls.Clear();
        Assert(!runner.Run(launch, out error) && error == "elevated" && !runner.Run(script("x.ps1"), out error) &&
               platform.Calls.Count == 0, "An elevated Tray started a program.");
    }

    // The engine's end of the pipe, in this process.
    private sealed class FakeEngine : IDisposable
    {
        internal readonly string Name = "ASB.FakeMapping." + Guid.NewGuid().ToString("N");
        internal readonly BlockingCollection<string> Received = new BlockingCollection<string>();
        internal volatile bool RejectProfiles;
        internal volatile bool Stopped;
        internal volatile bool Menus;
        internal volatile bool Switcher;
        internal volatile bool Captures;
        internal volatile bool RefuseCapture;
        internal volatile bool Mouse;
        internal volatile bool KeyOut;
        private readonly object sync = new object();
        private NamedPipeServerStream server;
        private volatile bool disposed;
        private readonly Thread thread;

        internal FakeEngine()
        {
            thread = new Thread(Serve) { IsBackground = true };
            thread.Start();
        }

        private void Serve()
        {
            while (!disposed)
            {
                try
                {
                    var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 65536, 65536);
                    lock (sync) server = pipe;
                    var connect = pipe.BeginWaitForConnection(null, null);
                    connect.AsyncWaitHandle.WaitOne();
                    pipe.EndWaitForConnection(connect);
                    var buffer = new byte[4096];
                    var line = new StringBuilder();
                    int count;
                    while ((count = pipe.ReadAsync(buffer, 0, buffer.Length).Result) > 0)
                        foreach (var c in Encoding.UTF8.GetString(buffer, 0, count))
                        {
                            if (c != '\n') { line.Append(c); continue; }
                            var text = line.ToString();
                            line.Clear();
                            Received.Add(text);
                            // The capability alone, so that it is what counts.
                            if (text == "HELLO 1") Say("HELLO 1 map,tune,keys,input" + (Menus ? ",menu" : "") +
                                                      (Switcher ? ",switcher" : "") +
                                                      (Captures ? ",capture" : "") +
                                                      (Mouse ? ",mouse" : "") +
                                                      (KeyOut ? ",keyout" : "") +
                                                      (Stopped ? ",stopped" : ""));
                            else if (text.StartsWith("PROFILE END "))
                                Say(RejectProfiles ? "PROFILE ERROR " + text.Substring(12) + " 1 no"
                                    : "PROFILE OK " + text.Substring(12));
                            else if (text.StartsWith("LAYOUT END ")) Say("LAYOUT OK " + text.Substring(11));
                            else if (text == "MOUSE ON" || text == "MOUSE OFF") Say(text);
                            else if (text == "CAPTURE ON") Say(RefuseCapture ? "CAPTURE OFF" : "CAPTURE ON");
                            else if (text == "STOP") { Stopped = true; Say("STOPPED"); }
                            else if (text == "RESUME") { Stopped = false; Say("RESUMED"); }
                        }
                }
                catch { }
                lock (sync) { if (server != null) server.Dispose(); server = null; }
            }
        }

        internal void Say(string line)
        {
            NamedPipeServerStream pipe;
            lock (sync) pipe = server;
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            try { if (pipe != null) pipe.Write(bytes, 0, bytes.Length); }
            catch { }
        }

        internal void Break()
        {
            lock (sync) if (server != null) server.Dispose();
        }

        internal string Next()
        {
            string line;
            Assert(Received.TryTake(out line, 5000), "The fake engine received nothing.");
            return line;
        }

        // The body of the next profile.
        internal string[] NextProfile()
        {
            var begin = Next();
            Assert(begin.StartsWith("PROFILE BEGIN "), "Expected a profile, got " + begin);
            var body = new List<string>();
            string line;
            while (!(line = Next()).StartsWith("PROFILE END ")) body.Add(line);
            return body.ToArray();
        }

        internal void Quiet()
        {
            string line;
            Assert(!Received.TryTake(out line, 300), "Unexpected line: " + line);
        }

        public void Dispose()
        {
            disposed = true;
            Break();
            // Ends a pending wait for a connection.
            try { using (var poke = new NamedPipeClientStream(".", Name)) poke.Connect(100); }
            catch { }
            thread.Join(2000);
        }
    }

    private sealed class FakeReleaser : IHeldInputReleaser
    {
        internal readonly List<string> Released = new List<string>();
        public void Release(HeldInput input) { lock (Released) Released.Add(input.Token); }
    }

    private static void TestMappingChannel()
    {
        Assert(MappingChannel.PipeName("ab12") == "ApexSenseBridge.Mapping.AB12", "Pipe name.");
        using (var engine = new FakeEngine())
        {
            var events = new BlockingCollection<string>();
            Func<string> next = () =>
            {
                string text;
                Assert(events.TryTake(out text, 5000), "No channel event.");
                return text;
            };
            var channel = new MappingChannel(engine.Name, () => false, new FakeReleaser());
            channel.Ready += () => events.Add("ready");
            channel.Disconnected += () => events.Add("disconnected");
            channel.ProfileAccepted += rev => events.Add("ok " + rev);
            channel.ProfileRejected += (rev, line, text) => events.Add("error " + rev + " " + line + " " + text);
            channel.RunRequested += (id, rev) => events.Add("run " + id + " " + rev);
            channel.StoppedChanged += value => events.Add("stopped " + value);
            channel.ErrorReported += text => events.Add("engine " + text);
            channel.InputReceived += input => events.Add("input " + input.Buttons + " " + input.Raw[0] + " " + input.Tuned[5]);
            Assert(!channel.SendProfile(1, new string[0]), "Sent before connecting.");
            var watch = Stopwatch.StartNew();
            channel.Start();
            Assert(watch.ElapsedMilliseconds < 1000, "Start blocks.");
            Assert(engine.Next() == "HELLO 1" && next() == "ready", "No handshake.");
            Assert(channel.SendProfile(7, new[] { "MAP M1 single none" }), "Send failed.");
            Assert(engine.NextProfile().Single() == "MAP M1 single none" && next() == "ok 7", "Profile exchange.");
            engine.Say("RUN notes 7");
            engine.Say("STOPPED");
            engine.Say("INPUT 5 1 2 3 4 5 6 7 8 9 10 11 12");
            engine.Say("ERROR keys blocked");
            engine.Say(new string('x', 3000));
            engine.Say("RUN bad id here 7");
            engine.Say("PROFILE ERROR 8 3 nope");
            Assert(next() == "run notes 7" && next() == "stopped True" && next() == "input 5 1 12" &&
                   next() == "engine keys blocked" && next() == "error 8 3 nope", "Engine lines.");
            channel.SetInputStreaming(true);
            Assert(engine.Next() == "INPUT ON", "Input on.");

            engine.Break();
            Assert(next() == "disconnected", "No disconnect.");
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "INPUT ON" && next() == "ready", "No reconnect.");
            channel.Dispose();
        }

        using (var gone = new ManualResetEvent(false))
        {
            var old = new MappingChannel("ASB.NoSuchPipe." + Guid.NewGuid().ToString("N"), () => false,
                new FakeReleaser(), null, TimeSpan.FromMilliseconds(500));
            old.Unavailable += () => gone.Set();
            old.Start();
            Assert(gone.WaitOne(5000) && !old.IsReady, "An engine without the channel was not noticed.");
            old.Dispose();
        }
    }

    private static void TestMappingChannelHeldRelease()
    {
        foreach (var engineDies in new[] { true, false })
        using (var engine = new FakeEngine())
        {
            bool exited = false;
            var releaser = new FakeReleaser();
            var channel = new MappingChannel(engine.Name, () => Volatile.Read(ref exited), releaser);
            channel.Start();
            Assert(engine.Next() == "HELLO 1", "No handshake.");
            WaitUntil(() => channel.IsReady, TimeSpan.FromSeconds(5), "Not ready.");
            engine.Say("HELD k:11,k:0Dn,m:left");
            WaitUntil(() => channel.Held.Count == 3, TimeSpan.FromSeconds(5), "HELD not tracked.");
            if (engineDies)
            {
                Volatile.Write(ref exited, true);
                engine.Break();
                WaitUntil(() => { lock (releaser.Released) return releaser.Released.Count == 3; },
                    TimeSpan.FromSeconds(8), "Held input was not released.");
                Assert(releaser.Released.SequenceEqual(new[] { "m:left", "k:0Dn", "k:11" }), "Wrong release.");
                channel.Dispose();
                Assert(releaser.Released.Count == 3, "Released twice.");
            }
            else
            {
                engine.Break();
                Assert(engine.Next() == "HELLO 1", "No reconnect.");
                channel.Dispose();
                Assert(releaser.Released.Count == 0, "Released while the engine runs.");
            }
        }
    }

    private static void TestMappingChannelKeys()
    {
        // An engine from before the capability is never sent a key.
        using (var engine = new FakeEngine())
        using (var channel = new MappingChannel(engine.Name, () => false, new FakeReleaser()))
        {
            channel.Start();
            WaitUntil(() => channel.IsReady, TimeSpan.FromSeconds(5), "Not ready.");
            Assert(!channel.Available && !channel.TryDown(0x1E) && !channel.TryTap(new ushort[] { 0x1E }) &&
                   !channel.Up(0x1E), "Keys for an old engine.");
            channel.Clear();
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "CLEAR", "Something else was sent.");
            engine.Say("KEYOUT MAYBE");
            engine.Say("SOMETHING NEW");
            engine.Say("KEYOUT ON");
            WaitUntil(() => channel.Available, TimeSpan.FromSeconds(5), "KEYOUT ON ignored.");
            Assert(channel.TryDown(0xE01D) && engine.Next() == "KEY DOWN E01D", "Down.");
            Assert(!channel.TryDown(0xE020), "A media key was taken.");
            engine.Say("KEYOUT OFF");
            WaitUntil(() => !channel.Available, TimeSpan.FromSeconds(5), "KEYOUT OFF ignored.");
            // What went down there still comes up there.
            Assert(!channel.TryDown(0x1E) && channel.Up(0xE01D) && engine.Next() == "KEY UP E01D", "Release.");
            Assert(!channel.Up(0xE01D), "Released twice.");
        }
        foreach (var engineDies in new[] { true, false })
        using (var engine = new FakeEngine { KeyOut = true })
        {
            bool exited = false;
            var releaser = new FakeReleaser();
            var channel = new MappingChannel(engine.Name, () => Volatile.Read(ref exited), releaser);
            channel.Start();
            WaitUntil(() => channel.Available, TimeSpan.FromSeconds(5), "No keys.");
            Assert(channel.TryDown(0x2A) && channel.TryDown(0x1E), "Down.");
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "KEY DOWN 2A" && engine.Next() == "KEY DOWN 1E",
                "Lines.");
            Assert(channel.TryTap(new ushort[] { 0xE05B, 0x32 }) && engine.Next() == "KEY DOWN E05B" &&
                   engine.Next() == "KEY DOWN 32" && engine.Next() == "KEY UP 32" && engine.Next() == "KEY UP E05B",
                "Tap.");
            if (engineDies) Volatile.Write(ref exited, true);
            engine.Break();
            if (engineDies)
            {
                WaitUntil(() => { lock (releaser.Released) return releaser.Released.Count == 2; },
                    TimeSpan.FromSeconds(8), "Tray keys were not released.");
                Assert(releaser.Released.SequenceEqual(new[] { "s:1E", "s:2A" }), "Modifiers last.");
            }
            else Assert(engine.Next() == "HELLO 1", "No reconnect.");
            // Swallowed, so that no release goes out a second way.
            Assert(channel.Up(0x1E) && channel.Up(0x2A), "Release after the pipe broke.");
            channel.Dispose();
            Assert(releaser.Released.Count == (engineDies ? 2 : 0), "Releases.");
        }
    }

    private static void TestRemappingCoordinator(string root)
    {
        var settings = new TraySettings();
        var playnite = SaveCustom(settings, null, "Playnite", false, @"C:\Fake\Playnite\Playnite.DesktopApp.exe");
        settings.SetDefaultCustomApp(playnite, true);
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "coordinator")), () => true);
        toolset.Defaults = NoDefaults;
        Action<string, RemapMapping> save = (key, mapping) =>
        {
            var profile = toolset.Read(key);
            profile.Mappings.Clear();
            profile.Mappings.Add(mapping);
            Assert(toolset.Apply(key, profile).Success, "Save failed.");
        };
        save("alphagame", Map("M1", "single", "key:41"));
        save("betagame", Map("M1", "single", "key:42"));
        save(playnite, Map("M1", "single", "key:43"));

        using (var engine = new FakeEngine())
        {
            SessionEndpoint endpoint = null;
            var platform = new FakePlatform();
            var now = new DateTime(2026, 1, 1);
            var stops = new List<bool>();
            var notices = new List<RemapNoticeKind>();
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(platform, a => false), work => work(), () => now);
            coordinator.StoppedChanged += stops.Add;
            coordinator.Notice += (kind, detail) => { lock (notices) notices.Add(kind); };
            Func<string, ForegroundTarget> front = key => ForegroundTarget.From(
                new CustomGame(key, new CustomApp { Name = key, Executables = new List<string> { @"C:\Fake\x.exe" } }));
            Action<string> expect = text => Assert(engine.NextProfile().SequenceEqual(new[] { text }), "Expected " + text);
            Action<uint> accepted = wantedRevision => WaitUntil(() => coordinator.LoadedRevision == wantedRevision, TimeSpan.FromSeconds(5), "Not accepted.");

            coordinator.SessionChanged();
            Assert(!coordinator.SessionActive, "Active without a session.");
            endpoint = new SessionEndpoint { Token = "a", ProcessId = 1, AppKey = "alphagame" };
            coordinator.SessionChanged();
            Assert(engine.Next() == "HELLO 1", "No connection.");
            expect("MAP M1 single key:41");
            accepted(1);

            coordinator.SetForeground(front("betagame"));
            expect("MAP M1 single key:42");
            coordinator.SetForeground(front(playnite));
            expect("MAP M1 single key:43");
            // An app without a profile gets the default one, already loaded.
            coordinator.SetForeground(front("gammagame"));
            engine.Quiet();
            // Neither a known app nor a default entry: the running game's.
            coordinator.SetForeground(null);
            expect("MAP M1 single key:41");
            coordinator.SetForeground(front("alphagame"));
            engine.Quiet();

            save("alphagame", Map("M2", "single", "key:44"));
            expect("MAP M2 single key:44");
            save("betagame", Map("M2", "single", "key:45"));
            engine.Quiet();

            var withAction = toolset.Read("alphagame");
            withAction.Actions["vol"] = new TrayAction { Type = "media", Command = "next" };
            withAction.Actions["lock"] = new TrayAction { Type = "system", Command = "lock" };
            withAction.Mappings.Add(Map("M4", "single", "run:lock"));
            Assert(toolset.Apply("alphagame", withAction).Success, "Save failed.");
            var begin = engine.Next();
            var rev = uint.Parse(begin.Substring("PROFILE BEGIN ".Length));
            while (!engine.Next().StartsWith("PROFILE END")) { }
            accepted(rev);
            engine.Say("RUN lock " + (rev - 1));
            engine.Say("RUN missing " + rev);
            engine.Say("RUN lock " + rev);
            engine.Say("RUN lock " + rev);
            engine.Say("RUN vol " + rev);
            engine.Say("RUN vol " + rev);
            WaitUntil(() => platform.Calls.Count == 3, TimeSpan.FromSeconds(5), "Actions: " + platform.Calls.Count);
            Assert(platform.Calls.SequenceEqual(new[] { "lock", "keys B0", "keys B0" }),
                "Actions: " + string.Join(",", platform.Calls.ToArray()));

            // While stopped nothing is sent: a new profile would end the stop.
            coordinator.EmergencyStop();
            Assert(engine.Next() == "STOP" && coordinator.IsStopped, "No stop.");
            coordinator.SetForeground(front("betagame"));
            save("betagame", Map("M2", "single", "key:46"));
            engine.Say("RUN vol " + rev);
            engine.Quiet();
            Assert(platform.Calls.Count == 3, "An action ran while stopped.");
            coordinator.Resume();
            Assert(engine.Next() == "RESUME", "No resume.");
            expect("MAP M2 single key:46");
            Assert(!coordinator.IsStopped && stops.SequenceEqual(new[] { true, false }), "Stop events.");

            // Stopped by the controller while disconnected: known before sending.
            WaitUntil(() => coordinator.LoadedRevision > rev, TimeSpan.FromSeconds(5), "Not accepted.");
            engine.Stopped = true;
            engine.Break();
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "STOP", "A profile ended an emergency stop.");
            engine.Quiet();
            Assert(coordinator.IsStopped, "The stop was not noticed.");
            coordinator.Resume();
            Assert(engine.Next() == "RESUME", "No resume.");
            expect("MAP M2 single key:46");

            // Live input is counted and survives reconnects and new sessions.
            coordinator.SetInputStreaming(true);
            coordinator.SetInputStreaming(true);
            Assert(engine.Next() == "INPUT ON", "Input was not turned on.");
            coordinator.SetInputStreaming(false);
            engine.Quiet();
            engine.Break();
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "INPUT ON", "Input lost on reconnect.");
            expect("MAP M2 single key:46");
            endpoint = new SessionEndpoint { Token = "b", ProcessId = 2, AppKey = "betagame" };
            coordinator.SessionChanged();
            // The fake engine serves one client; the old one has just left.
            Assert(engine.Next() == "HELLO 1" && engine.Next() == "INPUT ON", "Input lost on a new session.");
            expect("MAP M2 single key:46");
            coordinator.SetInputStreaming(false);
            Assert(engine.Next() == "INPUT OFF" && !coordinator.InputStreaming, "Input was not turned off.");
            coordinator.SetInputStreaming(false);
            coordinator.SetInputStreaming(true);
            Assert(engine.Next() == "INPUT ON", "The count went below zero.");

            // A new mode button is applied at once.
            settings.SetModeButton("Off");
            var held = toolset.Read("betagame");
            held.Mappings.Add(Map("M3", "long", "key:47"));
            Assert(toolset.Apply("betagame", held).Success, "Save failed.");
            Assert(engine.NextProfile().Length == 2, "The mapping was not sent.");
            settings.SetModeButton("M3");
            expect("MAP M2 single key:46");

            // A refused profile of another app must not leave the old one loaded.
            WaitUntil(() => coordinator.LoadedRevision > rev, TimeSpan.FromSeconds(5), "Not accepted.");
            engine.RejectProfiles = true;
            coordinator.SetForeground(front(playnite));
            expect("MAP M1 single key:43");
            Assert(engine.Next() == "CLEAR", "The other app's profile stayed.");
            WaitUntil(() => { lock (notices) return notices.Contains(RemapNoticeKind.ProfileRejected); },
                TimeSpan.FromSeconds(5), "No notice.");
            engine.RejectProfiles = false;

            endpoint = null;
            coordinator.SessionChanged();
            Assert(!coordinator.SessionActive && !coordinator.ChannelReady, "The session did not end.");
            coordinator.Dispose();
        }
    }

    private static void TestFocusDebounce()
    {
        Assert(ForegroundTargetResolver.SettleDelay == TimeSpan.FromMilliseconds(250), "Delay.");
        var debouncer = new ForegroundDebouncer<string>(ForegroundTargetResolver.SettleDelay);
        var time = new DateTime(2026, 1, 1);
        string value;
        debouncer.Push("game", time);
        debouncer.Push("browser", time.AddMilliseconds(100));
        debouncer.Push("game", time.AddMilliseconds(200));
        Assert(!debouncer.TryTake(time.AddMilliseconds(449), out value), "Flapped.");
        Assert(debouncer.TryTake(time.AddMilliseconds(450), out value) && value == "game", "Lost the last focus.");
    }
}
