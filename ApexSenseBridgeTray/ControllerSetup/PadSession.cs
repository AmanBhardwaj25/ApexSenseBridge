using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Where events come from, one at a time and best first.
    internal enum PadSource { None, Stream, Playnite, XInput }

    // What an open view of ours does with the controller: holding it back from the game,
    // reading it from one source, and closing only once the closing button is up.
    // No window in here; the panel, the full-screen setup and the keyboard use it.
    internal sealed class PadSession
    {
        private readonly Action<PadEvent> handle;
        private readonly RemappingCoordinator remapping;
        private readonly bool overGame;
        private readonly Action<Action> post;
        private readonly PlaynitePad playnite = new PlaynitePad();
        private PadReader reader = new PadReader();
        private PadSource source;
        private uint xinputButtons;
        private byte[] xinputRaw = PadReader.Rest();
        private bool xinputRead;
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
        // The add-on is there to report the controller.
        internal Func<bool> PlayniteConnected = () => false;
        // The session has lost the physical controller.
        internal Func<bool> ControllerAbsent = () => false;

        internal bool Blocked { get; private set; }
        // Blocked, only B works. Off where reacting along with the game is accepted.
        internal bool LimitWhenBlocked = true;
        internal PadSource Source { get { return source; } }
        // Only the engine's stream reports the back buttons and, reliably, Home.
        internal bool HasBackButtons { get { return source == PadSource.Stream; } }
        internal IList<string> HeldSources { get { return reader.HeldSources; } }
        internal byte[] Raw { get { return reader.Raw; } }

        internal PadSession(Action<PadEvent> handle, RemappingCoordinator remapping, bool overGame, Action<Action> post)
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
                if (source != PadSource.Stream) return;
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
            if (source == PadSource.Playnite) FeedPlaynite(now);
        }

        // The add-on went away: what it held counts as let go.
        internal void PlayniteGone(DateTime now)
        {
            if (ended) return;
            playnite.Release();
            if (source == PadSource.Playnite) FeedPlaynite(now);
        }

        private void FeedPlaynite(DateTime now)
        {
            Dispatch(playnite.Feed(reader, now));
            Watch(Neutral());
        }

        // A state read from XInput, in the engine's shape.
        internal void XInput(uint buttons, byte[] raw, DateTime now)
        {
            if (ended) return;
            // Stored first: this is what a new reader must see let go.
            xinputButtons = buttons;
            xinputRaw = (byte[])raw.Clone();
            xinputRead = true;
            Choose(now);
            if (source != PadSource.XInput) return;
            Dispatch(reader.Feed(buttons, raw, now));
            Watch(Neutral());
        }

        private void Choose(DateTime now)
        {
            var next = remapping != null && remapping.ChannelReady ? PadSource.Stream
                : PlayniteConnected() ? PadSource.Playnite : PadSource.XInput;
            if (next == source) return;
            carried = source != PadSource.None && !Neutral();
            source = next;
            var old = reader;
            reader = new PadReader();
            Dispatch(old.ReleaseAll());
            if (source == PadSource.Playnite) playnite.Feed(reader, now);
            else if (source == PadSource.XInput && xinputRead) reader.Feed(xinputButtons, xinputRaw, now);
        }

        private bool Neutral()
        {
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
                source = PadSource.None;
                Capture();
            }
            var expired = playnite.Expire(now);
            Choose(now);
            if (expired && source == PadSource.Playnite) FeedPlaynite(now);
            Dispatch(reader.Tick(now));
            Watch(Neutral());
        }

        private void Dispatch(IList<PadEvent> events)
        {
            foreach (var input in events)
            {
                if (ended) return;
                // Releases always pass, so that nothing stays held in a view.
                if (input.Phase != PadPhase.Release)
                {
                    if (closing || closeAfterPress) continue;
                    if (Blocked && LimitWhenBlocked && input.Button != PadButton.B) continue;
                }
                handle(input);
            }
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
                            source = PadSource.None;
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
