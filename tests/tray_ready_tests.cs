using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Reflection;
using System.Threading;

internal static partial class TrayLearningTests
{
    private static void RunReadyTests(string testRoot)
    {
        var wait = EngineSessionManager.TypeSwitchWaitMilliseconds;
        EngineSessionManager.TypeSwitchWaitMilliseconds = 2000;
        try
        {
            TestReadySettingDefaultAndMigration();
            TestReadyHandover();
            TestReadyHandoverChangesType();
            TestReadyHandoverRestarts();
            TestReadyFastStartAndStop();
            TestReadyKeeper();
            TestReadyKeeperFailures();
            TestStreamPadWatcher();
            TestStreamSessionStartsAndStops();
            TestStreamSessionStandsBackForTheApex();
            TestStreamSessionKeepsTheType();
            TestBlockedGames();
            TestRunningGameGetsBlocked();
            TestBlockList(testRoot);
            TestReadyProfileSelection(testRoot);
            TestEmergencyStopKeepsAGamesController();
            TestEmergencyStopOutlivesTheGame(testRoot);
            TestKeptSessionPauses();
            TestStartWithWindows();
            TestBlockWaitsForTheStop();
        }
        finally { EngineSessionManager.TypeSwitchWaitMilliseconds = wait; }
    }

    // A fake engine, a manager on it and what it reported.
    private sealed class ReadyRig : IDisposable
    {
        internal readonly string Discovery = "Local\\ASB.ReadyTest." + Guid.NewGuid().ToString("N");
        internal readonly TraySettings Settings = new TraySettings();
        internal readonly EngineSessionManager Manager;
        internal int Launches;
        internal readonly List<string> Started = new List<string>();
        internal readonly List<string> Stopped = new List<string>();

        internal ReadyRig()
        {
            var executable = Assembly.GetExecutingAssembly().Location;
            Manager = new EngineSessionManager(() => { Interlocked.Increment(ref Launches); return executable; },
                Discovery, () => false);
            Manager.ReadyTitle = "Desktop";
            Manager.KeepsReady = () => Settings.KeepsControllerReady;
            Manager.SessionStarted += (game, profile) => { lock (Started) Started.Add(game); };
            Manager.SessionStopped += reason => { lock (Stopped) Stopped.Add(reason); };
        }

        internal void Ready()
        {
            string error;
            int code;
            Assert(Manager.StartReadySession(Settings, out error, out code), "The ready session did not start: " + error);
        }

        internal bool Game(string title, int slot = 0)
        {
            string error;
            int code;
            return Manager.StartSessionForKey(null, title, "standard", Settings, slot, null, out error, out code);
        }

        internal string Token { get { return BridgeSession.ReadActiveSession(Discovery).Token; } }

        public void Dispose() { Manager.StopSession("test"); Manager.Dispose(); }
    }

    private static void TestReadySettingDefaultAndMigration()
    {
        var path = Path.Combine(DataFolder.Root, "tray_settings.json");
        var before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            Directory.CreateDirectory(DataFolder.Root);
            Assert(new TraySettings().KeepControllerReady, "Keeping the controller ready is not on by default.");
            File.WriteAllText(path, "{\"AutoDetectGames\":true,\"ExcludedGames\":[\"alphagame\"]}");
            var old = TraySettings.Load();
            Assert(old.KeepControllerReady && old.IsGameExcluded("alphagame"),
                "An older settings file did not get the switch on.");
            old.KeepControllerReady = false;
            old.ReadyForThisRun = true;
            Assert(old.KeepsControllerReady && old.TrySave(), "The start argument did not keep the controller ready.");
            var again = TraySettings.Load();
            Assert(!again.KeepControllerReady && !again.ReadyForThisRun && !again.KeepsControllerReady,
                "The switch was not saved, or the start argument was.");
        }
        finally
        {
            if (before != null) File.WriteAllBytes(path, before);
            else File.Delete(path);
        }
    }

    private static void TestReadyHandover()
    {
        using (var rig = new ReadyRig())
        {
            rig.Ready();
            var token = rig.Token;
            Assert(rig.Manager.IsReadySession && rig.Manager.ActiveGameTitle == "Desktop" && rig.Launches == 1,
                "No ready session.");
            for (int round = 0; round < 3; round++)
            {
                Assert(rig.Game("Alpha Game") && !rig.Manager.IsReadySession &&
                       rig.Manager.ActiveGameTitle == "Alpha Game" && rig.Started.Last() == "Alpha Game",
                    "The game did not take the session.");
                // Turning the switch or presence off must not stop a game's session.
                rig.Manager.StopReadySession("test");
                Assert(rig.Manager.IsSessionActive, "A game's session was stopped as the ready one.");
                rig.Manager.EndGameSession("Game closed", rig.Settings);
                Assert(rig.Manager.IsReadySession && rig.Manager.ActiveGameTitle == "Desktop" &&
                       rig.Stopped.Count == round + 1, "The session did not go back.");
            }
            Assert(rig.Launches == 1 && rig.Token == token, "A handover restarted the engine.");

            rig.Settings.KeepControllerReady = false;
            Assert(rig.Game("Alpha Game"), "The game did not take the session.");
            rig.Manager.EndGameSession("Game closed", rig.Settings);
            Assert(!rig.Manager.IsSessionActive, "The session stayed with the switch off.");
        }
    }

    private static void TestReadyHandoverChangesType()
    {
        using (var rig = new ReadyRig())
        {
            rig.Settings.SetControllerType("alphagame", "Alpha Game", "Xbox");
            var notices = new List<ControllerTypeNotice>();
            rig.Manager.ControllerTypeNotified += notice => { lock (notices) notices.Add(notice); };
            rig.Ready();
            using (var mapping = MemoryMappedFile.CreateNew(SessionTuningClient.MappingName(rig.Token), 128))
            using (var view = mapping.CreateViewAccessor(0, 128))
            using (var done = new ManualResetEvent(false))
            {
                view.Write(0, 0x54425341u);
                view.Write(4, 1u);
                view.Write(92, 1u);
                view.Write(40, 2u);
                var requests = new List<uint>();
                var engine = new Thread(() =>
                {
                    while (!done.WaitOne(20))
                    {
                        var wanted = view.ReadUInt32(88);
                        if (wanted == 0 || wanted == view.ReadUInt32(92)) continue;
                        requests.Add(wanted);
                        view.Write(92, wanted);
                        view.Write(100, 1u);
                        view.Write(96, (uint)requests.Count);
                    }
                });
                engine.Start();
                try
                {
                    Assert(rig.Game("Alpha Game") && view.ReadUInt32(92) == 3u,
                        "The game started before the controller had its type.");
                    rig.Manager.EndGameSession("Game closed", rig.Settings);
                    Assert(view.ReadUInt32(92) == 1u, "The default type did not come back.");
                    rig.Manager.PollControllerType();
                    Assert(rig.Launches == 1 && rig.Manager.IsReadySession && requests.SequenceEqual(new uint[] { 3, 1 }),
                        "A type change restarted the engine.");
                    Assert(notices.Count == 0, "A handover announced its type change.");
                }
                finally
                {
                    done.Set();
                    engine.Join();
                }
            }
        }
    }

    private static void TestReadyHandoverRestarts()
    {
        using (var rig = new ReadyRig())
        {
            rig.Ready();
            var token = rig.Token;
            Assert(rig.Game("Alpha Game", 2) && rig.Launches == 2 && rig.Token != token && !rig.Manager.IsReadySession,
                "A game with its own onboard slot did not restart the engine.");
            rig.Manager.EndGameSession("Game closed", rig.Settings);
            Assert(!rig.Manager.IsSessionActive, "The slot was not given back.");

            rig.Ready();
            rig.Settings.Apex6Rate2kHz = !rig.Settings.Apex6Rate2kHz;
            Assert(rig.Game("Alpha Game") && rig.Launches == 4, "A launch setting did not restart the engine.");
        }
    }

    private static void TestReadyFastStartAndStop()
    {
        using (var rig = new ReadyRig())
        {
            // A game arriving while the ready session is still starting.
            var starting = new Thread(() =>
            {
                string error;
                int code;
                rig.Manager.StartReadySession(rig.Settings, out error, out code);
            });
            starting.Start();
            WaitUntil(() => rig.Launches == 1, TimeSpan.FromSeconds(5), "The start did not begin.");
            Assert(rig.Game("Alpha Game"), "A game during the start was refused.");
            starting.Join();
            Assert(rig.Launches == 1 && rig.Manager.ActiveGameTitle == "Alpha Game" && !rig.Manager.IsReadySession,
                "The game did not get the starting session.");
            rig.Manager.EndGameSession("Game closed", rig.Settings);
            Assert(rig.Game("Alpha Game"), "A second start failed.");
            rig.Manager.EndGameSession("Game closed", rig.Settings);
            rig.Manager.StopReadySession("test");
            Assert(!rig.Manager.IsSessionActive && rig.Launches == 1, "The ready session did not stop.");

            // Stopped while starting.
            var second = new Thread(() =>
            {
                string error;
                int code;
                rig.Manager.StartReadySession(rig.Settings, out error, out code);
            });
            second.Start();
            WaitUntil(() => rig.Launches == 2, TimeSpan.FromSeconds(5), "The start did not begin.");
            rig.Manager.StopReadySession("test");
            second.Join();
            WaitUntil(() => !rig.Manager.IsSessionActive && !rig.Manager.IsBusy, TimeSpan.FromSeconds(10),
                "A stop during the start was lost.");
        }
    }

    private static void TestStreamPadWatcher()
    {
        var pads = new List<StreamPadNode> { new StreamPadNode { InstanceId = "old", Arrival = 1 } };
        bool host = false;
        var watcher = new StreamPadWatcher(() => pads.ToList(), () => host);
        Assert(watcher.Current() == null, "A pad that was there before was taken.");
        pads.Add(new StreamPadNode { InstanceId = "deck", Arrival = 2 });
        Assert(watcher.Current() == null, "Taken with no streaming host running.");
        host = true;
        Assert(watcher.Current() == "deck", "The new pad was not taken.");
        pads.Add(new StreamPadNode { InstanceId = "second", Arrival = 3 });
        Assert(watcher.Current() == "deck", "The chosen pad changed while it stayed.");
        pads.RemoveAll(pad => pad.InstanceId != "old");
        Assert(watcher.Current() == null, "A pad that left is still chosen.");
        // The earlier one, gone and back, is a new arrival.
        pads[0] = new StreamPadNode { InstanceId = "old", Arrival = 4 };
        Assert(watcher.Current() == "old", "A returned pad was not taken.");
    }

    private static ReadyKeeper StreamKeeper(ReadyRig rig, Func<bool> apex, Func<string> pad,
        Func<DateTime> clock = null)
    {
        rig.Settings.SteamDeckSupport = true;
        var keeper = new ReadyKeeper(rig.Settings, rig.Manager, apex, "Desktop", clock);
        keeper.StreamPad = pad;
        return keeper;
    }

    private static void TestStreamSessionStartsAndStops()
    {
        using (var rig = new ReadyRig())
        {
            var now = DateTime.UtcNow;
            string pad = null;
            var started = new List<string>();
            rig.Manager.LogMessage += line => { lock (started) if (line.StartsWith("Starting bridge:")) started.Add(line); };
            // A stream starts a session whether or not the APEX one is kept ready.
            rig.Settings.KeepControllerReady = false;
            using (var keeper = StreamKeeper(rig, () => false, () => pad, () => now))
            {
                rig.Settings.SteamDeckSupport = false;
                pad = "USB\\deck";
                keeper.Tick();
                Assert(rig.Launches == 0, "Started with the support off.");
                rig.Settings.SteamDeckSupport = true;
                keeper.Tick();
                Assert(rig.Manager.IsReadySession && rig.Manager.IsStreamSession &&
                       rig.Manager.ActiveController == "Steam Deck", "No stream session.");
                Assert(started.Single().Contains("bridge-stream --pad \"USB\\deck\" --controller-type xbox"),
                    "The engine was not started as a stream session: " + started.Single());

                // A short drop keeps the session.
                pad = null;
                keeper.Tick();
                now = now.AddSeconds(4);
                keeper.Tick();
                keeper.Tick();
                Assert(rig.Manager.IsStreamSession && rig.Launches == 1, "A short drop ended the session.");
                pad = "USB\\deck";
                keeper.Tick();
                pad = null;
                keeper.Tick();
                now = now.AddSeconds(7);
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive, "The session outlived the stream.");
                keeper.Tick();
                Assert(rig.Launches == 1, "Started again without a stream.");

                pad = "USB\\deck";
                keeper.Tick();
                Assert(rig.Manager.IsStreamSession && rig.Launches == 2, "Not started again on return.");
                rig.Settings.SteamDeckSupport = false;
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive, "Turning the support off did not end the session.");
            }
        }
    }

    private static void TestStreamSessionStandsBackForTheApex()
    {
        using (var rig = new ReadyRig())
        {
            bool apex = true;
            var started = new List<string>();
            rig.Manager.LogMessage += line => { lock (started) if (line.StartsWith("Starting bridge:")) started.Add(line); };
            using (var keeper = StreamKeeper(rig, () => apex, () => "USB\\deck"))
            {
                // Both there: the APEX's session, as without the Deck.
                keeper.Tick();
                Assert(rig.Manager.IsReadySession && !rig.Manager.IsStreamSession &&
                       started.Last().Contains("bridge-triggers"), "The APEX did not go first.");
                rig.Manager.StopSession("test");
                apex = false;
                keeper.Tick();
                Assert(rig.Manager.IsStreamSession, "No stream session without the APEX.");
                // A game takes the session; the APEX returning waits until it ends.
                Assert(rig.Game("Alpha Game", 2) && rig.Launches == 2, "The game did not take the stream session.");
                apex = true;
                keeper.Tick();
                Assert(rig.Manager.IsStreamSession && !rig.Manager.IsReadySession && rig.Launches == 2,
                    "Handed over while a game ran.");
                rig.Manager.EndGameSession("Game closed", rig.Settings);
                Assert(!rig.Manager.IsSessionActive, "The stream session stayed beside the APEX.");
                keeper.Tick();
                Assert(rig.Manager.IsReadySession && !rig.Manager.IsStreamSession && rig.Launches == 3,
                    "The APEX did not take over.");
            }
        }
    }

    private static void TestStreamSessionKeepsTheType()
    {
        using (var rig = new ReadyRig())
        {
            rig.Settings.SetControllerType("alphagame", "Alpha Game", "DualShock4");
            using (var keeper = StreamKeeper(rig, () => false, () => "USB\\deck"))
            {
                keeper.Tick();
                var before = rig.Manager.AppliedControllerType;
                Assert(rig.Game("Alpha Game"), "The game did not take the session.");
                rig.Manager.PollControllerType();
                Assert(rig.Manager.AppliedControllerType == before, "The type changed while a game runs.");
                Assert(rig.Settings.GetControllerType("alphagame") == "DualShock4", "The saved choice changed.");
            }
        }
        Assert(EngineSessionManager.BuildStreamArguments("p", "DualSense", new TraySettings(), null)
                   .Contains("--controller-type xbox") &&
               EngineSessionManager.BuildStreamArguments("p", "DualShock4", new TraySettings(), null)
                   .Contains("--controller-type ds4"), "The stream type rule is wrong.");
    }

    private static void TestReadyKeeper()
    {
        using (var rig = new ReadyRig())
        {
            bool present = false, blocked = false;
            using (var keeper = new ReadyKeeper(rig.Settings, rig.Manager, () => present, "Desktop"))
            {
                keeper.Blocked = () => blocked;
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive && rig.Launches == 0, "Started without a controller.");
                present = true;
                keeper.Tick();
                Assert(rig.Manager.IsReadySession, "Not started when the controller appeared.");

                rig.Settings.KeepControllerReady = false;
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive, "The switch did not stop the session.");
                rig.Settings.KeepControllerReady = true;
                keeper.Tick();
                Assert(rig.Manager.IsReadySession, "The switch did not start the session.");

                blocked = true;
                keeper.Tick();
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive, "A blocked game did not stop the session.");
                blocked = false;
                keeper.Tick();
                Assert(rig.Manager.IsReadySession, "Not resumed after the blocked game.");

                rig.Manager.HoldForEmergencyStop();
                keeper.Tick();
                keeper.Tick();
                Assert(!rig.Manager.IsSessionActive && rig.Manager.HeldByEmergencyStop && !rig.Game("Alpha Game"),
                    "Something started after the emergency stop.");
                rig.Manager.ReleaseHold();
                keeper.Tick();
                Assert(rig.Manager.IsReadySession, "Not resumed after the user asked.");
                rig.Manager.StopSession("test");

                var launches = rig.Launches;
                rig.Settings.ForcedProfile = "standard";
                keeper.Tick();
                Assert(rig.Launches == launches, "Started during a prepared launch.");
                rig.Settings.ForcedProfile = "none";
                keeper.DetectionReady = () => false;
                keeper.Tick();
                Assert(rig.Launches == launches, "Started before detection had looked.");
            }
        }
    }

    private static void TestReadyKeeperFailures()
    {
        using (var rig = new ReadyRig())
        {
            var now = new DateTime(2026, 1, 1);
            var paused = new List<string>();
            using (var keeper = new ReadyKeeper(rig.Settings, rig.Manager, () => true, "Desktop", () => now))
            {
                keeper.Paused += paused.Add;
                try
                {
                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_FAILURE", "11|Isolation impossible (test).");
                    keeper.Tick();
                    keeper.Tick();
                    Assert(rig.Launches == 1, "A failed start was retried at once.");
                    for (int i = 0; i < 20; i++)
                    {
                        now = now.AddSeconds(30);
                        keeper.Tick();
                    }
                    var attempts = rig.Launches;
                    Assert(attempts == 2 && paused.Count == 1,
                        "Failures did not back off, or were announced " + paused.Count + " times.");
                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_FAILURE", null);
                    // Sleep and resume, or the user asking.
                    keeper.Reset();
                    keeper.Tick();
                    Assert(rig.Manager.IsReadySession && rig.Launches == attempts + 1, "No start after a reset.");
                    rig.Manager.StopSession("test");

                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_RUNTIME_FAILURE", "11|The engine crashed (test).");
                    keeper.Tick();
                    WaitUntil(() => !rig.Manager.IsSessionActive, TimeSpan.FromSeconds(10), "The crash was not seen.");
                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_RUNTIME_FAILURE", null);
                    var launches = rig.Launches;
                    keeper.Tick();
                    Assert(rig.Launches == launches && !rig.Manager.Recovery.Pending,
                        "A crashed ready session was restarted at once, or offered for recovery.");
                    now = now.AddMinutes(10);
                    keeper.Tick();
                    Assert(rig.Manager.IsReadySession, "A crashed ready session did not come back.");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_FAILURE", null);
                    Environment.SetEnvironmentVariable("ASB_TEST_FAKE_RUNTIME_FAILURE", null);
                }
            }
        }
    }

    private static void TestEmergencyStopKeepsAGamesController()
    {
        using (var rig = new ReadyRig())
        {
            rig.Ready();
            Assert(rig.Game("Alpha Game"), "No game.");
            var token = rig.Token;
            rig.Manager.HoldForEmergencyStop();
            Assert(rig.Manager.IsSessionActive && !rig.Manager.HeldByEmergencyStop && rig.Token == token,
                "An emergency stop in a game took its controller away.");
            rig.Manager.EndGameSession("Game closed", rig.Settings);
            Assert(rig.Manager.IsReadySession && rig.Token == token, "The session did not go back.");

            // In the middle of a handover: the controller is changing type for the game.
            rig.Settings.SetControllerType("alphagame", "Alpha Game", "Xbox");
            using (var mapping = MemoryMappedFile.CreateNew(SessionTuningClient.MappingName(token), 128))
            using (var view = mapping.CreateViewAccessor(0, 128))
            {
                view.Write(0, 0x54425341u);
                view.Write(4, 1u);
                view.Write(92, 1u);
                view.Write(40, 2u);
                var engine = new Thread(() =>
                {
                    var limit = DateTime.UtcNow.AddSeconds(5);
                    while (view.ReadUInt32(88) != 3u && DateTime.UtcNow < limit) Thread.Sleep(10);
                    rig.Manager.HoldForEmergencyStop();
                    view.Write(92, 3u);
                    view.Write(96, 1u);
                });
                engine.Start();
                Assert(rig.Game("Alpha Game"), "No handover.");
                engine.Join();
                Assert(rig.Manager.IsSessionActive && !rig.Manager.HeldByEmergencyStop && rig.Launches == 1 &&
                       rig.Manager.ActiveGameTitle == "Alpha Game", "A stop during the handover unplugged.");
            }
        }
    }

    private static void TestEmergencyStopOutlivesTheGame(string testRoot)
    {
        var settings = new TraySettings();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(testRoot, "stop-profiles")), () => true);
        toolset.Defaults = NoDefaults;
        foreach (var key in new[] { RemapProfile.GlobalKey, "alphagame" })
        {
            var profile = toolset.Read(key);
            profile.Mappings.Clear();
            profile.Mappings.Add(Map("M1", "single", key == "alphagame" ? "key:41" : "key:42"));
            Assert(toolset.Apply(key, profile).Success, "Save failed.");
        }
        using (var engine = new FakeEngine())
        {
            SessionEndpoint endpoint = new SessionEndpoint { Token = "a", ProcessId = 1, AppKey = "alphagame" };
            var keep = true;
            var changes = new List<bool>();
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(new FakePlatform(), a => false), work => work());
            coordinator.KeepStop = () => keep;
            coordinator.StoppedChanged += value => { lock (changes) changes.Add(value); };
            try
            {
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1", "No connection.");
                engine.NextProfile();
                coordinator.EmergencyStop();
                Assert(engine.Next() == "STOP" && coordinator.IsStopped, "Not stopped.");

                // Back to the kept session on the same engine.
                endpoint = new SessionEndpoint { Token = "a", ProcessId = 1, AppKey = RemapProfile.GlobalKey, Ready = true };
                coordinator.SessionChanged();
                engine.Quiet();
                Assert(coordinator.IsStopped, "The stop ended with the game.");

                // The engine had to be restarted: the new one is stopped too.
                endpoint = null;
                coordinator.SessionChanged();
                Assert(coordinator.IsStopped, "The stop ended with the engine.");
                engine.Stopped = false;
                endpoint = new SessionEndpoint { Token = "b", ProcessId = 2, AppKey = RemapProfile.GlobalKey, Ready = true };
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1" && engine.Next() == "STOP", "A new engine was not stopped.");
                engine.Quiet();
                coordinator.Resume();
                Assert(engine.Next() == "RESUME", "No resume.");
                engine.NextProfile();
                Assert(!coordinator.IsStopped && changes.SequenceEqual(new[] { true, false }), "Not resumed.");

                // Resumed between two sessions.
                coordinator.EmergencyStop();
                Assert(engine.Next() == "STOP", "Not stopped again.");
                endpoint = null;
                coordinator.SessionChanged();
                coordinator.Resume();
                Assert(!coordinator.IsStopped, "Resume without a session did nothing.");

                // The kept session is off: a stop ends with its session, as before.
                engine.Stopped = false;
                endpoint = new SessionEndpoint { Token = "c", ProcessId = 3, AppKey = "alphagame" };
                coordinator.SessionChanged();
                Assert(engine.Next() == "HELLO 1", "No connection.");
                engine.NextProfile();
                coordinator.EmergencyStop();
                keep = false;
                endpoint = null;
                coordinator.SessionChanged();
                Assert(!coordinator.IsStopped, "The stop was kept.");
            }
            finally { coordinator.Dispose(); }
        }
    }

    private static void TestKeptSessionPauses()
    {
        using (var rig = new ReadyRig())
        using (var keeper = new ReadyKeeper(rig.Settings, rig.Manager, () => true, "Desktop"))
        {
            keeper.Tick();
            keeper.Tick();
            keeper.Tick();
            Assert(rig.Manager.IsReadySession && rig.Launches == 1, "Unchanged settings restarted the session.");

            var first = keeper.Suspend();
            var second = keeper.Suspend();
            Assert(first.Stopped.Wait(10000) && !rig.Manager.IsSessionActive, "The window did not pause the session.");
            first.Dispose();
            first.Dispose();
            keeper.Tick();
            Assert(!rig.Manager.IsSessionActive, "Started while a window still needs the controller.");
            second.Dispose();
            keeper.Tick();
            Assert(rig.Manager.IsReadySession, "Not back after the windows closed.");

            // A game keeps its session, and there is none to go back to while paused.
            Assert(rig.Game("Alpha Game"), "No game.");
            using (var during = keeper.Suspend())
            {
                Assert(during.Stopped.Wait(10000), "No pause.");
                keeper.Tick();
                Assert(rig.Manager.IsSessionActive && rig.Manager.ActiveGameTitle == "Alpha Game",
                    "A window stopped a game's session.");
                rig.Manager.EndGameSession("Game closed", rig.Settings);
                Assert(!rig.Manager.IsSessionActive, "The session was kept behind a paused window.");
            }
            keeper.Tick();
            Assert(rig.Manager.IsReadySession, "Not back.");

            // A changed launch setting restarts the kept session once it has settled.
            var launches = rig.Launches;
            rig.Settings.Apex6Rate2kHz = !rig.Settings.Apex6Rate2kHz;
            keeper.Tick();
            Assert(rig.Launches == launches, "Restarted while the setting may still be changing.");
            keeper.Tick();
            keeper.Tick();
            keeper.Tick();
            Assert(rig.Launches == launches + 1 && rig.Manager.IsReadySession, "The new setting was not applied.");
        }
    }

    private sealed class FakeStartupStore : IStartupStore
    {
        internal string Command;
        internal byte[] Approval;
        internal bool Broken;

        public string ReadCommand()
        {
            if (Broken) throw new UnauthorizedAccessException("test");
            return Command;
        }

        public void WriteCommand(string command) { ReadCommand(); Command = command; }
        public void DeleteCommand() { ReadCommand(); Command = null; }
        public byte[] ReadApproval() { return Approval; }
        public void DeleteApproval() { Approval = null; }
    }

    private static void TestStartWithWindows()
    {
        var store = new FakeStartupStore();
        var startup = new StartWithWindows(store, @"C:\Program Files\App\Tray.exe");
        Assert(StartWithWindows.Current == null && startup.Read() == StartupState.Off, "Not off by default.");
        Assert(startup.Set(true) && store.Command == "\"C:\\Program Files\\App\\Tray.exe\"" &&
               startup.Read() == StartupState.On, "Not written with a quoted path.");
        store.Approval = new byte[] { 3, 0, 0, 0 };
        Assert(startup.Read() == StartupState.DisabledByWindows, "Windows' own disable was not shown.");
        store.Approval = new byte[] { 2, 0, 0, 0 };
        Assert(startup.Read() == StartupState.On, "Enabled in Windows.");
        store.Approval = new byte[] { 3 };
        Assert(startup.Set(true) && startup.Read() == StartupState.On, "Turning it on did not lift the disable.");
        Assert(startup.Set(false) && store.Command == null && startup.Read() == StartupState.Off, "Not removed.");
        store.Broken = true;
        Assert(!startup.Set(true) && startup.Read() == null, "A refused change was not reported.");
    }

    private static void TestBlockWaitsForTheStop()
    {
        using (var rig = new ReadyRig())
        {
            rig.Settings.SetGameExcludedAliases("alphagame", "Alpha Game", true);
            var catalog = CreateGameList();
            SupportedGame alpha;
            Assert(catalog.TryFindExactGame("alphagame", out alpha), "No catalogue game.");
            using (var monitor = new ProcessMonitorService(catalog, rig.Manager, null, rig.Settings, false))
            {
                // Playnite starts a blocked game while the kept session is still starting.
                var starting = new Thread(() =>
                {
                    string error;
                    int code;
                    rig.Manager.StartReadySession(rig.Settings, out error, out code);
                });
                starting.Start();
                WaitUntil(() => rig.Launches == 1, TimeSpan.FromSeconds(5), "The start did not begin.");
                monitor.LibraryGameRunning("library-2", alpha, @"C:\Fake\Alpha Game", 0);
                monitor.WaitForBlockStop(10000);
                Assert(!rig.Manager.IsSessionActive && !rig.Manager.IsBusy, "Answered before the bridge was gone.");
                starting.Join();
            }
        }
    }

    private const string BlockedAlphaPath = @"C:\Fake\Alpha Game\Alpha.exe";

    private static void TestBlockedGames()
    {
        using (var rig = new ReadyRig())
        {
            rig.Settings.SetGameExecutable("alphagame", BlockedAlphaPath);
            rig.Settings.SetGameExcludedAliases("alphagame", "Alpha Game", true);
            var catalog = CreateGameList();
            SupportedGame alpha;
            Assert(catalog.TryFindExactGame("alphagame", out alpha), "No catalogue game.");
            using (var monitor = new ProcessMonitorService(catalog, rig.Manager, null, rig.Settings, false))
            {
                var now = new DateTime(2026, 1, 1);
                monitor.retryClock = () => now;
                var alive = true;
                monitor.livenessSource = (uint id, long expected, out long ticks) =>
                {
                    ticks = 1000;
                    return alive ? ProcessLivenessState.Alive : ProcessLivenessState.Exited;
                };
                var changes = new List<bool>();
                monitor.BlockedChanged += changes.Add;
                var check = typeof(ProcessMonitorService).GetMethod("CheckCandidateProcess",
                    BindingFlags.Instance | BindingFlags.NonPublic);

                rig.Ready();
                check.Invoke(monitor, new object[] { 8701u, "Alpha.exe", BlockedAlphaPath, 0L, null, "poll", false });
                Assert(monitor.HasBlockers && !rig.Manager.IsSessionActive && changes.SequenceEqual(new[] { true }),
                    "A blocked program did not stop the session.");
                string error;
                int code;
                Assert(!rig.Manager.StartReadySession(rig.Settings, out error, out code) &&
                       error == "Loc_ErrGameBlocked" && !rig.Game("Beta Game"),
                    "Something started while a blocked game ran.");

                alive = false;
                monitor.UpdateBlockers();
                Assert(monitor.HasBlockers, "Resumed before a launcher could hand over.");
                now += ProcessMonitorService.BlockedResumeDelay;
                monitor.UpdateBlockers();
                Assert(!monitor.HasBlockers && changes.SequenceEqual(new[] { true, false }), "Did not resume.");

                // Playnite says so before the game has a process.
                rig.Ready();
                monitor.LibraryGameRunning("library-1", alpha, @"C:\Fake\Alpha Game", 0);
                Assert(monitor.HasBlockers && !rig.Manager.IsSessionActive, "A library start did not block.");
                now += TimeSpan.FromHours(1);
                monitor.UpdateBlockers();
                Assert(monitor.HasBlockers, "A library block ended on its own.");
                monitor.LibraryGameStopped("library-1");
                now += ProcessMonitorService.BlockedResumeDelay;
                monitor.UpdateBlockers();
                Assert(!monitor.HasBlockers, "Still blocked after the library game closed.");

                // Unblocked by the user while it runs.
                alive = true;
                check.Invoke(monitor, new object[] { 8702u, "Alpha.exe", BlockedAlphaPath, 0L, null, "poll", false });
                rig.Settings.SetGameExcludedAliases("alphagame", "Alpha Game", false);
                monitor.UpdateBlockers();
                Assert(!monitor.HasBlockers, "Unblocking a running game did nothing.");
            }
        }
    }

    private static void TestRunningGameGetsBlocked()
    {
        using (var rig = new ReadyRig())
        {
            rig.Settings.SetGameExecutable("alphagame", BlockedAlphaPath);
            using (var monitor = new ProcessMonitorService(CreateGameList(), rig.Manager, null, rig.Settings, false))
            {
                monitor.livenessSource = (uint id, long expected, out long ticks) =>
                {
                    ticks = 1000;
                    return ProcessLivenessState.Alive;
                };
                var check = typeof(ProcessMonitorService).GetMethod("CheckCandidateProcess",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                rig.Ready();
                check.Invoke(monitor, new object[] { 8703u, "Alpha.exe", BlockedAlphaPath, 0L, null, "poll", false });
                Assert(rig.Manager.ActiveGameTitle == "Alpha Game" && rig.Launches == 1,
                    "Detection did not take over the ready session.");
                rig.Settings.SetGameExcludedAliases("alphagame", "Alpha Game", true);
                monitor.UpdateBlockers();
                Assert(monitor.HasBlockers && !rig.Manager.IsSessionActive, "Blocking the running game kept its session.");
            }
        }
    }

    private static void TestBlockList(string testRoot)
    {
        var settings = new TraySettings();
        var catalog = CreateGameList();
        var folder = Path.Combine(testRoot, "blocklist");
        Directory.CreateDirectory(folder);
        var program = Path.Combine(folder, "Shooter.exe");
        File.WriteAllText(program, "");
        var list = new BlockList(settings, () => catalog.GetAllGames());
        settings.SetGameExcludedAliases("alphagame", "Alpha Game", true);
        var error = list.AddProgram(program);
        Assert(error == null, "A program could not be blocked: " + error);
        var entries = list.Entries();
        Assert(entries.Select(e => e.Name).SequenceEqual(new[] { "Alpha Game", "Shooter" }),
            "The list does not show one line per game: " + string.Join(", ", entries.Select(e => e.Name)));
        CustomGame added;
        Assert(settings.TryGetCustomGame(program, out added) &&
               GameActivationPolicy.BlocksBridge(added, settings, null, null, null), "The program is not blocked.");
        foreach (var entry in entries) Assert(list.Remove(entry), "Removing was not saved.");
        Assert(list.Entries().Count == 0 && !GameActivationPolicy.BlocksBridge(added, settings, null, null, null),
            "Removing did not unblock.");
        // A game that only does not start the bridge is not one to stay away from.
        SaveCustom(settings, added.Normalized, "Shooter", false, program);
        Assert(settings.TryGetCustomGame(program, out added) && !added.StartBridge, "The entry was not saved.");
        Assert(!GameActivationPolicy.BlocksBridge(added, settings, null, null, null),
            "\"Use the bridge: off\" counted as a block.");
    }

    private static void TestReadyProfileSelection(string testRoot)
    {
        var settings = new TraySettings();
        var launcher = SaveCustom(settings, null, "Playnite", false, @"C:\Fake\Playnite\Playnite.DesktopApp.exe");
        settings.SetDefaultCustomApp(launcher, true);
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(testRoot, "ready-profiles")), () => true);
        toolset.Defaults = NoDefaults;
        foreach (var key in new[] { "alphagame", launcher })
        {
            var profile = toolset.Read(key);
            profile.Mappings.Clear();
            profile.Mappings.Add(Map("M1", "single", "key:41"));
            Assert(toolset.Apply(key, profile).Success, "Save failed.");
        }
        using (var engine = new FakeEngine())
        {
            var endpoint = new SessionEndpoint
            { Token = "r", ProcessId = 1, AppKey = RemapProfile.GlobalKey, Ready = true };
            var coordinator = new RemappingCoordinator(toolset, settings, () => endpoint,
                e => new MappingChannel(engine.Name, () => false, new FakeReleaser()),
                new ActionRunner(new FakePlatform(), a => false), work => work());
            try
            {
                coordinator.SessionChanged();
                Assert(coordinator.ActiveAppKey == RemapProfile.GlobalKey, "The desktop did not get the global profile.");
                Func<string, ForegroundTarget> front = key => ForegroundTarget.From(
                    new CustomGame(key, new CustomApp { Name = key, Executables = new List<string> { @"C:\Fake\x.exe" } }));
                coordinator.SetForeground(front("alphagame"));
                Assert(coordinator.ActiveAppKey == "alphagame", "An app's profile did not follow it.");
                coordinator.SetForeground(front("unknownapp"));
                Assert(coordinator.ActiveAppKey == RemapProfile.GlobalKey, "An unknown app did not get the global profile.");
                SupportedGame entry = settings.GetCustomGames().First(g => g.Normalized == launcher);
                coordinator.SetForeground(ForegroundTarget.Default(entry));
                Assert(coordinator.ActiveAppKey == RemapProfile.GlobalKey,
                    "The default entry's profile was used for an unknown app.");
                coordinator.SetForeground(ForegroundTarget.From(entry));
                Assert(coordinator.ActiveAppKey == launcher, "The default entry in front did not get its profile.");
            }
            finally { coordinator.Dispose(); }
        }
    }
}
