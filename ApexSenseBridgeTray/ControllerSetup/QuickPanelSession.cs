using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    internal enum PadCommand { Up, Down, Left, Right, Select, Back, PreviousSection, NextSection }

    // Turns the engine's INPUT stream into panel commands. Whatever is held when it
    // starts is ignored until everything is let go and both sticks are centred.
    internal sealed class PadReader
    {
        private const int StickOn = 70;
        private const int StickRest = 32;
        private const int TriggerRest = 30;
        private static readonly TimeSpan FirstRepeat = TimeSpan.FromMilliseconds(320);
        private static readonly TimeSpan NextRepeat = TimeSpan.FromMilliseconds(120);
        // Bits in the order of the engine's source names.
        private const int Cross = 0, Circle = 1, L1 = 4, R1 = 5, DpadUp = 14, DpadDown = 15, DpadLeft = 16, DpadRight = 17;

        private bool armed;
        private uint last;
        private PadCommand? direction;
        private DateTime due;

        internal bool IsNeutral { get; private set; }
        // Set once everything has been let go.
        internal bool Armed { get { return armed; } }

        internal PadReader()
        {
            IsNeutral = true;
        }

        // raw: lx ly rx ry lt rt, 0 to 255.
        internal IList<PadCommand> Feed(uint buttons, byte[] raw, DateTime now)
        {
            var result = new List<PadCommand>();
            IsNeutral = buttons == 0 && Math.Abs(raw[0] - 128) <= StickRest && Math.Abs(raw[1] - 128) <= StickRest &&
                        Math.Abs(raw[2] - 128) <= StickRest && Math.Abs(raw[3] - 128) <= StickRest &&
                        raw[4] <= TriggerRest && raw[5] <= TriggerRest;
            if (!armed)
            {
                armed = IsNeutral;
                last = buttons;
                return result;
            }
            var pressed = buttons & ~last;
            last = buttons;
            if ((pressed & (1u << Cross)) != 0) result.Add(PadCommand.Select);
            if ((pressed & (1u << Circle)) != 0) result.Add(PadCommand.Back);
            if ((pressed & (1u << L1)) != 0) result.Add(PadCommand.PreviousSection);
            if ((pressed & (1u << R1)) != 0) result.Add(PadCommand.NextSection);
            var next = Direction(buttons, raw[0] - 128, raw[1] - 128);
            if (next != direction)
            {
                direction = next;
                due = now + FirstRepeat;
                if (next.HasValue) result.Add(next.Value);
            }
            return result;
        }

        // INPUT only arrives on change, so a held direction repeats from a timer.
        internal IList<PadCommand> Tick(DateTime now)
        {
            if (!direction.HasValue || now < due) return new PadCommand[0];
            due = now + NextRepeat;
            return new[] { direction.Value };
        }

        private static PadCommand? Direction(uint buttons, int x, int y)
        {
            if ((buttons & (1u << DpadUp)) != 0) return PadCommand.Up;
            if ((buttons & (1u << DpadDown)) != 0) return PadCommand.Down;
            if ((buttons & (1u << DpadLeft)) != 0) return PadCommand.Left;
            if ((buttons & (1u << DpadRight)) != 0) return PadCommand.Right;
            if (Math.Abs(x) < StickOn && Math.Abs(y) < StickOn) return null;
            if (Math.Abs(x) > Math.Abs(y)) return x < 0 ? PadCommand.Left : PadCommand.Right;
            return y < 0 ? PadCommand.Up : PadCommand.Down;
        }
    }

    // The buttons the Playnite add-on reports as down, in the shape PadReader takes.
    internal sealed class PlaynitePad
    {
        // Playnite's ControllerInput names with the bit each one sets. The panel does
        // nothing with bit 31, which only keeps the pad from counting as at rest.
        private static readonly Dictionary<string, int> Bits = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "A", 0 }, { "B", 1 }, { "X", 31 }, { "Y", 31 }, { "Back", 31 }, { "Start", 31 }, { "Guide", 31 },
            { "LeftStick", 31 }, { "RightStick", 31 }, { "LeftShoulder", 4 }, { "RightShoulder", 5 },
            { "DPadUp", 14 }, { "DPadDown", 15 }, { "DPadLeft", 16 }, { "DPadRight", 17 }
        };
        // Sticks and triggers: the place in lx ly rx ry lt rt and the value there.
        private static readonly Dictionary<string, int[]> Axes = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            { "LeftStickLeft", new[] { 0, 0 } }, { "LeftStickRight", new[] { 0, 255 } },
            { "LeftStickUp", new[] { 1, 0 } }, { "LeftStickDown", new[] { 1, 255 } },
            { "RightStickLeft", new[] { 2, 0 } }, { "RightStickRight", new[] { 2, 255 } },
            { "RightStickUp", new[] { 3, 0 } }, { "RightStickDown", new[] { 3, 255 } },
            { "TriggerLeft", new[] { 4, 255 } }, { "TriggerRight", new[] { 5, 255 } }
        };
        private static readonly TimeSpan Silence = TimeSpan.FromSeconds(10);

        private readonly HashSet<string> held = new HashSet<string>(StringComparer.Ordinal);
        private DateTime heard;

        // False for a name that says nothing.
        internal bool Set(string button, bool down, DateTime now)
        {
            if (button == null || !(Bits.ContainsKey(button) || Axes.ContainsKey(button))) return false;
            heard = now;
            if (down) held.Add(button);
            else held.Remove(button);
            return true;
        }

        internal void Release()
        {
            held.Clear();
        }

        // A lost release must not hold a button down for ever.
        internal bool Expire(DateTime now)
        {
            if (held.Count == 0 || now - heard < Silence) return false;
            held.Clear();
            return true;
        }

        internal IList<PadCommand> Feed(PadReader reader, DateTime now)
        {
            uint buttons = 0;
            var raw = new byte[] { 128, 128, 128, 128, 0, 0 };
            foreach (var name in held)
            {
                int bit;
                if (Bits.TryGetValue(name, out bit)) buttons |= 1u << bit;
                else raw[Axes[name][0]] = (byte)Axes[name][1];
            }
            return reader.Feed(buttons, raw, now);
        }
    }

    // What the open panel does with input: holding it back from the game, reading it,
    // and closing only once the closing button is up. No window in here.
    internal sealed class QuickPanelSession
    {
        private readonly Action<PadCommand> handle;
        private readonly RemappingCoordinator remapping;
        private readonly bool overGame;
        private readonly Action<Action> post;
        // Where commands come from, one at a time and best first.
        private enum Source { None, Stream, Playnite, XInput }

        private readonly PlaynitePad playnite = new PlaynitePad();
        private PadReader reader = new PadReader();
        private Source source;
        // XInput has been at rest since it became the source.
        private bool xinputArmed;
        // Something was down when the source changed: the new one must see it let go.
        private bool carried;
        private bool streaming;
        private bool retried;
        private bool closing;
        private bool closeAfterPress;
        private bool sawPress;
        private bool ended;
        // Capture was refused for want of a controller and is asked again when it is back.
        private bool waiting;

        // Whether the controller cannot be kept from the game, to tell the user.
        internal Action<bool> BlockedChanged;
        // Capture is over and the window can go.
        internal Action Closed;
        // The XInput side, when the panel reads the pad itself.
        internal Func<bool> PadNeutral = () => true;
        // The add-on is there to report the controller.
        internal Func<bool> PlayniteConnected = () => false;
        // The session has lost the physical controller.
        internal Func<bool> ControllerAbsent = () => false;

        internal bool Blocked { get; private set; }

        internal QuickPanelSession(Action<PadCommand> handle, RemappingCoordinator remapping, bool overGame, Action<Action> post)
        {
            this.handle = handle;
            this.remapping = remapping;
            this.overGame = overGame;
            this.post = post;
        }

        internal void Start()
        {
            if (remapping != null)
            {
                streaming = true;
                remapping.InputReceived += OnInput;
                remapping.CaptureChanged += OnCapture;
                remapping.SetInputStreaming(true);
            }
            Capture();
        }

        private void Capture()
        {
            var mode = remapping != null ? remapping.SetCapture(true) : HeldBack.None;
            // Over a game nothing else keeps the input from it.
            SetBlocked(overGame && mode == HeldBack.None);
        }

        private void SetBlocked(bool blocked)
        {
            Blocked = blocked;
            if (BlockedChanged != null) BlockedChanged(blocked);
        }

        private void OnInput(MappingInput input)
        {
            post(() =>
            {
                if (ended) return;
                var now = DateTime.UtcNow;
                Choose(now);
                if (source != Source.Stream) return;
                Dispatch(reader.Feed(input.Buttons, input.Raw, now));
                Watch(Neutral());
            });
        }

        // A button as the add-on reports it.
        internal void Playnite(string button, bool down, DateTime now)
        {
            if (ended) return;
            // Chosen first: a new reader starts from what was down until now.
            Choose(now);
            if (!playnite.Set(button, down, now)) return;
            if (source == Source.Playnite) FeedPlaynite(now);
        }

        // The add-on went away: what it held counts as let go.
        internal void PlayniteGone(DateTime now)
        {
            if (ended) return;
            playnite.Release();
            if (source == Source.Playnite) FeedPlaynite(now);
        }

        private void FeedPlaynite(DateTime now)
        {
            Dispatch(playnite.Feed(reader, now));
            Watch(Neutral());
        }

        private void Choose(DateTime now)
        {
            var next = remapping != null && remapping.ChannelReady ? Source.Stream
                : PlayniteConnected() ? Source.Playnite : Source.XInput;
            if (next == source) return;
            carried = source != Source.None && !Neutral();
            source = next;
            reader = new PadReader();
            xinputArmed = false;
            if (source == Source.Playnite) playnite.Feed(reader, now);
        }

        private bool Neutral()
        {
            if (source == Source.XInput) return PadNeutral();
            return reader.IsNeutral && (!carried || reader.Armed);
        }

        // Called from a timer: repeats held directions and finishes a pending close.
        internal void Tick(DateTime now)
        {
            if (ended) return;
            if (ControllerAbsent())
            {
                // Nothing to close on without a controller.
                if (closeAfterPress)
                {
                    closeAfterPress = false;
                    waiting = true;
                }
            }
            else if (waiting)
            {
                waiting = false;
                retried = false;
                source = Source.None;
                Capture();
            }
            var expired = playnite.Expire(now);
            Choose(now);
            if (expired && source == Source.Playnite) FeedPlaynite(now);
            if (source == Source.XInput) xinputArmed |= PadNeutral();
            else Dispatch(reader.Tick(now));
            Watch(Neutral());
        }

        // From the panel's own XInput reading.
        internal void XInput(PadCommand command)
        {
            if (ended) return;
            Choose(DateTime.UtcNow);
            if (source == Source.XInput && xinputArmed) Command(command);
        }

        private void Dispatch(IList<PadCommand> commands)
        {
            foreach (var command in commands) Command(command);
        }

        // Blocked, only leaving works: the game sees the same buttons.
        private void Command(PadCommand command)
        {
            if (ended || closing || closeAfterPress) return;
            if (Blocked && command != PadCommand.Back) return;
            handle(command);
        }

        private void Watch(bool neutral)
        {
            if (closeAfterPress)
            {
                if (!neutral) sawPress = true;
                else if (sawPress) closing = true;
            }
            if (closing && neutral) End();
        }

        internal void RequestClose()
        {
            if (ended) return;
            closing = true;
            Choose(DateTime.UtcNow);
            if (Neutral()) End();
        }

        private void OnCapture(CaptureChange change)
        {
            post(() =>
            {
                if (ended) return;
                switch (change)
                {
                    case CaptureChange.Started:
                        retried = false;
                        break;
                    case CaptureChange.Ended:
                        if (ControllerAbsent())
                        {
                            waiting = true;
                            SetBlocked(overGame);
                        }
                        else if (!retried)
                        {
                            retried = true;
                            Capture();
                        }
                        else if (overGame)
                        {
                            // Refused: close rather than let the panel and the game both react.
                            SetBlocked(true);
                            closeAfterPress = true;
                            sawPress = !Neutral();
                        }
                        break;
                    case CaptureChange.Stopped:
                        if (remapping.IsStopped) End();
                        else
                        {
                            source = Source.None;
                            SetBlocked(overGame);
                        }
                        break;
                    case CaptureChange.Ready:
                        Capture();
                        break;
                }
            });
        }

        // Closes at once: emergency stop, exit, or another panel takes over.
        internal void End()
        {
            if (ended) return;
            ended = true;
            if (streaming)
            {
                remapping.InputReceived -= OnInput;
                remapping.CaptureChanged -= OnCapture;
                remapping.SetCapture(false);
                remapping.SetInputStreaming(false);
            }
            if (Closed != null) Closed();
        }
    }
}
