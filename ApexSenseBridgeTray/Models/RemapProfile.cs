using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace ApexSenseBridgeTray.Models
{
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

        internal static readonly int[] DefaultCurve = { 20, 20, 40, 40, 60, 60, 80, 80 };

        public StickTuning() { Sensitivity = 100; Curve = DefaultCurve.ToList(); }

        internal bool IsNeutral
        {
            get
            {
                return Inner == 0 && Outer == 0 && Anti == 0 && Sensitivity == 100 && !InvertX && !InvertY &&
                       Rotate == 0 && (Curve == null || Curve.SequenceEqual(DefaultCurve));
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
        public string Url { get; set; }
        // For media and system actions.
        public string Command { get; set; }
        // Null: ask only before log out, shut down and hibernate.
        public bool? Confirm { get; set; }

        public TrayAction() { Arguments = new List<string>(); }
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
        }

        // The one spelling of an app key: a custom entry ID or a normalized game name.
        internal static string AppKey(string keyOrTitle)
        {
            if (string.IsNullOrWhiteSpace(keyOrTitle)) return null;
            var trimmed = keyOrTitle.Trim();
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
}
