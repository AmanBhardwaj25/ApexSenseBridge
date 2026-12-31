using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    internal enum InputKind { Key, Mouse, Wheel, Pad }

    // One thing on the visual keyboard, mouse or controller.
    internal struct InputChoice
    {
        internal InputKind Kind;
        // A key token, a mouse button, a wheel direction or a controller button.
        internal string Token;

        internal InputChoice(InputKind kind, string token) { Kind = kind; Token = token; }
    }

    internal enum PickerNotice { None, Replaced, TooManyKeys, TooManyButtons }

    // What is chosen in the picker. A mapping holds one kind of action.
    internal sealed class PickerState
    {
        internal const int MaximumKeys = 6;
        internal const int MaximumButtons = 2;
        private readonly List<InputChoice> chosen = new List<InputChoice>();
        private ActionChoice other;

        // Set by the last change.
        internal PickerNotice Notice;
        // The kind that was replaced.
        internal InputKind? Replaced;

        internal IList<InputChoice> Chosen { get { return chosen.ToList(); } }
        // "Nothing" or a Tray action.
        internal ActionChoice Other { get { return other; } }
        internal bool IsEmpty { get { return chosen.Count == 0 && other == null; } }

        internal bool IsSelected(InputChoice choice)
        {
            return chosen.Any(c => c.Kind == choice.Kind && c.Token == choice.Token);
        }

        // Modifiers are pressed first, whatever order they were clicked in.
        private static int Order(string token)
        {
            switch (token)
            {
                case "11": case "A3": return 0;
                case "10": case "A1": return 1;
                case "12": case "A5": return 2;
                case "5B": case "5C": return 3;
                default: return 4;
            }
        }

        private void Sort()
        {
            var sorted = chosen.OrderBy(c => c.Kind == InputKind.Key ? Order(c.Token) : 0).ToList();
            chosen.Clear();
            chosen.AddRange(sorted);
        }

        private void Replace(InputKind kind)
        {
            Notice = PickerNotice.None;
            Replaced = null;
            other = null;
            if (chosen.Count == 0 || chosen[0].Kind == kind) return;
            Replaced = chosen[0].Kind;
            Notice = PickerNotice.Replaced;
            chosen.Clear();
        }

        internal void Toggle(InputChoice choice)
        {
            if (IsSelected(choice)) { Remove(choice); return; }
            Replace(choice.Kind);
            if (choice.Kind == InputKind.Key && chosen.Count >= MaximumKeys) { Notice = PickerNotice.TooManyKeys; return; }
            if (choice.Kind == InputKind.Pad && chosen.Count >= MaximumButtons) { Notice = PickerNotice.TooManyButtons; return; }
            // One mouse button or scroll direction at a time.
            if (choice.Kind == InputKind.Mouse || choice.Kind == InputKind.Wheel) chosen.Clear();
            chosen.Add(choice);
            Sort();
        }

        internal void Remove(InputChoice choice)
        {
            Notice = PickerNotice.None;
            chosen.RemoveAll(c => c.Kind == choice.Kind && c.Token == choice.Token);
        }

        // Typed keys take the place of the selection.
        internal void SetKeys(IEnumerable<string> tokens)
        {
            Replace(InputKind.Key);
            chosen.Clear();
            var distinct = tokens.Distinct().ToList();
            if (distinct.Count > MaximumKeys) Notice = PickerNotice.TooManyKeys;
            chosen.AddRange(distinct.Take(MaximumKeys).Select(t => new InputChoice(InputKind.Key, t)));
            Sort();
        }

        internal void SetOther(ActionChoice choice)
        {
            Notice = PickerNotice.None;
            Replaced = null;
            if (chosen.Count > 0)
            {
                Replaced = chosen[0].Kind;
                Notice = PickerNotice.Replaced;
                chosen.Clear();
            }
            other = choice;
        }

        internal void Clear()
        {
            chosen.Clear();
            other = null;
            Notice = PickerNotice.None;
        }

        // Null when nothing is chosen.
        internal ActionChoice Result()
        {
            if (other != null) return other;
            if (chosen.Count == 0) return null;
            var tokens = string.Join("+", chosen.Select(c => c.Token).ToArray());
            var kind = chosen[0].Kind;
            return ActionChoice.Of((kind == InputKind.Key ? "key:" : kind == InputKind.Mouse ? "mouse:"
                : kind == InputKind.Wheel ? "wheel:" : "pad:") + tokens);
        }

        // Fills the picker with a mapping's current action.
        internal void Load(string action, RemapProfile profile)
        {
            Clear();
            if (action == null) return;
            // These are chosen on their own pages, like "nothing".
            if (action == "none" || action == Services.ProfileText.Switcher ||
                action == Services.MouseLayouts.Toggle || action == Services.MouseLayouts.Slow ||
                action.StartsWith("menu:", StringComparison.Ordinal) ||
                action.StartsWith("type:", StringComparison.Ordinal))
            {
                other = ActionChoice.Of(action);
                return;
            }
            int colon = action.IndexOf(':');
            if (colon < 1) return;
            var value = action.Substring(colon + 1);
            var kind = action.Substring(0, colon);
            TrayAction tray;
            if (kind == "run")
            {
                if (profile != null && profile.Actions.TryGetValue(value, out tray) && tray != null)
                    other = ActionChoice.Run(tray);
                return;
            }
            var type = kind == "key" ? InputKind.Key : kind == "mouse" ? InputKind.Mouse
                : kind == "wheel" ? InputKind.Wheel : InputKind.Pad;
            foreach (var token in value.Split('+').Distinct())
                chosen.Add(new InputChoice(type, type == InputKind.Key ? KeyCapture.Normalize(token) : token));
        }
    }

    // Keys typed into the capture box. A new chord starts once all are released.
    internal sealed class KeyCapture
    {
        private readonly HashSet<string> held = new HashSet<string>();
        private readonly List<string> chord = new List<string>();

        // The on-screen keys that a specific virtual-key code lights: left
        // modifiers are the plain ones, right ones stay distinct.
        internal static string Normalize(string token)
        {
            switch ((token ?? string.Empty).ToUpperInvariant())
            {
                case "A0": return "10";
                case "A2": return "11";
                case "A4": return "12";
                case "0DN": return KeyCatalogue.NumberPadEnter;
                default: return (token ?? string.Empty).ToUpperInvariant();
            }
        }

        // The token of a key event, or null for something that is no key.
        internal static string Token(int virtualKey, bool extended)
        {
            if (virtualKey == 0x0D && extended) return KeyCatalogue.NumberPadEnter;
            if (virtualKey == 0x10) return "10";
            if (virtualKey == 0x11) return extended ? "A3" : "11";
            if (virtualKey == 0x12) return extended ? "A5" : "12";
            ushort vk;
            bool enter;
            var token = virtualKey.ToString("X2", CultureInfo.InvariantCulture);
            return KeyCatalogue.TryParse(token, out vk, out enter) ? Normalize(token) : null;
        }

        // The keys of the chord typed so far.
        internal IList<string> Down(string token)
        {
            if (held.Count == 0) chord.Clear();
            held.Add(token);
            if (!chord.Contains(token) && chord.Count < PickerState.MaximumKeys) chord.Add(token);
            return chord.ToList();
        }

        internal void Up(string token) { held.Remove(token); }

        internal void Reset()
        {
            held.Clear();
            chord.Clear();
        }
    }
}
