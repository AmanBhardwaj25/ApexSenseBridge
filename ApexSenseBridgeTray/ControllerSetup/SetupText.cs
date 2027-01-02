using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    internal sealed class ControlSummary
    {
        internal string Text;
        // False: the control does what it always does.
        internal bool Assigned;
        // Further press types that have a mapping.
        internal int More;
    }

    // The words the setup screen shows. "get" looks up a language key.
    internal sealed class SetupText
    {
        private readonly Func<string, string> get;

        internal SetupText(Func<string, string> get, string controllerType, string modeButton)
        {
            this.get = get;
            ControllerType = controllerType ?? ControllerTypes.DualSense;
            ModeButton = modeButton;
        }

        // The virtual controller the game sees; names outputs.
        internal string ControllerType;
        // Null when the mode button is off.
        internal string ModeButton;
        // The mouse layout: a control without a mapping does nothing.
        internal bool Layout;

        internal string Get(string key) { return get(key); }

        internal string Format(string key, params object[] values)
        {
            var template = get(key);
            try { return string.Format(CultureInfo.CurrentCulture, template, values); }
            catch (FormatException) { return template; }
        }

        private static readonly Dictionary<string, string> Caps = new Dictionary<string, string>
        {
            { "Cross", "A" }, { "Circle", "B" }, { "Square", "X" }, { "Triangle", "Y" },
            { "L1", "LB" }, { "R1", "RB" }, { "L2", "LT" }, { "R2", "RT" },
            { "M1", "M1" }, { "M2", "M2" }, { "M3", "M3" }, { "M4", "M4" }
        };

        private static bool IsBack(string source) { return BackButtonMapping.ButtonNames.Contains(source); }

        // The physical control of the APEX 4, as a title.
        internal string SourceName(string source)
        {
            if (IsBack(source)) return get("Loc_BackButtonPosition_" + source);
            string cap;
            return Caps.TryGetValue(source, out cap) ? cap : get("Loc_Setup_Source_" + source);
        }

        // Short enough for a chip or a row beside the drawing.
        internal string ShortName(string source)
        {
            string cap;
            return Caps.TryGetValue(source, out cap) ? cap : get("Loc_Setup_Short_" + source);
        }

        internal string ComboName(IEnumerable<string> sources)
        {
            return string.Join(" + ", sources.Select(ShortName).ToArray());
        }

        // A button of the virtual controller, named for the chosen type.
        internal string OutputName(string source)
        {
            if (source == ProfileText.Mute) return get("Loc_Setup_Output_Mute");
            if (source == "TouchpadClick") return get("Loc_BackButtonAction_Touchpad");
            if (source.StartsWith("Dpad", StringComparison.Ordinal)) return get("Loc_BackButtonAction_" + source);
            if (ControllerType == ControllerTypes.Xbox)
            {
                string cap;
                return Caps.TryGetValue(source, out cap) ? cap : get("Loc_Setup_Source_" + source);
            }
            if (source == "Create" && ControllerType == ControllerTypes.DualShock4) return get("Loc_Setup_Output_Share");
            return get("Loc_BackButtonAction_" + source);
        }

        internal string ActivatorName(string activator) { return get("Loc_Setup_Press_" + activator); }

        internal string KeyName(string token)
        {
            var key = KeyCatalogue.Keys.FirstOrDefault(k => k.Token == token);
            if (key != null && key.Group == KeyCatalogue.Media) return get("Loc_Setup_Key_" + token);
            return KeyCatalogue.Name(token);
        }

        internal string Keys(IEnumerable<string> tokens)
        {
            return string.Join(" + ", tokens.Select(KeyName).ToArray());
        }

        private static readonly Dictionary<string, string> KnownKeys = new Dictionary<string, string>
        {
            { "11+10+1B", "Loc_Setup_System_taskManager" }, { "12+09", "Loc_Setup_Hint_SwitchWindow" },
            { "5B+44", "Loc_Setup_Hint_Desktop" }, { "12+73", "Loc_Setup_Hint_CloseWindow" }
        };

        // Readable text for a mapping's action.
        internal string ActionText(string action, RemapProfile profile)
        {
            if (action == null || action == "none") return get("Loc_Setup_Nothing");
            if (action == ProfileText.Switcher) return get("Loc_Setup_Switcher");
            if (action == MouseLayouts.Toggle) return get("Loc_Mouse_Toggle");
            if (action == MouseLayouts.Slow) return get("Loc_Mouse_Slow");
            int colon = action.IndexOf(':');
            if (colon < 0) return action;
            var value = action.Substring(colon + 1);
            switch (action.Substring(0, colon))
            {
                case "key":
                    var text = Keys(value.Split('+'));
                    string hint;
                    return KnownKeys.TryGetValue(value, out hint) ? text + " (" + get(hint) + ")" : text;
                case "pad": return string.Join(" + ", value.Split('+').Select(OutputName).ToArray());
                case "type": return get("Loc_Setup_BuiltIn_" + TypeKey(value));
                case "menu":
                    var menu = profile != null ? profile.FindMenu(value) : null;
                    return menu != null ? Format("Loc_Radial_OpenMenu", menu.Name) : get("Loc_Radial_MissingMenu");
                case "mouse": return get("Loc_Setup_Mouse_" + value);
                case "wheel": return get("Loc_Setup_Wheel_" + value);
                case "run":
                    TrayAction tray;
                    return profile != null && profile.Actions.TryGetValue(value, out tray) && tray != null
                        ? TrayText(tray) : get("Loc_Setup_MissingAction");
                default: return action;
            }
        }

        internal static string TypeKey(string command)
        {
            return command == "xbox" ? "Xbox" : command == "dualsense" ? "DualSense"
                : command == "dualshock4" ? "DualShock" : "Save";
        }

        internal string TrayText(TrayAction action)
        {
            switch (action.Type)
            {
                case "launch":
                    return Format(action.OpenOrFocus ? "Loc_Setup_OpenOrFocus" : "Loc_Setup_Launch", FileName(action));
                case "script": return Format("Loc_Setup_Run", FileName(action));
                case "url": return Format("Loc_Setup_Open", action.Url);
                case "media": return get("Loc_Setup_Media_" + action.Command);
                case "system": return get("Loc_Setup_System_" + action.Command);
                default: return get("Loc_Setup_MissingAction");
            }
        }

        private static string FileName(TrayAction action)
        {
            if (!string.IsNullOrWhiteSpace(action.Name)) return action.Name;
            try { return Path.GetFileName(action.Path); }
            catch (ArgumentException) { return action.Path; }
        }

        internal string Options(RemapMapping mapping)
        {
            var parts = new List<string>();
            if (mapping.Turbo != 0) parts.Add(Format("Loc_Setup_TurboValue", mapping.Turbo));
            if (mapping.Toggle) parts.Add(get("Loc_Setup_Toggle"));
            if (mapping.Hold) parts.Add(get("Loc_Setup_Hold"));
            return string.Join(", ", parts.ToArray());
        }

        // One part of a profile that an app sets itself, such as "map:M1" or "swap".
        internal string ItemName(string item, RemapProfile effective, RemapProfile global)
        {
            var colon = item.IndexOf(':');
            var kind = colon < 0 ? item : item.Substring(0, colon);
            var value = colon < 0 ? string.Empty : item.Substring(colon + 1);
            if (kind == "map")
            {
                var sources = value.Split('+');
                return sources.Length == 1 ? SourceName(sources[0]) : ComboName(sources);
            }
            if (kind == "menu")
            {
                var menu = effective.FindMenu(value) ?? global.FindMenu(value);
                return get("Loc_Setup_Section_Radial") + (menu != null ? ": " + menu.Name : string.Empty);
            }
            if (kind == "swap") return get("Loc_Setup_Swap");
            if (kind == "gyro") return get("Loc_Setup_Gyro");
            return get("Loc_Item_" + item.Replace(':', '_'));
        }

        // What an unmapped control does.
        internal string Unassigned(string source)
        {
            if (source == ModeButton) return get("Loc_Setup_ModeButton");
            if (Layout) return get("Loc_Setup_Nothing");
            return IsBack(source) ? get("Loc_Setup_NotSet") : OutputName(source);
        }

        // The line shown for a control: its single press, or else its first mapping.
        internal ControlSummary Summary(RemapProfile profile, string source)
        {
            var own = SetupModel.ForSource(profile, source);
            var single = own.FirstOrDefault(m => m.Activator == "single");
            if (single != null)
                return new ControlSummary { Text = ActionText(single.Action, profile), Assigned = true, More = own.Count - 1 };
            if (own.Count > 0 && IsBack(source))
                return new ControlSummary
                {
                    Text = ActivatorName(own[0].Activator) + ": " + ActionText(own[0].Action, profile),
                    Assigned = true,
                    More = own.Count - 1
                };
            return new ControlSummary { Text = Unassigned(source), Assigned = false, More = own.Count };
        }

        // Validation speaks English; the screen explains the cases it can meet.
        private static readonly string[][] Errors =
        {
            new[] { "cannot open a menu", "Loc_Radial_Error_Turbo" },
            new[] { "do not apply to a submenu", "Loc_Radial_Error_Turbo" },
            new[] { "cannot be the mode button", "Loc_Radial_Error_ModeButton" },
            new[] { "at most 16 menus", "Loc_Radial_Error_TooMany" },
            new[] { "3 to 16 entries", "Loc_Radial_Error_Entries" },
            new[] { "submenu has 1 to 8", "Loc_Radial_Error_Entries" },
            new[] { "Apply and Back are", "Loc_Radial_Error_ApplyBack" },
            new[] { "name is too long", "Loc_Radial_Error_Long" },
            new[] { "label is too long", "Loc_Radial_Error_Long" },
            new[] { "is not defined", "Loc_Radial_MissingMenu" },
            new[] { "mapped twice", "Loc_Setup_Error_Duplicate" },
            new[] { "window switcher", "Loc_Setup_Error_Switcher" },
            new[] { "the mode button", "Loc_Setup_Error_ModeButton" },
            new[] { "turbo is 40", "Loc_Setup_Error_Turbo" },
            new[] { "turbo and toggle do not", "Loc_Setup_Error_TurboRun" },
            new[] { "a shortcut cannot use triple", "Loc_Setup_Error_ComboTriple" },
            new[] { "hold applies", "Loc_Setup_Error_Hold" },
            new[] { "one to six", "Loc_Setup_Error_Keys" },
            new[] { "Choose a file", "Loc_Setup_Error_Path" },
            new[] { "Only programs and shortcuts", "Loc_Setup_Error_Program" },
            new[] { "Scripts are", "Loc_Setup_Error_Script" },
            new[] { "working directory", "Loc_Setup_Error_Folder" },
            new[] { "Batch files", "Loc_Setup_Error_Batch" },
            new[] { "Only http", "Loc_Setup_Error_Url" },
            new[] { "dead zones", "Loc_Setup_Error_DeadZone" },
            new[] { "trigger starts", "Loc_Setup_Error_Trigger" },
            new[] { "curve is not valid", "Loc_Setup_Error_Curve" },
            new[] { "could not be written", "Loc_Setup_Error_Save" }
        };

        internal string Error(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;
            var known = Errors.FirstOrDefault(e => message.IndexOf(e[0], StringComparison.OrdinalIgnoreCase) >= 0);
            var text = known != null ? get(known[1]) : Format("Loc_Setup_Error_Other", message);
            // "M1+M2 (single): ..." names the mapping at fault.
            int open = message.IndexOf(" (", StringComparison.Ordinal);
            int close = message.IndexOf("): ", StringComparison.Ordinal);
            if (known == null || open < 1 || close < open) return text;
            var sources = message.Substring(0, open).Split('+');
            if (!sources.All(s => ProfileText.Sources.Contains(s))) return text;
            return ComboName(sources) + ", " + ActivatorName(message.Substring(open + 2, close - open - 2)) + ": " + text;
        }

        internal string ErrorList(IEnumerable<string> messages)
        {
            return string.Join(Environment.NewLine, messages.Select(Error).Distinct().ToArray());
        }
    }
}
