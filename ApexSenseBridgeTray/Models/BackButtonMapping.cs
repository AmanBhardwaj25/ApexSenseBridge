using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.Models
{
    // One game's back-button mapping. Stored in tray settings, so it has to
    // survive files written by other versions: values are read as objects (a
    // later version may store keys or macros there) and anything this version
    // does not understand counts as "None".
    public sealed class BackButtonMapping
    {
        public const int CurrentVersion = 1;
        public const string NoAction = "None";

        internal static readonly string[] ButtonNames = { "M1", "M2", "M3", "M4" };

        // Must match kActionTable in src/platform/RearButtonBindings.h. Only
        // these exact strings ever reach the engine command line.
        internal static readonly string[] ActionNames =
        {
            NoAction, "Cross", "Circle", "Square", "Triangle", "L1", "R1", "L2", "R2", "L3", "R3",
            "Create", "Options", "PS", "Touchpad", "Mute", "DpadUp", "DpadDown", "DpadLeft", "DpadRight"
        };

        public int Version { get; set; }
        public Dictionary<string, object> Bindings { get; set; }

        public BackButtonMapping()
        {
            Version = CurrentVersion;
            Bindings = new Dictionary<string, object>();
        }

        internal string GetAction(string button)
        {
            if (Bindings == null) return NoAction;
            foreach (var item in Bindings)
            {
                if (string.Equals(item.Key, button, StringComparison.OrdinalIgnoreCase))
                    return Canonical(item.Value as string);
            }
            return NoAction;
        }

        internal void SetAction(string button, string action)
        {
            var name = ButtonNames.FirstOrDefault(
                item => string.Equals(item, button, StringComparison.OrdinalIgnoreCase));
            if (name == null) return;
            if (Bindings == null) Bindings = new Dictionary<string, object>();
            foreach (var key in Bindings.Keys.Where(
                key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)).ToArray())
                Bindings.Remove(key);
            var canonical = Canonical(action);
            if (canonical != NoAction) Bindings[name] = canonical;
        }

        // Internal, so it is not written to the settings file.
        internal bool IsEmpty
        {
            get { return ButtonNames.All(button => GetAction(button) == NoAction); }
        }

        // A normalized copy: known buttons and allowed actions only.
        internal BackButtonMapping Clone()
        {
            var copy = new BackButtonMapping();
            foreach (var button in ButtonNames) copy.SetAction(button, GetAction(button));
            return copy;
        }

        // The value of --rear-map, or an empty string when nothing is mapped.
        internal string ToRearMap()
        {
            return string.Join(",", ButtonNames
                .Where(button => GetAction(button) != NoAction)
                .Select(button => button + "=" + GetAction(button))
                .ToArray());
        }

        // The whole M1-M4 map for a running session: a present bit, then 5 bits
        // per button holding its index in ActionNames. See SessionTuning.h.
        internal uint ToTuningWord()
        {
            uint word = 1u;
            for (int i = 0; i < ButtonNames.Length; i++)
                word |= (uint)Array.IndexOf(ActionNames, GetAction(ButtonNames[i])) << (1 + i * 5);
            return word;
        }

        private static string Canonical(string action)
        {
            return ActionNames.FirstOrDefault(
                item => string.Equals(item, action, StringComparison.OrdinalIgnoreCase)) ?? NoAction;
        }
    }
}
