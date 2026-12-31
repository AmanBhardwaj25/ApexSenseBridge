using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // What the picker hands back: an action text, or something only the Tray can do.
    internal sealed class ActionChoice
    {
        internal string Action;
        internal TrayAction Tray;

        internal static ActionChoice Of(string action) { return new ActionChoice { Action = action }; }
        internal static ActionChoice Run(TrayAction tray) { return new ActionChoice { Tray = tray }; }
    }

    internal sealed class MappingRow
    {
        internal List<string> Sources;
        internal string Activator;
        internal string Control;
        internal string Press;
        internal string Does;
        internal string Options;
        internal bool BuiltIn;
    }

    internal sealed class AppChoice
    {
        internal string Key;
        internal string Name;
        // The title the game's settings are stored under.
        internal string Title;
        internal bool HasProfile;
        internal bool IsDefault;
    }

    // Edits of a profile as the screen makes them. Nothing here saves.
    internal static class SetupModel
    {
        internal const int DefaultTurbo = 100;
        internal const int MaximumComboButtons = 4;

        // Key token and name of each media key.
        internal static readonly string[][] MediaKeys =
        {
            new[] { "AF", "volumeUp" }, new[] { "AE", "volumeDown" }, new[] { "AD", "mute" },
            new[] { "B3", "playPause" }, new[] { "B0", "next" }, new[] { "B1", "previous" }
        };

        // Everything on the APEX 4 that can be mapped, in the order rows are listed.
        internal static readonly string[] Controls =
        {
            "L2", "L1", "L3", "M4", "M2", "DpadUp", "DpadLeft", "DpadRight", "DpadDown",
            "R2", "R1", "Triangle", "Square", "Circle", "Cross", "M3", "M1", "R3",
            "Create", "Options", "PS"
        };

        private static bool SameSet(IList<string> a, IList<string> b)
        {
            return a.Count == b.Count && a.All(b.Contains);
        }

        internal static RemapMapping Find(RemapProfile profile, IList<string> sources, string activator)
        {
            return profile.Mappings.FirstOrDefault(
                m => m != null && m.Activator == activator && SameSet(m.Sources, sources));
        }

        // A control's own mappings, in press type order.
        internal static List<RemapMapping> ForSource(RemapProfile profile, string source)
        {
            return profile.Mappings.Where(m => m != null && m.Sources.Count == 1 && m.Sources[0] == source)
                .OrderBy(m => Array.IndexOf(ProfileText.Activators, m.Activator)).ToList();
        }

        internal static List<RemapMapping> Combos(RemapProfile profile)
        {
            return profile.Mappings.Where(m => m != null && m.Sources.Count > 1).ToList();
        }

        internal static IList<string> Activators(IList<string> sources, string modeButton)
        {
            if (modeButton != null && sources.Contains(modeButton))
            {
                if (sources.Count == 1) return new[] { "single" };
                // With a face button the mode button changes the controller type.
                if (sources.Any(ProfileText.FaceButtons.Contains)) return new string[0];
            }
            return ProfileText.Activators.Where(a => sources.Count == 1 || a != "triple").ToList();
        }

        private static bool IsRun(string action)
        {
            return action != null && action.StartsWith("run:", StringComparison.Ordinal);
        }

        // Turbo and toggle: not for Tray actions, "nothing" or the mode button.
        internal static bool CanRepeat(RemapMapping mapping, string modeButton)
        {
            return mapping != null && mapping.Action != "none" && ProfileText.Repeats(mapping.Action) &&
                   (modeButton == null || mapping.Sources.Count > 1 || !mapping.Sources.Contains(modeButton));
        }

        internal static bool CanHold(RemapMapping mapping)
        {
            return mapping != null && mapping.Activator == "start";
        }

        internal static RemapMapping SetAction(RemapProfile profile, IList<string> sources, string activator,
            ActionChoice choice, string modeButton)
        {
            var mapping = Find(profile, sources, activator);
            if (mapping == null)
            {
                mapping = new RemapMapping { Sources = sources.ToList(), Activator = activator };
                profile.Mappings.Add(mapping);
            }
            if (choice.Tray != null)
            {
                var id = "a" + Guid.NewGuid().ToString("N").Substring(0, 10);
                profile.Actions[id] = choice.Tray;
                mapping.Action = "run:" + id;
            }
            else mapping.Action = choice.Action;
            if (mapping.Action == MouseLayouts.Slow) mapping.Turbo = 0;
            if (!CanRepeat(mapping, modeButton))
            {
                mapping.Turbo = 0;
                mapping.Toggle = false;
            }
            CollectActions(profile);
            return mapping;
        }

        internal static void Clear(RemapProfile profile, IList<string> sources, string activator)
        {
            profile.Mappings.RemoveAll(m => m != null && m.Activator == activator && SameSet(m.Sources, sources));
            CollectActions(profile);
        }

        // False when the buttons already have a mapping for that press type.
        internal static bool ChangeActivator(RemapProfile profile, IList<string> sources, string from, string to)
        {
            var mapping = Find(profile, sources, from);
            if (mapping == null || from == to) return mapping != null;
            if (Find(profile, sources, to) != null) return false;
            mapping.Activator = to;
            if (!CanHold(mapping)) mapping.Hold = false;
            return true;
        }

        // Drops Tray actions that no mapping and no menu entry runs any more.
        internal static void CollectActions(RemapProfile profile)
        {
            var used = new HashSet<string>(profile.Mappings.Where(m => m != null).Select(m => m.Action)
                .Concat(profile.MenuEntries().Select(i => i.Action))
                .Where(IsRun).Select(a => a.Substring(4)), StringComparer.Ordinal);
            foreach (var id in profile.Actions.Keys.Where(k => !used.Contains(k)).ToList()) profile.Actions.Remove(id);
        }

        // Up to four buttons. A fifth is refused, and so is the mode button with a face button.
        internal static bool ToggleComboButton(List<string> picked, string source, string modeButton)
        {
            if (picked.Remove(source)) return true;
            if (picked.Count >= MaximumComboButtons || (modeButton != null &&
                (picked.Contains(modeButton) || source == modeButton) &&
                picked.Concat(new[] { source }).Any(ProfileText.FaceButtons.Contains))) return false;
            picked.Add(source);
            return true;
        }

        // Press types a double or triple press would delay.
        internal static bool DelaysSingle(RemapProfile profile, string source)
        {
            return ForSource(profile, source).Any(m => m.Activator == "double" || m.Activator == "triple");
        }

        internal static List<MappingRow> Rows(RemapProfile profile, SetupText text)
        {
            var rows = profile.Mappings.Where(m => m != null && m.Sources.Count > 0)
                .OrderBy(m => m.Sources.Count > 1)
                .ThenBy(m => Array.IndexOf(Controls, m.Sources[0]))
                .ThenBy(m => Array.IndexOf(ProfileText.Activators, m.Activator))
                .Select(m => new MappingRow
                {
                    Sources = m.Sources.ToList(),
                    Activator = m.Activator,
                    Control = m.Sources.Count == 1 ? text.SourceName(m.Sources[0]) : text.ComboName(m.Sources),
                    Press = text.ActivatorName(m.Activator),
                    Does = text.ActionText(m.Action, profile),
                    Options = text.Options(m)
                }).ToList();
            foreach (var builtIn in BuiltInCombos(text.ModeButton))
                rows.Add(new MappingRow
                {
                    Sources = builtIn.Key.ToList(),
                    Activator = "single",
                    Control = text.ComboName(builtIn.Key),
                    Press = text.ActivatorName("single"),
                    Does = text.Get(builtIn.Value),
                    Options = text.Get("Loc_Setup_BuiltIn"),
                    BuiltIn = true
                });
            return rows;
        }

        // The mode button's controller type combos, with the language key of each.
        internal static IList<KeyValuePair<string[], string>> BuiltInCombos(string modeButton)
        {
            if (modeButton == null) return new KeyValuePair<string[], string>[0];
            return new[]
            {
                new[] { "Square", "Loc_Setup_BuiltIn_Xbox" }, new[] { "Triangle", "Loc_Setup_BuiltIn_DualSense" },
                new[] { "Circle", "Loc_Setup_BuiltIn_DualShock" }, new[] { "Cross", "Loc_Setup_BuiltIn_Save" }
            }.Select(p => new KeyValuePair<string[], string>(new[] { modeButton, p[0] }, p[1])).ToList();
        }

        internal static List<MappingRow> Filter(IEnumerable<MappingRow> rows, string query)
        {
            return rows.Where(r => Matches(string.Join(" ",
                new[] { r.Control, r.Press, r.Does, r.Options }), query)).ToList();
        }

        // Every word of the query appears, in any order.
        internal static bool Matches(string text, string query)
        {
            return string.IsNullOrWhiteSpace(query) || query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .All(word => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        // By name. A kind ("keyboard") finds its whole group only when typed out,
        // so that one letter does not match every entry of it.
        internal static bool SearchHit(string kind, string name, string query)
        {
            return Matches(name, query) || (query.Trim().Length > 2 && Matches(kind, query));
        }

        // Apps with a profile first, then by name.
        internal static List<AppChoice> FilterApps(IEnumerable<AppChoice> apps, string query)
        {
            return apps.Where(a => Matches(a.Name, query))
                .OrderByDescending(a => a.Key == RemapProfile.GlobalKey)
                .ThenByDescending(a => a.HasProfile || a.IsDefault)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // Opens on the running app, else the last one edited, else the one selected in the list.
        internal static AppChoice Initial(IList<AppChoice> apps, params string[] preferred)
        {
            foreach (var key in preferred)
            {
                var wanted = RemapProfile.AppKey(key);
                var found = wanted == null ? null : apps.FirstOrDefault(a => a.Key == wanted);
                if (found != null) return found;
            }
            var sorted = FilterApps(apps, null);
            return sorted.FirstOrDefault(a => a.Key != RemapProfile.GlobalKey) ?? sorted.FirstOrDefault();
        }

        // One argument per line: no quoting rules to explain.
        internal static List<string> Arguments(string text)
        {
            return (text ?? string.Empty).Replace("\r", string.Empty).Split('\n')
                .Where(line => line.Length > 0).ToList();
        }

        // Flydigi Space Station and its service; they fight the bridge for the controller.
        internal static bool IsSpaceStation(string processName)
        {
            return processName != null && processName.Replace(" ", string.Empty)
                .StartsWith("SpaceStation", StringComparison.OrdinalIgnoreCase);
        }
    }
}
