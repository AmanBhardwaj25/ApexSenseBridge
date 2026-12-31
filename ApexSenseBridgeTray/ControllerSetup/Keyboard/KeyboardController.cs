using System;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // What the controller and the mouse do to the keyboard. No window in here.
    internal sealed class KeyboardController
    {
        private readonly KeyboardModel model;
        private readonly KeyTyper typer;

        // The keyboard should close; over a game it waits for the button to come up.
        internal Action Close = () => { };
        // Enter on a field of our own.
        internal Action Done = () => { };
        internal Action Changed = () => { };
        // A language key to tell the user.
        internal Action<string> Note = key => { };
        // Before keys go out: the target may have changed.
        internal Action BeforeType = () => { };
        internal Action Move = () => { };
        internal Action Speed = () => { };

        internal KeyboardController(KeyboardModel model, KeyTyper typer)
        {
            this.model = model;
            this.typer = typer;
        }

        internal void Handle(PadEvent input)
        {
            if (input.Button == PadButton.LT)
            {
                model.Capitals = input.Phase != PadPhase.Release;
                Changed();
                return;
            }
            if (input.Phase == PadPhase.Release) return;
            var repeat = input.Phase == PadPhase.Repeat;
            // A held button never runs ahead of what is being sent.
            var wait = repeat && typer != null && !typer.Idle;
            switch (input.Button)
            {
                case PadButton.Up: model.Move(0, -1); break;
                case PadButton.Down: model.Move(0, 1); break;
                case PadButton.Left: model.Move(-1, 0); break;
                case PadButton.Right: model.Move(1, 0); break;
                case PadButton.A:
                    var kind = model.Current.Kind;
                    if (repeat && (wait || !(kind == KeyKind.Char || kind == KeyKind.Space ||
                                             kind == KeyKind.Backspace || kind == KeyKind.Scan))) return;
                    Press(model.Current);
                    return;
                case PadButton.X: if (wait) return; Send(model.Backspace); break;
                case PadButton.Y: if (wait) return; Send(model.Space); break;
                case PadButton.LB: if (wait) return; Send(model.CursorLeft); break;
                case PadButton.RB: if (wait) return; Send(model.CursorRight); break;
                case PadButton.RT: if (repeat) return; model.NextPage(); break;
                case PadButton.Menu: if (!repeat) Enter(); return;
                case PadButton.B: if (!repeat) Close(); return;
                default: return;
            }
            Changed();
        }

        internal void Click(int row, int column)
        {
            model.MoveTo(row, column);
            Press(model.Current);
        }

        private void Press(KeyDef key)
        {
            switch (key.Kind)
            {
                case KeyKind.Page: model.Show(key.Page); break;
                case KeyKind.Hide: model.ToggleHidden(); break;
                case KeyKind.Move: Move(); break;
                case KeyKind.Speed: Speed(); break;
                case KeyKind.Close: Close(); return;
                case KeyKind.Enter: Enter(); return;
                case KeyKind.Modifier: model.Type(key); break;
                default: Send(() => model.Type(key)); break;
            }
            Changed();
        }

        private void Enter()
        {
            if (model.Editing)
            {
                Done();
                return;
            }
            Send(model.Enter);
            Changed();
        }

        private void Send(Func<TypeResult> type)
        {
            BeforeType();
            if (type() == TypeResult.NoKey) Note("Loc_Keyboard_NoKey");
        }
    }
}
