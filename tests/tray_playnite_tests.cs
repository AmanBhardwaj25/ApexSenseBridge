using ApexSenseBridge.Common;
using ApexSenseBridgeTray;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

// The Playnite library, its pipe, the per-game settings and the quick panel's input.
internal static partial class TrayLearningTests
{
    private const string SteamGame = "11111111-1111-1111-1111-111111111111";
    private const string TitleGame = "22222222-2222-2222-2222-222222222222";
    private const string OtherGame = "33333333-3333-3333-3333-333333333333";
    private const string CustomFolderGame = "44444444-4444-4444-4444-444444444444";
    private const string RomGame = "55555555-5555-5555-5555-555555555555";
    private const string LibraryFolder = @"D:\Library\";

    private static void RunPlayniteTests(string root)
    {
        TestSnapshotParsing();
        TestInstallFolderRules();
        TestLibraryMatching(root);
        TestLibrarySessions(root);
        TestPlayniteServer();
        TestGameSettingsModel(root);
        TestControllerSettingsDefault(root);
        TestPadReader();
        TestPanelCapture(root);
        TestPlaynitePad();
        TestPanelSources(root);
        TestPadOverPipe();
    }

    private static Dictionary<string, object> LibraryEntry(string id, string name, string folder,
        string source = null, string storeId = null)
    {
        return new Dictionary<string, object>
        {
            { "id", id }, { "name", name }, { "sortingName", null }, { "source", source }, { "pluginId", OtherGame },
            { "storeId", storeId }, { "installDirectory", folder }, { "playExecutables", new string[0] },
            { "cover", null }, { "icon", null }, { "hidden", false }, { "emulated", false }, { "lastPlayedUtc", null }
        };
    }

    private static string Snapshot(params Dictionary<string, object>[] games)
    {
        return new JavaScriptSerializer().Serialize(new Dictionary<string, object>
            { { "version", 1 }, { "writtenUtc", "2026-01-01T00:00:00Z" }, { "playniteVersion", "10.0" }, { "games", games } });
    }

    private static void TestSnapshotParsing()
    {
        bool newer;
        var rom = LibraryEntry(RomGame, "Old Cartridge", LibraryFolder + "Roms");
        rom["emulated"] = true;
        var dated = LibraryEntry(TitleGame, "Title\tGame", LibraryFolder + "Title Game");
        dated["lastPlayedUtc"] = "2026-05-04T03:02:01Z";
        dated["cover"] = "relative.png";
        var games = PlayniteLibrary.Parse(Snapshot(dated, rom,
            LibraryEntry("not-an-id", "Broken", null), LibraryEntry(OtherGame, null, null),
            LibraryEntry(TitleGame, "Twice", null)), out newer);
        Assert(!newer && games.Length == 2, "Usable games: " + (games == null ? "none" : games.Length.ToString()));
        Assert(games[0].Name == "TitleGame" && games[0].SortingName == games[0].Name && games[0].Cover == null &&
               games[0].LastPlayedUtc.Value.Hour == 3 && games[0].InstallFolder != null, "A field was read wrongly.");
        Assert(games[1].Emulated && games[1].InstallDirectory != null && games[1].InstallFolder == null,
            "A ROM folder must not own executables.");
        Assert(PlayniteLibrary.Parse("{\"version\":2,\"games\":[]}", out newer) == null && newer, "Newer version.");
        foreach (var text in new[] { "", "{", "[]", "{\"version\":1}", "{\"version\":\"1\",\"games\":[]}" })
            Assert(PlayniteLibrary.Parse(text, out newer) == null && !newer, "Accepted: " + text);
    }

    private static void TestInstallFolderRules()
    {
        foreach (var folder in new[] { @"D:\", @"D:\Games", @"D:\SteamLibrary\steamapps\common",
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"\\server\share" })
            Assert(InstallFolders.Normalize(folder) == null, "A shared folder was accepted: " + folder);
        var game = InstallFolders.Normalize(LibraryFolder + "Some Game");
        Assert(game != null && InstallFolders.Owns(game, LibraryFolder + @"Some Game\bin\x64\game.exe"), "Not owned.");
        foreach (var path in new[] { @"Some Game Two\game.exe", @"Some Game\_CommonRedist\setup.exe",
            @"Some Game\unins000.exe", @"Some Game\EasyAntiCheat\launcher.exe" })
            Assert(!InstallFolders.Owns(game, LibraryFolder + path), "Owned: " + path);
    }

    private static PlayniteLibrary WrittenLibrary(string root, string name, TraySettings settings,
        CloudGameListService catalogue, string json)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, PlayniteLibrary.FileName), json);
        var library = new PlayniteLibrary(folder, settings, catalogue);
        library.Reload();
        return library;
    }

    private static CloudGameListService LibraryCatalogue()
    {
        return CreateGameList("{\"games\":[" +
            "{\"title\":\"Alpha Game\",\"normalized\":\"alphagame\",\"profile\":\"standard\",\"adaptiveTriggers\":true," +
            "\"steamAppId\":123456,\"steamAppIdVerified\":true}," +
            "{\"title\":\"Beta Game\",\"normalized\":\"betagame\",\"profile\":\"standard\",\"adaptiveTriggers\":true}]}");
    }

    private static string StandardLibrary()
    {
        return Snapshot(
            LibraryEntry(SteamGame, "Renamed By The User", LibraryFolder + "Alpha", "Steam", "123456"),
            LibraryEntry(TitleGame, "Beta Game", LibraryFolder + "Beta"),
            LibraryEntry(OtherGame, "Gamma Unknown", LibraryFolder + "Gamma"),
            LibraryEntry(CustomFolderGame, "Delta Unknown", LibraryFolder + "Delta"));
    }

    private static void TestLibraryMatching(string root)
    {
        var settings = new TraySettings();
        var existing = SaveCustom(settings, null, "My Delta", true, LibraryFolder + @"Delta\delta.exe");
        using (var library = WrittenLibrary(root, "matching", settings, LibraryCatalogue(), StandardLibrary()))
        {
            Func<string, PlayniteMatch> match = id => library.Match(library.Find(id));
            Assert(library.State == PlayniteLibraryState.Ready && library.Games.Count == 4, "Not loaded.");
            Assert(match(SteamGame).Key == "alphagame", "Steam ID.");
            Assert(match(TitleGame).Key == "betagame", "Title.");
            Assert(match(CustomFolderGame).Key == existing, "An entry's executable in the folder.");
            Assert(match(OtherGame).Key == null && settings.GetCustomGames().Count == 1,
                "Reading the library must not create entries.");

            int length;
            var owner = library.FindFolderOwner(LibraryFolder + @"Alpha\bin\other-name.exe", out length);
            Assert(owner != null && owner.Normalized == "alphagame" && length > 0, "Folder ownership.");
            Assert(library.FindFolderOwner(LibraryFolder + @"Gamma\gamma.exe", out length) == null,
                "An unknown game owns nothing yet.");

            var key = library.EnsureKey(library.Find(OtherGame));
            Assert(key != null && library.EnsureKey(library.Find(OtherGame)) == key && match(OtherGame).Key == key,
                "The linked entry.");
            var app = settings.GetCustomApp(key);
            Assert(!app.StartBridge && app.PlayniteId == OtherGame && app.Executables.Count == 0 && app.InstallFolder != null,
                "A new entry starts with the bridge off.");
            var owned = settings.FindCustomGameByFolder(LibraryFolder + @"Gamma\gamma.exe", out length);
            Assert(owned != null && owned.Normalized == key, "The linked entry owns its folder.");

            var file = Path.Combine(root, "matching", PlayniteLibrary.FileName);
            File.WriteAllText(file, "{ half written");
            library.Reload();
            Assert(library.Games.Count == 4, "A bad file must keep the last good list.");
            File.WriteAllText(file, Snapshot(LibraryEntry(OtherGame, "Gamma Unknown", LibraryFolder + "Moved")));
            library.Reload();
            Assert(library.Games.Count == 1 &&
                   settings.GetCustomApp(key).InstallFolder.TrimEnd('\\') == LibraryFolder + "Moved",
                "A moved folder must follow the entry.");
            File.Delete(file);
            library.Reload();
            Assert(library.Games.Count == 1, "A missing file must keep the last good list.");
        }
    }

    private static void TestLibrarySessions(string root)
    {
        var executable = Assembly.GetExecutingAssembly().Location;
        var catalogue = LibraryCatalogue();
        var settings = new TraySettings();
        int launches = 0, detections = 0;
        var manager = new EngineSessionManager(() => { launches++; return executable; },
            "Local\\ASB.LibraryTest." + Guid.NewGuid().ToString("N"), () => false);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var check = typeof(ProcessMonitorService).GetMethod("CheckCandidateProcess", flags);
        var prune = typeof(ProcessMonitorService).GetMethod("PruneExitedTrackedProcesses", flags);
        var expire = typeof(ProcessMonitorService).GetMethod("TryStopExpiredSession", flags);
        var release = typeof(ProcessMonitorService).GetMethod("ReleaseEndedSession", flags);
        try
        {
            using (var library = WrittenLibrary(root, "sessions", settings, catalogue, StandardLibrary()))
            using (var monitor = new ProcessMonitorService(catalogue, manager, null, settings, false))
            {
                var session = (GameProcessSessionTracker)typeof(ProcessMonitorService).GetField("processSession", flags)
                    .GetValue(monitor);
                monitor.libraryFolderOwner = library.FindFolderOwner;
                monitor.GameDetected += (game, path) => detections++;
                var creation = new Dictionary<uint, long>();
                monitor.livenessSource = (uint id, long expected, out long ticks) =>
                {
                    ticks = 0;
                    return creation.TryGetValue(id, out ticks) ? ProcessLivenessState.Alive : ProcessLivenessState.Exited;
                };
                var match = library.Match(library.Find(SteamGame));
                var gamePath = LibraryFolder + @"Alpha\other-name.exe";
                monitor.processPathSource = id => id == 9001 ? gamePath : null;

                monitor.LibraryGameRunning(SteamGame, match.Target, match.Game.InstallFolder, 0);
                Assert(manager.IsSessionActive && launches == 1 && detections == 1 && session.IsHeld,
                    "A reported start must begin the session at once.");
                for (var i = 0; i < 40; i++)
                {
                    release.Invoke(monitor, null);
                    Assert(!(bool)expire.Invoke(monitor, null), "A held session expired.");
                }
                // The second report and process detection join the same session.
                creation[9001] = 1;
                monitor.LibraryGameRunning(SteamGame, match.Target, match.Game.InstallFolder, 9001);
                check.Invoke(monitor, new object[] { 9001u, "other-name.exe", gamePath, 0L, null, "test", false });
                Assert(launches == 1 && detections == 1 && session.Contains(9001), "The same game was started twice.");
                // A process that ends while the library still says it runs ends nothing.
                creation.Remove(9001);
                prune.Invoke(monitor, null);
                release.Invoke(monitor, null);
                Assert(!(bool)expire.Invoke(monitor, null) && manager.IsSessionActive, "A launcher's exit ended it.");
                monitor.LibraryGameStopped(TitleGame);
                Assert(session.IsHeld, "Another game's stop released this one.");
                monitor.LibraryGameStopped(SteamGame);
                Assert(!session.IsHeld, "Not released.");
                manager.StopSession("Test stop");
                release.Invoke(monitor, null);

                settings.SetGameExcludedAliases("betagame", "Beta Game", true);
                var excluded = library.Match(library.Find(TitleGame));
                monitor.LibraryGameRunning(TitleGame, excluded.Target, excluded.Game.InstallFolder, 0);
                Assert(!manager.IsSessionActive && launches == 1, "A game with the bridge off was started.");
                monitor.livenessSource = ProcessLiveness.Check;
            }
        }
        finally { manager.Dispose(); }
    }

    private static string ReadLine(Stream stream)
    {
        var line = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            var read = stream.ReadAsync(one, 0, 1);
            Assert(read.Wait(5000) && read.Result == 1, "The Tray sent nothing.");
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(line.ToArray());
            line.WriteByte(one[0]);
        }
    }

    private static void WriteLine(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void TestPlayniteServer()
    {
        Assert(PlayniteServer.DefaultName().StartsWith("ApexSenseBridge.Playnite.", StringComparison.Ordinal), "Name.");
        // Never the real name: a running Tray owns that one.
        var name = "ASB.PlayniteTest." + Guid.NewGuid().ToString("N");
        var events = new List<string>();
        uint allowed = 0;
        Action<string> add = text => { lock (events) events.Add(text); };
        Func<int> count = () => { lock (events) return events.Count; };
        using (var server = new PlayniteServer(name))
        {
            server.AllowForeground = id => allowed = id;
            server.ConnectionChanged += () => add("connection " + server.Mode);
            server.GameStarting += id => add("starting " + id);
            server.GameStarted += (id, pid) => add("started " + id + " " + pid);
            server.GameStopped += id => add("stopped " + id);
            server.OpenRequested += id => add("open " + id);
            server.Start();
            using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                client.Connect(5000);
                WriteLine(client, "not json");
                WriteLine(client, new string('x', PlayniteServer.MaximumLineBytes + 10));
                WriteLine(client, "{\"type\":\"hello\",\"version\":\"1\",\"mode\":\"fullscreen\"}");
                var greeting = ReadLine(client);
                Assert(greeting.Contains("\"hello\"") && greeting.Contains("\"ready\":true"), "No hello.");
                Assert(ReadLine(client).Contains("\"panel\""), "No panel state.");
                WriteLine(client, "{\"type\":\"selected\",\"id\":\"" + SteamGame + "\"}");
                WriteLine(client, "{\"type\":\"starting\",\"id\":\"nonsense\"}");
                WriteLine(client, "{\"type\":\"starting\",\"id\":\"" + SteamGame + "\"}");
                WriteLine(client, "{\"type\":\"started\",\"id\":\"" + SteamGame + "\",\"processId\":42}");
                WriteLine(client, "{\"type\":\"open\",\"id\":\"" + TitleGame + "\"}");
                WriteLine(client, "{\"type\":\"stopped\",\"id\":\"" + SteamGame + "\"}");
                WaitUntil(() => count() == 5, TimeSpan.FromSeconds(5), "Events: " + count());
                Assert(events.SequenceEqual(new[] { "connection fullscreen", "starting " + SteamGame,
                    "started " + SteamGame + " 42", "open " + TitleGame, "stopped " + SteamGame }),
                    string.Join(", ", events.ToArray()));
                Assert(server.SelectedId == SteamGame, "Selection.");
                // The older add-on above asked for nothing, so the next line is the panel's.
                server.SetPanelOpen(true);
                var panelLine = ReadLine(client);
                Assert(panelLine.Contains("\"panel\"") && panelLine.Contains("true"), "Panel open.");
                var handled = new ManualResetEventSlim();
                server.GameStarting += id => { Thread.Sleep(200); handled.Set(); };
                WriteLine(client, "{\"type\":\"starting\",\"id\":\"" + SteamGame + "\",\"reply\":true}");
                var answer = ReadLine(client);
                Assert(answer.Contains("\"ready\"") && answer.Contains(SteamGame) && handled.IsSet,
                    "No answer once the start was handled: " + answer);
                lock (events) events.RemoveAt(events.Count - 1);
                server.Focus();
                Assert(ReadLine(client).Contains("\"focus\""), "No focus.");
                Assert(allowed == System.Diagnostics.Process.GetCurrentProcess().Id,
                    "The client's process must be allowed to take the foreground.");
                WriteLine(client, "{\"type\":\"bye\"}");
                WaitUntil(() => count() == 6 && !server.IsConnected, TimeSpan.FromSeconds(5), "No disconnect.");
            }
        }
    }

    private static void TestGameSettingsModel(string root)
    {
        var settings = new TraySettings();
        var catalogue = LibraryCatalogue();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "model-profiles")), () => true);
        using (var library = WrittenLibrary(root, "model", settings, catalogue, StandardLibrary()))
        {
            var changes = 0;
            var model = new GameSettingsModel(settings, toolset, library, catalogue) { Persist = () => true };
            model.Changed += () => changes++;
            var cards = model.Installed();
            Assert(cards.Count == 4 && cards[0].Title == "Beta Game", "Sorted by name.");
            var unknown = model.Find(null, OtherGame);
            Assert(unknown.Key == null && !model.BridgeOn(unknown) && !model.IsChanged(unknown), "Unknown game.");
            model.SetControllerType(unknown, null);
            model.SetTuning(unknown, null);
            Assert(model.SetBridge(unknown, false) && settings.GetCustomGames().Count == 0,
                "Nothing changed, so no entry.");

            var certified = model.Find(null, SteamGame);
            Assert(certified.Certified && model.BridgeOn(certified), "Certified games start on.");
            Assert(model.SetBridge(certified, false) && !model.BridgeOn(certified) && model.IsChanged(certified), "Off.");
            Assert(model.SetBridge(certified, true) && model.BridgeOn(certified), "On.");

            Assert(model.SetBackButton(unknown, "M1", "key:41").Success, "Back button.");
            Assert(unknown.Key != null && model.BackButton(unknown, "M1") == "key:41" &&
                   model.IsOwnButton(unknown, "M1") && model.IsChanged(unknown), "Own button.");
            Assert(model.SetBackButton(unknown, "M1", null).Success && !model.IsOwnButton(unknown, "M1"), "Global again.");

            var off = model.OffCards(model.Installed());
            Assert(model.TurnOn(off) == off.Count && model.OffCards(model.Installed()).Count == 0, "Turn on for all.");
            Assert(changes > 0, "No change was reported.");

            Func<LibraryFilter, string, int> shown = (filter, search) =>
                GameSettingsModel.Filter(model, model.Installed(), filter, search, null).Count;
            Assert(shown(LibraryFilter.All, "gamma") == 1 && shown(LibraryFilter.Certified, null) == 2 &&
                   shown(LibraryFilter.BridgeOn, null) == 4 && shown(LibraryFilter.All, "nothing like it") == 0,
                "Filters.");
        }
    }

    private static void TestControllerSettingsDefault(string root)
    {
        const string action = "run:general-controllerSettings";
        Func<RemapProfile, bool> has = profile => profile.Menus[0].Items.Any(item => item.Action == action);
        var current = GlobalDefaults.Profile(GlobalDefaults.English);
        Assert(has(current) && !has(GlobalDefaults.Original(GlobalDefaults.English)), "Menu entry.");

        var store = new ProfileStore(Path.Combine(root, "panel-entry"));
        var toolset = new ProfileToolset(new TraySettings(), store, () => true);
        var original = GlobalDefaults.Original(GlobalDefaults.English);
        Assert(toolset.Apply(Global, original).Success, "Save failed.");
        Assert(has(toolset.Read(Global)), "An untouched saved global profile must get the entry.");

        var edited = GlobalDefaults.Original(GlobalDefaults.English);
        edited.Menus[0].Items.RemoveAt(0);
        Assert(toolset.Apply(Global, edited).Success, "Save failed.");
        Assert(!has(toolset.Read(Global)), "An edited global profile was altered.");
    }

    private static byte[] Sticks(byte leftY = 128, byte rightY = 128)
    {
        return new byte[] { 128, leftY, 128, rightY, 0, 0 };
    }

    private static IList<PadCommand> Commands(IList<PadEvent> events)
    {
        return events.Where(e => e.Command.HasValue).Select(e => e.Command.Value).ToList();
    }

    private static void TestPadReader()
    {
        const uint cross = 1, down = 1u << 15;
        var reader = new PadReader();
        var now = new DateTime(2026, 1, 1);
        // The stick that opened the panel is still up.
        Assert(Commands(reader.Feed(0, Sticks(128, 0), now)).Count == 0 && !reader.IsNeutral, "Held stick.");
        Assert(Commands(reader.Feed(cross, Sticks(128, 0), now)).Count == 0, "Pressed before rest.");
        Assert(Commands(reader.Feed(0, Sticks(), now)).Count == 0 && reader.IsNeutral, "Rest.");
        Assert(Commands(reader.Feed(cross, Sticks(), now)).SequenceEqual(new[] { PadCommand.Select }), "A.");
        Commands(reader.Feed(0, Sticks(), now));
        Assert(Commands(reader.Feed(down, Sticks(), now)).SequenceEqual(new[] { PadCommand.Down }), "Down.");
        Assert(!Commands(reader.Tick(now.AddMilliseconds(100))).Any() &&
               Commands(reader.Tick(now.AddMilliseconds(400))).SequenceEqual(new[] { PadCommand.Down }), "Repeat.");
        Commands(reader.Feed(0, Sticks(), now));
        Assert(!Commands(reader.Tick(now.AddSeconds(2))).Any(), "Released.");
        Assert(Commands(reader.Feed(0, Sticks(255), now)).SequenceEqual(new[] { PadCommand.Down }), "Stick.");
    }

    private sealed class Panel
    {
        internal readonly List<PadCommand> Commands = new List<PadCommand>();
        internal readonly PadSession Session;
        internal readonly List<string> Events = new List<string>();
        internal int Closed;
        internal bool Connected = true;
        internal DateTime Now = new DateTime(2026, 1, 1);

        internal Panel(RemappingCoordinator remapping = null)
        {
            Session = new PadSession(input =>
            {
                Events.Add(input.ToString());
                if (input.Command.HasValue) lock (Commands) Commands.Add(input.Command.Value);
            }, remapping, false, work => work());
            Session.Closed = () => Closed++;
            Session.PlayniteConnected = () => Connected;
            Session.Start();
        }

        internal void Down(string button) { Session.Playnite(button, true, Now); }
        internal void Up(string button) { Session.Playnite(button, false, Now); }
        // A state read from XInput.
        internal void Pad(uint buttons = 0, byte[] raw = null)
        {
            Session.XInput(buttons, raw ?? Sticks(), Now);
        }

        internal void Tick(int milliseconds = 0)
        {
            Now = Now.AddMilliseconds(milliseconds);
            Session.Tick(Now);
        }

        // The commands since the last call.
        internal string Took()
        {
            lock (Commands)
            {
                var text = string.Join(",", Commands.Select(c => c.ToString()).ToArray());
                Commands.Clear();
                return text;
            }
        }
    }

    private static void TestPlaynitePad()
    {
        var panel = new Panel();
        foreach (var pair in new[]
        {
            "A:Select", "B:Back", "LeftShoulder:PreviousSection", "RightShoulder:NextSection", "DPadUp:Up",
            "DPadDown:Down", "DPadLeft:Left", "DPadRight:Right", "LeftStickUp:Up", "LeftStickDown:Down",
            "LeftStickLeft:Left", "LeftStickRight:Right", "X:", "RightStickUp:", "TriggerLeft:", "Nonsense:"
        })
        {
            var name = pair.Split(':')[0];
            panel.Down(name);
            panel.Up(name);
            var got = panel.Took();
            Assert(got == pair.Split(':')[1], name + " gave " + got);
        }

        // A held direction repeats like the other sources.
        panel.Down("DPadDown");
        Assert(panel.Took() == "Down", "Press.");
        panel.Tick(100);
        Assert(panel.Took() == "", "Repeated too soon.");
        panel.Tick(300);
        Assert(panel.Took() == "Down", "No repeat.");
        panel.Tick(150);
        Assert(panel.Took() == "Down", "No second repeat.");
        panel.Up("DPadDown");
        panel.Tick(1000);
        Assert(panel.Took() == "", "Repeated after release.");

        // Ten silent seconds with a button down let it go.
        panel.Down("DPadDown");
        panel.Tick(10000);
        panel.Took();
        panel.Tick(500);
        Assert(panel.Took() == "", "A button stayed down for ever.");
        panel.Down("A");
        Assert(panel.Took() == "Select", "Dead after the timeout.");
        panel.Up("A");

        // What was held when the panel opened only reports its release.
        var held = new Panel();
        held.Up("RightStickUp");
        held.Down("B");
        Assert(held.Took() == "Back", "Held at open.");
        // Closing waits for the button.
        held.Session.RequestClose();
        held.Tick();
        Assert(held.Closed == 0, "Closed with a button down.");
        held.Up("B");
        Assert(held.Closed == 1, "Not closed on release.");

        var gone = new Panel();
        gone.Down("B");
        gone.Session.RequestClose();
        gone.Connected = false;
        gone.Session.PlayniteGone(gone.Now);
        Assert(gone.Closed == 1, "A disconnect must count as the release.");
    }

    private static void TestPanelSources(string root)
    {
        // Playnite before XInput: the same press seen by both counts once.
        const uint cross = 1, down = 1u << 15;
        var panel = new Panel();
        panel.Down("A");
        panel.Pad(cross);
        Assert(panel.Took() == "Select", "Counted twice.");
        panel.Up("A");
        panel.Pad();

        // Playnite gone: XInput, but only once it has been at rest.
        panel.Down("DPadDown");
        panel.Took();
        panel.Connected = false;
        panel.Pad(down);
        panel.Session.PlayniteGone(panel.Now);
        panel.Tick();
        panel.Pad(down);
        Assert(panel.Took() == "", "XInput counted before it was at rest.");
        panel.Pad();
        panel.Pad(down);
        Assert(panel.Took() == "Down" && !panel.Session.HasBackButtons, "No XInput.");
        panel.Pad();

        // Back to Playnite with a button down: ignored until it is up.
        panel.Down("A");
        panel.Connected = true;
        panel.Tick();
        panel.Down("B");
        Assert(panel.Took() == "", "Counted before neutral.");
        panel.Up("A");
        panel.Up("B");
        panel.Down("B");
        Assert(panel.Took() == "Back", "Not armed again.");
        panel.Up("B");

        // Every button reports press and release, and a source change releases.
        panel.Events.Clear();
        foreach (var name in new[] { "X", "Y", "Start", "Back", "TriggerLeft", "TriggerRight", "RightStickUp" })
        {
            panel.Down(name);
            panel.Up(name);
        }
        Assert(string.Join(",", panel.Events.ToArray()) == "X Press,X Release,Y Press,Y Release,Menu Press,Menu Release," +
               "View Press,View Release,LT Press,LT Release,RT Press,RT Release,RightUp Press,RightUp Release",
            string.Join(",", panel.Events.ToArray()));
        panel.Down("TriggerLeft");
        Assert(panel.Session.HeldSources.SequenceEqual(new[] { "L2" }) && panel.Session.Raw[4] == 255, "Held sources.");
        panel.Events.Clear();
        panel.Connected = false;
        panel.Tick();
        Assert(panel.Events.Contains("LT Release"), "A source change left a button held.");

        // The engine's stream before both.
        var settings = new TraySettings();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "sources")), () => true);
        toolset.Defaults = NoDefaults;
        using (var engine = new FakeEngine { Captures = true })
        {
            var endpoint = new SessionEndpoint { Token = "s", ProcessId = 1, AppKey = "alphagame" };
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(new FakePlatform(), a => false), work => work(), () => new DateTime(2026, 1, 1));
            try
            {
                coordinator.SessionChanged();
                WaitUntil(() => coordinator.ChannelReady, TimeSpan.FromSeconds(5), "No channel.");
                var streamed = new Panel(coordinator);
                const string rest = " 128 128 128 128 0 0 128 128 128 128 0 0";
                engine.Say("INPUT 0" + rest);
                engine.Say("INPUT 1" + rest);
                WaitUntil(() => { lock (streamed.Commands) return streamed.Commands.Count == 1; },
                    TimeSpan.FromSeconds(5), "No stream input.");
                streamed.Down("A");
                streamed.Pad(1);
                Assert(streamed.Took() == "Select", "Another source counted beside the stream.");
                streamed.Up("A");
                streamed.Session.End();
            }
            finally { coordinator.Dispose(); }
        }
    }

    private static void TestPadOverPipe()
    {
        var name = "ASB.PlaynitePadTest." + Guid.NewGuid().ToString("N");
        using (var server = new PlayniteServer(name))
        {
            var panel = new Panel();
            panel.Session.PlayniteConnected = () => server.IsConnected;
            var events = 0;
            server.PadButton += (button, down) => { panel.Session.Playnite(button, down, panel.Now); events++; };
            server.ConnectionChanged += () => { if (!server.IsConnected) panel.Session.PlayniteGone(panel.Now); };
            server.Start();
            using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                client.Connect(5000);
                WriteLine(client, "{\"type\":\"hello\",\"version\":1,\"mode\":\"fullscreen\"}");
                ReadLine(client);
                ReadLine(client);
                foreach (var bad in new[] { "{\"type\":\"pad\"}", "{\"type\":\"pad\",\"button\":\"A\",\"down\":\"yes\"}",
                    "{\"type\":\"pad\",\"button\":5,\"down\":true}" })
                    WriteLine(client, bad);
                WriteLine(client, "{\"type\":\"pad\",\"button\":\"DPadDown\",\"down\":true}");
                WriteLine(client, "{\"type\":\"pad\",\"button\":\"DPadDown\",\"down\":false}");
                WriteLine(client, "{\"type\":\"pad\",\"button\":\"B\",\"down\":true}");
                WaitUntil(() => events == 3, TimeSpan.FromSeconds(5), "Pad events: " + events);
                Assert(panel.Took() == "Down,Back", "Over the pipe.");
                panel.Session.RequestClose();
                Assert(panel.Closed == 0, "Closed with B down.");
            }
            WaitUntil(() => panel.Closed == 1, TimeSpan.FromSeconds(5), "A dropped pipe did not release B.");
        }
    }

    private static void TestPanelCapture(string root)
    {
        var settings = new TraySettings();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "capture")), () => true);
        toolset.Defaults = NoDefaults;
        foreach (var captures in new[] { true, false })
            using (var engine = new FakeEngine { Captures = captures })
            {
                var endpoint = new SessionEndpoint { Token = "c", ProcessId = 1, AppKey = "alphagame" };
                var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                    e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                    new ActionRunner(new FakePlatform(), a => false), work => work(), () => new DateTime(2026, 1, 1));
                try
                {
                    coordinator.SessionChanged();
                    WaitUntil(() => coordinator.ChannelReady, TimeSpan.FromSeconds(5), "No channel.");
                    var commands = new List<PadCommand>();
                    var closed = 0;
                    var session = new PadSession(input => { if (input.Command.HasValue) lock (commands) commands.Add(input.Command.Value); },
                        coordinator, true, work => work());
                    session.Closed = () => closed++;
                    session.Start();
                    Assert(!session.Blocked, "Held back in one way or the other.");
                    Assert(coordinator.Capture == (captures ? HeldBack.Engine : HeldBack.Muted), "How it is held back.");
                    var seen = new List<string>();
                    WaitUntil(() =>
                    {
                        string line;
                        while (engine.Received.TryTake(out line)) seen.Add(line);
                        // Without the capability a profile that sends nothing takes its place.
                        return captures ? seen.Contains("CAPTURE ON") : seen.Any(l => l.StartsWith("MAP Cross single none"));
                    }, TimeSpan.FromSeconds(5), "Not asked: " + string.Join("|", seen.ToArray()));

                    const string rest = " 128 128 128 128 0 0 128 128 128 128 0 0";
                    engine.Say("INPUT 0" + rest);
                    engine.Say("INPUT 2" + rest);
                    WaitUntil(() => { lock (commands) return commands.Count == 1; }, TimeSpan.FromSeconds(5), "No input.");
                    Assert(commands[0] == PadCommand.Back, "B.");
                    // Closing waits for the button to come up.
                    session.RequestClose();
                    Assert(closed == 0, "Closed with a button down.");
                    engine.Say("INPUT 0" + rest);
                    WaitUntil(() =>
                    {
                        session.Tick(new DateTime(2026, 1, 1));
                        return closed == 1;
                    }, TimeSpan.FromSeconds(5), "Never closed.");
                    Assert(coordinator.Capture == HeldBack.None, "Still held back.");

                    if (!captures) continue;
                    // Ended by the engine: asked once more, then given up.
                    var blocked = false;
                    var again = new PadSession(input => { }, coordinator, true, work => work());
                    again.BlockedChanged = value => blocked = value;
                    again.Closed = () => closed++;
                    again.Start();
                    var absent = true;
                    again.ControllerAbsent = () => absent;
                    engine.RefuseCapture = true;
                    engine.Say("CAPTURE OFF");
                    WaitUntil(() => blocked, TimeSpan.FromSeconds(5), "A lost controller was not told.");
                    again.Tick(new DateTime(2026, 1, 1));
                    Assert(closed == 1, "Closed while the controller was away.");
                    // Asked again when it returns.
                    engine.RefuseCapture = false;
                    absent = false;
                    again.Tick(new DateTime(2026, 1, 1));
                    Assert(!blocked && coordinator.Capture == HeldBack.Engine, "Not asked again after the controller returned.");
                    engine.RefuseCapture = true;
                    engine.Say("CAPTURE OFF");
                    WaitUntil(() => blocked, TimeSpan.FromSeconds(5), "A refusal was not told.");
                    engine.Say("INPUT 1" + rest);
                    engine.Say("INPUT 0" + rest);
                    WaitUntil(() =>
                    {
                        again.Tick(new DateTime(2026, 1, 1));
                        return closed == 2;
                    }, TimeSpan.FromSeconds(5), "It did not close.");
                }
                finally
                {
                    coordinator.Dispose();
                }
            }
    }
}
