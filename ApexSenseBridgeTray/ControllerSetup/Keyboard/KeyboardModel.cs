using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Where a character sits on a layout.
    internal struct CharKey
    {
        internal ushort Scan;
        internal bool Extended, Shift, Ctrl, Alt;
        // The key only arms an accent; a space after it gives the character.
        internal bool Dead;
    }

    // The target window's keyboard layout.
    internal interface IKeyLayout
    {
        bool TryChar(char c, out CharKey key);
        // What a key position types, or '\0'.
        char CharAt(ushort scan);
        // Caps Lock is on and turns Shift around for this key.
        bool CapsInverts(char c, CharKey key);
    }

    internal enum KeyboardPage { Letters, Symbols, Keys }

    internal enum KeyKind { Char, Scan, Modifier, Space, Backspace, Enter, Page, Hide, Move, Speed, Close }

    internal sealed class KeyDef
    {
        internal KeyKind Kind;
        internal string Label;
        internal char Char;
        internal ushort Scan;
        internal bool Extended;
        internal KeyboardPage Page;
        internal double Width = 1;
    }

    internal enum TypeResult { Sent, NoKey, Nothing }

    // The keys on screen, the cursor on them, sticky keys and what was typed.
    // No window and no Windows in here. Nothing typed is ever logged or saved.
    internal sealed class KeyboardModel
    {
        internal const ushort ScanEsc = 0x01, ScanBackspace = 0x0E, ScanTab = 0x0F, ScanEnter = 0x1C,
            ScanCtrl = 0x1D, ScanConsole = 0x29, ScanShift = 0x2A, ScanAlt = 0x38, ScanSpace = 0x39,
            ScanHome = 0x47, ScanUp = 0x48, ScanPageUp = 0x49, ScanLeft = 0x4B, ScanRight = 0x4D,
            ScanEnd = 0x4F, ScanDown = 0x50, ScanPageDown = 0x51, ScanInsert = 0x52, ScanDelete = 0x53,
            ScanWin = 0x5B;
        internal static readonly string[] Modifiers = { "Ctrl", "Alt", "Shift", "Win" };
        private const int PreviewLimit = 500;
        // Digits, punctuation and the bottom row, without any letter row.
        private const int RowsWithoutLetters = 1;

        private readonly KeyTyper typer;
        private readonly StringBuilder typed = new StringBuilder();
        // 0 off, 1 for the next key, 2 until pressed again.
        private readonly int[] sticky = new int[4];
        private IKeyLayout layout;
        private List<List<KeyDef>> rows;

        internal KeyboardPage Page { get; private set; }
        internal int Row { get; private set; }
        internal int Column { get; private set; }
        // Held down for capital letters.
        internal bool Capitals;
        internal bool Hidden { get; private set; }
        internal int Caret { get; private set; }
        // Set by the host: a character without a key may then not be sent as Unicode.
        internal Func<bool> InGame = () => false;
        internal KeyTiming Timing = new KeyTiming();

        // Editing: the text is for one of our own fields and no keys are sent.
        internal KeyboardModel(KeyTyper typer, IKeyLayout layout, bool editing = false)
        {
            this.typer = typer;
            this.layout = layout;
            Editing = editing;
            Build();
            Row = 1;
        }

        internal bool Editing { get; private set; }
        // The longest text a field takes.
        internal int Limit = PreviewLimit;
        internal string Text { get { return typed.ToString(); } }

        internal void Edit(string text)
        {
            Forget();
            foreach (var c in (text ?? string.Empty))
                Insert(c);
        }

        internal IKeyLayout Layout
        {
            get { return layout; }
            set
            {
                layout = value;
                Build();
                Clamp();
            }
        }

        internal IList<List<KeyDef>> Rows { get { return rows; } }
        internal KeyDef Current { get { return rows[Row][Column]; } }
        internal int StickyState(string name) { return sticky[Array.IndexOf(Modifiers, name)]; }
        internal bool Shifted { get { return Capitals || sticky[2] > 0; } }

        internal string Preview { get { return Hidden ? new string('\u2022', typed.Length) : typed.ToString(); } }

        internal string LabelOf(KeyDef key)
        {
            return key.Kind == KeyKind.Char && Shifted ? char.ToUpperInvariant(key.Char).ToString() : key.Label;
        }

        private static KeyDef Char(char c)
        {
            return new KeyDef { Kind = KeyKind.Char, Char = c, Label = c.ToString() };
        }

        private static KeyDef Key(string label, ushort scan, bool extended = false)
        {
            return new KeyDef { Kind = KeyKind.Scan, Label = label, Scan = scan, Extended = extended };
        }

        private static KeyDef Command(KeyKind kind, string label, double width = 1.5)
        {
            return new KeyDef { Kind = kind, Label = label, Width = width };
        }

        private static KeyDef To(KeyboardPage page, string label)
        {
            return new KeyDef { Kind = KeyKind.Page, Page = page, Label = label, Width = 1.5 };
        }

        private static List<KeyDef> Chars(string text)
        {
            return text.Select(Char).ToList();
        }

        private void Build()
        {
            var result = new List<List<KeyDef>>();
            switch (Page)
            {
                case KeyboardPage.Letters:
                    result.Add(Chars("1234567890"));
                    // The three letter rows by position, so they read as this keyboard does.
                    foreach (var range in new[] { new[] { 0x10, 0x1B }, new[] { 0x1E, 0x28 }, new[] { 0x2B, 0x35 } })
                    {
                        var row = new List<KeyDef>();
                        for (var scan = range[0]; scan <= range[1]; scan++)
                        {
                            var c = layout.CharAt((ushort)scan);
                            if (char.IsLetter(c)) row.Add(Char(c));
                        }
                        if (row.Count > 0) result.Add(row);
                    }
                    // A layout without Latin letters still needs them for games.
                    if (result.Count < RowsWithoutLetters + 3)
                    {
                        result.RemoveRange(1, result.Count - 1);
                        result.Add(Chars("qwertyuiop"));
                        result.Add(Chars("asdfghjkl"));
                        result.Add(Chars("zxcvbnm"));
                    }
                    result.Add(Chars(".,-_'!?@:/"));
                    break;
                case KeyboardPage.Symbols:
                    result.Add(Chars("1234567890"));
                    result.Add(Chars("!@#$%^&*()"));
                    result.Add(Chars("-_=+[]{}\\|"));
                    result.Add(Chars(";:'\",.<>/?"));
                    result.Add(Chars("`~\u20AC\u00A3\u00A7\u00B0"));
                    break;
                default:
                    var functions = new List<KeyDef> { Key("Esc", ScanEsc) };
                    for (var i = 0; i < 12; i++)
                        functions.Add(Key("F" + (i + 1), (ushort)(i < 10 ? 0x3B + i : 0x57 + i - 10)));
                    result.Add(functions);
                    result.Add(new List<KeyDef>
                    {
                        // The key beside 1, which modded games open their console with.
                        Key("` ~", ScanConsole), Key("Tab", ScanTab), Key("Home", ScanHome, true),
                        Key("End", ScanEnd, true), Key("Delete", ScanDelete, true), Key("Insert", ScanInsert, true),
                        Key("PgUp", ScanPageUp, true), Key("PgDn", ScanPageDown, true)
                    });
                    result.Add(Modifiers.Select(m => Command(KeyKind.Modifier, m)).ToList());
                    result.Add(new List<KeyDef>
                    {
                        Key("\u2190", ScanLeft, true), Key("\u2191", ScanUp, true),
                        Key("\u2193", ScanDown, true), Key("\u2192", ScanRight, true)
                    });
                    break;
            }
            var bottom = new List<KeyDef>
            {
                Page == KeyboardPage.Letters ? To(KeyboardPage.Symbols, "123") : To(KeyboardPage.Letters, "ABC"),
                Page == KeyboardPage.Keys ? To(KeyboardPage.Symbols, "123") : To(KeyboardPage.Keys, "Keys"),
                Command(KeyKind.Space, "Space", 3), Command(KeyKind.Backspace, "\u232B"),
                Command(KeyKind.Enter, "Enter"), Command(KeyKind.Hide, "Hide"), Command(KeyKind.Move, "Move"),
                Command(KeyKind.Speed, "Speed"), Command(KeyKind.Close, "Close")
            };
            if (Page != KeyboardPage.Keys) bottom.Insert(2, Command(KeyKind.Modifier, "Shift"));
            // A field has no use for the keys page, or for where and how fast to type.
            if (Editing)
                bottom.RemoveAll(k => (k.Kind == KeyKind.Page && k.Page == KeyboardPage.Keys) ||
                                      k.Kind == KeyKind.Move || k.Kind == KeyKind.Speed);
            result.Add(bottom);
            rows = result;
        }

        internal void Show(KeyboardPage page)
        {
            if (page == Page) return;
            Page = page;
            Build();
            Clamp();
        }

        internal void NextPage()
        {
            Show((KeyboardPage)(((int)Page + 1) % (Editing ? 2 : 3)));
        }

        private void Clamp()
        {
            Row = Math.Max(0, Math.Min(Row, rows.Count - 1));
            Column = Math.Max(0, Math.Min(Column, rows[Row].Count - 1));
        }

        internal void MoveTo(int row, int column)
        {
            Row = row;
            Column = column;
            Clamp();
        }

        // Wraps at every edge. Up and down go to the key nearest underneath.
        internal void Move(int dx, int dy)
        {
            if (dx != 0) Column = (Column + dx + rows[Row].Count) % rows[Row].Count;
            if (dy == 0) return;
            var centre = Centre(rows[Row], Column);
            Row = (Row + dy + rows.Count) % rows.Count;
            var row = rows[Row];
            Column = Enumerable.Range(0, row.Count).OrderBy(i => Math.Abs(Centre(row, i) - centre)).First();
        }

        // Where a key's middle is, as a share of its row: every row is drawn full width.
        private static double Centre(IList<KeyDef> row, int column)
        {
            return (row.Take(column).Sum(k => k.Width) + row[column].Width / 2) / row.Sum(k => k.Width);
        }

        internal void ToggleHidden() { Hidden = !Hidden; }

        internal void Forget()
        {
            typed.Clear();
            Caret = 0;
        }

        // Keys that type, move or edit. Page, Hide, Move, Speed and Close are the caller's.
        internal TypeResult Type(KeyDef key)
        {
            switch (key.Kind)
            {
                case KeyKind.Char:
                    return TypeChar(Shifted ? char.ToUpperInvariant(key.Char) : key.Char);
                case KeyKind.Space: return Space();
                case KeyKind.Backspace: return Backspace();
                case KeyKind.Enter: return Enter();
                case KeyKind.Scan: return Physical(key.Scan, key.Extended);
                case KeyKind.Modifier:
                    var index = Array.IndexOf(Modifiers, key.Label);
                    sticky[index] = (sticky[index] + 1) % 3;
                    return TypeResult.Nothing;
                default: return TypeResult.Nothing;
            }
        }

        internal TypeResult Space() { return Physical(ScanSpace, false); }
        internal TypeResult Backspace() { return Physical(ScanBackspace, false); }
        internal TypeResult Enter() { return Physical(ScanEnter, false); }
        internal TypeResult CursorLeft() { return Physical(ScanLeft, true); }
        internal TypeResult CursorRight() { return Physical(ScanRight, true); }

        // Ctrl, Alt or Win is waiting: what follows is a shortcut, not text.
        private bool Shortcut { get { return sticky[0] > 0 || sticky[1] > 0 || sticky[3] > 0; } }

        private List<KeyStroke> Held(bool shift, bool ctrl, bool alt)
        {
            var held = new List<KeyStroke>();
            if (ctrl || sticky[0] > 0) held.Add(KeyStroke.Key(ScanCtrl));
            // Ctrl with Alt is AltGr, which is the right-hand Alt.
            if (ctrl && alt) held.Add(KeyStroke.Key(ScanAlt, true));
            else if (alt || sticky[1] > 0) held.Add(KeyStroke.Key(ScanAlt));
            if (shift) held.Add(KeyStroke.Key(ScanShift));
            if (sticky[3] > 0) held.Add(KeyStroke.Key(ScanWin, true));
            return held;
        }

        private void Used()
        {
            for (var i = 0; i < sticky.Length; i++)
                if (sticky[i] == 1) sticky[i] = 0;
        }

        private TypeResult Physical(ushort scan, bool extended)
        {
            var shortcut = Shortcut;
            if (!Editing) typer.Press(Held(sticky[2] > 0, false, false), KeyStroke.Key(scan, extended), Timing);
            if (shortcut) Forget();
            else Follow(scan);
            Used();
            return TypeResult.Sent;
        }

        private TypeResult TypeChar(char c)
        {
            var shortcut = Shortcut;
            CharKey key;
            if (Editing) { }
            else if (layout.TryChar(c, out key))
            {
                var shift = key.Shift;
                if (!shortcut && !key.Ctrl && !key.Alt && layout.CapsInverts(c, key)) shift = !shift;
                // A sticky Shift counts for shortcuts; for text the character decides.
                if (shortcut && sticky[2] > 0) shift = true;
                typer.Press(Held(shift, key.Ctrl, key.Alt), KeyStroke.Key(key.Scan, key.Extended), Timing);
                if (key.Dead) typer.Press(new KeyStroke[0], KeyStroke.Key(ScanSpace), Timing);
            }
            else
            {
                // A game reads keys, not text: better to say so than to lose it quietly.
                if (shortcut || InGame()) return TypeResult.NoKey;
                typer.Press(new KeyStroke[0], new KeyStroke { Unicode = c }, Timing);
            }
            if (shortcut) Forget();
            else Insert(c);
            Used();
            return TypeResult.Sent;
        }

        private void Insert(char c)
        {
            if (typed.Length >= Limit)
            {
                if (Editing) return;
                typed.Remove(0, 1);
                Caret = Math.Max(0, Caret - 1);
            }
            typed.Insert(Caret++, c);
        }

        // Keeps the copy of what was typed in step with an editing key.
        private void Follow(ushort scan)
        {
            switch (scan)
            {
                case ScanSpace: Insert(' '); break;
                case ScanBackspace: if (Caret > 0) typed.Remove(--Caret, 1); break;
                case ScanDelete: if (Caret < typed.Length) typed.Remove(Caret, 1); break;
                case ScanLeft: Caret = Math.Max(0, Caret - 1); break;
                case ScanRight: Caret = Math.Min(typed.Length, Caret + 1); break;
                case ScanHome: Caret = 0; break;
                case ScanEnd: Caret = typed.Length; break;
                case ScanInsert: break;
                // Sent, or somewhere else: the field's content is no longer known.
                default: Forget(); break;
            }
        }
    }
}
