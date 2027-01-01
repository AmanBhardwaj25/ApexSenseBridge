using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;

namespace ApexSenseBridgeTray.Services
{
    // A key or mouse button the engine holds, as named in a HELD line.
    internal sealed class HeldInput
    {
        internal string Token;
        // Null for a key.
        internal string MouseButton;
        // A key the Tray held on the engine's keyboard, by scan code; 0 otherwise.
        internal ushort Scan;
        internal ushort VirtualKey;
        internal bool NumberPadEnter;

        // Null when the token is not understood.
        internal static HeldInput Parse(string token)
        {
            if (token == null) return null;
            if (token.StartsWith("m:", StringComparison.Ordinal))
                return ProfileText.MouseButtons.Contains(token.Substring(2))
                    ? new HeldInput { Token = token, MouseButton = token.Substring(2) } : null;
            if (!token.StartsWith("k:", StringComparison.Ordinal)) return null;
            ushort vk;
            bool numberPad;
            return KeyCatalogue.TryParse(token.Substring(2), out vk, out numberPad)
                ? new HeldInput { Token = token, VirtualKey = vk, NumberPadEnter = numberPad } : null;
        }
    }

    internal enum MenuLineKind { Open, At, Sub, Fired, Close }

    // One MENU line of the engine.
    internal sealed class MenuLine
    {
        internal MenuLineKind Kind;
        internal string MenuId;
        internal uint Revision;
        internal int Item;
        internal int SubItem;

        // Null when the line is not understood.
        internal static MenuLine Parse(string[] parts)
        {
            if (parts.Length < 2) return null;
            var line = new MenuLine();
            switch (parts[1])
            {
                case "OPEN":
                    line.Kind = MenuLineKind.Open;
                    if (parts.Length != 4 || !ProfileText.ActionId.IsMatch(parts[2]) ||
                        !uint.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out line.Revision))
                        return null;
                    line.MenuId = parts[2];
                    return line;
                case "AT":
                case "FIRED":
                    line.Kind = parts[1] == "AT" ? MenuLineKind.At : MenuLineKind.Fired;
                    return parts.Length == 4 && Number(parts[2], out line.Item) && Number(parts[3], out line.SubItem)
                        ? line : null;
                case "SUB":
                    line.Kind = MenuLineKind.Sub;
                    return parts.Length == 3 && Number(parts[2], out line.Item) ? line : null;
                case "CLOSE":
                    line.Kind = MenuLineKind.Close;
                    return line;
                default:
                    return null;
            }
        }

        private static bool Number(string text, out int value)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 16;
        }
    }

    // Keys typed on the engine's virtual USB keyboard, which reaches administrator
    // windows where SendInput does not. A scan code is written as Windows does:
    // 0xE0 in the high byte for extended keys. No call waits for the engine.
    internal interface IEngineKeys
    {
        // The engine takes keys now.
        bool Available { get; }
        // False: not taken; send it through Windows instead.
        bool TryDown(ushort scan);
        // False when the key was not pressed through here.
        bool Up(ushort scan);
        // Pressed in order, released in reverse; all of them here, or none.
        bool TryTap(IList<ushort> scans);
    }

    internal static class EngineKeyCodes
    {
        // The keys a USB keyboard has, as in the engine's table. Media, volume
        // and browser keys are not among them.
        internal static bool OnUsb(ushort scan)
        {
            var low = scan & 0xFF;
            if ((scan >> 8) == 0xE0)
            {
                switch (low)
                {
                    case 0x1C: case 0x1D: case 0x35: case 0x37: case 0x38: case 0x45: case 0x47:
                    case 0x48: case 0x49: case 0x4B: case 0x4D: case 0x4F: case 0x50: case 0x51:
                    case 0x52: case 0x53: case 0x5B: case 0x5C: case 0x5D: return true;
                    default: return false;
                }
            }
            if ((scan >> 8) != 0) return false;
            if ((low >= 0x01 && low <= 0x53) || (low >= 0x56 && low <= 0x58) || (low >= 0x64 && low <= 0x6E))
                return true;
            return low == 0x70 || low == 0x73 || low == 0x76 || low == 0x79 || low == 0x7B || low == 0x7D ||
                   low == 0x7E;
        }

        // The scan code of a virtual key; scanOf is MapVirtualKey with
        // MAPVK_VK_TO_VSC_EX.
        internal static ushort ScanOf(ushort virtualKey, Func<ushort, uint> scanOf)
        {
            // Print Screen maps to the Alt+SysRq code instead of its own.
            if (virtualKey == 0x2C) return 0xE037;
            var scan = (ushort)scanOf(virtualKey);
            // Reported without the prefix on some Windows versions.
            switch (virtualKey)
            {
                case 0x21: case 0x22: case 0x23: case 0x24: case 0x25: case 0x26: case 0x27: case 0x28:
                case 0x2D: case 0x2E: case 0x5B: case 0x5C: case 0x5D: case 0x6F: case 0x90: case 0xA3:
                case 0xA5:
                    return scan == 0 ? scan : (ushort)(0xE000 | (scan & 0xFF));
                default: return scan;
            }
        }

        // False when the engine cannot take the whole chord: send none of it there.
        internal static bool TryTap(IEngineKeys engine, IList<ushort> virtualKeys, Func<ushort, uint> scanOf)
        {
            if (engine == null || !engine.Available) return false;
            var scans = virtualKeys.Select(k => ScanOf(k, scanOf)).ToList();
            return scans.All(OnUsb) && engine.TryTap(scans);
        }
    }

    // Releases what a dead engine left held. Tests use a fake.
    internal interface IHeldInputReleaser
    {
        void Release(HeldInput input);
    }

    internal sealed class MappingInput
    {
        // Bit 0 is Cross, in the order of the source names.
        internal uint Buttons;
        // lx ly rx ry lt rt, then the same after tuning.
        internal byte[] Raw;
        internal byte[] Tuned;

        internal static MappingInput Parse(string[] parts)
        {
            uint buttons;
            if (parts.Length != 14 ||
                !uint.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out buttons))
                return null;
            var values = new byte[12];
            for (int i = 0; i < 12; i++)
                if (!byte.TryParse(parts[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return null;
            return new MappingInput { Buttons = buttons, Raw = values.Take(6).ToArray(), Tuned = values.Skip(6).ToArray() };
        }
    }

    // The client of research/mappingProtocol.md for one engine session. All
    // calls return at once; events are raised on the channel's own thread.
    internal sealed class MappingChannel : IDisposable, IEngineKeys
    {
        private const int MaximumLineBytes = 1024;
        private readonly string pipeName;
        private readonly Func<bool> engineExited;
        private readonly IHeldInputReleaser releaser;
        private readonly Action<string> log;
        private readonly TimeSpan connectWindow;
        private readonly ManualResetEvent stopping = new ManualResetEvent(false);
        private readonly object sync = new object();
        private BlockingCollection<string> outgoing;
        private List<HeldInput> held = new List<HeldInput>();
        private Thread worker;
        private bool ready;
        private bool inputStreaming;
        private bool hasMenu;
        private bool hasSwitcher;
        private bool hasCapture;
        private bool hasMouse;
        private bool hasSubOpen;
        private bool overlay;
        private bool hasKeyOut;
        // Keys pressed through TryDown and not yet let go.
        private readonly List<ushort> keys = new List<ushort>();

        // The handshake finished; sent again after every reconnect.
        internal event Action Ready;
        // This engine has no usable mapping channel.
        internal event Action Unavailable;
        internal event Action Disconnected;
        internal event Action<uint> ProfileAccepted;
        internal event Action<uint, int, string> ProfileRejected;
        internal event Action Cleared;
        internal event Action<string, uint> RunRequested;
        // True: stopped.
        internal event Action<bool> StoppedChanged;
        internal event Action<MappingInput> InputReceived;
        internal event Action<string> ErrorReported;
        internal event Action<MenuLine> MenuReported;
        // True: the engine started capturing; false: it ended or refused it.
        internal event Action<bool> CaptureReported;

        // The connected engine knows radial menus.
        internal bool HasMenu { get { lock (sync) return ready && hasMenu; } }
        // It can switch windows, and takes the mode button in shortcuts.
        internal bool HasSwitcher { get { lock (sync) return ready && hasSwitcher; } }

        // It has the mouse and keyboard mode.
        internal bool HasMouse { get { lock (sync) return ready && hasMouse; } }
        // Its menus take subopen; an older engine rejects the whole profile for it.
        internal bool HasSubOpen { get { lock (sync) return ready && hasSubOpen; } }

        // True: mouse mode went on; false: off. Repeats are possible.
        internal event Action<bool> MouseReported;
        // A refused layout: revision, line and reason.
        internal event Action<uint, int, string> LayoutRejected;

        internal bool SetMouse(bool on)
        {
            lock (sync) return hasMouse && Send(on ? "MOUSE ON\n" : "MOUSE OFF\n");
        }

        internal bool SendLayout(uint revision, IList<string> lines)
        {
            lock (sync) if (!hasMouse) return false;
            return SendBlock("LAYOUT", revision, lines);
        }

        // It can keep the controller from the game while the Tray reads it.
        internal bool HasCapture { get { lock (sync) return ready && hasCapture; } }

        // On is repeated while wanted: the engine drops it when the repeats stop.
        internal bool SetCapture(bool on)
        {
            lock (sync) return hasCapture && Send(on ? "CAPTURE ON\n" : "CAPTURE OFF\n");
        }

        // Whether menus can be drawn. Off at every new connection, so it is sent
        // again after each handshake; never to an engine without menus.
        internal void SetOverlay(bool on)
        {
            lock (sync)
            {
                if (overlay == on) return;
                overlay = on;
                if (hasMenu) Send(on ? "OVERLAY ON\n" : "OVERLAY OFF\n");
            }
        }

        internal bool IsReady { get { lock (sync) return ready; } }

        public bool Available { get { lock (sync) return ready && hasKeyOut; } }

        public bool TryDown(ushort scan)
        {
            lock (sync)
            {
                if (!Available || !EngineKeyCodes.OnUsb(scan) || !Send(KeyLine("DOWN", scan))) return false;
                keys.Add(scan);
                return true;
            }
        }

        public bool Up(ushort scan)
        {
            lock (sync)
            {
                if (!keys.Remove(scan)) return false;
                // Without a connection the engine has released it already.
                Send(KeyLine("UP", scan));
                return true;
            }
        }

        public bool TryTap(IList<ushort> scans)
        {
            if (scans.Count == 0 || !scans.All(EngineKeyCodes.OnUsb)) return false;
            var text = string.Concat(scans.Select(s => KeyLine("DOWN", s)).Concat(
                scans.Reverse().Select(s => KeyLine("UP", s))).ToArray());
            lock (sync) return Available && Send(text);
        }

        private static string KeyLine(string what, ushort scan)
        {
            return "KEY " + what + " " + scan.ToString("X2", CultureInfo.InvariantCulture) + "\n";
        }

        internal IList<string> Held { get { lock (sync) return held.Select(h => h.Token).ToList(); } }

        internal static string PipeName(string token)
        {
            return "ApexSenseBridge.Mapping." + token.ToUpperInvariant();
        }

        internal MappingChannel(string pipeName, Func<bool> engineExited, IHeldInputReleaser releaser,
            Action<string> log = null, TimeSpan? connectWindow = null)
        {
            this.pipeName = pipeName;
            this.engineExited = engineExited;
            this.releaser = releaser;
            this.log = log ?? (message => { });
            this.connectWindow = connectWindow ?? TimeSpan.FromSeconds(10);
        }

        internal void Start()
        {
            if (worker != null) return;
            worker = new Thread(Run) { IsBackground = true, Name = "MappingChannel" };
            worker.Start();
        }

        internal bool SendProfile(uint revision, IList<string> lines)
        {
            return SendBlock("PROFILE", revision, lines);
        }

        private bool SendBlock(string kind, uint revision, IList<string> lines)
        {
            var text = new StringBuilder();
            var rev = revision.ToString(CultureInfo.InvariantCulture);
            text.Append(kind).Append(" BEGIN ").Append(rev).Append('\n');
            foreach (var line in lines) text.Append(line).Append('\n');
            text.Append(kind).Append(" END ").Append(rev).Append('\n');
            return Send(text.ToString());
        }

        internal bool Clear() { return Send("CLEAR\n"); }
        internal bool Stop() { return Send("STOP\n"); }
        internal bool Resume() { return Send("RESUME\n"); }

        internal void SetInputStreaming(bool on)
        {
            lock (sync) inputStreaming = on;
            Send(on ? "INPUT ON\n" : "INPUT OFF\n");
        }

        // Queued as one piece, so a profile is never interleaved.
        private bool Send(string text)
        {
            lock (sync) return ready && outgoing != null && !outgoing.IsAddingCompleted && outgoing.TryAdd(text);
        }

        private void Run()
        {
            try
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                bool everReady = false;
                while (!stopping.WaitOne(0))
                {
                    var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
                        System.Security.Principal.TokenImpersonationLevel.Identification);
                    using (pipe)
                    {
                        bool connected = false;
                        try { pipe.Connect(200); connected = true; }
                        catch (TimeoutException) { }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        if (connected)
                        {
                            everReady |= Converse(pipe);
                            bool wasReady;
                            lock (sync) { wasReady = ready; ready = false; }
                            if (wasReady) Raise(Disconnected);
                            if (stopping.WaitOne(0)) break;
                            if (EngineGone(TimeSpan.FromSeconds(3))) break;
                            // A server that never says HELLO still runs out of time.
                            if (everReady) waited.Restart();
                        }
                    }
                    if (engineExited()) break;
                    if (!everReady && waited.Elapsed > connectWindow)
                    {
                        log("This engine has no mapping channel.");
                        Raise(Unavailable);
                        return;
                    }
                    stopping.WaitOne(100);
                }
            }
            catch (Exception ex) { log("Mapping channel failed: " + ex.GetType().Name); }
            finally
            {
                lock (sync) ready = false;
                // Covers both a broken pipe and a session the Tray ended.
                if (EngineGone(TimeSpan.FromSeconds(stopping.WaitOne(0) ? 1 : 0))) ReleaseHeld();
            }
        }

        // The pipe can break a moment before the process is gone.
        private bool EngineGone(TimeSpan wait)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                if (engineExited()) return true;
                if (watch.Elapsed >= wait) return false;
                Thread.Sleep(50);
            }
        }

        // Runs one connection until it ends. True when the handshake succeeded.
        private bool Converse(NamedPipeClientStream pipe)
        {
            var queue = new BlockingCollection<string>(256);
            var writer = new Thread(() =>
            {
                try
                {
                    foreach (var text in queue.GetConsumingEnumerable())
                    {
                        var bytes = Encoding.UTF8.GetBytes(text);
                        pipe.Write(bytes, 0, bytes.Length);
                    }
                }
                catch { }
            }) { IsBackground = true, Name = "MappingChannel writer" };
            bool handshaken = false;
            lock (sync) outgoing = queue;
            try
            {
                queue.Add("HELLO 1\n");
                writer.Start();
                var buffer = new byte[4096];
                var line = new List<byte>();
                bool tooLong = false;
                var started = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    var read = pipe.ReadAsync(buffer, 0, buffer.Length);
                    var handles = new[] { ((IAsyncResult)read).AsyncWaitHandle, stopping };
                    int signalled;
                    do
                    {
                        signalled = WaitHandle.WaitAny(handles, handshaken ? Timeout.Infinite : 100);
                        if (!handshaken && started.Elapsed > TimeSpan.FromSeconds(3)) return false;
                    } while (signalled == WaitHandle.WaitTimeout);
                    if (signalled == 1 || read.Result <= 0) return handshaken;
                    for (int i = 0; i < read.Result; i++)
                    {
                        if (buffer[i] != (byte)'\n')
                        {
                            if (line.Count < MaximumLineBytes) line.Add(buffer[i]);
                            else tooLong = true;
                            continue;
                        }
                        if (!tooLong) handshaken |= Handle(Encoding.UTF8.GetString(line.ToArray()).TrimEnd('\r'), handshaken);
                        line.Clear();
                        tooLong = false;
                    }
                }
            }
            catch (IOException) { return handshaken; }
            catch (AggregateException) { return handshaken; }
            catch (ObjectDisposedException) { return handshaken; }
            finally
            {
                lock (sync) outgoing = null;
                queue.CompleteAdding();
            }
        }

        // True for the engine's HELLO.
        private bool Handle(string text, bool handshaken)
        {
            var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return false;
            uint revision;
            try
            {
                switch (parts[0])
                {
                    case "HELLO":
                        if (handshaken || parts.Length < 3 || parts[1] != "1" || !parts[2].Split(',').Contains("map"))
                            return false;
                        // Known before Ready: a profile would end the stop.
                        var stoppedAlready = StoppedChanged;
                        if (parts[2].Split(',').Contains("stopped") && stoppedAlready != null) stoppedAlready(true);
                        bool input;
                        lock (sync)
                        {
                            ready = true;
                            input = inputStreaming;
                            hasMenu = parts[2].Split(',').Contains("menu");
                            hasSwitcher = parts[2].Split(',').Contains("switcher");
                            hasCapture = parts[2].Split(',').Contains("capture");
                            hasMouse = parts[2].Split(',').Contains("mouse");
                            hasSubOpen = parts[2].Split(',').Contains("subopen");
                            hasKeyOut = parts[2].Split(',').Contains("keyout");
                            if (hasMenu && overlay) Send("OVERLAY ON\n");
                        }
                        if (input) Send("INPUT ON\n");
                        Raise(Ready);
                        return true;
                    case "PROFILE":
                        if (parts.Length >= 3 && parts[1] == "OK" && Revision(parts[2], out revision))
                        {
                            var accepted = ProfileAccepted;
                            if (accepted != null) accepted(revision);
                        }
                        else if (parts.Length >= 4 && parts[1] == "ERROR" && Revision(parts[2], out revision))
                        {
                            int number;
                            int.TryParse(parts[3], out number);
                            var rejected = ProfileRejected;
                            if (rejected != null) rejected(revision, number, string.Join(" ", parts.Skip(4).ToArray()));
                        }
                        break;
                    case "KEYOUT":
                        if (parts.Length == 2 && (parts[1] == "ON" || parts[1] == "OFF"))
                            lock (sync) hasKeyOut = parts[1] == "ON";
                        break;
                    case "LAYOUT":
                        if (parts.Length >= 4 && parts[1] == "ERROR" && Revision(parts[2], out revision))
                        {
                            int at;
                            int.TryParse(parts[3], out at);
                            var refused = LayoutRejected;
                            if (refused != null) refused(revision, at, string.Join(" ", parts.Skip(4).ToArray()));
                        }
                        break;
                    case "MOUSE":
                        var mouse = MouseReported;
                        if (mouse != null && parts.Length == 2 && (parts[1] == "ON" || parts[1] == "OFF"))
                            mouse(parts[1] == "ON");
                        break;
                    case "CLEARED":
                        Raise(Cleared);
                        break;
                    case "RUN":
                        var run = RunRequested;
                        if (parts.Length == 3 && ProfileText.ActionId.IsMatch(parts[1]) && Revision(parts[2], out revision) &&
                            run != null) run(parts[1], revision);
                        break;
                    case "HELD":
                        if (parts.Length != 2) break;
                        var list = parts[1] == "-" ? new List<HeldInput>()
                            : parts[1].Split(',').Select(HeldInput.Parse).Where(h => h != null).ToList();
                        lock (sync) held = list;
                        break;
                    case "STOPPED":
                    case "RESUMED":
                        var stopped = StoppedChanged;
                        if (stopped != null) stopped(parts[0] == "STOPPED");
                        break;
                    case "CAPTURE":
                        var captured = CaptureReported;
                        if (captured != null && parts.Length == 2 && (parts[1] == "ON" || parts[1] == "OFF"))
                            captured(parts[1] == "ON");
                        break;
                    case "MENU":
                        var menu = MenuReported;
                        var menuLine = menu != null ? MenuLine.Parse(parts) : null;
                        if (menuLine != null) menu(menuLine);
                        break;
                    case "INPUT":
                        var received = InputReceived;
                        var values = received != null ? MappingInput.Parse(parts) : null;
                        if (values != null) received(values);
                        break;
                    case "ERROR":
                        var message = text.Length > 6 ? text.Substring(6) : string.Empty;
                        log("Engine: " + message);
                        var error = ErrorReported;
                        if (error != null) error(message);
                        break;
                }
            }
            catch (Exception ex) { log("Mapping line failed: " + ex.GetType().Name); }
            return false;
        }

        private static bool Revision(string text, out uint revision)
        {
            return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out revision);
        }

        private static void Raise(Action handler)
        {
            if (handler != null) handler();
        }

        private void ReleaseHeld()
        {
            List<HeldInput> list;
            lock (sync)
            {
                list = held;
                held = new List<HeldInput>();
                // Kept, so that their later release does not go out a second way.
                list.AddRange(keys.Select(k => new HeldInput
                { Token = "s:" + k.ToString("X2", CultureInfo.InvariantCulture), Scan = k }));
            }
            if (list.Count == 0) return;
            log("The engine is gone; releasing " + list.Count + " held input(s).");
            // Modifiers were pressed first, so they are released last.
            for (int i = list.Count - 1; i >= 0; i--)
            {
                try { releaser.Release(list[i]); }
                catch (Exception ex) { log("Release failed: " + ex.GetType().Name); }
            }
        }

        // Waits for the worker, so call it off the UI thread while running.
        public void Dispose()
        {
            stopping.Set();
            if (worker != null && worker != Thread.CurrentThread) worker.Join(5000);
        }
    }
}
