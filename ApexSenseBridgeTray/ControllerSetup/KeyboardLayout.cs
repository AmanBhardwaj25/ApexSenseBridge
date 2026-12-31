using System.Collections.Generic;

namespace ApexSenseBridgeTray.ControllerSetup
{
    internal sealed class KeyCap
    {
        internal string Token;
        internal string Label;
        // An icon-font glyph instead of the label.
        internal bool Glyph;
        // In key units.
        internal double X, Y, W = 1, H = 1;
    }

    // Where the keys of a full US keyboard sit, media and browser keys on top.
    internal static class KeyboardLayout
    {
        internal const double Width = 22.5;
        internal const double Height = 8.4;

        internal static readonly IList<KeyCap> Keys = Build();

        private static List<KeyCap> Build()
        {
            var keys = new List<KeyCap>();
            double x = 0, y = 0;
            System.Action<string, string, double> add = (token, label, w) =>
            {
                keys.Add(new KeyCap { Token = token, Label = label, X = x, Y = y, W = w });
                x += w;
            };
            System.Action<string, string> glyph = (token, label) =>
            {
                add(token, label, 1.2);
                keys[keys.Count - 1].Glyph = true;
            };

            // Media, then browser.
            glyph("AD", "\uE74F"); glyph("AE", "\uE993"); glyph("AF", "\uE995"); glyph("B1", "\uE892");
            glyph("B3", "\uE768"); glyph("B0", "\uE893"); glyph("B2", "\uE71A");
            x += 0.5;
            glyph("A6", "\uE72B"); glyph("A7", "\uE72A"); glyph("A8", "\uE72C"); glyph("A9", "\uE711");
            glyph("AA", "\uE721"); glyph("AB", "\uE734"); glyph("AC", "\uE80F");

            y = 1.15; x = 2;
            for (int i = 13; i <= 24; i++) add((0x70 + i - 1).ToString("X2"), "F" + i, 1);

            y = 2.15; x = 0;
            add("1B", "Esc", 1);
            x = 2;
            for (int i = 1; i <= 12; i++) add((0x70 + i - 1).ToString("X2"), "F" + i, 1);
            x = 15.25; add("2C", "PrtSc", 1); add("91", "ScrLk", 1); add("13", "Pause", 1);

            y = 3.4; x = 0;
            add("C0", "`", 1);
            foreach (var c in "1234567890") add(((int)c).ToString("X2"), c.ToString(), 1);
            add("BD", "-", 1); add("BB", "=", 1); add("08", "Backspace", 2);
            x = 15.25; add("2D", "Ins", 1); add("24", "Home", 1); add("21", "PgUp", 1);
            x = 18.5; add("90", "Num", 1); add("6F", "/", 1); add("6A", "*", 1); add("6D", "-", 1);

            y = 4.4; x = 0;
            add("09", "Tab", 1.5);
            foreach (var c in "QWERTYUIOP") add(((int)c).ToString("X2"), c.ToString(), 1);
            add("DB", "[", 1); add("DD", "]", 1); add("DC", "\\", 1.5);
            x = 15.25; add("2E", "Del", 1); add("23", "End", 1); add("22", "PgDn", 1);
            x = 18.5; add("67", "7", 1); add("68", "8", 1); add("69", "9", 1); add("6B", "+", 1);
            keys[keys.Count - 1].H = 2;

            y = 5.4; x = 0;
            add("14", "Caps", 1.75);
            foreach (var c in "ASDFGHJKL") add(((int)c).ToString("X2"), c.ToString(), 1);
            add("BA", ";", 1); add("DE", "'", 1); add("0D", "Enter", 2.25);
            x = 18.5; add("64", "4", 1); add("65", "5", 1); add("66", "6", 1);

            y = 6.4; x = 0;
            add("10", "Shift", 1.25); add("E2", "< >", 1);
            foreach (var c in "ZXCVBNM") add(((int)c).ToString("X2"), c.ToString(), 1);
            add("BC", ",", 1); add("BE", ".", 1); add("BF", "/", 1); add("A1", "Right Shift", 2.75);
            x = 16.25; add("26", "\u2191", 1);
            x = 18.5; add("61", "1", 1); add("62", "2", 1); add("63", "3", 1); add("0Dn", "Enter", 1);
            keys[keys.Count - 1].H = 2;

            y = 7.4; x = 0;
            add("11", "Ctrl", 1.25); add("5B", "Win", 1.25); add("12", "Alt", 1.25); add("20", "Space", 6.25);
            add("A5", "Right Alt", 1.25); add("5C", "Right Win", 1.25); add("5D", "Menu", 1.25); add("A3", "Right Ctrl", 1.25);
            x = 15.25; add("25", "\u2190", 1); add("28", "\u2193", 1); add("27", "\u2192", 1);
            x = 18.5; add("60", "0", 2); add("6E", ".", 1);
            return keys;
        }
    }
}
