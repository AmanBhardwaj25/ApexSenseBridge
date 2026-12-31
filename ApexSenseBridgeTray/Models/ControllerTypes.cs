using ApexSenseBridgeTray.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.Models
{
    // The virtual controller types and the mode button choices. The stored names
    // and the numbers must match the engine (SessionTuning.h, BridgeOptions.cpp).
    internal static class ControllerTypes
    {
        internal const string DualSense = "DualSense";
        internal const string DualShock4 = "DualShock4";
        internal const string Xbox = "Xbox";
        internal const string DefaultModeButton = "M3";
        internal const string ModeButtonOff = "Off";

        internal static readonly string[] Names = { DualSense, DualShock4, Xbox };
        internal static readonly string[] ModeButtons = { "M3", "M4", "M2", "M1", ModeButtonOff };

        // Null when this version does not know the value.
        internal static string Canonical(string value)
        {
            return Names.FirstOrDefault(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase));
        }

        // 1 DualSense, 2 DualShock 4, 3 Xbox 360; 0 when unknown.
        internal static uint Value(string type)
        {
            return (uint)(Array.IndexOf(Names, Canonical(type)) + 1);
        }

        internal static string FromValue(uint value)
        {
            return value >= 1 && value <= Names.Length ? Names[value - 1] : null;
        }

        internal static string Argument(string type)
        {
            var name = Canonical(type);
            return name == Xbox ? "xbox" : name == DualShock4 ? "ds4" : "dualsense";
        }

        // Product names; they are not translated.
        internal static string DisplayName(string type)
        {
            var name = Canonical(type);
            return name == Xbox ? "Xbox" : name == DualShock4 ? "DualShock 4" : "DualSense";
        }
    }

    public partial class TraySettings
    {
        // Untyped on purpose, like CustomApps: a damaged or newer value must not
        // make Load() throw and reset every other setting.
        public object GameControllerTypes { get; set; }
        public object DefaultControllerType { get; set; }
        public object ModeButton { get; set; }

        internal event Action ModeButtonChanged;

        internal void SetModeButton(string button)
        {
            ModeButton = button;
            var changed = ModeButtonChanged;
            if (changed != null) changed();
        }

        internal string GetDefaultControllerType()
        {
            return ControllerTypes.Canonical(DefaultControllerType as string) ?? ControllerTypes.DualSense;
        }

        internal string GetModeButton()
        {
            var stored = ModeButton as string;
            return ControllerTypes.ModeButtons.FirstOrDefault(
                name => string.Equals(name, stored, StringComparison.OrdinalIgnoreCase)) ?? ControllerTypes.DefaultModeButton;
        }

        // The game's own type, or null when it follows the default.
        internal string GetControllerType(string normalizedOrTitle)
        {
            if (string.IsNullOrWhiteSpace(normalizedOrTitle)) return null;
            lock (this)
            {
                var table = GameControllerTypes as IDictionary;
                if (table == null) return null;
                var trimmed = normalizedOrTitle.Trim();
                foreach (var wanted in new[] { trimmed, CloudGameListService.Normalize(trimmed) })
                    foreach (DictionaryEntry item in table)
                        if (string.Equals(item.Key as string, wanted, StringComparison.OrdinalIgnoreCase))
                            return ControllerTypes.Canonical(item.Value as string);
                return null;
            }
        }

        // A null type removes the game's entry. Values of other versions are kept.
        internal void SetControllerType(string normalized, string title, string type)
        {
            lock (this)
            {
                var next = new Dictionary<string, object>();
                var table = GameControllerTypes as IDictionary;
                if (table != null)
                    foreach (DictionaryEntry item in table)
                        if (item.Key is string) next[(string)item.Key] = item.Value;
                var canonical = ControllerTypes.Canonical(type);
                foreach (var key in new[] { normalized, title })
                {
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    var trimmed = key.Trim();
                    foreach (var existing in next.Keys.Where(
                        current => string.Equals(current, trimmed, StringComparison.OrdinalIgnoreCase)).ToArray())
                        next.Remove(existing);
                    if (canonical != null) next[trimmed] = canonical;
                }
                GameControllerTypes = next;
            }
        }

        internal string EffectiveControllerType(string normalizedOrTitle)
        {
            return GetControllerType(normalizedOrTitle) ?? GetDefaultControllerType();
        }

        internal string BuildControllerTypeArguments(string type)
        {
            var mode = GetModeButton();
            return " --controller-type " + ControllerTypes.Argument(type) +
                   (mode == ControllerTypes.ModeButtonOff ? string.Empty : " --mode-button " + mode);
        }
    }
}
