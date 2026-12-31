using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using ApexSense.ControllerSetup;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;

namespace ControllerSetupTests
{
    internal static class Program
    {
        private static int passed;
        private static int failed;
        private static string work;

        private static int Main(string[] args)
        {
            work = args[0];
            var sources = args[1];
            foreach (var test in new Action[]
            {
                Paths, SnapshotContent, SnapshotRewrite, SnapshotDebounce, SnapshotLargeLibrary,
                DataFolderOverride, PipeName, NoTray, PipeMessages, PipeFaults, HoldButton, PluginSurface, PadRepeats, PadMessages, MenuOpen, LaunchHold
            })
            {
                try
                {
                    test();
                }
                catch (Exception exception)
                {
                    Check(false, test.Method.Name + " threw " + exception);
                }
            }

            Localisation(sources);
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        private static void Check(bool condition, string what)
        {
            if (condition)
            {
                passed++;
                return;
            }

            failed++;
            Console.WriteLine("FAILED: " + what);
        }

        private static bool Until(Func<bool> condition, int timeoutMs = 3000)
        {
            var watch = Stopwatch.StartNew();
            while (!condition())
            {
                if (watch.ElapsedMilliseconds > timeoutMs)
                {
                    return false;
                }

                Thread.Sleep(10);
            }

            return true;
        }

        private static string Folder(string name)
        {
            var folder = Path.Combine(work, name);
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static Game NewGame(string name, string install)
        {
            return new Game(name) { IsInstalled = true, InstallDirectory = install };
        }

        private static GameAction PlayFile(string path, string workingDir = null)
        {
            return new GameAction { IsPlayAction = true, Type = GameActionType.File, Path = path, WorkingDir = workingDir };
        }

        private static IDictionary<string, object> ReadJson(string path)
        {
            return (IDictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = int.MaxValue }
                .DeserializeObject(File.ReadAllText(path));
        }

        private static void Paths()
        {
            Func<string, string, string> absolute = LibrarySnapshot.Absolute;
            Check(absolute(@"bin\a.exe", @"D:\Games\X") == @"D:\Games\X\bin\a.exe", "relative path");
            Check(absolute("D:/Games/X/a.exe", null) == @"D:\Games\X\a.exe", "forward slashes");
            Check(absolute("\"D:\\Games\\a b.exe\"", null) == @"D:\Games\a b.exe", "quoted path");
            Check(absolute(@"..\Y\a.exe", @"D:\Games\X\") == @"D:\Games\Y\a.exe", "parent folder");
            Check(absolute(@"\\server\share\a.exe", null) == @"\\server\share\a.exe", "network share");
            Check(absolute(@"\Games\a.exe", @"D:\Games") == null, "drive-less root is not guessed");
            Check(absolute("C:a.exe", @"D:\Games") == null, "drive-relative is not guessed");
            Check(absolute("a.exe", null) == null, "relative without a base");
            Check(absolute("a<|>.exe", @"D:\Games") == null, "invalid characters");
            Check(absolute("  ", @"D:\Games") == null, "blank");
            Check(absolute(new string('a', 300), @"D:\Games") != null, "long path does not throw");
        }

        private static void SnapshotContent()
        {
            var playnite = new FakePlaynite();
            var data = Folder("content");
            playnite.FilesFolder = Folder("content-files");
            File.WriteAllText(Path.Combine(playnite.FilesFolder, "cover.jpg"), "x");
            var steam = Guid.NewGuid();
            playnite.Sources[steam] = "Steam";

            var first = NewGame("Ōkami \"HD\" & <Ünïcode> ゲーム", @"D:\Games\Ōkami");
            first.SourceId = steam;
            first.GameId = "587620";
            first.PluginId = Guid.NewGuid();
            first.CoverImage = "cover.jpg";
            first.Icon = "missing.ico";
            first.LastActivity = new DateTime(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc);
            first.GameActions = new ObservableCollection<GameAction>
            {
                PlayFile(@"{InstallDir}\okami.exe"),
                PlayFile("launch.exe", "bin"),
                new GameAction { IsPlayAction = true, Type = GameActionType.URL, Path = "steam://run/1" },
                new GameAction { IsPlayAction = false, Type = GameActionType.File, Path = "tool.exe" }
            };
            var portable = NewGame("Portable", @"{PlayniteDir}\Games\P");
            portable.Hidden = true;
            portable.CoverImage = "https://example.invalid/cover.jpg";
            portable.Roms = new ObservableCollection<GameRom> { new GameRom("r", "r.bin") };
            var bare = NewGame(null, null);
            var absent = NewGame("Not installed", @"D:\Games\No");
            absent.IsInstalled = false;
            playnite.Games.AddRange(new[] { first, portable, bare, absent });

            using (var snapshot = new LibrarySnapshot(playnite.Api, data, 50))
            {
                snapshot.Write();
            }

            var root = ReadJson(Path.Combine(data, LibrarySnapshot.FileName));
            var games = ((object[])root["games"]).Cast<IDictionary<string, object>>()
                .ToDictionary(g => (string)g["id"]);
            Check((int)root["version"] == 1 && (string)root["playniteVersion"] == "10.56", "header");
            Check(Regex.IsMatch((string)root["writtenUtc"], @"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$"), "time format");
            Check(games.Count == 3, "installed games only");
            var entry = games[first.Id.ToString()];
            Check((string)entry["name"] == first.Name, "Unicode name round trip");
            Check((string)entry["source"] == "Steam" && (string)entry["storeId"] == "587620" &&
                  (string)entry["pluginId"] == first.PluginId.ToString(), "source and store");
            var executables = ((object[])entry["playExecutables"]).Cast<string>().ToArray();
            Check(executables.SequenceEqual(new[] { @"D:\Games\Ōkami\okami.exe", @"D:\Games\Ōkami\bin\launch.exe" }),
                "play executables: " + string.Join(", ", executables));
            Check((string)entry["cover"] == Path.Combine(playnite.FilesFolder, "cover.jpg"), "cover path");
            Check(entry["icon"] == null, "missing icon is null");
            Check((string)entry["lastPlayedUtc"] == "2026-05-04T12:00:00Z", "last played");
            var moved = games[portable.Id.ToString()];
            Check((string)moved["installDirectory"] == @"C:\Playnite\Games\P", "variables expanded");
            Check((bool)moved["hidden"] && (bool)moved["emulated"] && moved["cover"] == null, "flags and web cover");
            Check(games[bare.Id.ToString()]["installDirectory"] == null, "no folder");
            Check(playnite.ReadsOffUiThread == 0, "games read on the UI thread only");
            var bytes = File.ReadAllBytes(Path.Combine(data, LibrarySnapshot.FileName));
            Check(bytes[0] == (byte)'{', "no byte order mark");
            Check(!File.Exists(Path.Combine(data, LibrarySnapshot.FileName + ".tmp")), "no temporary file left");
            playnite.Ui.Dispose();
        }

        private static void SnapshotRewrite()
        {
            var playnite = new FakePlaynite();
            var data = Folder("rewrite");
            var path = Path.Combine(data, LibrarySnapshot.FileName);
            playnite.Games.Add(NewGame("A", @"D:\A"));
            using (var snapshot = new LibrarySnapshot(playnite.Api, data, 50))
            {
                snapshot.Write();
                var before = File.ReadAllText(path);
                Thread.Sleep(1100);
                snapshot.Write();
                Check(snapshot.Writes == 1 && File.ReadAllText(path) == before, "unchanged list is not rewritten");

                playnite.Games[0].Name = "B";
                snapshot.Write();
                Check(snapshot.Writes == 2, "changed list is rewritten");

                File.WriteAllText(path, "{ broken");
                snapshot.Write();
                Check(snapshot.Writes == 3 && ReadJson(path).ContainsKey("games"), "broken file is replaced");

                // A reader that does not share the file for a moment.
                playnite.Games[0].Name = "C";
                var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var release = new Timer(_ => reader.Dispose(), null, 300, Timeout.Infinite);
                snapshot.Write();
                release.Dispose();
                Check(File.ReadAllText(path).Contains("\"name\":\"C\""), "replaced after a reader let go");
            }

            playnite.Ui.Dispose();
        }

        private static void SnapshotDebounce()
        {
            var playnite = new FakePlaynite();
            var data = Folder("debounce");
            playnite.Games.Add(NewGame("A", @"D:\A"));
            using (var snapshot = new LibrarySnapshot(playnite.Api, data, 300))
            {
                for (var i = 0; i < 5; i++)
                {
                    snapshot.Request();
                    Thread.Sleep(100);
                }

                Check(snapshot.Runs == 0, "each change pushes the write back");
                Check(Until(() => snapshot.Writes == 1), "written after the last change");
                Thread.Sleep(500);
                Check(snapshot.Runs == 1, "one run for a burst");
            }

            playnite.Ui.Dispose();
        }

        private static void SnapshotLargeLibrary()
        {
            var playnite = new FakePlaynite();
            var data = Folder("large");
            playnite.FilesFolder = data;
            for (var i = 0; i < 2000; i++)
            {
                var game = NewGame("Game " + i, @"D:\Games\Game " + i);
                game.CoverImage = "c" + i + ".jpg";
                game.GameActions = new ObservableCollection<GameAction> { PlayFile("game.exe") };
                playnite.Games.Add(game);
            }

            using (var session = new ControllerSetupSession(playnite.Api, () => ControllerInput.None,
                "ApexSenseTest." + Guid.NewGuid().ToString("N"), data, 100))
            {
                var start = Stopwatch.StartNew();
                playnite.Ui.Run(session.Start);
                var startMs = start.ElapsedMilliseconds;
                long longest = 0;
                var path = Path.Combine(data, LibrarySnapshot.FileName);
                while (!File.Exists(path) && start.ElapsedMilliseconds < 20000)
                {
                    var ping = Stopwatch.StartNew();
                    playnite.Ui.Run(() => { });
                    longest = Math.Max(longest, ping.ElapsedMilliseconds);
                    Thread.Sleep(1);
                }

                Console.WriteLine("2000 games: start " + startMs + " ms, written after " +
                    start.ElapsedMilliseconds + " ms, longest UI wait " + longest + " ms");
                Check(File.Exists(path), "large library written");
                Check(startMs < 100, "start returns at once");
                Check(longest < 100, "the UI thread is never held for long");
                Check(((object[])ReadJson(path)["games"]).Length == 2000, "all games");
            }

            playnite.Ui.Dispose();
        }

        private static void DataFolderOverride()
        {
            var original = Environment.GetEnvironmentVariable(DataFolder.Override);
            try
            {
                var folder = Path.Combine(work, "data dir ü");
                Environment.SetEnvironmentVariable(DataFolder.Override, folder + "\\");
                Check(DataFolder.Resolve() == folder, "override used");
                Environment.SetEnvironmentVariable(DataFolder.Override, "relative");
                Check(DataFolder.Resolve() == null, "unusable override writes nothing");
                Environment.SetEnvironmentVariable(DataFolder.Override, null);
                Check(DataFolder.Resolve().EndsWith(@"\ApexSenseBridge"), "default folder");
            }
            finally
            {
                Environment.SetEnvironmentVariable(DataFolder.Override, original);
            }
        }

        private static void PipeName()
        {
            var name = PipeClient.PipeNameFor("S-1-5-21-1-2-3-1001");
            Check(Regex.IsMatch(name, @"^ApexSenseBridge\.Playnite\.[0-9a-f]{16}$"), "pipe name " + name);
            Check(name != PipeClient.PipeNameFor("S-1-5-21-1-2-3-1002"), "differs by user");
        }

        private static ControllerSetupSession Session(FakePlaynite playnite, string name,
            Func<ControllerInput> button = null)
        {
            var session = new ControllerSetupSession(playnite.Api,
                button ?? (() => ControllerInput.RightStickUp), name, null, 50, 100, 100);
            session.IsPlayniteActive = () => true;
            return session;
        }

        private static string NewPipe()
        {
            return "ApexSenseTest." + Guid.NewGuid().ToString("N");
        }

        private static bool Is(IDictionary<string, object> message, string type)
        {
            return message != null && (string)message["type"] == type;
        }

        private static void LaunchHold()
        {
            var playnite = new FakePlaynite();
            var name = NewPipe();
            var session = Session(playnite, name);
            session.LaunchHold = 1500;
            var watch = Stopwatch.StartNew();
            session.Starting(Guid.NewGuid());
            Check(watch.ElapsedMilliseconds < 200, "no wait without a Tray");

            // A Tray from before this: its hello offers nothing.
            using (var tray = new FakeTray(name))
            {
                playnite.Ui.Run(session.Start);
                Check(tray.Accept(), "connects to an old Tray");
                Check(Is(tray.Read(), "hello") && Is(tray.Read(), "starting"), "replay");
                tray.Send("{\"type\":\"hello\",\"version\":1}");
                tray.Send("{\"type\":\"panel\",\"open\":true}");
                Check(Until(() => session.PanelOpen), "hello read");
                watch.Restart();
                session.Starting(Guid.NewGuid());
                Check(watch.ElapsedMilliseconds < 200, "no wait for an old Tray");
                var plain = tray.Read();
                Check(Is(plain, "starting") && !plain.ContainsKey("reply"), "an old Tray is not asked");

                tray.Send("{\"type\":\"hello\",\"version\":1,\"ready\":true}");
                tray.Send("{\"type\":\"panel\",\"open\":false}");
                Check(Until(() => !session.PanelOpen), "new hello read");

                var game = Guid.NewGuid();
                var held = Task.Run(() => session.Starting(game));
                var asked = tray.Read();
                Check(Is(asked, "starting") && Equals(asked["reply"], true), "asks for an answer");
                tray.Send("{\"type\":\"ready\",\"id\":\"" + Guid.NewGuid() + "\"}");
                Check(!held.Wait(200), "another game's answer does not release the launch");
                tray.Send("{\"type\":\"ready\",\"id\":\"" + game + "\"}");
                Check(held.Wait(700), "released by the answer");

                watch.Restart();
                session.Starting(Guid.NewGuid());
                Check(watch.ElapsedMilliseconds >= 1400 && watch.ElapsedMilliseconds < 3000,
                    "a silent Tray holds the launch only for the limit, got " + watch.ElapsedMilliseconds);
                tray.Read();

                session.LaunchHold = 10000;
                held = Task.Run(() => session.Starting(Guid.NewGuid()));
                Check(Is(tray.Read(), "starting"), "asked again");
                tray.Dispose();
                Check(held.Wait(2000), "a lost connection ends the wait");
            }

            session.Dispose();
            playnite.Ui.Dispose();
        }

        private static void NoTray()
        {
            var playnite = new FakePlaynite();
            var session = Session(playnite, NewPipe());
            playnite.Ui.Run(session.Start);
            var watch = Stopwatch.StartNew();
            session.Selected(Guid.NewGuid());
            session.Starting(Guid.NewGuid());
            session.LibraryChanged();
            Check(playnite.Notifications.Count == 0, "no notification without a request");
            session.Open(Guid.NewGuid());
            Check(watch.ElapsedMilliseconds < 50, "callers do not wait for the Tray");
            Check(Until(() => playnite.Notifications.Count == 1), "open without a Tray notifies");
            Check(playnite.Notifications.Count == 1 &&
                  playnite.Notifications[0].Text == "LOCApexSetupTrayNotRunning", "notification text");
            watch.Restart();
            session.Dispose();
            Check(watch.ElapsedMilliseconds < 1000, "stops quickly");
            playnite.Ui.Dispose();
        }

        private static void PipeMessages()
        {
            var playnite = new FakePlaynite();
            var name = NewPipe();
            var game = NewGame("A", @"D:\A");
            playnite.Games.Add(game);
            playnite.Selected.Add(game);
            var other = Guid.NewGuid();
            var session = Session(playnite, name);
            using (var tray = new FakeTray(name))
            {
                session.Starting(other);
                session.Started(other, 4321);
                session.Selected(game.Id);
                playnite.Ui.Run(session.Start);
                Check(tray.Accept(), "connects");
                var hello = tray.Read();
                Check(Is(hello, "hello") && (int)hello["version"] == 1 && (string)hello["mode"] == "fullscreen", "hello");
                var started = tray.Read();
                Check(Is(started, "started") && (int)started["processId"] == 4321, "running game replayed");
                var selected = tray.Read();
                Check(Is(selected, "selected") && (string)selected["id"] == game.Id.ToString(), "selection replayed");

                var next = Guid.NewGuid();
                session.Starting(next);
                Check(Is(tray.Read(), "starting"), "starting");
                session.Started(next, 0);
                var zero = tray.Read();
                Check(Is(zero, "started") && (int)zero["processId"] == 0, "unknown process");
                session.Stopped(next);
                Check(Is(tray.Read(), "stopped"), "stopped");

                Guid? last = null;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 1000)
                {
                    last = Guid.NewGuid();
                    session.Selected(last);
                    Thread.Sleep(10);
                }

                var count = 0;
                IDictionary<string, object> message;
                string lastSent = null;
                while ((message = tray.Read(500)) != null)
                {
                    count++;
                    lastSent = (string)message["id"];
                }

                Check(count >= 3 && count <= 7, "at most 5 selections a second, got " + count);
                Check(lastSent == last.ToString(), "the last selection arrives");
                session.Selected(null);
                var none = tray.Read();
                Check(Is(none, "selected") && none["id"] == null, "nothing selected");

                session.Open(game.Id);
                var open = tray.Read();
                Check(Is(open, "open") && (string)open["id"] == game.Id.ToString(), "open");

                Hold(playnite, session, 250);
                Check(Is(tray.Read(), "open"), "held button opens the selected game");

                tray.Send("{\"type\":\"panel\",\"open\":true}");
                Check(Until(() => session.PanelOpen), "panel open");
                Hold(playnite, session, 250);
                var down = tray.Read();
                var up = tray.Read();
                Check(Is(down, "pad") && (bool)down["down"] && Is(up, "pad") && !(bool)up["down"] &&
                    tray.Read(300) == null, "shortcut ignored while the panel is open");
                tray.Send("not json");
                tray.Send("[1,2]");
                tray.Send("{\"type\":\"unknown\",\"more\":1}");
                tray.Send("{\"type\":\"panel\",\"open\":false}");
                Check(Until(() => !session.PanelOpen), "bad lines ignored, panel closed");
                tray.Send("{\"type\":\"focus\"}");
                playnite.Ui.Drain();
                Hold(playnite, session, 250);
                Check(Is(tray.Read(), "open"), "shortcut works again");

                session.Dispose();
                Check(Is(tray.Read(), "bye"), "bye");
            }

            playnite.Ui.Dispose();
        }

        private static void PipeFaults()
        {
            var playnite = new FakePlaynite();
            var name = NewPipe();
            var session = Session(playnite, name);
            playnite.Ui.Run(session.Start);
            var tray = new FakeTray(name);
            Check(tray.Accept() && Is(tray.Read(), "hello"), "connects");
            tray.Send("{\"type\":\"panel\",\"open\":true}");
            Check(Until(() => session.PanelOpen), "panel open");
            tray.Dispose();
            Check(Until(() => !session.PipeConnected && !session.PanelOpen), "a broken pipe forgets the panel");

            using (tray = new FakeTray(name))
            {
                Check(tray.Accept() && Is(tray.Read(), "hello"), "reconnects");
                tray.Send(new string('x', PipeClient.MaxLine + 10));
                Check(Until(() => !session.PipeConnected), "an oversized line drops the connection");
            }

            using (tray = new FakeTray(name))
            {
                Check(tray.Accept() && Is(tray.Read(), "hello"), "reconnects again");
                // The Tray stops reading: callers must not notice.
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < 5000; i++)
                {
                    session.Stopped(Guid.NewGuid());
                }

                Check(watch.ElapsedMilliseconds < 500, "a stuck Tray does not block Playnite");
                watch.Restart();
                session.Dispose();
                Check(watch.ElapsedMilliseconds < 1000, "stops while the Tray is stuck");
            }

            playnite.Ui.Dispose();
        }

        private static void Hold(FakePlaynite playnite, ControllerSetupSession session, int ms,
            ControllerInput button = ControllerInput.RightStickUp)
        {
            playnite.Ui.Run(() => session.Button(button, ControllerInputState.Pressed));
            Thread.Sleep(ms);
            playnite.Ui.Run(() => session.Button(button, ControllerInputState.Released));
        }

        private static void HoldButton()
        {
            var playnite = new FakePlaynite();
            var fired = 0;
            var shortcut = new HoldShortcut(150, a => playnite.Ui.Dispatcher.BeginInvoke(a),
                () => Interlocked.Increment(ref fired));
            const ControllerInput button = ControllerInput.RightStickUp;

            shortcut.Press(button);
            Thread.Sleep(30);
            shortcut.Release(button);
            Thread.Sleep(300);
            Check(fired == 0, "a short press does nothing");

            for (var i = 0; i < 6; i++)
            {
                shortcut.Press(button);
                Thread.Sleep(60);
            }

            shortcut.Release(ControllerInput.A);
            Thread.Sleep(100);
            Check(fired == 1, "repeated presses fire once, got " + fired);
            shortcut.Release(button);
            shortcut.Press(button);
            Check(Until(() => fired == 2), "fires again after release");

            shortcut.Press(ControllerInput.Back);
            shortcut.Cancel();
            Thread.Sleep(300);
            Check(fired == 2, "cancel stops it");

            // Off and inactive Playnite, through the session: no connection, so an open notifies.
            var chosen = ControllerInput.None;
            var session = Session(playnite, NewPipe(), () => chosen);
            var game = NewGame("A", @"D:\A");
            playnite.Selected.Add(game);
            Hold(playnite, session, 250);
            chosen = button;
            session.IsPlayniteActive = () => false;
            Hold(playnite, session, 250);
            session.IsPlayniteActive = () => true;
            Hold(playnite, session, 250, ControllerInput.A);
            playnite.Ui.Run(session.Start);
            Thread.Sleep(300);
            Check(playnite.Notifications.Count == 0, "off, inactive and other buttons open nothing");
            Hold(playnite, session, 250);
            Check(Until(() => playnite.Notifications.Count == 1), "the chosen button opens");
            session.Dispose();
            playnite.Ui.Dispose();
        }

        private static void PadRepeats()
        {
            long now = 0;
            var pad = new PadForwarder(() => now);
            Check(pad.Changed(1, ControllerInput.DPadUp, true), "first press");
            now = 700;
            Check(!pad.Changed(1, ControllerInput.DPadUp, true), "first repeat left out");
            now = 780;
            Check(!pad.Changed(1, ControllerInput.DPadUp, true), "later repeat left out");
            Check(pad.Changed(2, ControllerInput.DPadUp, true), "another controller");
            Check(pad.Changed(1, ControllerInput.DPadUp, false), "release");
            Check(pad.Changed(1, ControllerInput.DPadUp, true), "press after release");
            now = 5000;
            Check(pad.Changed(1, ControllerInput.DPadUp, true), "a lost release does not swallow the next press");
            foreach (var button in new[] { ControllerInput.A, ControllerInput.LeftStick, ControllerInput.RightStick })
            {
                Check(pad.Changed(1, button, true) && pad.Changed(1, button, true), "never repeats: " + button);
            }

            foreach (var button in new[]
            {
                ControllerInput.TriggerLeft, ControllerInput.LeftStickDown, ControllerInput.RightStickUp
            })
            {
                Check(pad.Changed(3, button, true) && !pad.Changed(3, button, true), "repeats: " + button);
            }

            Check(pad.Lost(3).Count == 3 && pad.Lost(3).Count == 0, "a lost controller releases what it held");
        }

        private static void PadMessages()
        {
            var playnite = new FakePlaynite();
            var name = NewPipe();
            var session = Session(playnite, name, () => ControllerInput.None);
            Action<ControllerInput, bool> button = (input, down) => playnite.Ui.Run(() => session.Button(input,
                down ? ControllerInputState.Pressed : ControllerInputState.Released));
            Func<IDictionary<string, object>, string> text = m => m == null ? "nothing"
                : (string)m["type"] + (m.ContainsKey("button")
                    ? " " + m["button"] + ((bool)m["down"] ? "+" : "-") : "");
            using (var tray = new FakeTray(name))
            {
                playnite.Ui.Run(session.Start);
                Check(tray.Accept() && Is(tray.Read(), "hello"), "connects");
                button(ControllerInput.A, true);
                button(ControllerInput.DPadDown, true);
                button(ControllerInput.B, true);
                button(ControllerInput.B, false);
                Check(tray.Read(300) == null, "nothing while the panel is closed");

                tray.Send("{\"type\":\"panel\",\"open\":true}");
                Check(Until(() => session.PanelOpen), "panel open");
                button(ControllerInput.DPadDown, true);
                button(ControllerInput.A, false);
                button(ControllerInput.DPadDown, false);
                Check(text(tray.Read()) == "pad A-", "release of a button pressed before; repeat left out");
                Check(text(tray.Read()) == "pad DPadDown-", "direction released");

                // A selection waits for its turn; presses do not wait for it.
                session.Selected(Guid.NewGuid());
                Check(Is(tray.Read(), "selected"), "selection");
                session.Selected(Guid.NewGuid());
                var expected = new List<string>();
                var watch = Stopwatch.StartNew();
                for (var i = 0; i < 10; i++)
                {
                    button(ControllerInput.X, true);
                    button(ControllerInput.X, false);
                    expected.Add("pad X+");
                    expected.Add("pad X-");
                }

                var received = new List<string>();
                while (received.Count < expected.Count)
                {
                    received.Add(text(tray.Read()));
                }

                Check(received.SequenceEqual(expected) && watch.ElapsedMilliseconds < 190,
                    "in order, ahead of the waiting selection: " + watch.ElapsedMilliseconds + " ms " +
                    string.Join(",", received));
                Check(Is(tray.Read(), "selected"), "then the selection");

                button(ControllerInput.Y, true);
                Check(text(tray.Read()) == "pad Y+", "press");
                playnite.Ui.Run(() => session.ControllerLost());
                Check(text(tray.Read()) == "pad Y-", "a lost controller releases");

                tray.Send("{\"type\":\"panel\",\"open\":false}");
                Check(Until(() => !session.PanelOpen), "panel closed");
                button(ControllerInput.A, true);
                button(ControllerInput.A, false);
                Check(tray.Read(300) == null, "nothing after it closes");
                session.Dispose();
            }

            playnite.Ui.Dispose();
        }

        private static void MenuOpen()
        {
            var playnite = new FakePlaynite();
            var name = NewPipe();
            var session = Session(playnite, name, () => ControllerInput.None);
            var id = Guid.NewGuid();
            Action<ControllerInput, bool> button = (input, down) => playnite.Ui.Run(() => session.Button(input,
                down ? ControllerInputState.Pressed : ControllerInputState.Released));
            using (var tray = new FakeTray(name))
            {
                playnite.Ui.Run(session.Start);
                Check(tray.Accept() && Is(tray.Read(), "hello"), "connects");

                // Playnite runs the entry, then reports the press that chose it.
                playnite.Ui.Run(() =>
                {
                    session.OpenFromMenu(id);
                    session.Button(ControllerInput.A, ControllerInputState.Pressed);
                });
                Check(tray.Read(400) == null, "waits while the button is down");
                button(ControllerInput.A, false);
                var open = tray.Read();
                Check(Is(open, "open") && (string)open["id"] == id.ToString(), "opens once it is up");

                // By mouse or keyboard no button is involved.
                playnite.Ui.Run(() => session.OpenFromMenu(id));
                Check(Is(tray.Read(), "open"), "opens without a controller");

                button(ControllerInput.B, true);
                var watch = Stopwatch.StartNew();
                playnite.Ui.Run(() => session.OpenFromMenu(id));
                Check(Is(tray.Read(4000), "open") && watch.ElapsedMilliseconds >= 1900,
                    "a release that never arrives does not block it");
                Check(tray.Read(300) == null, "asked once");
                session.Dispose();
            }

            playnite.Ui.Dispose();
        }

        private static void PluginSurface()
        {
            var playnite = new FakePlaynite { FilesFolder = Folder("plugin") };
            playnite.Ui.Run(() =>
            {
                var plugin = new ControllerSetupPlugin(playnite.Api);
                var game = NewGame("A", @"D:\A");
                var items = plugin.GetGameMenuItems(new GetGameMenuItemsArgs { Games = new List<Game> { game } }).ToList();
                Check(items.Count == 1 && items[0].Description == "LOCApexSetupMenuItem", "menu item");
                items[0].Action(null);
                game.IsInstalled = false;
                Check(!plugin.GetGameMenuItems(new GetGameMenuItemsArgs { Games = new List<Game> { game } }).Any(),
                    "no item for a game that is not installed");
                Check(!plugin.GetGameMenuItems(new GetGameMenuItemsArgs
                {
                    Games = new List<Game> { game, game }
                }).Any(), "no item for several games");

                // Callbacks before start must be harmless.
                plugin.OnLibraryUpdated(new OnLibraryUpdatedEventArgs());
                plugin.OnGameSelected(new OnGameSelectedEventArgs(null, null));

                var settings = (ControllerSetupSettings)plugin.GetSettings(false);
                Check(settings.HoldButton == ControllerInput.None, "off by default");
                Check(settings.Choices.Any(c => c.Button == ControllerInput.None), "off can be chosen");
                Check(plugin.GetSettingsView(false) != null, "settings view loads");
                plugin.Dispose();
            });
            Check(ControllerSetupSettings.Parse("Back") == ControllerInput.Back, "saved button");
            Check(ControllerSetupSettings.Parse("None") == ControllerInput.None, "saved off");
            Check(ControllerSetupSettings.Parse("junk") == ControllerInput.None, "unknown value");
            Check(ControllerSetupSettings.Parse("A") == ControllerInput.None, "button that is not offered");
            Func<string, int, ControllerInput> saved = (button, version) => ControllerSetupSettings.Saved(
                new ControllerSetupOptions { HoldButton = button, Version = version });
            Check(ControllerSetupSettings.Saved(null) == ControllerInput.None, "nothing saved");
            Check(saved("RightStickUp", 0) == ControllerInput.None, "the old default becomes off");
            Check(saved("RightStickUp", 1) == ControllerInput.RightStickUp, "chosen again, it stays");
            Check(saved("Back", 0) == ControllerInput.Back && saved("None", 0) == ControllerInput.None,
                "other choices stay");
            playnite.Ui.Dispose();
        }

        private static void Localisation(string sources)
        {
            var text = File.ReadAllText(Path.Combine(sources, @"Localization\en_US.xaml"));
            var keys = new HashSet<string>(Regex.Matches(text, "x:Key=\"(\\w+)\"").Cast<Match>()
                .Select(m => m.Groups[1].Value));
            var used = Directory.GetFiles(sources, "*.*").Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml"))
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), "LOCApexSetup\\w+").Cast<Match>())
                .Select(m => m.Value).Distinct().Where(k => k != "LOCApexSetupButton");
            foreach (var key in used)
            {
                Check(keys.Contains(key), "missing string " + key);
            }

            var playnite = new FakePlaynite { FilesFolder = Folder("strings") };
            playnite.Ui.Run(() =>
            {
                var plugin = new ControllerSetupPlugin(playnite.Api);
                foreach (var choice in ((ControllerSetupSettings)plugin.GetSettings(false)).Choices)
                {
                    Check(keys.Contains(choice.Label), "missing string " + choice.Label);
                }
            });
            playnite.Ui.Dispose();
        }
    }
}
