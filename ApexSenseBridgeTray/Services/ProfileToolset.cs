using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class AppEntry
    {
        internal string Key;
        internal string Name;
        // False: the profile is still built from the back-button settings.
        internal bool Saved;
    }

    internal sealed class ProfilePreview
    {
        internal List<string> Errors = new List<string>();
        internal List<string> Changes = new List<string>();
    }

    internal sealed class ProfileResult
    {
        internal bool Success;
        internal List<string> Errors = new List<string>();
        internal List<string> Changes = new List<string>();

        internal static ProfileResult Failed(params string[] errors)
        {
            return new ProfileResult { Errors = errors.ToList() };
        }
    }

    // What a mapping may do, for pickers and the assistant.
    internal sealed class ActionCatalogue
    {
        internal IList<string> Activators;
        // Complete action texts: nothing, controller buttons, mouse and wheel.
        internal IList<string> Actions;
        // Those of Actions that only a DualSense has.
        internal IList<string> DualSenseOnly;
        // Combined as "key:11+10+1B", at most MaximumKeys.
        internal IList<KeyInfo> Keys;
        internal int MaximumKeys = 6;
        // Kinds of TrayAction, reached with "run:<action id>".
        internal IList<string> TrayActionTypes;
        internal IList<string> MediaCommands;
        internal IList<string> SystemCommands;
    }

    // The one way to read and change profiles, for the screens and later the
    // assistant. No UI here. Every change is validated, saved and sent on.
    internal sealed class ProfileToolset
    {
        internal const int HistoryLimit = 50;
        private readonly object sync = new object();
        private readonly TraySettings settings;
        private readonly ProfileStore store;
        private readonly Func<bool> persistSettings;
        private readonly Dictionary<string, List<RemapProfile>> undo = new Dictionary<string, List<RemapProfile>>();
        private readonly Dictionary<string, List<RemapProfile>> redo = new Dictionary<string, List<RemapProfile>>();

        // A profile changed; the argument is the app key.
        internal event Action<string> ProfileChanged;

        internal ProfileToolset(TraySettings settings, ProfileStore store = null, Func<bool> persistSettings = null)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            this.settings = settings;
            this.store = store ?? new ProfileStore();
            this.persistSettings = persistSettings ?? settings.TrySave;
        }

        internal ProfileStore Store { get { return store; } }

        private string ModeButton()
        {
            var mode = settings.GetModeButton();
            return mode == ControllerTypes.ModeButtonOff ? null : mode;
        }

        // Every spelling of the app under which back buttons are stored.
        private List<string> LegacyKeys(string appKey)
        {
            lock (settings)
                return settings.GameBackButtons == null ? new List<string>()
                    : settings.GameBackButtons.Keys.Where(k => RemapProfile.AppKey(k) == appKey).ToList();
        }

        private BackButtonMapping LegacyButtons(string appKey)
        {
            return LegacyKeys(appKey).Select(settings.GetBackButtonMapping).FirstOrDefault(m => m != null);
        }

        private string NameOf(string appKey)
        {
            var app = settings.GetCustomApp(appKey);
            if (app != null) return app.Name;
            var keys = LegacyKeys(appKey);
            return keys.FirstOrDefault(k => RemapProfile.AppKey(k) != k) ?? keys.FirstOrDefault() ?? appKey;
        }

        // True when the app has a profile of its own, saved or in its old settings.
        internal bool HasProfile(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            return key != null && (store.ForApp(key) != null || LegacyButtons(key) != null);
        }

        internal IList<AppEntry> ListApps()
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var game in settings.GetCustomGames()) keys.Add(RemapProfile.AppKey(game.Normalized));
            lock (settings)
                if (settings.GameBackButtons != null)
                    foreach (var key in settings.GameBackButtons.Keys) keys.Add(RemapProfile.AppKey(key));
            var saved = store.All();
            foreach (var profile in saved)
                foreach (var key in profile.Apps) keys.Add(RemapProfile.AppKey(key));
            // A removed app may leave its profile file behind.
            return keys.Where(k => k != null && (!k.StartsWith(CustomApp.IdPrefix, StringComparison.Ordinal) ||
                                                 settings.GetCustomApp(k) != null)).Select(k => new AppEntry
            {
                Key = k,
                Name = NameOf(k),
                Saved = saved.Any(p => p.Apps.Contains(k, StringComparer.OrdinalIgnoreCase))
            }).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal IList<RemapProfile> ListProfiles()
        {
            return store.All();
        }

        // A copy: the saved profile, or one built from the back-button settings.
        internal RemapProfile Read(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null) return null;
            var saved = store.ForApp(key);
            if (saved != null) return saved;
            var profile = RemapProfile.FromBackButtons(key, NameOf(key), LegacyButtons(key));
            var app = settings.GetCustomApp(key);
            if (app != null) profile.Executables = app.Executables.ToList();
            return profile;
        }

        internal IList<string> ListSources()
        {
            return ProfileText.Sources.ToList();
        }

        internal ActionCatalogue ListActions()
        {
            var actions = new List<string> { "none" };
            actions.AddRange(ProfileText.Sources.Where(s => !BackButtonMapping.ButtonNames.Contains(s)).Select(s => "pad:" + s));
            actions.Add("pad:" + ProfileText.Mute);
            actions.AddRange(ProfileText.MouseButtons.Select(b => "mouse:" + b));
            actions.AddRange(ProfileText.WheelDirections.Select(d => "wheel:" + d));
            return new ActionCatalogue
            {
                Activators = ProfileText.Activators.ToList(),
                Actions = actions,
                DualSenseOnly = new[] { "pad:" + ProfileText.Mute },
                Keys = KeyCatalogue.Keys,
                TrayActionTypes = new[] { "launch", "script", "url", "media", "system" },
                MediaCommands = ProfileText.MediaCommands.ToList(),
                SystemCommands = ProfileText.SystemCommands.ToList()
            };
        }

        // The proposed profile with the identity the app's profile must keep.
        private static RemapProfile Prepare(RemapProfile proposed, RemapProfile current, string key)
        {
            var next = proposed.Clone();
            next.Version = RemapProfile.CurrentVersion;
            next.Id = current.Id;
            next.Slot = current.Slot;
            if (string.IsNullOrWhiteSpace(next.Name)) next.Name = current.Name;
            next.Apps = current.Apps.ToList();
            if (!next.Apps.Contains(key, StringComparer.OrdinalIgnoreCase)) next.Apps.Add(key);
            return next;
        }

        internal ProfilePreview Preview(string keyOrTitle, RemapProfile proposed)
        {
            var result = new ProfilePreview();
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || proposed == null) { result.Errors.Add("No app or no profile was given."); return result; }
            var current = Read(key);
            var next = Prepare(proposed, current, key);
            result.Errors = ProfileText.Validate(next, ModeButton());
            result.Changes = Differences(current, next);
            return result;
        }

        internal ProfileResult Apply(string keyOrTitle, RemapProfile proposed)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || proposed == null) return ProfileResult.Failed("No app or no profile was given.");
            ProfileResult result;
            lock (sync)
            {
                var current = Read(key);
                var next = Prepare(proposed, current, key);
                var errors = ProfileText.Validate(next, ModeButton());
                if (errors.Count > 0) return ProfileResult.Failed(errors.ToArray());
                var changes = Differences(current, next);
                if (changes.Count == 0) return new ProfileResult { Success = true };
                result = Write(key, next, changes);
                if (!result.Success) return result;
                Push(undo, key, current);
                redo.Remove(key);
            }
            Raise(key);
            return result;
        }

        internal bool CanUndo(string keyOrTitle) { return Has(undo, keyOrTitle); }
        internal bool CanRedo(string keyOrTitle) { return Has(redo, keyOrTitle); }

        internal ProfileResult Undo(string keyOrTitle) { return Step(keyOrTitle, undo, redo); }
        internal ProfileResult Redo(string keyOrTitle) { return Step(keyOrTitle, redo, undo); }

        private bool Has(Dictionary<string, List<RemapProfile>> history, string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            List<RemapProfile> list;
            lock (sync) return key != null && history.TryGetValue(key, out list) && list.Count > 0;
        }

        private ProfileResult Step(string keyOrTitle, Dictionary<string, List<RemapProfile>> from,
            Dictionary<string, List<RemapProfile>> to)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            ProfileResult result;
            lock (sync)
            {
                if (!Has(from, key)) return ProfileResult.Failed("There is nothing to undo or redo.");
                var list = from[key];
                var target = list[list.Count - 1];
                var current = Read(key);
                result = Write(key, target, Differences(current, target));
                if (!result.Success) return result;
                list.RemoveAt(list.Count - 1);
                Push(to, key, current);
            }
            Raise(key);
            return result;
        }

        private static void Push(Dictionary<string, List<RemapProfile>> history, string key, RemapProfile profile)
        {
            List<RemapProfile> list;
            if (!history.TryGetValue(key, out list)) history[key] = list = new List<RemapProfile>();
            list.Add(profile);
            if (list.Count > HistoryLimit) list.RemoveAt(0);
        }

        // Saves the file, then keeps the old back-button settings in step: an
        // engine without the mapping channel still reads those.
        private ProfileResult Write(string key, RemapProfile profile, List<string> changes)
        {
            string error;
            if (!store.Save(profile, out error)) return ProfileResult.Failed(error);
            var buttons = profile.ToBackButtons();
            var keys = LegacyKeys(key);
            if (!keys.Contains(key)) keys.Add(key);
            var name = profile.Name;
            if (RemapProfile.AppKey(name) == key && !keys.Contains(name)) keys.Add(name);
            foreach (var spelling in keys) settings.SetBackButtonMapping(spelling, null, buttons);
            var result = new ProfileResult { Success = true, Changes = changes };
            if (!persistSettings()) result.Errors.Add("The profile was saved, but the settings file could not be written.");
            return result;
        }

        private void Raise(string key)
        {
            var handler = ProfileChanged;
            if (handler != null) handler(key);
        }

        // What the back-button dropdowns show for this app.
        internal BackButtonMapping GetBackButtons(string keyOrTitle)
        {
            var profile = Read(keyOrTitle);
            return profile != null ? profile.ToBackButtons() : new BackButtonMapping();
        }

        // The back-button dropdowns. Only the buttons whose choice differs from
        // what was shown are replaced, so other kinds of mapping survive.
        internal ProfileResult SetBackButtons(string keyOrTitle, string title, BackButtonMapping chosen, bool clearAll = false)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || chosen == null) return ProfileResult.Failed("No app was given.");
            var profile = Read(key);
            var shown = profile.ToBackButtons();
            if (!string.IsNullOrWhiteSpace(title) && store.ForApp(key) == null) profile.Name = title.Trim();
            bool changed = false;
            foreach (var button in BackButtonMapping.ButtonNames)
            {
                var action = chosen.GetAction(button);
                if (!clearAll && action == shown.GetAction(button)) continue;
                changed |= profile.Mappings.RemoveAll(
                    m => RemapProfile.IsBackButtonSingle(m) && m.Sources[0] == button) > 0;
                if (action == BackButtonMapping.NoAction) continue;
                profile.Mappings.Add(RemapMapping.Single(button, "pad:" + RemapProfile.SourceForBackAction(action)));
                changed = true;
            }
            // A title alone is not a change worth a file.
            return changed ? Apply(key, profile) : new ProfileResult { Success = true };
        }

        // Plain English, one line per difference.
        internal static List<string> Differences(RemapProfile before, RemapProfile after)
        {
            var changes = new List<string>();
            if (before.Name != after.Name) changes.Add("Rename the profile to \"" + after.Name + "\".");
            var old = ByTrigger(before);
            var now = ByTrigger(after);
            foreach (var trigger in old.Keys.Union(now.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                string was, becomes;
                old.TryGetValue(trigger, out was);
                now.TryGetValue(trigger, out becomes);
                if (was == becomes) continue;
                changes.Add(was == null ? trigger + ": add " + becomes + "."
                    : becomes == null ? trigger + ": remove " + was + "."
                    : trigger + ": change " + was + " to " + becomes + ".");
            }
            Compare(changes, "timings", before.Timings, after.Timings);
            Compare(changes, "left stick tuning", before.LeftStick, after.LeftStick);
            Compare(changes, "right stick tuning", before.RightStick, after.RightStick);
            Compare(changes, "left trigger tuning", before.LeftTrigger, after.LeftTrigger);
            Compare(changes, "right trigger tuning", before.RightTrigger, after.RightTrigger);
            if (before.SwapSticks != after.SwapSticks) changes.Add(after.SwapSticks ? "Swap the sticks." : "Stop swapping the sticks.");
            if (before.GyroSensitivity != after.GyroSensitivity)
                changes.Add(string.Format(CultureInfo.InvariantCulture, "Gyro sensitivity: {0}% to {1}%.",
                    before.GyroSensitivity, after.GyroSensitivity));
            foreach (var id in before.Actions.Keys.Union(after.Actions.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                TrayAction was, becomes;
                before.Actions.TryGetValue(id, out was);
                after.Actions.TryGetValue(id, out becomes);
                if (Json(was) == Json(becomes)) continue;
                changes.Add(was == null ? "Add the action \"" + id + "\": " + Describe(becomes) + "."
                    : becomes == null ? "Remove the action \"" + id + "\"."
                    : "Change the action \"" + id + "\" to: " + Describe(becomes) + ".");
            }
            return changes;
        }

        private static Dictionary<string, string> ByTrigger(RemapProfile profile)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in profile.Mappings.Where(m => m != null))
                result[string.Join("+", m.Sources.ToArray()) + " " + m.Activator + " press"] =
                    KeyCatalogue.FormatAction(m.Action) +
                    (m.Turbo != 0 ? " with turbo " + m.Turbo + " ms" : "") + (m.Toggle ? " as a toggle" : "") +
                    (m.Hold ? " held" : "");
            return result;
        }

        private static string Describe(TrayAction action)
        {
            if (action.Type == "url") return "open " + action.Url;
            if (action.Type == "media" || action.Type == "system") return action.Type + " command " + action.Command;
            return (action.Type == "script" ? "run " : "launch ") + action.Path +
                   (action.Arguments.Count > 0 ? " " + CommandLine.Join(action.Arguments) : "");
        }

        private static string Json(object value)
        {
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(value);
        }

        private static void Compare(List<string> changes, string what, object before, object after)
        {
            var was = Json(before);
            var becomes = Json(after);
            if (was != becomes) changes.Add("Change the " + what + " from " + was + " to " + becomes + ".");
        }
    }
}
