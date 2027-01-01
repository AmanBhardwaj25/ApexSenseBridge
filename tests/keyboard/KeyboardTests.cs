using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.ControllerSetup;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Stands in for the Tray's plain fields, which need the whole desktop editor.
    internal sealed class PlainTextEntry : ITextEntry
    {
        public System.Windows.FrameworkElement View { get { return null; } }
        public bool IsOpen { get { return false; } }
        public void EditText(TextRequest request, Action<string> done) { }
        public void PickKey(string title, Action<string> done) { }
        public void Handle(PadEvent input) { }
        public void Cancel() { }
    }
}

namespace ApexSenseBridgeTray.KeyboardTests
{
    // Keeps every stroke. Nothing here ever reaches Windows.
    internal sealed class FakeSink : IKeySink
    {
        internal readonly List<KeyStroke> Strokes = new List<KeyStroke>();
        internal readonly List<long> Times = new List<long>();
        internal bool Refuse;
        private readonly Stopwatch watch = Stopwatch.StartNew();

        public bool Send(KeyStroke stroke)
        {
            lock (Strokes)
            {
                Strokes.Add(stroke);
                Times.Add(watch.ElapsedMilliseconds);
            }
            return !Refuse;
        }

        internal string Text
        {
            get
            {
                lock (Strokes)
                    return string.Join(" ", Strokes.Select(s =>
                        (s.Unicode != '\0' ? "u" + s.Unicode : s.Scan.ToString("X2") + (s.Extended ? "e" : "")) +
                        (s.Up ? "-" : "+")).ToArray());
            }
        }

        // Keys that went down and did not come up.
        internal int Stuck
        {
            get
            {
                var down = new List<string>();
                lock (Strokes)
                    foreach (var s in Strokes)
                    {
                        var key = s.Scan + "/" + s.Extended + "/" + (int)s.Unicode;
                        if (s.Up) down.RemoveAll(k => k == key);
                        else down.Add(key);
                    }
                return down.Count;
            }
        }
    }

    // A layout from its rows, plain and with Shift, plus AltGr and dead keys.
    internal sealed class FakeLayout : IKeyLayout
    {
        private readonly Dictionary<ushort, char> keys = new Dictionary<ushort, char>();
        private readonly Dictionary<char, CharKey> chars = new Dictionary<char, CharKey>();
        internal bool CapsLock;

        private void Row(ushort first, string plain, string shifted)
        {
            for (var i = 0; i < plain.Length; i++)
            {
                var scan = (ushort)(first + i);
                keys[scan] = plain[i];
                Add(plain[i], new CharKey { Scan = scan });
                Add(shifted[i], new CharKey { Scan = scan, Shift = true });
            }
        }

        private void Add(char c, CharKey key)
        {
            if (!chars.ContainsKey(c)) chars[c] = key;
        }

        private void AltGr(char c, ushort scan)
        {
            chars[c] = new CharKey { Scan = scan, Ctrl = true, Alt = true };
        }

        private void Dead(params char[] dead)
        {
            foreach (var c in dead)
            {
                var key = chars[c];
                key.Dead = true;
                chars[c] = key;
            }
        }

        private FakeLayout Space()
        {
            chars[' '] = new CharKey { Scan = 0x39 };
            return this;
        }

        internal static FakeLayout US()
        {
            var layout = new FakeLayout();
            layout.Row(0x29, "`", "~");
            layout.Row(0x02, "1234567890-=", "!@#$%^&*()_+");
            layout.Row(0x10, "qwertyuiop[]", "QWERTYUIOP{}");
            layout.Row(0x1E, "asdfghjkl;'", "ASDFGHJKL:\"");
            layout.Row(0x2B, "\\zxcvbnm,./", "|ZXCVBNM<>?");
            return layout.Space();
        }

        internal static FakeLayout UK()
        {
            var layout = new FakeLayout();
            layout.Row(0x29, "`", "\u00AC");
            layout.Row(0x02, "1234567890-=", "!\"\u00A3$%^&*()_+");
            layout.Row(0x10, "qwertyuiop[]", "QWERTYUIOP{}");
            layout.Row(0x1E, "asdfghjkl;'", "ASDFGHJKL:@");
            layout.Row(0x2B, "#zxcvbnm,./", "~ZXCVBNM<>?");
            layout.Row(0x56, "\\", "|");
            layout.AltGr('\u20AC', 0x05);
            return layout.Space();
        }

        internal static FakeLayout German()
        {
            var layout = new FakeLayout();
            layout.Row(0x29, "^", "\u00B0");
            layout.Row(0x02, "1234567890\u00DF\u00B4", "!\"\u00A7$%&/()=?`");
            layout.Row(0x10, "qwertzuiop\u00FC+", "QWERTZUIOP\u00DC*");
            layout.Row(0x1E, "asdfghjkl\u00F6\u00E4", "ASDFGHJKL\u00D6\u00C4");
            layout.Row(0x2B, "#yxcvbnm,.-", "'YXCVBNM;:_");
            layout.AltGr('@', 0x10);
            layout.AltGr('\u20AC', 0x12);
            layout.AltGr('~', 0x1B);
            layout.Dead('^', '\u00B4', '`');
            return layout.Space();
        }

        internal static FakeLayout French()
        {
            var layout = new FakeLayout();
            layout.Row(0x02, "&\u00E9\"'(-\u00E8_\u00E7\u00E0)=", "1234567890\u00B0+");
            layout.Row(0x10, "azertyuiop^$", "AZERTYUIOP\u00A8\u00A3");
            layout.Row(0x1E, "qsdfghjklm\u00F9", "QSDFGHJKLM%");
            layout.Row(0x2B, "*wxcvbn,;:!", "\u00B5WXCVBN?./\u00A7");
            layout.AltGr('@', 0x0B);
            layout.Dead('^', '\u00A8');
            return layout.Space();
        }

        // US with the accents on dead keys.
        internal static FakeLayout International()
        {
            var layout = US();
            layout.Dead('\'', '"', '`', '~', '^');
            return layout;
        }

        public bool TryChar(char c, out CharKey key) { return chars.TryGetValue(c, out key); }

        public char CharAt(ushort scan)
        {
            char found;
            return keys.TryGetValue(scan, out found) ? found : '\0';
        }

        public bool CapsInverts(char c, CharKey key) { return CapsLock && char.IsLetter(c); }
    }

    // A model with its keys, pumped by a clock of its own.
    internal sealed class Rig
    {
        internal readonly FakeSink Sink = new FakeSink();
        internal readonly KeyTyper Typer;
        internal readonly KeyboardModel Model;
        internal long Now;

        internal Rig(IKeyLayout layout)
        {
            Typer = new KeyTyper(Sink);
            Model = new KeyboardModel(Typer, layout);
        }

        internal void Drain()
        {
            while (!Typer.Idle)
            {
                Typer.Pump(Now);
                Now += 1;
            }
        }

        internal string Take()
        {
            Drain();
            var text = Sink.Text;
            Sink.Strokes.Clear();
            Sink.Times.Clear();
            return text;
        }

        internal KeyDef Find(string label)
        {
            return Model.Rows.SelectMany(r => r).First(k => k.Label == label);
        }

        internal TypeResult Char(char c)
        {
            return Model.Type(new KeyDef { Kind = KeyKind.Char, Char = c });
        }
    }

    // The engine's virtual keyboard: keeps the lines, sends nothing.
    internal sealed class FakeEngineKeys : IEngineKeys
    {
        internal bool On = true;
        internal readonly List<string> Sent = new List<string>();
        private readonly List<ushort> down = new List<ushort>();

        public bool Available { get { return On; } }
        public bool TryDown(ushort scan)
        {
            if (!On) return false;
            down.Add(scan);
            Sent.Add(scan.ToString("X2") + "+");
            return true;
        }
        public bool Up(ushort scan)
        {
            if (!down.Remove(scan)) return false;
            Sent.Add(scan.ToString("X2") + "-");
            return true;
        }
        public bool TryTap(IList<ushort> scans)
        {
            if (!On) return false;
            Sent.Add("tap " + string.Join(" ", scans.Select(s => s.ToString("X2")).ToArray()));
            return true;
        }
        internal string Take()
        {
            var text = string.Join(" ", Sent.ToArray());
            Sent.Clear();
            return text;
        }
    }

    internal static class Program
    {
        private static readonly PadButton[] Directions = { PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right };
        private static int passed, failed;

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint thread);

        private static void Check(bool ok, string name)
        {
            if (ok) passed++;
            else
            {
                failed++;
                Console.WriteLine("FAILED: " + name);
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            var root = args[0];
            var data = DataFolder.Root;
            if (data == DataFolder.RealRoot) throw new InvalidOperationException("Not isolated.");
            foreach (var test in new Action[]
            {
                Layouts, Shift, DeadKeys, NoKey, Timing, NothingHeld, Sticky, CursorAndPreview,
                () => Settings(data), Controller, () => Scripted(data), OneAtATime, Fullscreen, CapsSource, TextEntry, PickKey, RealLayout,
                () => ActionAndDefaults(data), () => Languages(root), Routing, RoutedTaps
            })
            {
                try { test(); }
                catch (Exception error)
                {
                    failed++;
                    Console.WriteLine("FAILED: " + test.Method.Name + ": " + error);
                }
            }
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        private static string Letters(KeyboardModel model, int row)
        {
            return new string(model.Rows[row].Select(k => k.Char).ToArray());
        }

        private static void Layouts()
        {
            var us = new Rig(FakeLayout.US()).Model;
            Check(Letters(us, 1) == "qwertyuiop" && Letters(us, 2) == "asdfghjkl" && Letters(us, 3) == "zxcvbnm", "US");
            Check(Letters(new Rig(FakeLayout.UK()).Model, 1) == "qwertyuiop", "UK");
            var german = new Rig(FakeLayout.German()).Model;
            Check(Letters(german, 1) == "qwertzuiop\u00FC" && Letters(german, 2) == "asdfghjkl\u00F6\u00E4" &&
                  Letters(german, 3) == "yxcvbnm", "German: " + Letters(german, 1));
            var french = new Rig(FakeLayout.French()).Model;
            Check(Letters(french, 1) == "azertyuiop" && Letters(french, 2) == "qsdfghjklm\u00F9" &&
                  Letters(french, 3) == "wxcvbn", "French: " + Letters(french, 2));
            Check(Letters(new Rig(new FakeLayout()).Model, 1) == "qwertyuiop", "a layout without letters still has them");

            // The same character, each layout's own key.
            var rig = new Rig(FakeLayout.US());
            rig.Char('@');
            Check(rig.Take() == "2A+ 03+ 03- 2A-", "US @");
            rig.Model.Layout = FakeLayout.UK();
            rig.Char('@');
            Check(rig.Take() == "2A+ 28+ 28- 2A-", "UK @");
            rig.Model.Layout = FakeLayout.German();
            rig.Char('@');
            Check(rig.Take() == "1D+ 38e+ 10+ 10- 38e- 1D-", "German AltGr @");
            rig.Char('z');
            Check(rig.Take() == "15+ 15-", "German z");
            rig.Model.Layout = FakeLayout.French();
            rig.Char('a');
            rig.Char('1');
            Check(rig.Take() == "10+ 10- 2A+ 02+ 02- 2A-", "French a and 1");

            rig.Model.Show(KeyboardPage.Keys);
            rig.Model.Type(rig.Find("` ~"));
            Check(rig.Take() == "29+ 29-", "the console key is the position beside 1 on every layout");
            rig.Model.Type(rig.Find("F1"));
            rig.Model.Type(rig.Find("F11"));
            rig.Model.Type(rig.Find("\u2191"));
            Check(rig.Take() == "3B+ 3B- 57+ 57- 48e+ 48e-", "function and arrow keys");
            foreach (KeyboardPage page in Enum.GetValues(typeof(KeyboardPage)))
            {
                rig.Model.Show(page);
                var bottom = rig.Model.Rows.Last();
                Check(bottom.Any(k => k.Kind == KeyKind.Close) && bottom.Any(k => k.Kind == KeyKind.Hide),
                    "close and hide on " + page);
            }
        }

        private static void Shift()
        {
            var rig = new Rig(FakeLayout.US());
            rig.Char('A');
            rig.Char('a');
            Check(rig.Take() == "2A+ 1E+ 1E- 2A- 1E+ 1E-", "Shift around each capital only");
            rig.Model.Capitals = true;
            var q = rig.Model.Rows[1][0];
            Check(rig.Model.LabelOf(q) == "Q", "capitals shown");
            rig.Model.Type(q);
            Check(rig.Take() == "2A+ 10+ 10- 2A-", "held capitals");
            rig.Model.Capitals = false;

            var caps = FakeLayout.US();
            caps.CapsLock = true;
            rig.Model.Layout = caps;
            rig.Char('a');
            rig.Char('A');
            rig.Char('!');
            Check(rig.Take() == "2A+ 1E+ 1E- 2A- 1E+ 1E- 2A+ 02+ 02- 2A-", "Caps Lock is allowed for");
        }

        private static void DeadKeys()
        {
            var rig = new Rig(FakeLayout.International());
            rig.Char('\'');
            Check(rig.Take() == "28+ 28- 39+ 39-", "a dead key is followed by a space");
            rig.Char('"');
            Check(rig.Take() == "2A+ 28+ 28- 2A- 39+ 39-", "with Shift");
            rig.Char('a');
            Check(rig.Take() == "1E+ 1E-", "letters are not affected");
            Check(rig.Model.Preview == "'\"a", "each shows once");
        }

        private static void NoKey()
        {
            var rig = new Rig(FakeLayout.US());
            Check(rig.Char('\u20AC') == TypeResult.Sent && rig.Take() == "u\u20AC+ u\u20AC-", "Unicode outside games");
            rig.Model.InGame = () => true;
            Check(rig.Char('\u20AC') == TypeResult.NoKey && rig.Take() == "" && rig.Model.Preview == "\u20AC",
                "refused in a game");
            string note = null;
            var controller = new KeyboardController(rig.Model, rig.Typer) { Note = key => note = key };
            rig.Model.Show(KeyboardPage.Symbols);
            for (var r = 0; r < rig.Model.Rows.Count; r++)
                for (var c = 0; c < rig.Model.Rows[r].Count; c++)
                    if (rig.Model.Rows[r][c].Char == '\u20AC') controller.Click(r, c);
            Check(note == "Loc_Keyboard_NoKey", "and the user is told");
        }

        private static void Timing()
        {
            var rig = new Rig(FakeLayout.US());
            rig.Char('A');
            var sent = new List<string>();
            for (long now = 1000; !rig.Typer.Idle; now++)
            {
                var before = rig.Sink.Strokes.Count;
                rig.Typer.Pump(now);
                if (rig.Sink.Strokes.Count > before) sent.Add((now - 1000).ToString());
            }
            // Shift, gap, key held 30, gap, Shift up.
            Check(string.Join(",", sent.ToArray()) == "0,20,50,70", "default timing: " + string.Join(",", sent.ToArray()));

            rig.Sink.Strokes.Clear();
            rig.Model.Timing = new KeyTiming { HoldMs = 90, GapMs = 70 };
            rig.Char('a');
            rig.Char('a');
            Check(rig.Typer.Pump(5000) == 90 && rig.Typer.Pump(5050) == 40, "asks to be called when due");
            Check(rig.Sink.Strokes.Count == 1, "nothing early");
            // Called very late, still one stroke a call and the full gap after it.
            rig.Typer.Pump(9000);
            Check(rig.Sink.Strokes.Count == 2 && rig.Typer.Pump(9001) == 69, "a late call does not bunch keys");
            rig.Typer.Abort();
        }

        private static void Routing()
        {
            var engine = new FakeEngineKeys();
            var windows = new FakeSink();
            var sink = new RoutedKeySink(() => engine, windows);
            var typer = new KeyTyper(sink);
            var model = new KeyboardModel(typer, FakeLayout.US());
            Action drain = () => { for (var i = 0; !typer.Idle; i++) typer.Pump(i * 1000); };
            Action<char> type = c => model.Type(new KeyDef { Kind = KeyKind.Char, Char = c });

            type('A');
            model.CursorLeft();
            drain();
            Check(engine.Take() == "2A+ 1E+ 1E- 2A- E04B+ E04B-" && windows.Text == "", "keys go to the engine");
            // No key on the layout: Windows, as a character.
            type('\u00E9');
            drain();
            Check(engine.Take() == "" && windows.Text == "u\u00E9+ u\u00E9-", "a character without a key");
            windows.Strokes.Clear();

            engine.On = false;
            type('a');
            drain();
            Check(engine.Take() == "" && windows.Text == "1E+ 1E-", "without the engine, as before");
            windows.Strokes.Clear();

            // Released the way it was pressed, whichever way the engine changed.
            engine.On = true;
            type('A');
            typer.Pump(1000000);
            engine.On = false;
            for (var i = 0; !typer.Idle; i++) typer.Pump(2000000 + i * 1000);
            Check(engine.Take() == "2A+ 2A-" && windows.Text == "1E+ 1E-", "lost in the middle of a press");
            windows.Strokes.Clear();
            type('A');
            typer.Pump(3000000);
            engine.On = true;
            for (var i = 0; !typer.Idle; i++) typer.Pump(4000000 + i * 1000);
            Check(engine.Take() == "1E+ 1E-" && windows.Text == "2A+ 2A-", "found in the middle of a press");
            windows.Strokes.Clear();

            type('A');
            typer.Pump(5000000);
            typer.Pump(6000000);
            typer.Abort();
            Check(engine.Take() == "2A+ 1E+ 1E- 2A-" && windows.Text == "" && typer.HeldCount == 0, "abort");
        }

        private static void RoutedTaps()
        {
            var scans = new Dictionary<ushort, uint>
            { { 0x11, 0x1D }, { 0x10, 0x2A }, { 0x1B, 0x01 }, { 0x5B, 0xE05B }, { 0x4D, 0x32 }, { 0x25, 0x4B },
              { 0xAD, 0xE020 }, { 0xAF, 0xE030 }, { 0xB3, 0xE022 } };
            Func<ushort, uint> scanOf = k => scans.ContainsKey(k) ? scans[k] : 0;
            var engine = new FakeEngineKeys();
            Func<ushort[], bool> tap = keys => EngineKeyCodes.TryTap(engine, keys, scanOf);
            Check(tap(new ushort[] { 0x11, 0x10, 0x1B }) && engine.Take() == "tap 1D 2A 01", "task manager");
            Check(tap(new ushort[] { 0x5B, 0x4D }) && engine.Take() == "tap E05B 32", "minimise all");
            Check(tap(new ushort[] { 0x5B, 0x2C }) && engine.Take() == "tap E05B E037", "screenshot");
            Check(EngineKeyCodes.ScanOf(0x25, scanOf) == 0xE04B, "arrows are extended");
            foreach (ushort media in new ushort[] { 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB3 })
                Check(!tap(new[] { media }), "media keys stay with Windows");
            Check(!tap(new ushort[] { 0x5B, 0xAD }) && !tap(new ushort[] { 0x99 }) && engine.Take() == "",
                "all of a chord or none");
            engine.On = false;
            Check(!tap(new ushort[] { 0x5B, 0x4D }) && !EngineKeyCodes.TryTap(null, new ushort[] { 0x4D }, scanOf),
                "no engine");
            var usable = Enumerable.Range(0, 0x100).Concat(Enumerable.Range(0xE000, 0x100))
                .Count(s => EngineKeyCodes.OnUsb((ushort)s));
            Check(usable == 123, "the engine's count of USB keys: " + usable);
        }

        private static void NothingHeld()
        {
            // Stopped at every point of a press with all four modifiers.
            for (var steps = 0; steps <= 12; steps++)
            {
                var rig = new Rig(FakeLayout.US());
                rig.Model.Show(KeyboardPage.Keys);
                foreach (var name in KeyboardModel.Modifiers) rig.Model.Type(rig.Find(name));
                rig.Model.Type(rig.Find("F1"));
                for (var i = 0; i < steps; i++) rig.Typer.Pump(i * 1000);
                rig.Typer.Abort();
                Check(rig.Sink.Stuck == 0 && rig.Typer.HeldCount == 0 && rig.Typer.Idle, "stopped after " + steps);
                var count = rig.Sink.Strokes.Count;
                rig.Typer.Pump(100000);
                Check(rig.Sink.Strokes.Count == count, "nothing more after a stop");
            }

            var refused = new Rig(FakeLayout.US());
            var told = 0;
            refused.Typer.Refused += () => told++;
            refused.Sink.Refuse = true;
            refused.Char('a');
            refused.Drain();
            Check(told == 2 && refused.Typer.HeldCount == 0, "a refused key is reported");

            // The real thread, with the fake output.
            var sink = new FakeSink();
            var typer = new KeyTyper(sink);
            var model = new KeyboardModel(typer, FakeLayout.US());
            var pump = new KeyTyperThread(typer);
            foreach (var c in "Ab") model.Type(new KeyDef { Kind = KeyKind.Char, Char = c });
            var watch = Stopwatch.StartNew();
            while (!typer.Idle && watch.ElapsedMilliseconds < 3000) Thread.Sleep(5);
            Thread.Sleep(50);
            Check(sink.Strokes.Count == 6 && sink.Stuck == 0, "the thread sends everything: " + sink.Text);
            Check(sink.Times[2] - sink.Times[1] >= 29, "held at least 30 ms: " + (sink.Times[2] - sink.Times[1]));
            model.Timing = new KeyTiming { HoldMs = 500, GapMs = 500 };
            model.Type(new KeyDef { Kind = KeyKind.Char, Char = 'C' });
            Thread.Sleep(100);
            pump.Dispose();
            Check(sink.Stuck == 0 && typer.Idle, "closing the thread releases");
        }

        private static void Sticky()
        {
            var rig = new Rig(FakeLayout.US());
            var model = rig.Model;
            model.Show(KeyboardPage.Keys);
            model.Type(rig.Find("Ctrl"));
            Check(model.StickyState("Ctrl") == 1 && rig.Take() == "", "a modifier alone sends nothing");
            model.Show(KeyboardPage.Letters);
            rig.Char('c');
            Check(rig.Take() == "1D+ 2E+ 2E- 1D-" && model.StickyState("Ctrl") == 0, "Ctrl+C, once");
            Check(model.Preview == "", "a shortcut is not text");

            model.Show(KeyboardPage.Keys);
            model.Type(rig.Find("Ctrl"));
            model.Type(rig.Find("Ctrl"));
            model.Show(KeyboardPage.Letters);
            rig.Char('a');
            rig.Char('a');
            Check(rig.Take() == "1D+ 1E+ 1E- 1D- 1D+ 1E+ 1E- 1D-" && model.StickyState("Ctrl") == 2, "locked");
            model.Show(KeyboardPage.Keys);
            model.Type(rig.Find("Ctrl"));
            Check(model.StickyState("Ctrl") == 0, "and off");

            model.Type(rig.Find("Alt"));
            model.Type(rig.Find("F1"));
            model.Type(rig.Find("Shift"));
            model.Type(rig.Find("Tab"));
            Check(rig.Take() == "38+ 3B+ 3B- 38- 2A+ 0F+ 0F- 2A-", "Alt+F1 and Shift+Tab");
            model.InGame = () => true;
            model.Type(rig.Find("Ctrl"));
            Check(rig.Char('\u20AC') == TypeResult.NoKey && rig.Take() == "", "no Unicode in a shortcut");
        }

        private static void CursorAndPreview()
        {
            var rig = new Rig(FakeLayout.US());
            var model = rig.Model;
            model.MoveTo(1, 0);
            model.Move(-1, 0);
            Check(model.Current.Char == 'p', "wraps left");
            model.Move(1, 0);
            Check(model.Current.Char == 'q', "wraps right");
            model.MoveTo(0, 0);
            model.Move(0, -1);
            Check(model.Row == model.Rows.Count - 1, "wraps up");
            model.Move(0, 1);
            Check(model.Row == 0, "wraps down");

            foreach (var c in "helo") rig.Char(c);
            model.CursorLeft();
            rig.Char('l');
            Check(model.Preview == "hello" && model.Caret == 4, "cursor and insert: " + model.Preview);
            model.CursorRight();
            model.Space();
            rig.Char('x');
            model.Backspace();
            Check(model.Preview == "hello ", "space and delete");
            model.ToggleHidden();
            Check(model.Preview == new string('\u2022', 6), "hidden");
            model.ToggleHidden();
            model.Enter();
            Check(model.Preview == "", "Enter clears it");
            var sent = rig.Take();
            Check(sent.Contains("4Be+ 4Be-") && sent.Contains("4De+ 4De-"), "the cursor keys are sent");
        }

        private static void Settings(string data)
        {
            var folder = Path.Combine(data, "settings");
            var settings = new KeyboardSettings(folder);
            Check(settings.TimingFor("game.exe").HoldMs == 30 && settings.TimingFor(null).GapMs == 20 && !settings.Top,
                "defaults");
            settings.CycleSpeed("game.exe");
            settings.Top = true;
            var again = new KeyboardSettings(folder);
            Check(again.TimingFor("GAME.EXE").HoldMs == 50 && again.SpeedOf("game.exe") == 1 && again.Top, "kept");
            Check(again.TimingFor("other.exe").HoldMs == 30, "per app");
            again.CycleSpeed("game.exe");
            again.CycleSpeed("game.exe");
            Check(new KeyboardSettings(folder).SpeedOf("game.exe") == 0, "round to normal");
            File.WriteAllText(Path.Combine(folder, KeyboardSettings.FileName), "not json");
            Check(new KeyboardSettings(folder).TimingFor("game.exe").HoldMs == 30, "damaged file");
            File.WriteAllText(Path.Combine(folder, KeyboardSettings.FileName),
                "{\"Apps\":{\"game.exe\":[100000,-4],\"odd.exe\":[1]}}");
            var clamped = new KeyboardSettings(folder).TimingFor("game.exe");
            Check(clamped.HoldMs == 500 && clamped.GapMs == 5, "hand-edited values are bounded");
        }

        private static void Controller()
        {
            var rig = new Rig(FakeLayout.US());
            var closed = 0;
            var controller = new KeyboardController(rig.Model, rig.Typer) { Close = () => closed++ };
            Action<PadButton, PadPhase> send = (button, phase) => controller.Handle(new PadEvent(button, phase));
            send(PadButton.A, PadPhase.Press);
            send(PadButton.A, PadPhase.Repeat);
            send(PadButton.X, PadPhase.Repeat);
            Check(rig.Take() == "10+ 10-", "a repeat does not run ahead of the output");
            send(PadButton.A, PadPhase.Repeat);
            send(PadButton.A, PadPhase.Release);
            Check(rig.Take() == "10+ 10-", "it repeats once the last is out");
            send(PadButton.X, PadPhase.Press);
            send(PadButton.Y, PadPhase.Press);
            send(PadButton.LB, PadPhase.Press);
            send(PadButton.RB, PadPhase.Press);
            send(PadButton.Menu, PadPhase.Press);
            send(PadButton.Menu, PadPhase.Repeat);
            Check(rig.Take() == "0E+ 0E- 39+ 39- 4Be+ 4Be- 4De+ 4De- 1C+ 1C-", "X, Y, LB, RB and Menu");
            send(PadButton.LT, PadPhase.Press);
            send(PadButton.A, PadPhase.Press);
            send(PadButton.LT, PadPhase.Release);
            send(PadButton.A, PadPhase.Press);
            Check(rig.Take() == "2A+ 10+ 10- 2A- 10+ 10-", "LT held gives capitals");
            send(PadButton.RT, PadPhase.Press);
            Check(rig.Model.Page == KeyboardPage.Symbols, "RT turns the page");
            send(PadButton.RT, PadPhase.Press);
            send(PadButton.RT, PadPhase.Press);
            Check(rig.Model.Page == KeyboardPage.Letters, "and round again");
            send(PadButton.B, PadPhase.Press);
            Check(closed == 1, "B closes");
        }

        // A session fed by add-on button names, as the strip's would be.
        private static PadSession Session(Action<PadEvent> handle)
        {
            return new PadSession(handle, null, true, work => work())
            { LimitWhenBlocked = false, PlayniteConnected = () => true };
        }

        // Only controller buttons, through the same session the Tray's other views use.
        private static void Scripted(string data)
        {
            var rig = new Rig(FakeLayout.US());
            var controller = new KeyboardController(rig.Model, rig.Typer);
            var ended = false;
            var session = Session(controller.Handle);
            controller.Close = session.RequestClose;
            session.Closed = () => ended = true;
            var now = new DateTime(2026, 1, 1);
            Action<string, bool> set = (name, down) => session.Playnite(name, down, now = now.AddMilliseconds(20));
            Action<string> tap = name =>
            {
                set(name, true);
                set(name, false);
                rig.Drain();
            };
            // A button still down when it opens, as read directly: ignored until let go.
            var early = new Rig(FakeLayout.US());
            var direct = new PadSession(new KeyboardController(early.Model, early.Typer).Handle, null, true,
                work => work()) { LimitWhenBlocked = false };
            direct.Start();
            direct.XInput(1, PadReader.Rest(), now);
            direct.Tick(now.AddSeconds(2));
            direct.XInput(0, PadReader.Rest(), now.AddSeconds(2));
            early.Drain();
            Check(early.Sink.Strokes.Count == 0, "what is held when it opens types nothing");
            direct.XInput(1, PadReader.Rest(), now.AddSeconds(3));
            early.Drain();
            Check(early.Sink.Strokes.Count == 2, "the next press types");
            direct.End();

            session.Start();
            session.Tick(now);
            Action<char> type = wanted =>
            {
                var model = rig.Model;
                var row = model.Rows.Select((r, i) => new { r, i }).First(x => x.r.Any(k => k.Char == wanted)).i;
                while (model.Row != row) tap("DPadDown");
                var guard = 0;
                while (model.Current.Char != wanted && guard++ < 20) tap("DPadRight");
                tap("A");
            };
            set("TriggerLeft", true);
            type('s');
            set("TriggerLeft", false);
            foreach (var c in "ecret") type(c);
            tap("Y");
            type('x');
            tap("X");
            tap("TriggerRight");
            type('!');
            Check(rig.Model.Preview == "Secret !", "typed with the controller: " + rig.Model.Preview);
            const string expected =
                "2A+ 1F+ 1F- 2A- 12+ 12- 2E+ 2E- 13+ 13- 12+ 12- 14+ 14- 39+ 39- 2D+ 2D- 0E+ 0E- 2A+ 02+ 02- 2A-";
            Check(rig.Sink.Text == expected, "what went out: " + rig.Sink.Text);
            set("B", true);
            Check(!ended, "stays until B is up, so the game does not get it");
            set("B", false);
            session.Tick(now);
            Check(ended && rig.Sink.Stuck == 0, "closed with nothing held");

            // Nothing typed reaches a file or a log.
            new KeyboardSettings(data).CycleSpeed("game.exe");
            var files = Directory.GetFiles(data, "*", SearchOption.AllDirectories);
            Check(files.Length > 0 && files.All(f => File.ReadAllText(f)
                .IndexOf("ecret", StringComparison.OrdinalIgnoreCase) < 0), "no typed text in a file");
        }

        // The strip and the other views never hold the controller together.
        private static void OneAtATime()
        {
            var busy = true;
            var opened = 0;
            var order = new List<string>();
            PadSession session = null;
            var slot = new KeyboardSlot { Busy = () => busy };
            slot.Create = () =>
            {
                opened++;
                session = Session(input => { });
                session.Closed = () => order.Add("strip closed");
                session.Start();
                return session;
            };
            slot.Toggle();
            Check(opened == 0 && !slot.IsOpen, "ignored while the panel or setup is open");
            Check(!slot.CloseThen(() => order.Add("no")), "nothing to close: the caller goes ahead");

            busy = false;
            slot.Toggle();
            Check(opened == 1 && slot.IsOpen, "opens");
            var now = new DateTime(2026, 1, 1);
            session.Playnite("A", true, now);
            Check(slot.CloseThen(() => order.Add("panel")), "the panel is asked for");
            Check(order.Count == 0, "it waits while a button is down");
            session.Playnite("A", false, now);
            Check(string.Join(",", order.ToArray()) == "strip closed,panel" && !slot.IsOpen,
                "the strip closes first: " + string.Join(",", order.ToArray()));

            order.Clear();
            slot.Toggle();
            slot.Toggle();
            Check(!slot.IsOpen && order.Count == 1, "the action again closes it, and no panel follows");

            order.Clear();
            slot.Toggle();
            session.Playnite("A", true, now);
            slot.CloseThen(() => order.Add("panel"));
            slot.End();
            Check(string.Join(",", order.ToArray()) == "strip closed" && !slot.IsOpen,
                "a stop opens nothing in its place");

            slot.Create = () => null;
            slot.Toggle();
            Check(!slot.IsOpen, "a strip that cannot open");
        }

        private static void Fullscreen()
        {
            var notice = new FullscreenNotice();
            Check(!notice.Due(5, "game.exe") && !notice.Due(2, "game.exe"), "said for the full screen state only");
            Check(notice.Due(3, "game.exe"), "said for a full screen game");
            Check(!notice.Due(3, "game.exe") && !notice.Due(3, "GAME.EXE"), "once per app");
            Check(notice.Due(3, "other.exe"), "and again for another app");

            // A strip that cannot be seen: B still closes it, from every page.
            foreach (KeyboardPage page in Enum.GetValues(typeof(KeyboardPage)))
            {
                var rig = new Rig(FakeLayout.US());
                var controller = new KeyboardController(rig.Model, rig.Typer);
                PadSession session = null;
                var slot = new KeyboardSlot();
                slot.Create = () =>
                {
                    session = Session(controller.Handle);
                    controller.Close = session.RequestClose;
                    session.Start();
                    return session;
                };
                slot.Toggle();
                rig.Model.Show(page);
                var now = new DateTime(2026, 1, 1);
                session.Playnite("B", true, now);
                session.Playnite("B", false, now);
                Check(!slot.IsOpen && rig.Take() == "", "B closes it and types nothing: " + page);
            }
        }

        private static void CapsSource()
        {
            var asked = 0;
            Func<bool> thread = () =>
            {
                asked++;
                return true;
            };
            Check(!CapsLockState.Decide(new[] { 0, 2 }, thread) && asked == 0, "the lights overrule the thread");
            Check(CapsLockState.Decide(new[] { 0, 4 }, thread), "one light is enough");
            Check(CapsLockState.Decide(new int[0], thread) && asked == 1, "no keyboard answers: the thread");

            var layout = new WindowsKeyLayout(GetKeyboardLayout(0));
            CharKey key;
            if (!layout.TryChar('a', out key)) return;
            layout.CapsLock = () => false;
            Check(!layout.CapsInverts('a', key), "Caps Lock off");
            layout.CapsLock = () => true;
            Check(layout.CapsInverts('a', key), "Caps Lock on");
            // Reads only; whatever the answer, it must not fail.
            CapsLockState.IsOn();
        }

        private static void TextEntry()
        {
            var entry = new KeyboardTextEntry(key => key, () => FakeLayout.US());
            string result = "unset";
            var calls = 0;
            Action<string> done = value => { result = value; calls++; };
            Action<PadButton> press = button => entry.Handle(new PadEvent(button, PadPhase.Press));
            entry.EditText(new TextRequest { Title = "Name", Text = "ab", MaximumLength = 3 }, done);
            Check(entry.IsOpen && entry.Model.Text == "ab", "starts with the field's text");
            press(PadButton.A);
            press(PadButton.A);
            Check(entry.Model.Text == "abq", "no longer than the field takes: " + entry.Model.Text);
            press(PadButton.X);
            press(PadButton.LB);
            press(PadButton.A);
            press(PadButton.RT);
            press(PadButton.RT);
            Check(entry.Model.Page == KeyboardPage.Letters, "no keys page for a field");
            press(PadButton.Menu);
            Check(!entry.IsOpen && result == "aqb" && calls == 1, "Menu finishes: " + result);
            entry.EditText(new TextRequest { Text = "keep" }, done);
            press(PadButton.B);
            Check(result == null && calls == 2, "B cancels");
            entry.Cancel();
            Check(calls == 2, "done is called once");
            entry.EditText(new TextRequest { Hide = true, Text = "pw" }, done);
            Check(entry.Model.Preview == "\u2022\u2022", "a password shows as dots");
            entry.Cancel();
        }

        // The presses from where a pick starts to every key, found through the view itself.
        private static Dictionary<string, PadButton[]> Paths(KeyboardTextEntry entry)
        {
            var paths = new Dictionary<string, PadButton[]>();
            var queue = new Queue<PadButton[]>();
            queue.Enqueue(new PadButton[0]);
            while (queue.Count > 0)
            {
                var path = queue.Dequeue();
                entry.PickKey("t", value => { });
                foreach (var step in path) entry.Handle(new PadEvent(step, PadPhase.Press));
                if (paths.ContainsKey(entry.Cursor)) continue;
                paths[entry.Cursor] = path;
                foreach (var step in Directions) queue.Enqueue(path.Concat(new[] { step }).ToArray());
            }
            entry.Cancel();
            return paths;
        }

        // From wherever the cursor is, over keys, to a token.
        private static void Walk(KeyboardTextEntry entry, string token)
        {
            var random = new Random(1);
            for (var i = 0; i < 20000 && entry.Cursor != token; i++)
                entry.Handle(new PadEvent(Directions[random.Next(4)], PadPhase.Press));
            if (entry.Cursor != token) throw new InvalidOperationException("Not reached: " + token);
        }

        private static void PickKey()
        {
            var entry = new KeyboardTextEntry(key => key, () => FakeLayout.US());
            var paths = Paths(entry);
            var missing = KeyboardLayout.Keys.Select(k => k.Token).Distinct().Where(t => !paths.ContainsKey(t)).ToArray();
            Check(missing.Length == 0, "keys the stick cannot reach: " + string.Join(",", missing));

            string result = null;
            Action<PadButton> press = button => entry.Handle(new PadEvent(button, PadPhase.Press));
            // Ctrl+Shift+Esc without typing anything.
            entry.PickKey("Combination", value => result = value);
            foreach (var token in new[] { "11", "10", "1B" })
            {
                Walk(entry, token);
                press(PadButton.A);
            }
            Check(result == "key:11+10+1B" && !entry.IsOpen, "Ctrl+Shift+Esc: " + result);
            var profile = GlobalDefaults.Profile(GlobalDefaults.English);
            profile.Mappings.Add(RemapMapping.Single("M1", result));
            Check(ProfileText.Validate(profile).Count == 0, "and a profile takes it");
            entry.PickKey("t", value => result = value);
            Walk(entry, "5B");
            press(PadButton.A);
            press(PadButton.Menu);
            Check(result == "key:5B", "a modifier alone, with Menu");
            entry.PickKey("t", value => result = value);
            Walk(entry, "11");
            press(PadButton.A);
            press(PadButton.X);
            Check(entry.Combination.Count == 0, "X removes");
            press(PadButton.B);
            Check(result == null, "B cancels a pick");
        }

        // Asks the layout in use about itself; sends nothing and changes nothing.
        private static void RealLayout()
        {
            var layout = new WindowsKeyLayout(GetKeyboardLayout(0));
            CharKey key;
            if (!layout.TryChar('a', out key))
            {
                Console.WriteLine("The active layout has no Latin letters; real layout check skipped.");
                return;
            }
            Check(layout.CharAt(key.Scan) == 'a' && !key.Shift, "the real layout agrees with itself");
            Check(layout.TryChar('A', out key) && key.Shift, "capital needs Shift");
        }

        private sealed class NoPlatform : IActionPlatform
        {
            public bool IsElevated { get { return false; } }
            public bool FileExists(string path) { return false; }
            public string FindPython() { return null; }
            public string SystemDirectory { get { return "C:\\none"; } }
            public void Start(ProgramStart start) { throw new InvalidOperationException(); }
            public bool TryFocus(string executablePath) { return false; }
            public void OpenUrl(string url) { throw new InvalidOperationException(); }
            public void TapKeys(params ushort[] virtualKeys) { throw new InvalidOperationException(); }
            public void Lock() { throw new InvalidOperationException(); }
            public void Suspend(bool hibernate) { throw new InvalidOperationException(); }
            public void LogOff() { throw new InvalidOperationException(); }
            public void CloseForegroundWindow() { throw new InvalidOperationException(); }
        }

        private static void ActionAndDefaults(string data)
        {
            var runner = new ActionRunner(new NoPlatform(), null);
            var opened = 0;
            string error;
            var action = new TrayAction { Type = "system", Command = "keyboard" };
            Check(runner.Run(action, out error), "runs without a keyboard");
            runner.OpenKeyboard = () => opened++;
            Check(runner.Run(action, out error) && opened == 1, "the action opens the keyboard");

            var profile = GlobalDefaults.Profile(GlobalDefaults.English);
            Check(profile.Menus[0].Items.Any(i => i.Label == "Keyboard"), "in the global menu");
            Check(ProfileText.Validate(profile).Count == 0, "a valid profile");
            // The newest of them came after the keyboard; the tray mouse tests cover it.
            var earlier = GlobalDefaults.Earlier(GlobalDefaults.English).Skip(1).ToList();
            Check(earlier.Count == 2 && earlier.All(p => p.Menus[0].Items.All(i => i.Label != "Keyboard")) &&
                  earlier[0].Menus[0].Items.Any(i => i.Label == "Controller settings") &&
                  earlier[1].Menus[0].Items.All(i => i.Label != "Controller settings"), "both earlier defaults");

            // Saved but never edited: brought up to date. Edited: left alone.
            for (var version = 0; version < 2; version++)
            {
                var store = new ProfileStore(Path.Combine(data, "defaults" + version));
                var toolset = new ProfileToolset(new TraySettings(), store, () => true);
                Check(toolset.Apply(RemapProfile.GlobalKey, earlier[version]).Success, "saved");
                Check(toolset.Read(RemapProfile.GlobalKey).Menus[0].Items.Any(i => i.Label == "Keyboard"),
                    "an untouched earlier default gets the keyboard: " + version);
                var edited = GlobalDefaults.Earlier(GlobalDefaults.English).ElementAt(version + 1);
                edited.Menus[0].Items.RemoveAt(0);
                Check(toolset.Apply(RemapProfile.GlobalKey, edited).Success, "saved");
                Check(toolset.Read(RemapProfile.GlobalKey).Menus[0].Items.All(i => i.Label != "Keyboard"),
                    "an edited one does not: " + version);
            }
        }

        private static void Languages(string root)
        {
            var folder = Path.Combine(root, "ApexSenseBridgeTray", "Resources", "Languages");
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Func<string, List<string>> keys = file => serializer
                .Deserialize<Dictionary<string, string>>(File.ReadAllText(file))
                .Keys.Where(k => k.StartsWith("Loc_Keyboard_") || k == "Loc_Setup_System_keyboard")
                .OrderBy(k => k).ToList();
            var english = keys(Path.Combine(folder, "en.json"));
            var files = Directory.GetFiles(folder, "*.json");
            Check(english.Count == 21 && files.Length == 9, "keys: " + english.Count);
            foreach (var file in files)
                Check(keys(file).SequenceEqual(english), "keys in " + Path.GetFileName(file));
        }
    }
}
