using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace ApexSenseBridgeTray.Services
{
    // The pipe the Playnite add-on talks to: one JSON object per line, current user only.
    // Events arrive one after another on worker threads, never on the reading one.
    internal sealed class PlayniteServer : IDisposable
    {
        internal const int MaximumLineBytes = 64 * 1024;
        private const string NamePrefix = "ApexSenseBridge.Playnite.";

        private readonly string pipeName;
        private readonly object sync = new object();
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private Thread thread;
        private NamedPipeServerStream current;
        private Task events = Task.FromResult(true);
        private Task writes = Task.FromResult(true);
        private volatile string mode;
        private volatile string selectedId;
        private bool panelOpen;
        private volatile uint clientProcessId;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(uint processId);

        // Lets the add-on's process take the foreground back; replaced in tests.
        internal Action<uint> AllowForeground = id => AllowSetForegroundWindow(id);
        internal uint ClientProcessId { get { return clientProcessId; } }

        // "desktop" or "fullscreen" after the add-on said hello, otherwise null.
        internal string Mode { get { return mode; } }
        internal string SelectedId { get { return selectedId; } }
        internal bool IsConnected { get { return mode != null; } }

        internal event Action ConnectionChanged;
        internal event Action<string> GameStarting;
        internal event Action<string, uint> GameStarted;
        internal event Action<string> GameStopped;
        internal event Action<string> OpenRequested;
        // A controller button by Playnite's name, down or up, while a panel is open.
        internal event Action<string, bool> PadButton;

        internal PlayniteServer(string pipeName)
        {
            this.pipeName = pipeName;
        }

        internal static string DefaultName()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(identity.User.Value));
                var text = new StringBuilder(NamePrefix);
                for (var i = 0; i < 8; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        internal void Start()
        {
            if (thread != null) return;
            thread = new Thread(Run) { IsBackground = true, Name = "Playnite pipe" };
            thread.Start();
        }

        // While a panel is open the add-on ignores its own shortcut.
        internal void SetPanelOpen(bool open)
        {
            lock (sync) panelOpen = open;
            Send(new Dictionary<string, object> { { "type", "panel" }, { "open", open } });
        }

        internal void Focus()
        {
            var client = clientProcessId;
            if (client != 0) AllowForeground(client);
            Send(new Dictionary<string, object> { { "type", "focus" } });
        }

        private void Run()
        {
            while (!stop.WaitOne(0))
            {
                try
                {
                    using (var pipe = Create())
                    {
                        var connecting = pipe.BeginWaitForConnection(null, null);
                        if (WaitHandle.WaitAny(new[] { stop, connecting.AsyncWaitHandle }) == 0) return;
                        pipe.EndWaitForConnection(connecting);
                        uint processId;
                        clientProcessId = GetNamedPipeClientProcessId(pipe.SafePipeHandle, out processId) ? processId : 0;
                        lock (sync) current = pipe;
                        try { Read(pipe); }
                        finally
                        {
                            lock (sync) current = null;
                            Disconnected();
                        }
                    }
                }
                catch (Exception error)
                {
                    if (stop.WaitOne(0)) return;
                    AppLog.WriteLine("tray_playnite.log", "pipe: " + error.Message);
                    // The name may be taken, or the client vanished while connecting.
                    if (stop.WaitOne(1000)) return;
                }
            }
        }

        private NamedPipeServerStream Create()
        {
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            return new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096, security);
        }

        private void Read(Stream pipe)
        {
            var chunk = new byte[4096];
            var line = new MemoryStream();
            var tooLong = false;
            while (true)
            {
                int count;
                try { count = pipe.ReadAsync(chunk, 0, chunk.Length).Result; }
                catch (AggregateException) { return; }
                catch (ObjectDisposedException) { return; }
                if (count == 0) return;
                for (var i = 0; i < count; i++)
                {
                    if (chunk[i] == (byte)'\n')
                    {
                        if (!tooLong && !Handle(Encoding.UTF8.GetString(line.ToArray()))) return;
                        line.SetLength(0);
                        tooLong = false;
                    }
                    else if (line.Length < MaximumLineBytes) line.WriteByte(chunk[i]);
                    else tooLong = true;
                }
            }
        }

        // False when the add-on said goodbye.
        private bool Handle(string text)
        {
            IDictionary<string, object> message;
            try
            {
                message = new JavaScriptSerializer { RecursionLimit = 8 }
                    .DeserializeObject(text.Trim().TrimStart('\uFEFF')) as IDictionary<string, object>;
            }
            catch (ArgumentException) { return true; }
            catch (InvalidOperationException) { return true; }
            if (message == null) return true;
            object value;
            var type = message.TryGetValue("type", out value) ? value as string : null;
            var id = message.TryGetValue("id", out value) ? CustomApp.NormalizePlayniteId(value as string) : null;
            switch (type)
            {
                case "hello":
                    mode = message.TryGetValue("mode", out value) && "fullscreen".Equals(value) ? "fullscreen" : "desktop";
                    // ready: a "starting" that asks is answered, so the add-on may hold the launch.
                    Send(new Dictionary<string, object> { { "type", "hello" }, { "version", 1 }, { "ready", true } });
                    bool open;
                    lock (sync) open = panelOpen;
                    Send(new Dictionary<string, object> { { "type", "panel" }, { "open", open } });
                    Raise(() => { var handler = ConnectionChanged; if (handler != null) handler(); });
                    break;
                case "selected":
                    selectedId = id;
                    break;
                case "starting":
                    var reply = message.TryGetValue("reply", out value) && value is bool && (bool)value;
                    if (id != null) Raise(() =>
                    {
                        // The handler returns once the bridge is what the game should find.
                        try { var handler = GameStarting; if (handler != null) handler(id); }
                        finally
                        {
                            if (reply) Send(new Dictionary<string, object> { { "type", "ready" }, { "id", id } });
                        }
                    });
                    break;
                case "started":
                    var processId = message.TryGetValue("processId", out value) && value is int && (int)value > 0
                        ? (uint)(int)value : 0;
                    if (id != null) Raise(() => { var handler = GameStarted; if (handler != null) handler(id, processId); });
                    break;
                case "stopped":
                    if (id != null) Raise(() => { var handler = GameStopped; if (handler != null) handler(id); });
                    break;
                case "open":
                    if (id != null) Raise(() => { var handler = OpenRequested; if (handler != null) handler(id); });
                    break;
                case "pad":
                    object down;
                    var button = message.TryGetValue("button", out value) ? value as string : null;
                    if (button != null && button.Length <= 32 && message.TryGetValue("down", out down) && down is bool)
                        Raise(() => { var handler = PadButton; if (handler != null) handler(button, (bool)down); });
                    break;
                case "bye":
                    return false;
            }
            return true;
        }

        private void Disconnected()
        {
            var wasConnected = mode != null;
            mode = null;
            selectedId = null;
            clientProcessId = 0;
            if (wasConnected) Raise(() => { var handler = ConnectionChanged; if (handler != null) handler(); });
        }

        private void Raise(Action action)
        {
            lock (sync)
                events = events.ContinueWith(_ =>
                {
                    try { action(); }
                    catch (Exception error) { AppLog.WriteLine("tray_playnite.log", error.ToString()); }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private void Send(IDictionary<string, object> message)
        {
            var bytes = new UTF8Encoding(false).GetBytes(new JavaScriptSerializer().Serialize(message) + "\n");
            lock (sync)
            {
                var pipe = current;
                if (pipe == null) return;
                writes = writes.ContinueWith(_ =>
                {
                    try
                    {
                        // A client that stops reading must not hold up later messages for ever.
                        if (!pipe.WriteAsync(bytes, 0, bytes.Length).Wait(2000)) pipe.Disconnect();
                    }
                    catch (AggregateException) { }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        public void Dispose()
        {
            stop.Set();
            lock (sync)
                if (current != null) current.Dispose();
            if (thread != null) thread.Join(2000);
        }
    }

    // Turns what the add-on reports into session and library actions.
    internal sealed class PlayniteCoordinator
    {
        private readonly PlayniteLibrary library;
        private readonly ProcessMonitorService monitor;
        // Just under what the add-on waits.
        private const int BlockStopWaitMilliseconds = 4500;

        internal PlayniteCoordinator(PlayniteServer server, PlayniteLibrary library, ProcessMonitorService monitor)
        {
            this.library = library;
            this.monitor = monitor;
            monitor.libraryFolderOwner = library.FindFolderOwner;
            server.GameStarting += id =>
            {
                Running(id, 0);
                monitor.WaitForBlockStop(BlockStopWaitMilliseconds);
            };
            server.GameStarted += Running;
            server.GameStopped += monitor.LibraryGameStopped;
            server.ConnectionChanged += () =>
            {
                if (!server.IsConnected) monitor.LibraryGameStopped(null);
            };
        }

        private void Running(string id, uint processId)
        {
            // A game installed a moment ago may not have been read yet.
            if (library.Find(id) == null) library.Reload();
            var match = library.Match(library.Find(id));
            if (match != null && match.Target != null)
                monitor.LibraryGameRunning(id, match.Target, match.Game.InstallFolder, processId);
        }
    }
}
