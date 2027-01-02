using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace ApexSenseBridgeTray.Models
{
    // Serialized text for comparing only. JavaScriptSerializer writes properties in the
    // order reflection gives them, which .NET Framework may change within a process.
    internal static class ComparableJson
    {
        internal static string Of(object value)
        {
            return OfText(new JavaScriptSerializer().Serialize(value));
        }

        // Object keys in ordinal order at every level, lists as they are.
        internal static string OfText(string json)
        {
            var serializer = new JavaScriptSerializer();
            return serializer.Serialize(Ordered(serializer.DeserializeObject(json)));
        }

        private static object Ordered(object value)
        {
            var map = value as IDictionary<string, object>;
            if (map != null)
            {
                var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (var pair in map) sorted.Add(pair.Key, Ordered(pair.Value));
                return sorted;
            }
            var list = value as object[];
            return list != null ? list.Select(Ordered).ToArray() : value;
        }
    }

    public sealed class RemapMapping
    {
        // One button, or the 2 to 4 buttons of a shortcut.
        public List<string> Sources { get; set; }
        public string Activator { get; set; }
        // The protocol's action text, for example "key:11+10" or "run:taskmgr".
        public string Action { get; set; }
        // Period in milliseconds; 0 means no turbo.
        public int Turbo { get; set; }
        public bool Toggle { get; set; }
        public bool Hold { get; set; }

        public RemapMapping()
        {
            Sources = new List<string>();
            Activator = "single";
            Action = "none";
        }

        public static RemapMapping Single(string source, string action)
        {
            return new RemapMapping { Sources = new List<string> { source }, Action = action };
        }
    }

    public sealed class RemapTimings
    {
        public int Long { get; set; }
        public int Multi { get; set; }
        public int Shortcut { get; set; }

        public RemapTimings() { Long = 300; Multi = 250; Shortcut = 60; }

        internal bool IsDefault { get { return Long == 300 && Multi == 250 && Shortcut == 60; } }
    }

    public sealed class StickTuning
    {
        public int Inner { get; set; }
        public int Outer { get; set; }
        public int Anti { get; set; }
        public int Sensitivity { get; set; }
        // x1,y1 ... x4,y4
        public List<int> Curve { get; set; }
        public bool InvertX { get; set; }
        public bool InvertY { get; set; }
        // Degrees; positive is clockwise.
        public int Rotate { get; set; }
        // Mouse layouts only: what the stick drives (null in a profile), 1-100 and 0-100.
        public string Role { get; set; }
        public int Speed { get; set; }
        public int Acceleration { get; set; }

        internal static readonly int[] DefaultCurve = { 20, 20, 40, 40, 60, 60, 80, 80 };

        public StickTuning() { Sensitivity = 100; Curve = DefaultCurve.ToList(); }

        internal bool IsNeutral
        {
            get
            {
                return Inner == 0 && Outer == 0 && Anti == 0 && Sensitivity == 100 && !InvertX && !InvertY &&
                       Rotate == 0 && Role == null && (Curve == null || Curve.SequenceEqual(DefaultCurve));
            }
        }
    }

    public sealed class TriggerTuning
    {
        public int Start { get; set; }
        public int End { get; set; }
        public List<int> Curve { get; set; }

        public TriggerTuning() { End = 100; Curve = StickTuning.DefaultCurve.ToList(); }

        internal bool IsNeutral
        {
            get { return Start == 0 && End == 100 && (Curve == null || Curve.SequenceEqual(StickTuning.DefaultCurve)); }
        }
    }

    // Something only the Tray can do. The engine only ever learns its ID.
    public sealed class TrayAction
    {
        // "launch", "script", "url", "media" or "system".
        public string Type { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public List<string> Arguments { get; set; }
        public string WorkingDirectory { get; set; }
        public bool Hidden { get; set; }
        public bool FocusIfRunning { get; set; }
        // "launch" only: "Open or focus an app". An older Tray reads it as a launch.
        public bool OpenOrFocus { get; set; }
        public string Url { get; set; }
        // For media and system actions.
        public string Command { get; set; }
        // Null: ask only before log out, shut down and hibernate.
        public bool? Confirm { get; set; }

        public TrayAction() { Arguments = new List<string>(); }
    }

    // One entry of a radial menu: an action, or a submenu of up to 8 entries.
    public sealed class RadialItem
    {
        // Looks stay in the Tray. An empty label, icon or colour means automatic.
        public string Label { get; set; }
        public string Icon { get; set; }
        public string Color { get; set; }
        public string Action { get; set; }
        public int Turbo { get; set; }
        public bool Toggle { get; set; }
        public List<RadialItem> Items { get; set; }

        public RadialItem()
        {
            Action = "none";
            Items = new List<RadialItem>();
        }

        internal bool IsSubmenu { get { return Items != null && Items.Count > 0; } }
    }

    // A menu on a stick. The defaults are those of the mapping protocol.
    public sealed class RadialMenu
    {
        internal const int MinimumItems = 3;
        internal const int MaximumItems = 16;
        internal const int MaximumSubItems = 8;
        internal const int MaximumMenus = 16;
        internal const int MaximumText = 60;

        public string Id { get; set; }
        public string Name { get; set; }
        // "hold" or "toggle".
        public string Mode { get; set; }
        public string Stick { get; set; }
        public int Zone { get; set; }
        // "release" or "button".
        public string Run { get; set; }
        public string Apply { get; set; }
        public string Back { get; set; }
        public bool Close { get; set; }
        public bool Keep { get; set; }
        // "button": Apply opens a submenu. "delay": also resting on its entry for SubDelay.
        public string SubOpen { get; set; }
        public int SubDelay { get; set; }
        // Percent of the full size and of a black background.
        public int Size { get; set; }
        public int Tint { get; set; }
        public string Accent { get; set; }
        // A display's device name; null for the monitor of the app in front.
        public string Monitor { get; set; }
        public List<RadialItem> Items { get; set; }

        public RadialMenu()
        {
            Mode = "hold";
            Stick = "right";
            Zone = 35;
            Run = "release";
            Apply = "Cross";
            Back = "Circle";
            Close = true;
            SubOpen = "button";
            SubDelay = 300;
            Size = 92;
            Tint = 35;
            Items = new List<RadialItem>();
        }
    }

    // One controller profile. Stored as one JSON file.
    public sealed class RemapProfile
    {
        public const int CurrentVersion = 1;
        public const int MaximumSlots = 4;

        public int Version { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        // Slot 1 is the active one; more slots and layers come later.
        public int Slot { get; set; }
        // Settings keys of the apps it belongs to, and their executables.
        public List<string> Apps { get; set; }
        public List<string> Executables { get; set; }
        public List<RemapMapping> Mappings { get; set; }
        public RemapTimings Timings { get; set; }
        public StickTuning LeftStick { get; set; }
        public StickTuning RightStick { get; set; }
        public bool SwapSticks { get; set; }
        public TriggerTuning LeftTrigger { get; set; }
        public TriggerTuning RightTrigger { get; set; }
        // Percent of the global gyro setting; 100 leaves it unchanged.
        public int GyroSensitivity { get; set; }
        public Dictionary<string, TrayAction> Actions { get; set; }
        public List<RadialMenu> Menus { get; set; }
        // What an app's profile sets itself (see ProfileMerge); everything else
        // comes from the global profile. Null in the global profile and in files
        // from before there was one.
        public List<string> Own { get; set; }

        // The key of the profile every app inherits.
        internal const string GlobalKey = "@global";

        public RemapProfile()
        {
            Version = CurrentVersion;
            Slot = 1;
            Apps = new List<string>();
            Executables = new List<string>();
            Mappings = new List<RemapMapping>();
            Timings = new RemapTimings();
            LeftStick = new StickTuning();
            RightStick = new StickTuning();
            LeftTrigger = new TriggerTuning();
            RightTrigger = new TriggerTuning();
            GyroSensitivity = 100;
            Actions = new Dictionary<string, TrayAction>();
            Menus = new List<RadialMenu>();
        }

        internal RadialMenu FindMenu(string id)
        {
            return Menus.FirstOrDefault(m => m != null && m.Id == id);
        }

        // Every entry of every menu, submenu entries included.
        internal IEnumerable<RadialItem> MenuEntries()
        {
            return Menus.Where(m => m != null && m.Items != null).SelectMany(m => m.Items)
                .Where(i => i != null)
                .SelectMany(i => new[] { i }.Concat((i.Items ?? new List<RadialItem>()).Where(s => s != null)));
        }

        // The one spelling of an app key: a custom entry ID or a normalized game name.
        internal static string AppKey(string keyOrTitle)
        {
            if (string.IsNullOrWhiteSpace(keyOrTitle)) return null;
            var trimmed = keyOrTitle.Trim();
            if (trimmed == GlobalKey) return GlobalKey;
            if (MouseLayouts.IsLayout(trimmed.ToLowerInvariant())) return trimmed.ToLowerInvariant();
            if (trimmed.StartsWith(CustomApp.IdPrefix, StringComparison.OrdinalIgnoreCase))
                return trimmed.ToLowerInvariant();
            var normalized = CloudGameListService.Normalize(trimmed);
            return normalized.Length > 0 ? normalized : trimmed.ToLowerInvariant();
        }

        internal string ToJson()
        {
            return new JavaScriptSerializer().Serialize(this);
        }

        // Throws on text that is not a profile. Missing parts get their defaults.
        internal static RemapProfile FromJson(string json)
        {
            var profile = new JavaScriptSerializer().Deserialize<RemapProfile>(json);
            if (profile == null) throw new FormatException("Empty profile.");
            profile.FillNulls();
            return profile;
        }

        internal void FillNulls()
        {
            if (Apps == null) Apps = new List<string>();
            if (Executables == null) Executables = new List<string>();
            if (Mappings == null) Mappings = new List<RemapMapping>();
            if (Timings == null) Timings = new RemapTimings();
            if (LeftStick == null) LeftStick = new StickTuning();
            if (RightStick == null) RightStick = new StickTuning();
            if (LeftTrigger == null) LeftTrigger = new TriggerTuning();
            if (RightTrigger == null) RightTrigger = new TriggerTuning();
            if (Actions == null) Actions = new Dictionary<string, TrayAction>();
            foreach (var stick in new[] { LeftStick, RightStick })
                if (stick.Curve == null) stick.Curve = StickTuning.DefaultCurve.ToList();
            foreach (var trigger in new[] { LeftTrigger, RightTrigger })
                if (trigger.Curve == null) trigger.Curve = StickTuning.DefaultCurve.ToList();
            foreach (var mapping in Mappings.Where(m => m != null))
                if (mapping.Sources == null) mapping.Sources = new List<string>();
            foreach (var action in Actions.Values.Where(a => a != null))
                if (action.Arguments == null) action.Arguments = new List<string>();
            if (Menus == null) Menus = new List<RadialMenu>();
            foreach (var menu in Menus.Where(m => m != null && m.Items == null)) menu.Items = new List<RadialItem>();
            foreach (var item in MenuEntries().ToList())
                if (item.Items == null) item.Items = new List<RadialItem>();
        }

        internal RemapProfile Clone()
        {
            return FromJson(ToJson());
        }

        // The profile an app has before anyone saved one: its back-button settings.
        internal static RemapProfile FromBackButtons(string appKey, string name, BackButtonMapping buttons)
        {
            var profile = new RemapProfile { Id = appKey, Name = name ?? appKey };
            profile.Apps.Add(appKey);
            if (buttons == null) return profile;
            foreach (var button in BackButtonMapping.ButtonNames)
            {
                var action = buttons.GetAction(button);
                if (action != BackButtonMapping.NoAction)
                    profile.Mappings.Add(RemapMapping.Single(button, "pad:" + SourceForBackAction(action)));
            }
            return profile;
        }

        internal static string SourceForBackAction(string action)
        {
            return action == "Touchpad" ? "TouchpadClick" : action;
        }

        // What the back-button settings can express of this profile.
        internal BackButtonMapping ToBackButtons()
        {
            var result = new BackButtonMapping();
            foreach (var mapping in Mappings)
            {
                if (!IsBackButtonSingle(mapping) || mapping.Turbo != 0 || mapping.Toggle || mapping.Hold ||
                    mapping.Action == null || !mapping.Action.StartsWith("pad:", StringComparison.Ordinal)) continue;
                var target = mapping.Action.Substring(4);
                result.SetAction(mapping.Sources[0], target == "TouchpadClick" ? "Touchpad" : target);
            }
            return result;
        }

        internal static bool IsBackButtonSingle(RemapMapping mapping)
        {
            return mapping != null && mapping.Sources != null && mapping.Sources.Count == 1 &&
                   mapping.Activator == "single" &&
                   BackButtonMapping.ButtonNames.Contains(mapping.Sources[0]);
        }
    }

    // How a global profile and an app's own parts make one profile. A part is a
    // button or combination with all its press types, a radial menu, a stick, a
    // trigger, the timings, the gyro or the stick swap.
    internal static class ProfileMerge
    {
        private const string Map = "map:";
        private const string Menu = "menu:";
        private const string Run = "run:";

        internal static string MappingItem(IEnumerable<string> sources)
        {
            return Map + string.Join("+", sources.OrderBy(s => s, StringComparer.Ordinal).ToArray());
        }

        internal static string MenuItem(string id) { return Menu + id; }

        // The parts a profile sets to something other than the neutral value.
        internal static List<string> Items(RemapProfile profile)
        {
            var items = new List<string>();
            items.AddRange(profile.Mappings.Where(m => m != null && m.Sources.Count > 0)
                .Select(m => MappingItem(m.Sources)).Distinct());
            items.AddRange(profile.Menus.Where(m => m != null).Select(m => MenuItem(m.Id)));
            if (!profile.LeftStick.IsNeutral) items.Add("stick:left");
            if (!profile.RightStick.IsNeutral) items.Add("stick:right");
            if (!profile.LeftTrigger.IsNeutral) items.Add("trigger:left");
            if (!profile.RightTrigger.IsNeutral) items.Add("trigger:right");
            if (!profile.Timings.IsDefault) items.Add("timings");
            if (profile.GyroSensitivity != 100) items.Add("gyro");
            if (profile.SwapSticks) items.Add("swap");
            return items;
        }

        private static string Json(object value)
        {
            return ComparableJson.Of(value);
        }

        // Tray actions are compared by what they do, not by their ID.
        private static string Resolved(RemapProfile profile, string action)
        {
            TrayAction tray;
            return action != null && action.StartsWith(Run, StringComparison.Ordinal) &&
                   profile.Actions.TryGetValue(action.Substring(4), out tray) ? Run + Json(tray) : action;
        }

        private static IEnumerable<RemapMapping> Mappings(RemapProfile profile, string item)
        {
            return profile.Mappings.Where(m => m != null && m.Sources.Count > 0 && MappingItem(m.Sources) == item);
        }

        internal static string Value(RemapProfile profile, string item)
        {
            if (item.StartsWith(Map, StringComparison.Ordinal))
                return string.Join(";", Mappings(profile, item).OrderBy(m => m.Activator, StringComparer.Ordinal)
                    .Select(m => m.Activator + "|" + Resolved(profile, m.Action) + "|" + m.Turbo + "|" + m.Toggle +
                                 "|" + m.Hold).ToArray());
            if (item.StartsWith(Menu, StringComparison.Ordinal))
            {
                var menu = profile.FindMenu(item.Substring(Menu.Length));
                if (menu == null) return string.Empty;
                var copy = new JavaScriptSerializer().Deserialize<RadialMenu>(Json(menu));
                foreach (var entry in Entries(copy)) entry.Action = Resolved(profile, entry.Action);
                return Json(copy);
            }
            switch (item)
            {
                case "stick:left": return Json(profile.LeftStick);
                case "stick:right": return Json(profile.RightStick);
                case "trigger:left": return Json(profile.LeftTrigger);
                case "trigger:right": return Json(profile.RightTrigger);
                case "timings": return Json(profile.Timings);
                case "gyro": return profile.GyroSensitivity.ToString();
                case "swap": return profile.SwapSticks.ToString();
                default: return string.Empty;
            }
        }

        private static IEnumerable<RadialItem> Entries(RadialMenu menu)
        {
            var holder = new RemapProfile();
            holder.Menus.Add(menu);
            return holder.MenuEntries();
        }

        // Replaces a part of "to" with the one "from" has; from must not be used afterwards.
        private static void Take(RemapProfile to, RemapProfile from, string item)
        {
            if (item.StartsWith(Map, StringComparison.Ordinal))
            {
                var mappings = Mappings(from, item).ToList();
                var at = to.Mappings.FindIndex(m => m != null && m.Sources.Count > 0 && MappingItem(m.Sources) == item);
                to.Mappings.RemoveAll(m => m != null && m.Sources.Count > 0 && MappingItem(m.Sources) == item);
                to.Mappings.InsertRange(at < 0 ? to.Mappings.Count : at, mappings);
            }
            else if (item.StartsWith(Menu, StringComparison.Ordinal))
            {
                var id = item.Substring(Menu.Length);
                var menu = from.FindMenu(id);
                var at = to.Menus.FindIndex(m => m != null && m.Id == id);
                if (at >= 0) to.Menus.RemoveAt(at);
                if (menu != null) to.Menus.Insert(at < 0 ? to.Menus.Count : at, menu);
            }
            else if (item == "stick:left") to.LeftStick = from.LeftStick;
            else if (item == "stick:right") to.RightStick = from.RightStick;
            else if (item == "trigger:left") to.LeftTrigger = from.LeftTrigger;
            else if (item == "trigger:right") to.RightTrigger = from.RightTrigger;
            else if (item == "timings") to.Timings = from.Timings;
            else if (item == "gyro") to.GyroSensitivity = from.GyroSensitivity;
            else if (item == "swap") to.SwapSticks = from.SwapSticks;
        }

        private static void Identify(RemapProfile to, RemapProfile from)
        {
            to.Version = from.Version;
            to.Id = from.Id;
            to.Name = from.Name;
            to.Slot = from.Slot;
            to.Apps = from.Apps.ToList();
            to.Executables = from.Executables.ToList();
        }

        // Drops Tray actions that nothing runs, except those to keep anyway.
        private static void Collect(RemapProfile profile, IEnumerable<string> keep)
        {
            var used = new HashSet<string>(profile.Mappings.Where(m => m != null).Select(m => m.Action)
                .Concat(profile.MenuEntries().Select(i => i.Action))
                .Where(a => a != null && a.StartsWith(Run, StringComparison.Ordinal))
                .Select(a => a.Substring(4)).Concat(keep), StringComparer.Ordinal);
            foreach (var id in profile.Actions.Keys.Where(k => !used.Contains(k)).ToList()) profile.Actions.Remove(id);
        }

        // An app's action under an ID the global profile uses for something else gets a new one.
        private static void Separate(RemapProfile app, RemapProfile global)
        {
            foreach (var id in app.Actions.Keys.ToList())
            {
                TrayAction other;
                if (!global.Actions.TryGetValue(id, out other) || Json(other) == Json(app.Actions[id])) continue;
                var fresh = "a" + Guid.NewGuid().ToString("N").Substring(0, 12);
                app.Actions[fresh] = app.Actions[id];
                app.Actions.Remove(id);
                foreach (var mapping in app.Mappings.Where(m => m != null && m.Action == Run + id))
                    mapping.Action = Run + fresh;
                foreach (var entry in app.MenuEntries().Where(i => i.Action == Run + id)) entry.Action = Run + fresh;
            }
        }

        // The profile that applies to the app: global, with the app's own parts.
        internal static RemapProfile Merge(RemapProfile global, RemapProfile app)
        {
            var own = app.Own ?? Items(app);
            var mine = app.Clone();
            var result = global.Clone();
            Separate(mine, result);
            Identify(result, mine);
            foreach (var pair in mine.Actions) result.Actions[pair.Key] = pair.Value;
            var saved = mine.Clone();
            foreach (var item in own) Take(result, mine, item);
            // A button must not point at a menu that is gone. The app's own button keeps
            // the copy saved with it, unless the app itself removed the menu.
            foreach (var mapping in result.Mappings.ToList())
            {
                if (mapping == null || mapping.Action == null ||
                    !mapping.Action.StartsWith(Menu, StringComparison.Ordinal)) continue;
                var id = mapping.Action.Substring(Menu.Length);
                if (result.FindMenu(id) != null) continue;
                var copy = saved.FindMenu(id);
                if (copy != null && own.Contains(MappingItem(mapping.Sources)) && !own.Contains(MenuItem(id)))
                    result.Menus.Add(copy);
                else result.Mappings.Remove(mapping);
            }
            Collect(result, mine.Actions.Keys);
            result.Own = own.ToList();
            return result;
        }

        // What to keep for an app whose profile is now "full".
        internal static RemapProfile Difference(RemapProfile global, RemapProfile full, IList<string> own)
        {
            var source = full.Clone();
            var result = new RemapProfile { Own = own.Distinct().ToList() };
            Identify(result, source);
            foreach (var item in result.Own) Take(result, source, item);
            // Menus its buttons open travel with them, so the file stands on its own.
            foreach (var mapping in result.Mappings.ToList())
            {
                if (mapping.Action == null || !mapping.Action.StartsWith(Menu, StringComparison.Ordinal)) continue;
                var menu = source.FindMenu(mapping.Action.Substring(Menu.Length));
                if (menu != null && result.FindMenu(menu.Id) == null) result.Menus.Add(menu);
            }
            foreach (var pair in source.Actions) result.Actions[pair.Key] = pair.Value;
            Collect(result, source.Actions.Keys.Where(k => !global.Actions.ContainsKey(k)).ToList());
            return result;
        }

        // The own parts after "before" was changed to "after": what changed is the
        // app's where it differs from global, and global's where it matches.
        internal static List<string> Owned(RemapProfile global, IList<string> own, RemapProfile before,
            RemapProfile after)
        {
            var result = own.ToList();
            foreach (var item in Items(before).Concat(Items(after)).Concat(Items(global)).Concat(own).Distinct().ToList())
            {
                var now = Value(after, item);
                if (Value(before, item) == now) continue;
                if (now == Value(global, item)) result.Remove(item);
                else if (!result.Contains(item)) result.Add(item);
            }
            return result;
        }
    }

    // The global profile before anyone changes it.
    internal static class GlobalDefaults
    {
        internal const string MenuId = "general";
        private const string PanelCommand = "controllerSettings";
        private const string KeyboardCommand = "keyboard";

        // Every global profile that came built in before this one. A saved profile
        // that still is exactly one of them was never edited.
        internal static IEnumerable<RemapProfile> Earlier(Func<string, string> get)
        {
            // Before "Mouse and keyboard" was added, before "Keyboard" was, and
            // before "Controller settings" was.
            yield return Without(get);
            yield return Without(get, KeyboardCommand);
            yield return Original(get);
        }

        // The first one.
        internal static RemapProfile Original(Func<string, string> get)
        {
            return Without(get, KeyboardCommand, PanelCommand);
        }

        private static RemapProfile Without(Func<string, string> get, params string[] commands)
        {
            var profile = Profile(get);
            profile.Menus[0].Items.RemoveAll(item => item.Action == MouseLayouts.Toggle);
            foreach (var command in commands)
            {
                profile.Menus[0].Items.RemoveAll(item => item.Action == "run:general-" + command);
                profile.Actions.Remove("general-" + command);
            }
            return profile;
        }

        // The words a new profile needs, when nothing translates them.
        internal static string English(string key)
        {
            switch (key)
            {
                case "Loc_Global_Name": return "Global defaults";
                case "Loc_Radial_General": return "General";
                case "Loc_Radial_Volume": return "Volume";
                case "Loc_Radial_Controller": return "Controller";
                case "Loc_Setup_System_taskManager": return "Task Manager";
                case "Loc_Setup_System_screenshot": return "Screenshot";
                case "Loc_Setup_System_minimiseAll": return "Minimise all windows";
                case "Loc_Setup_Media_volumeUp": return "Volume up";
                case "Loc_Setup_Media_volumeDown": return "Volume down";
                case "Loc_Setup_Media_mute": return "Mute";
                case "Loc_Setup_Media_playPause": return "Play or pause";
                case "Loc_Setup_System_controllerSettings": return "Controller settings";
                case "Loc_Setup_System_keyboard": return "Keyboard";
                case "Loc_Mouse_Mode": return "Mouse and keyboard";
                default: return key;
            }
        }

        internal static RemapProfile Profile(Func<string, string> get)
        {
            var profile = new RemapProfile { Id = RemapProfile.GlobalKey, Name = get("Loc_Global_Name") };
            var menu = new RadialMenu { Id = MenuId, Name = get("Loc_Radial_General") };
            profile.Menus.Add(menu);
            // Fixed IDs: the defaults are made again on every read.
            AddGeneral(profile, menu, get, command => "general-" + command);
            var panelId = "general-" + PanelCommand;
            profile.Actions[panelId] = new TrayAction { Type = "system", Command = PanelCommand };
            menu.Items.Add(new RadialItem
            {
                Label = get("Loc_Setup_System_controllerSettings"), Icon = "settings", Action = "run:" + panelId
            });
            var keyboardId = "general-" + KeyboardCommand;
            profile.Actions[keyboardId] = new TrayAction { Type = "system", Command = KeyboardCommand };
            menu.Items.Add(new RadialItem
            {
                Label = get("Loc_Setup_System_keyboard"), Icon = "keyboard", Action = "run:" + keyboardId
            });
            menu.Items.Add(new RadialItem
            {
                Label = get("Loc_Mouse_Mode"), Icon = "mouse", Action = MouseLayouts.Toggle
            });
            // Top left holds the menu, bottom left switches windows.
            profile.Mappings.Add(RemapMapping.Single("M4", "menu:" + MenuId));
            profile.Mappings.Add(RemapMapping.Single("M2", "switcher"));
            return profile;
        }

        // The entries of the "General" menu.
        internal static void AddGeneral(RemapProfile profile, RadialMenu menu, Func<string, string> get,
            Func<string, string> actionId)
        {
            Func<string, string, string, RadialItem> entry = (label, icon, action) =>
                new RadialItem { Label = get(label), Icon = icon, Action = action };
            Func<string, string, string, RadialItem> system = (label, icon, command) =>
            {
                var id = actionId(command);
                profile.Actions[id] = new TrayAction { Type = "system", Command = command };
                return entry(label, icon, "run:" + id);
            };
            menu.Items.Add(entry("Loc_Setup_System_taskManager", "task", "key:11+10+1B"));
            menu.Items.Add(system("Loc_Setup_System_screenshot", "screenshot", "screenshot"));
            var volume = entry("Loc_Radial_Volume", "volume", "none");
            volume.Items.Add(entry("Loc_Setup_Media_volumeUp", "volumeUp", "key:AF"));
            volume.Items.Add(entry("Loc_Setup_Media_volumeDown", "volumeDown", "key:AE"));
            volume.Items.Add(entry("Loc_Setup_Media_mute", "mute", "key:AD"));
            menu.Items.Add(volume);
            menu.Items.Add(entry("Loc_Setup_Media_playPause", "playPause", "key:B3"));
            menu.Items.Add(system("Loc_Setup_System_minimiseAll", "minimise", "minimiseAll"));
            var controller = entry("Loc_Radial_Controller", "pad", "none");
            controller.Items.Add(new RadialItem { Label = "Xbox", Icon = "xbox", Action = "type:xbox" });
            controller.Items.Add(new RadialItem { Label = "DualSense", Icon = "dualsense", Action = "type:dualsense" });
            controller.Items.Add(new RadialItem { Label = "DualShock 4", Icon = "dualshock4", Action = "type:dualshock4" });
            menu.Items.Add(controller);
        }
    }
}
