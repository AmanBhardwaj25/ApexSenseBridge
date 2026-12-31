using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ApexSenseBridgeTray.Models
{
    internal sealed class KeyInfo
    {
        // As it is written in "key:" actions and HELD lines.
        internal string Token;
        internal string Name;
        internal string Group;
    }

    // Every keyboard key a picker offers. Names are the key caps of a US layout.
    internal static class KeyCatalogue
    {
        internal const string Main = "main";
        internal const string Function = "function";
        internal const string Navigation = "navigation";
        internal const string Arrows = "arrows";
        internal const string NumberPad = "number pad";
        internal const string Media = "media/browser";
        // Number pad Enter shares its virtual-key code with Enter.
        internal const string NumberPadEnter = "0Dn";

        internal static readonly IList<KeyInfo> Keys = Build().AsReadOnly();

        private static List<KeyInfo> Build()
        {
            var keys = new List<KeyInfo>();
            Action<string, string, int> add = (group, name, vk) =>
                keys.Add(new KeyInfo { Group = group, Name = name, Token = vk.ToString("X2", CultureInfo.InvariantCulture) });
            Action<string, int, string[]> run = (group, first, names) =>
            {
                for (int i = 0; i < names.Length; i++) add(group, names[i], first + i);
            };

            add(Main, "Esc", 0x1B); add(Main, "Tab", 0x09); add(Main, "Caps Lock", 0x14);
            run(Main, 0x41, Enumerable.Range('A', 26).Select(c => ((char)c).ToString()).ToArray());
            run(Main, 0x30, Enumerable.Range(0, 10).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray());
            run(Main, 0xBA, new[] { ";", "=", ",", "-", ".", "/", "`" });
            run(Main, 0xDB, new[] { "[", "\\", "]", "'" });
            add(Main, "< >", 0xE2);
            add(Main, "Space", 0x20); add(Main, "Enter", 0x0D); add(Main, "Backspace", 0x08);
            run(Main, 0x10, new[] { "Shift", "Ctrl", "Alt" });
            run(Main, 0xA0, new[] { "Left Shift", "Right Shift", "Left Ctrl", "Right Ctrl", "Left Alt", "Right Alt" });
            add(Main, "Win", 0x5B); add(Main, "Right Win", 0x5C); add(Main, "Menu", 0x5D);

            run(Function, 0x70, Enumerable.Range(1, 24).Select(i => "F" + i.ToString(CultureInfo.InvariantCulture)).ToArray());

            add(Navigation, "Print Screen", 0x2C); add(Navigation, "Scroll Lock", 0x91); add(Navigation, "Pause", 0x13);
            add(Navigation, "Insert", 0x2D); add(Navigation, "Delete", 0x2E); add(Navigation, "Home", 0x24);
            add(Navigation, "End", 0x23); add(Navigation, "Page Up", 0x21); add(Navigation, "Page Down", 0x22);

            run(Arrows, 0x25, new[] { "Left", "Up", "Right", "Down" });

            add(NumberPad, "Num Lock", 0x90);
            run(NumberPad, 0x60, Enumerable.Range(0, 10).Select(i => "Num " + i.ToString(CultureInfo.InvariantCulture)).ToArray());
            run(NumberPad, 0x6A, new[] { "Num *", "Num +", "Num Separator", "Num -", "Num .", "Num /" });
            keys.Add(new KeyInfo { Group = NumberPad, Name = "Num Enter", Token = NumberPadEnter });

            run(Media, 0xAD, new[] { "Volume Mute", "Volume Down", "Volume Up", "Next Track", "Previous Track",
                "Stop Media", "Play/Pause" });
            run(Media, 0xA6, new[] { "Browser Back", "Browser Forward", "Browser Refresh", "Browser Stop",
                "Browser Search", "Browser Favorites", "Browser Home" });
            run(Media, 0xB4, new[] { "Mail", "Media Select", "App 1", "App 2" });
            return keys;
        }

        // Any keyboard virtual-key code, listed above or not; never a mouse button.
        internal static bool TryParse(string token, out ushort vk, out bool numberPadEnter)
        {
            vk = 0;
            numberPadEnter = false;
            if (string.IsNullOrEmpty(token)) return false;
            if (token.Length == 3 && token.EndsWith("n", StringComparison.Ordinal))
            {
                if (!string.Equals(token.Substring(0, 2), "0D", StringComparison.OrdinalIgnoreCase)) return false;
                vk = 0x0D;
                numberPadEnter = true;
                return true;
            }
            byte code;
            if (token.Length > 2 || !token.All(Uri.IsHexDigit) ||
                !byte.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)) return false;
            // 01, 02, 04-06 are mouse buttons; 00, 07 and FF are not keys.
            if (code == 0 || code == 0x01 || code == 0x02 || (code >= 0x04 && code <= 0x07) || code == 0xFF) return false;
            vk = code;
            return true;
        }

        internal static string Name(string token)
        {
            ushort vk;
            bool numberPadEnter;
            if (!TryParse(token, out vk, out numberPadEnter)) return token;
            var wanted = numberPadEnter ? NumberPadEnter : vk.ToString("X2", CultureInfo.InvariantCulture);
            var found = Keys.FirstOrDefault(k => k.Token == wanted);
            return found != null ? found.Name : "Key 0x" + wanted;
        }

        // "11+10+1B" or "key:11+10+1B" as "Ctrl + Shift + Esc".
        internal static string FormatKeys(string combination)
        {
            if (string.IsNullOrEmpty(combination)) return string.Empty;
            if (combination.StartsWith("key:", StringComparison.Ordinal)) combination = combination.Substring(4);
            return string.Join(" + ", combination.Split('+').Select(Name).ToArray());
        }

        // Readable text for any action of a mapping.
        internal static string FormatAction(string action)
        {
            if (action == null || action == "none") return "Nothing";
            if (action == "switcher") return "Switch windows (Alt+Tab)";
            int colon = action.IndexOf(':');
            if (colon < 0) return action;
            var value = action.Substring(colon + 1);
            switch (action.Substring(0, colon))
            {
                case "key": return FormatKeys(value);
                case "pad":
                    return string.Join(" + ", value.Split('+').Select(p => p == "Mute" ? "Mute (DualSense only)" : p).ToArray());
                case "mouse":
                    return value == "x1" ? "Mouse side button 1" : value == "x2" ? "Mouse side button 2" : "Mouse " + value;
                case "wheel": return "Scroll " + value;
                case "run": return "Run " + value;
                case "menu": return "Open the menu " + value;
                case "type": return value == "save" ? "Save the controller type" : "Switch the controller to " + value;
                default: return action;
            }
        }
    }
}
