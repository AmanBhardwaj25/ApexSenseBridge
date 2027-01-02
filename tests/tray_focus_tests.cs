using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// "Open or focus an app" and the Playnite shortcut. The processes, windows and
// the clock are made up: nothing is started and no window is touched.
internal static partial class TrayLearningTests
{
    private const string FocusExe = @"C:\Apps\Tool\tool.exe";

    private sealed class FakeDesktop : IAppDesktop
    {
        internal readonly List<AppProcess> Running = new List<AppProcess>();
        internal readonly List<AppWindow> Open = new List<AppWindow>();
        internal readonly List<string> Calls = new List<string>();
        private readonly List<KeyValuePair<long, Action>> later = new List<KeyValuePair<long, Action>>();
        internal IntPtr Front;
        // The first attempt that works; 9 never does.
        internal int Allowed;
        internal long Clock = 100000, LastInput;
        internal string Link, Playnite;
        private int next = 100;

        public int Session { get { return 1; } }
        public string User { get { return "me"; } }
        public IList<AppProcess> Processes() { return Running.ToList(); }
        public IList<AppWindow> Windows() { return Open.ToList(); }
        public IntPtr Foreground() { return Front; }
        public int ProcessOf(IntPtr window)
        {
            var found = Open.FirstOrDefault(w => w.Handle == window || w.Popup == window);
            return found != null ? found.ProcessId : 0;
        }
        public bool IsMinimised(IntPtr window) { return Open.Any(w => w.Handle == window && w.Minimised); }
        public void Restore(IntPtr window)
        {
            Calls.Add("restore");
            Open.First(w => w.Handle == window).Minimised = false;
        }
        public void Activate(IntPtr window, int attempt)
        {
            Calls.Add("activate " + window.ToInt64() + " " + attempt);
            if (attempt >= Allowed) Front = window;
        }
        public bool InputSince(long time) { return LastInput > time; }
        public string ShortcutTarget(string path) { return Link; }
        public string PlayniteFullscreen() { return Playnite; }
        public long Now { get { return Clock; } }
        public void Sleep(int milliseconds)
        {
            Clock += milliseconds;
            foreach (var due in later.Where(l => l.Key <= Clock).ToList())
            {
                later.Remove(due);
                due.Value();
            }
        }

        internal void After(int milliseconds, Action action)
        {
            later.Add(new KeyValuePair<long, Action>(Clock + milliseconds, action));
        }
        internal AppProcess Process(string path, int parent = 0, int session = 1, string user = "me")
        {
            var process = new AppProcess { Id = next++, Path = path, Parent = parent, Session = session, User = user };
            Running.Add(process);
            return process;
        }
        internal AppWindow Window(AppProcess process, string title = "Window", long area = 1000)
        {
            var window = new AppWindow
            {
                Handle = new IntPtr(next++), ProcessId = process.Id, Visible = true, Title = title, Area = area
            };
            Open.Add(window);
            return window;
        }
    }

    private sealed class FocusCase
    {
        internal readonly FakeDesktop Desktop = new FakeDesktop();
        internal readonly FakePlatform Platform = new FakePlatform();
        internal readonly ActionRunner Runner;
        internal readonly AppWindow Other;
        internal TrayAction Action = new TrayAction
        { Type = "launch", Path = FocusExe, OpenOrFocus = true, FocusIfRunning = true };
        internal string Error;

        internal FocusCase()
        {
            Runner = new ActionRunner(Platform, a => true) { Focus = new AppFocus(Desktop) };
            Other = Desktop.Window(Desktop.Process(@"C:\Games\Game\game.exe"), "Game");
            Desktop.Front = Other.Handle;
        }

        internal bool Run() { return Runner.Run(Action, out Error); }
        internal bool Started { get { return Platform.Calls.Any(c => c.StartsWith("start ")); } }
        internal int Starts { get { return Platform.Calls.Count(c => c.StartsWith("start ")); } }
        internal bool IsFront(AppWindow window) { return Desktop.Front == window.Handle; }
        // Its window appears this long after the start.
        internal void Appears(int milliseconds, string path = FocusExe, string title = "Window")
        {
            Platform.Started = s => Desktop.After(milliseconds, () => Desktop.Window(Desktop.Process(path), title));
        }
        internal AppWindow Shown(string title = "Window")
        {
            return Desktop.Open.FirstOrDefault(w => w.Title == title);
        }
    }

    private static void TestOpenOrFocus()
    {
        var c = new FocusCase();
        var window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        c.Desktop.Front = window.Handle;
        Assert(c.Run() && c.Desktop.Calls.Count == 0 && !c.Started, "An app in front was touched.");

        c = new FocusCase();
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        window.Minimised = true;
        Assert(c.Run() && c.Desktop.Calls[0] == "restore" && c.IsFront(window) && !c.Started, "Minimised app.");

        c = new FocusCase();
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        Assert(c.Run() && !c.Desktop.Calls.Contains("restore") && c.IsFront(window), "A shown window was restored.");

        c = new FocusCase();
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        window.Popup = new IntPtr(5000);
        Assert(c.Run() && c.Desktop.Front == window.Popup, "A dialog was left behind its window.");

        c = new FocusCase();
        var process = c.Desktop.Process(FocusExe);
        c.Desktop.Window(process, "tool", 9000).ToolWindow = true;
        c.Desktop.Window(process, "cloaked", 9000).Cloaked = true;
        c.Desktop.Window(process, "owned", 9000).Owned = true;
        c.Desktop.Window(process, "inactive", 9000).NoActivate = true;
        c.Desktop.Window(process, "empty", 0);
        c.Desktop.Window(process, "", 8000);
        c.Desktop.Window(process, "small", 10);
        window = c.Desktop.Window(process, "main", 500);
        Assert(c.Run() && c.IsFront(window), "The wrong window was chosen.");

        // Another user's or session's program is not this one.
        c = new FocusCase();
        c.Desktop.Window(c.Desktop.Process(FocusExe, 0, 2), "session");
        c.Desktop.Window(c.Desktop.Process(FocusExe, 0, 1, "you"), "user");
        c.Appears(500, FocusExe, "mine");
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown("mine")), "Another user's program was focused.");

        // Only in the notification area: started again, then focused.
        c = new FocusCase();
        process = c.Desktop.Process(FocusExe);
        c.Platform.Started = s => c.Desktop.After(1000, () => c.Desktop.Window(process, "shown"));
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown("shown")), "Tray-only app.");

        // A helper it started owns the window; a sibling program does not count.
        c = new FocusCase();
        process = c.Desktop.Process(FocusExe);
        window = c.Desktop.Window(c.Desktop.Process(@"C:\Apps\Tool\bin\helper.exe", process.Id));
        Assert(c.Run() && !c.Started && c.IsFront(window), "Helper window.");

        c = new FocusCase();
        c.Desktop.Process(FocusExe);
        c.Desktop.Window(c.Desktop.Process(@"C:\Apps\Tool\other.exe"), "sibling");
        c.Appears(500, FocusExe, "mine");
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown("mine")), "A sibling program was focused.");

        // Slow start.
        c = new FocusCase();
        c.Appears(30000);
        var from = c.Desktop.Clock;
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown()) && c.Desktop.Clock - from >= 30000, "Slow start.");

        c = new FocusCase();
        from = c.Desktop.Clock;
        Assert(!c.Run() && c.Error == "nowindow" && c.Desktop.Clock - from >= AppFocus.StartTimeout &&
               c.Desktop.Clock - from < AppFocus.StartTimeout + 1000, "No window.");

        c = new FocusCase();
        c.Desktop.Window(c.Desktop.Process(FocusExe));
        c.Desktop.Allowed = 9;
        Assert(!c.Run() && c.Error == "notfront" && c.Desktop.Calls.Count == 4 && c.IsFront(c.Other), "Refused focus.");

        c = new FocusCase();
        c.Desktop.Window(c.Desktop.Process(FocusExe)).Elevated = true;
        c.Desktop.Allowed = 9;
        Assert(!c.Run() && c.Error == "adminfocus", "Refused administrator app.");

        c = new FocusCase();
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        c.Desktop.Allowed = 2;
        Assert(c.Run() && c.IsFront(window) && c.Desktop.Calls.Count == 3, "Stronger attempts.");

        // The user went elsewhere while it started.
        c = new FocusCase();
        var elsewhere = c.Desktop.Window(c.Desktop.Process(@"C:\Apps\Notes\notes.exe"), "notes");
        c.Appears(3000);
        var appear = c.Platform.Started;
        c.Platform.Started = s =>
        {
            appear(s);
            c.Desktop.After(1000, () => { c.Desktop.Front = elsewhere.Handle; c.Desktop.LastInput = c.Desktop.Clock; });
        };
        Assert(c.Run() && c.IsFront(elsewhere) && c.Desktop.Calls.Count == 0, "Focus was stolen.");

        // The front changed by itself, as when a window closed.
        c = new FocusCase();
        elsewhere = c.Desktop.Window(c.Desktop.Process(@"C:\Apps\Notes\notes.exe"), "notes");
        c.Appears(3000);
        appear = c.Platform.Started;
        c.Platform.Started = s => { appear(s); c.Desktop.After(1000, () => c.Desktop.Front = elsewhere.Handle); };
        Assert(c.Run() && c.IsFront(c.Shown()), "A change without input stopped the focus.");

        // A starter ends; a program already in its folder shows its window.
        c = new FocusCase();
        c.Action.Path = @"C:\Apps\Chat\update.exe";
        window = null;
        var chat = c.Desktop.Process(@"C:\Apps\Chat\app-1\chat.exe");
        c.Platform.Started = s => c.Desktop.After(500, () => window = c.Desktop.Window(chat, "chat"));
        from = c.Desktop.Clock;
        Assert(c.Run() && c.IsFront(window) && c.Desktop.Clock - from >= AppFocus.HandOver, "Hand-over to a running app.");

        c = new FocusCase();
        c.Action.Path = @"C:\Apps\Chat\update.exe";
        c.Appears(500, @"C:\Apps\Chat\app-1\chat.exe");
        from = c.Desktop.Clock;
        Assert(c.Run() && c.IsFront(c.Shown()) && c.Desktop.Clock - from < AppFocus.HandOver + 3500, "Hand-over to a new app.");

        // A splash window goes away and the real one follows.
        c = new FocusCase();
        c.Platform.Started = s => c.Desktop.After(500, () =>
        {
            var started = c.Desktop.Process(FocusExe);
            var splash = c.Desktop.Window(started, "splash");
            c.Desktop.After(1000, () =>
            {
                c.Desktop.Open.Remove(splash);
                c.Desktop.Front = c.Other.Handle;
                c.Desktop.After(1000, () => c.Desktop.Window(started, "main"));
            });
        });
        Assert(c.Run() && c.IsFront(c.Shown("main")), "Splash window.");

        // A second press while it starts does not start it again.
        c = new FocusCase();
        var second = false;
        c.Platform.Started = s => c.Desktop.After(2000, () =>
        {
            second = c.Runner.Run(c.Action, out c.Error);
            c.Desktop.Window(c.Desktop.Process(FocusExe));
        });
        Assert(c.Run() && second && c.Starts == 1, "Started twice.");
        Assert(c.Run() && c.Starts == 1, "The app could not be asked for again.");

        c = new FocusCase();
        c.Platform.Missing = true;
        Assert(!c.Run() && c.Error == "missing" && !c.Started, "Missing file.");
        c = new FocusCase();
        c.Platform.Elevated = true;
        Assert(!c.Run() && c.Error == "elevated" && !c.Started, "An elevated Tray started a program.");
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        Assert(c.Run() && c.IsFront(window), "An elevated Tray could not focus.");

        // Playnite: the Desktop program in the same folder is not Fullscreen.
        c = new FocusCase();
        const string fullscreen = @"C:\P\Playnite\Playnite.FullscreenApp.exe";
        c.Action.Path = fullscreen;
        c.Desktop.Window(c.Desktop.Process(@"C:\P\Playnite\Playnite.DesktopApp.exe"), "desktop");
        c.Appears(7000, fullscreen, "fullscreen");
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown("fullscreen")), "Playnite Desktop was focused.");
        Assert(AppFocus.FolderOf(fullscreen) == null && AppFocus.FolderOf(@"C:\Windows\System32\a.exe") == null &&
               AppFocus.FolderOf(@"C:\a.exe") == null && AppFocus.FolderOf(FocusExe) == @"C:\Apps\Tool\", "Folders.");

        // Moved or stored elsewhere: found through the install.
        c = new FocusCase();
        c.Action.Path = @"C:\Old\Playnite.FullscreenApp.exe";
        c.Desktop.Playnite = fullscreen;
        window = c.Desktop.Window(c.Desktop.Process(fullscreen));
        var onlyNew = new OnlyFile(c.Platform, fullscreen);
        string error;
        Assert(new AppFocus(c.Desktop).Run(c.Action, onlyNew, out error) && c.IsFront(window), "Playnite moved.");

        // A shortcut is matched by what it starts.
        c = new FocusCase();
        c.Action.Path = @"C:\Links\tool.lnk";
        c.Desktop.Link = FocusExe;
        window = c.Desktop.Window(c.Desktop.Process(FocusExe));
        Assert(c.Run() && !c.Started && c.IsFront(window), "Shortcut target.");
        c = new FocusCase();
        c.Action.Path = @"C:\Links\store.lnk";
        c.Appears(500, @"C:\Elsewhere\x.exe");
        Assert(c.Run() && c.Starts == 1 && c.IsFront(c.Shown()), "Unknown shortcut.");

        // Old "Open an app" entries do what they did.
        c = new FocusCase();
        c.Action.OpenOrFocus = false;
        c.Platform.Running = true;
        Assert(c.Run() && c.Platform.Calls.SequenceEqual(new[] { "focus" }) && c.Desktop.Calls.Count == 0, "Old launch.");
        var old = RemapProfile.FromJson("{\"Actions\":{\"a\":{\"Type\":\"launch\",\"Path\":\"C:\\\\a.exe\",\"FocusIfRunning\":true}}}");
        Assert(!old.Actions["a"].OpenOrFocus && old.Actions["a"].FocusIfRunning, "An old profile changed.");
        old.Actions["a"].OpenOrFocus = true;
        Assert(RemapProfile.FromJson(old.ToJson()).Actions["a"].OpenOrFocus, "The choice was not saved.");
    }

    // A platform on which only one file exists.
    private sealed class OnlyFile : IActionPlatform
    {
        private readonly IActionPlatform inner;
        private readonly string file;
        internal OnlyFile(IActionPlatform inner, string file) { this.inner = inner; this.file = file; }
        public bool IsElevated { get { return inner.IsElevated; } }
        public bool FileExists(string path) { return path == file; }
        public string FindPython() { return null; }
        public string SystemDirectory { get { return inner.SystemDirectory; } }
        public void Start(ProgramStart start) { inner.Start(start); }
        public bool TryFocus(string path) { return false; }
        public void OpenUrl(string url) { }
        public void TapKeys(params ushort[] keys) { }
        public void Lock() { }
        public void Suspend(bool hibernate) { }
        public void LogOff() { }
        public void CloseForegroundWindow() { }
    }

    private static void TestPlayniteShortcut(string root)
    {
        var settings = new TraySettings();
        var toolset = new ProfileToolset(settings, new ProfileStore(Path.Combine(root, "shortcut")), () => true);
        Func<RemapMapping> mapping = () => toolset.Read(RemapProfile.GlobalKey).Mappings
            .FirstOrDefault(m => m.Activator == "double" && m.Sources.SequenceEqual(new[] { "PS" }));
        Assert(!PlayniteShortcut.Offer(settings, toolset, () => null) && mapping() == null &&
               !settings.PlayniteShortcutOffered, "Added without Playnite.");
        Func<string> installed = () => @"C:\P\Playnite\Playnite.FullscreenApp.exe";
        Assert(PlayniteShortcut.Offer(settings, toolset, installed) && settings.PlayniteShortcutOffered &&
               mapping() != null, "Not added.");
        var global = toolset.Read(RemapProfile.GlobalKey);
        var action = global.Actions[mapping().Action.Substring(4)];
        Assert(action.OpenOrFocus && action.Type == "launch" && action.Path == installed(), "Wrong action.");

        global.Mappings.RemoveAll(m => m.Activator == "double");
        Assert(toolset.Apply(RemapProfile.GlobalKey, global).Success, "Could not remove it.");
        Assert(!PlayniteShortcut.Offer(settings, toolset, installed) && mapping() == null, "Added again.");

        var taken = new TraySettings();
        toolset = new ProfileToolset(taken, new ProfileStore(Path.Combine(root, "shortcut-taken")), () => true);
        global = toolset.Read(RemapProfile.GlobalKey);
        global.Mappings.Add(new RemapMapping { Sources = new List<string> { "PS" }, Activator = "double", Action = "key:41" });
        Assert(toolset.Apply(RemapProfile.GlobalKey, global).Success, "Could not take PS.");
        Assert(!PlayniteShortcut.Offer(taken, toolset, installed) && taken.PlayniteShortcutOffered &&
               toolset.Read(RemapProfile.GlobalKey).Mappings.Single(m => m.Activator == "double").Action == "key:41",
            "A mapping was replaced.");
    }
}
