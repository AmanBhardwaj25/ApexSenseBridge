using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ApexSenseBridgeTray.Services
{
    // Checks a profile and writes it as the lines of research/mappingProtocol.md.
    internal static class ProfileText
    {
        internal const int MaximumLineBytes = 1024;
        internal const int MaximumLines = 2048;

        internal static readonly string[] Sources =
        {
            "Cross", "Circle", "Square", "Triangle", "L1", "R1", "L2", "R2", "L3", "R3", "Create", "Options",
            "PS", "TouchpadClick", "DpadUp", "DpadDown", "DpadLeft", "DpadRight", "M1", "M2", "M3", "M4"
        };
        internal const string Mute = "Mute";
        internal static readonly string[] Activators = { "single", "long", "double", "triple", "start", "release" };
        internal static readonly string[] MouseButtons = { "left", "right", "middle", "x1", "x2" };
        internal static readonly string[] WheelDirections = { "up", "down", "left", "right" };
        internal static readonly string[] ScriptExtensions = { ".ps1", ".bat", ".cmd", ".py", ".ahk" };
        internal static readonly string[] MediaCommands = { "volumeUp", "volumeDown", "mute", "playPause", "next", "previous" };
        internal static readonly string[] SystemCommands =
        {
            "lock", "sleep", "hibernate", "logOut", "shutDown", "minimiseAll", "mute", "screenshot",
            "closeApp", "taskManager", "controllerSettings", "keyboard"
        };
        internal static readonly string[] TypeCommands = { "xbox", "dualsense", "dualshock4", "save" };
        internal static readonly Regex Colour = new Regex(@"\A#[0-9A-Fa-f]{6}\z", RegexOptions.CultureInvariant);
        internal static readonly Regex ActionId = new Regex(@"\A[A-Za-z0-9_\-]{1,32}\z", RegexOptions.CultureInvariant);

        private static bool IsBackButton(string source)
        {
            return BackButtonMapping.ButtonNames.Contains(source);
        }

        // Null when the action text is valid.
        internal static string CheckAction(string action, RemapProfile profile)
        {
            if (action == "none" || action == Switcher || action == MouseLayouts.Toggle) return null;
            if (action == MouseLayouts.Slow)
                return MouseLayouts.IsLayout(profile.Id) ? null : "\"slow\" is only for the mouse layout.";
            int colon = action == null ? -1 : action.IndexOf(':');
            if (colon < 1) return "Unknown action \"" + action + "\".";
            var kind = action.Substring(0, colon);
            var value = action.Substring(colon + 1);
            var parts = value.Split('+');
            switch (kind)
            {
                case "pad":
                    // Mute is an output only: it is not among the sources.
                    return parts.Length <= 2 && parts.Distinct().Count() == parts.Length &&
                           parts.All(p => p == Mute || (Sources.Contains(p) && !IsBackButton(p)))
                        ? null : "Controller actions take one or two buttons other than M1 to M4.";
                case "key":
                    ushort vk;
                    bool numberPadEnter;
                    var keys = new HashSet<int>();
                    return parts.Length <= 6 && parts.All(p => KeyCatalogue.TryParse(p, out vk, out numberPadEnter) &&
                                                               keys.Add(numberPadEnter ? vk | 0x100 : vk))
                        ? null : "Key actions take one to six different keyboard keys.";
                case "mouse":
                    return MouseButtons.Contains(value) ? null : "Unknown mouse button.";
                case "wheel":
                    return WheelDirections.Contains(value) ? null : "Unknown scroll direction.";
                case "type":
                    return TypeCommands.Contains(value) ? null : "Unknown controller type.";
                case "menu":
                    return profile.FindMenu(value) != null ? null : "The menu \"" + value + "\" is not defined.";
                case "run":
                    if (!ActionId.IsMatch(value)) return "An action ID is 1 to 32 letters, digits, _ or -.";
                    return profile.Actions.ContainsKey(value) ? null : "The action \"" + value + "\" is not defined.";
                default:
                    return "Unknown action \"" + action + "\".";
            }
        }

        // Null when the Tray action is usable.
        internal static string CheckTrayAction(TrayAction action)
        {
            if (action == null) return "The action is empty.";
            if (action.Arguments != null && action.Arguments.Any(a => a == null || a.IndexOf('\0') >= 0))
                return "An argument is not valid.";
            switch (action.Type)
            {
                case "launch":
                case "script":
                    if (!IsRootedPath(action.Path)) return "Choose a file with its full path.";
                    var extension = Path.GetExtension(action.Path).ToLowerInvariant();
                    if (action.Type == "launch" && extension != ".exe" && extension != ".lnk")
                        return "Only programs and shortcuts can be launched.";
                    if (action.Type == "script" && !ScriptExtensions.Contains(extension))
                        return "Scripts are .ps1, .bat, .cmd, .py or .ahk files.";
                    if (!string.IsNullOrEmpty(action.WorkingDirectory) && !IsRootedPath(action.WorkingDirectory))
                        return "The working directory needs its full path.";
                    if ((extension == ".bat" || extension == ".cmd") &&
                        !new[] { action.Path }.Concat(action.Arguments ?? new List<string>()).All(CommandLine.IsSafeForBatch))
                        return "Batch files cannot take quotes, % or ! in their path or arguments.";
                    return null;
                case "url":
                    Uri uri;
                    return action.Url != null && Uri.TryCreate(action.Url, UriKind.Absolute, out uri) &&
                           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                        ? null : "Only http and https addresses can be opened.";
                case "media":
                    return MediaCommands.Contains(action.Command) ? null : "Unknown media key.";
                case "system":
                    return SystemCommands.Contains(action.Command) ? null : "Unknown system command.";
                default:
                    return "Unknown kind of action.";
            }
        }

        private static bool IsRootedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            // "C:file" and "\file" depend on the current drive or folder.
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                   (path.Length > 2 && path[1] == ':' && (path[2] == '\\' || path[2] == '/'));
        }

        // modeButton: the configured mode button, or null when there is none.
        internal static List<string> Validate(RemapProfile profile, string modeButton = null)
        {
            var errors = new List<string>();
            if (profile == null) { errors.Add("There is no profile."); return errors; }
            profile.FillNulls();
            if (profile.Version != RemapProfile.CurrentVersion) errors.Add("Unsupported profile version.");
            if (profile.Slot < 1 || profile.Slot > RemapProfile.MaximumSlots) errors.Add("The slot is 1 to 4.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mapping in profile.Mappings)
            {
                if (mapping == null) { errors.Add("A mapping is empty."); continue; }
                var name = string.Join("+", mapping.Sources.ToArray()) + " (" + mapping.Activator + ")";
                if (mapping.Sources.Count < 1 || mapping.Sources.Count > 4 ||
                    mapping.Sources.Any(s => !Sources.Contains(s)) ||
                    mapping.Sources.Distinct().Count() != mapping.Sources.Count)
                {
                    errors.Add(name + ": use one button, or two to four different buttons.");
                    continue;
                }
                if (!Activators.Contains(mapping.Activator)) errors.Add(name + ": unknown press type.");
                else if (mapping.Sources.Count > 1 && mapping.Activator == "triple")
                    errors.Add(name + ": a shortcut cannot use triple press.");
                var problem = CheckAction(mapping.Action, profile);
                if (problem != null) errors.Add(name + ": " + problem);
                if (mapping.Turbo != 0 && (mapping.Turbo < 40 || mapping.Turbo > 2000))
                    errors.Add(name + ": turbo is 40 to 2000 ms.");
                if (mapping.Action == MouseLayouts.Toggle && (mapping.Turbo != 0 || mapping.Toggle || mapping.Hold))
                    errors.Add(name + ": mouse mode has no turbo, toggle or hold.");
                else if (mapping.Action == MouseLayouts.Slow && mapping.Turbo != 0)
                    errors.Add(name + ": the slow pointer has no turbo.");
                else if ((mapping.Turbo != 0 || mapping.Toggle) && IsRun(mapping))
                    errors.Add(name + ": turbo and toggle do not apply to a Tray action.");
                else if ((mapping.Turbo != 0 || mapping.Toggle) && !Repeats(mapping.Action) && mapping.Action != Switcher)
                    errors.Add(name + ": turbo and toggle cannot open a menu or switch the controller.");
                if (mapping.Hold && mapping.Activator != "start")
                    errors.Add(name + ": hold applies to the start press only.");
                if (!seen.Add(string.Join("+", mapping.Sources.OrderBy(s => s, StringComparer.Ordinal).ToArray()) +
                              " " + mapping.Activator))
                    errors.Add(name + ": mapped twice.");
                if (mapping.Action == Switcher)
                {
                    if (mapping.Activator != "single" || profile.Mappings.Any(m => m != null && m != mapping &&
                            m.Activator != mapping.Activator && SameSources(m, mapping)))
                        errors.Add(name + ": the window switcher takes the whole button, with a single press.");
                    else if (mapping.Turbo != 0 || mapping.Toggle || mapping.Hold)
                        errors.Add(name + ": the window switcher has no turbo, toggle or hold.");
                }
                if (BreaksModeButton(mapping, modeButton))
                    errors.Add(name + ": the mode button can only have its own single press, or be combined with " +
                               "buttons other than the four face buttons.");
                else if (modeButton != null && mapping.Sources.Count == 1 && mapping.Sources.Contains(modeButton) &&
                         (mapping.Turbo != 0 || mapping.Toggle))
                    errors.Add(name + ": the mode button's press cannot use turbo or toggle.");
            }

            var timings = profile.Timings;
            if (new[] { timings.Long, timings.Multi, timings.Shortcut }.Any(ms => ms < 1 || ms > 10000))
                errors.Add("Timings are 1 to 10000 ms.");

            foreach (var stick in new[] { profile.LeftStick, profile.RightStick })
            {
                if (stick.Inner < 0 || stick.Inner > 90 || stick.Outer < 0 || stick.Outer > 90 ||
                    stick.Inner + stick.Outer > 95 || stick.Anti < 0 || stick.Anti > 90)
                    errors.Add("Stick dead zones are 0 to 90 and must leave 5% of travel.");
                if (stick.Sensitivity < 10 || stick.Sensitivity > 400) errors.Add("Stick sensitivity is 10 to 400%.");
                if (stick.Rotate < -180 || stick.Rotate > 180) errors.Add("Stick rotation is -180 to 180.");
                if (!IsCurve(stick.Curve)) errors.Add("A stick curve is not valid.");
                if (MouseLayouts.IsLayout(profile.Id) && stick.Role != null && stick.Role != "off" &&
                    (!MouseLayouts.Roles.Contains(stick.Role) || stick.Speed < 1 || stick.Speed > 100 ||
                     stick.Acceleration < 0 || stick.Acceleration > 100))
                    errors.Add("A stick's speed is 1 to 100 and its acceleration 0 to 100.");
            }
            foreach (var trigger in new[] { profile.LeftTrigger, profile.RightTrigger })
            {
                if (trigger.Start < 0 || trigger.Start > 90 || trigger.End < 10 || trigger.End > 100 ||
                    trigger.End < trigger.Start + 5)
                    errors.Add("A trigger starts at 0-90 and ends at 10-100, at least 5 apart.");
                if (!IsCurve(trigger.Curve)) errors.Add("A trigger curve is not valid.");
            }
            if (profile.GyroSensitivity < 25 || profile.GyroSensitivity > 400) errors.Add("Gyro sensitivity is 25 to 400%.");

            ValidateMenus(profile, errors, modeButton);

            foreach (var item in profile.Actions)
            {
                if (!ActionId.IsMatch(item.Key)) errors.Add("An action ID is 1 to 32 letters, digits, _ or -.");
                var problem = CheckTrayAction(item.Value);
                if (problem != null) errors.Add(item.Key + ": " + problem);
            }

            if (errors.Count == 0)
            {
                var lines = Lines(profile, modeButton);
                if (lines.Count > MaximumLines - 2) errors.Add("The profile is too large.");
                if (lines.Any(l => Encoding.UTF8.GetByteCount(l) >= MaximumLineBytes)) errors.Add("A line is too long.");
            }
            return errors;
        }

        private static bool IsRun(RemapMapping mapping)
        {
            return mapping.Action != null && mapping.Action.StartsWith("run:", StringComparison.Ordinal);
        }

        // False for the actions that take neither turbo nor toggle.
        internal static bool Repeats(string action)
        {
            return action == null || !(action == Switcher || action == MouseLayouts.Toggle || action.StartsWith("run:", StringComparison.Ordinal) ||
                                       action.StartsWith("menu:", StringComparison.Ordinal) ||
                                       action.StartsWith("type:", StringComparison.Ordinal));
        }

        private static bool NeedsMenus(string action)
        {
            return action != null && (action.StartsWith("menu:", StringComparison.Ordinal) ||
                                      action.StartsWith("type:", StringComparison.Ordinal));
        }

        // True when an engine without radial menus cannot run all of the profile.
        internal static bool UsesMenus(RemapProfile profile)
        {
            return profile.Mappings.Any(m => m != null && NeedsMenus(m.Action));
        }

        private static void ValidateMenus(RemapProfile profile, List<string> errors, string modeButton)
        {
            if (profile.Menus.Count > RadialMenu.MaximumMenus) errors.Add("A profile has at most 16 menus.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var menu in profile.Menus)
            {
                if (menu == null) { errors.Add("A menu is empty."); continue; }
                if (menu.Id == null || !ActionId.IsMatch(menu.Id) || !ids.Add(menu.Id))
                {
                    errors.Add("A menu needs its own ID.");
                    continue;
                }
                var name = "Menu " + (menu.Name ?? menu.Id);
                if ((menu.Name ?? string.Empty).Length > RadialMenu.MaximumText) errors.Add(name + ": the name is too long.");
                if ((menu.Mode != "hold" && menu.Mode != "toggle") || (menu.Stick != "left" && menu.Stick != "right") ||
                    (menu.Run != "release" && menu.Run != "button") || menu.Zone < 10 || menu.Zone > 90 ||
                    (menu.SubOpen != "button" && menu.SubOpen != "delay") ||
                    menu.SubDelay < 0 || menu.SubDelay > 2000)
                    errors.Add(name + ": a menu option is out of range.");
                if (!Sources.Contains(menu.Apply) || !Sources.Contains(menu.Back) || menu.Apply == menu.Back)
                    errors.Add(name + ": Apply and Back are two different buttons.");
                if (UsesButton(menu, modeButton)) errors.Add(name + ": Apply and Back cannot be the mode button.");
                if (menu.Size < 60 || menu.Size > 100 || menu.Tint < 0 || menu.Tint > 80 ||
                    (!string.IsNullOrEmpty(menu.Accent) && !Colour.IsMatch(menu.Accent)))
                    errors.Add(name + ": a look setting is out of range.");
                if (menu.Items.Count < RadialMenu.MinimumItems || menu.Items.Count > RadialMenu.MaximumItems)
                    errors.Add(name + ": a menu has 3 to 16 entries.");
                for (int i = 0; i < menu.Items.Count; i++)
                {
                    var item = menu.Items[i];
                    var entry = name + ", entry " + (i + 1);
                    CheckItem(profile, item, entry, errors);
                    if (item == null || !item.IsSubmenu) continue;
                    if (item.Items.Count > RadialMenu.MaximumSubItems) errors.Add(entry + ": a submenu has 1 to 8 entries.");
                    for (int j = 0; j < item.Items.Count; j++)
                    {
                        CheckItem(profile, item.Items[j], entry + "." + (j + 1), errors);
                        if (item.Items[j] != null && item.Items[j].IsSubmenu)
                            errors.Add(entry + ": a submenu has no submenus.");
                    }
                }
            }
        }

        private static void CheckItem(RemapProfile profile, RadialItem item, string name, List<string> errors)
        {
            if (item == null) { errors.Add(name + ": the entry is empty."); return; }
            if ((item.Label ?? string.Empty).Length > RadialMenu.MaximumText) errors.Add(name + ": the label is too long.");
            if ((item.Icon ?? string.Empty).Length > 100 ||
                (!string.IsNullOrEmpty(item.Color) && !Colour.IsMatch(item.Color)))
                errors.Add(name + ": a look setting is out of range.");
            if (item.IsSubmenu)
            {
                if (item.Turbo != 0 || item.Toggle) errors.Add(name + ": turbo and toggle do not apply to a submenu.");
                return;
            }
            var problem = item.Action != null && item.Action.StartsWith("menu:", StringComparison.Ordinal)
                ? "a menu cannot open another menu." : item.Action == Switcher
                ? "a menu cannot open the window switcher." : CheckAction(item.Action, profile);
            if (problem != null) errors.Add(name + ": " + problem);
            if (item.Turbo != 0 && (item.Turbo < 40 || item.Turbo > 2000)) errors.Add(name + ": turbo is 40 to 2000 ms.");
            if ((item.Turbo != 0 || item.Toggle) && !Repeats(item.Action))
                errors.Add(name + ": turbo and toggle cannot open a menu or switch the controller.");
        }

        private static bool UsesButton(RadialMenu menu, string button)
        {
            return button != null && (menu.Apply == button || menu.Back == button);
        }

        internal const string Switcher = "switcher";
        // With the mode button these choose the controller type.
        internal static readonly string[] FaceButtons = { "Cross", "Circle", "Square", "Triangle" };

        private static bool SameSources(RemapMapping a, RemapMapping b)
        {
            return a.Sources.Count == b.Sources.Count && a.Sources.All(b.Sources.Contains);
        }

        private static bool BreaksModeButton(RemapMapping mapping, string modeButton)
        {
            if (modeButton == null || !mapping.Sources.Contains(modeButton)) return false;
            if (mapping.Sources.Count > 1) return mapping.Sources.Any(FaceButtons.Contains);
            return mapping.Activator != "single" || mapping.Action == Switcher;
        }

        // Points are 0-100, x strictly rising from the implied (0,0), y not falling.
        private static bool IsCurve(List<int> curve)
        {
            if (curve == null || curve.Count != 8 || curve.Any(v => v < 0 || v > 100)) return false;
            for (int i = 2; i < 8; i += 2)
                if (curve[i] <= curve[i - 2] || curve[i + 1] < curve[i - 1]) return false;
            return curve[0] > 0 && curve[6] < 100;
        }

        // The body between PROFILE BEGIN and PROFILE END, for a validated profile.
        // Mappings the current mode button forbids are left out: the engine would
        // refuse the whole profile. So are menus and what needs them, for an
        // engine that does not know them.
        internal static List<string> Lines(RemapProfile profile, string modeButton = null, string sessionModeButton = null,
            bool menus = true, bool switcher = true, bool mouse = true, bool subOpen = true)
        {
            if (!mouse) profile = MouseLayouts.Without(profile);
            var lines = new List<string>();
            var timings = profile.Timings;
            if (!timings.IsDefault)
                lines.Add(Format("TIMING long={0} multi={1} shortcut={2}", timings.Long, timings.Multi, timings.Shortcut));
            // A menu whose Apply or Back became the mode button is left out, with what opens it.
            var dropped = new HashSet<string>(StringComparer.Ordinal);
            if (menus)
                foreach (var menu in profile.Menus)
                {
                    if (UsesButton(menu, modeButton) || UsesButton(menu, sessionModeButton)) dropped.Add("menu:" + menu.Id);
                    else AddMenu(lines, menu, subOpen);
                }
            foreach (var mapping in profile.Mappings)
            {
                if (BreaksModeButton(mapping, modeButton) || BreaksModeButton(mapping, sessionModeButton)) continue;
                if ((!menus && NeedsMenus(mapping.Action)) || dropped.Contains(mapping.Action)) continue;
                // An engine without the switcher also refuses the mode button in a shortcut.
                if (!switcher && NeedsSwitcher(mapping, modeButton, sessionModeButton)) continue;
                var line = new StringBuilder("MAP ").Append(string.Join("+", mapping.Sources.ToArray()))
                    .Append(' ').Append(mapping.Activator).Append(' ').Append(mapping.Action);
                // The engine ignores both on run:, and the mode button's tap has neither.
                bool plain = !Repeats(mapping.Action) || (mapping.Sources.Count == 1 &&
                    (mapping.Sources.Contains(modeButton) || mapping.Sources.Contains(sessionModeButton)));
                if (mapping.Turbo != 0 && !plain)
                    line.Append(" turbo=").Append(mapping.Turbo.ToString(CultureInfo.InvariantCulture));
                if (mapping.Toggle && !plain) line.Append(" toggle=1");
                if (mapping.Hold) line.Append(" hold=1");
                lines.Add(line.ToString());
            }
            AddStick(lines, "left", profile.LeftStick);
            AddStick(lines, "right", profile.RightStick);
            if (profile.SwapSticks) lines.Add("STICKSWAP 1");
            AddTrigger(lines, "left", profile.LeftTrigger);
            AddTrigger(lines, "right", profile.RightTrigger);
            if (profile.GyroSensitivity != 100) lines.Add(Format("GYRO sens={0}", profile.GyroSensitivity));
            return lines;
        }

        private static bool NeedsSwitcher(RemapMapping mapping, string modeButton, string sessionModeButton)
        {
            return mapping.Action == Switcher || (mapping.Sources.Count > 1 &&
                ((modeButton != null && mapping.Sources.Contains(modeButton)) ||
                 (sessionModeButton != null && mapping.Sources.Contains(sessionModeButton))));
        }

        internal static bool UsesSwitcher(RemapProfile profile, string modeButton, string sessionModeButton)
        {
            return profile.Mappings.Any(m => m != null && NeedsSwitcher(m, modeButton, sessionModeButton));
        }

        private static void AddMenu(List<string> lines, RadialMenu menu, bool subOpen)
        {
            lines.Add(Format("MENU {0} mode={1} stick={2} zone={3} run={4} apply={5} back={6} close={7} keep={8} subdelay={9}",
                menu.Id, menu.Mode, menu.Stick, menu.Zone, menu.Run, menu.Apply, menu.Back,
                menu.Close ? 1 : 0, menu.Keep ? 1 : 0, menu.SubDelay) +
                (subOpen ? " subopen=" + menu.SubOpen : string.Empty));
            for (int i = 0; i < menu.Items.Count; i++)
            {
                var item = menu.Items[i];
                lines.Add(ItemLine(Format("ITEM {0} {1}", menu.Id, i + 1), item));
                for (int j = 0; j < item.Items.Count; j++)
                    lines.Add(ItemLine(Format("SUBITEM {0} {1} {2}", menu.Id, i + 1, j + 1), item.Items[j]));
            }
        }

        private static string ItemLine(string start, RadialItem item)
        {
            if (item.IsSubmenu) return start + " sub";
            var line = start + " " + item.Action;
            if (item.Turbo != 0 && Repeats(item.Action)) line += Format(" turbo={0}", item.Turbo);
            if (item.Toggle && Repeats(item.Action)) line += " toggle=1";
            return line;
        }

        private static void AddStick(List<string> lines, string side, StickTuning stick)
        {
            if (stick.IsNeutral) return;
            var line = Format("STICK {0} inner={1} outer={2} anti={3} sens={4} curve={5} invertx={6} inverty={7} rotate={8}",
                side, stick.Inner, stick.Outer, stick.Anti, stick.Sensitivity, Curve(stick.Curve),
                stick.InvertX ? 1 : 0, stick.InvertY ? 1 : 0, stick.Rotate);
            if (stick.Role == "off") line += " role=off";
            else if (stick.Role != null)
                line += Format(" role={0} speed={1} accel={2}", stick.Role, stick.Speed, stick.Acceleration);
            lines.Add(line);
        }

        private static void AddTrigger(List<string> lines, string side, TriggerTuning trigger)
        {
            if (trigger.IsNeutral) return;
            lines.Add(Format("TRIGGER {0} start={1} end={2} curve={3}", side, trigger.Start, trigger.End, Curve(trigger.Curve)));
        }

        private static string Curve(List<int> curve)
        {
            return string.Join(",", curve.Select(v => v.ToString(CultureInfo.InvariantCulture)).ToArray());
        }

        private static string Format(string format, params object[] values)
        {
            return string.Format(CultureInfo.InvariantCulture, format, values);
        }
    }

    // Windows command-line quoting, as CommandLineToArgvW and the C runtime read it.
    internal static class CommandLine
    {
        internal static string Quote(string argument)
        {
            var text = argument ?? string.Empty;
            if (text.Length > 0 && text.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return text;
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (var c in text)
            {
                if (c == '\\') { slashes++; continue; }
                // Backslashes are literal unless a quote follows.
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        internal static string Join(IEnumerable<string> arguments)
        {
            return arguments == null ? string.Empty : string.Join(" ", arguments.Select(Quote).ToArray());
        }

        // cmd.exe has no reliable escape for these inside a command line.
        internal static bool IsSafeForBatch(string value)
        {
            return value != null && value.IndexOfAny(new[] { '"', '%', '!', '\r', '\n', '\0' }) < 0;
        }
    }
}
