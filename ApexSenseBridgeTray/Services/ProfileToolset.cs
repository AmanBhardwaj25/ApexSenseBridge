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
        // Translates the names in the built-in global profile.
        internal Func<string, string> Localize = GlobalDefaults.English;
        // The global profile until it is changed, and what restoring it gives.
        internal Func<Func<string, string>, RemapProfile> Defaults = GlobalDefaults.Profile;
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

        // True when the app changes something, in a saved profile or its old settings.
        internal bool HasProfile(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || key == RemapProfile.GlobalKey) return false;
            var saved = store.ForApp(key);
            return saved != null ? saved.Own == null || saved.Own.Count > 0 : LegacyButtons(key) != null;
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
            return keys.Where(k => k != null && !MouseLayouts.IsLayout(k) && (!k.StartsWith(CustomApp.IdPrefix, StringComparison.Ordinal) ||
                                                 settings.GetCustomApp(k) != null)).Select(k => new AppEntry
            {
                Key = k,
                Name = NameOf(k),
                Saved = saved.Any(p => p.Apps.Contains(k, StringComparer.OrdinalIgnoreCase))
            }).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal IList<RemapProfile> ListProfiles()
        {
            return store.All().Where(p => p.Id != RemapProfile.GlobalKey && !MouseLayouts.IsLayout(p.Id)).ToList();
        }

        private RemapProfile Global()
        {
            var stored = store.All().FirstOrDefault(p => p.Id == RemapProfile.GlobalKey);
            return stored == null || IsOriginalGlobal(stored) ? Defaults(Localize) : stored;
        }

        // Saved, but never changed from an earlier built-in version.
        private bool IsOriginalGlobal(RemapProfile stored)
        {
            var text = Comparable(stored);
            return GlobalDefaults.Earlier(Localize).Concat(GlobalDefaults.Earlier(GlobalDefaults.English))
                .Any(earlier => text == Comparable(earlier));
        }

        private static string Comparable(RemapProfile profile)
        {
            var copy = profile.Clone();
            copy.Id = copy.Name = string.Empty;
            copy.Slot = 1;
            copy.Apps.Clear();
            copy.Executables.Clear();
            copy.Own = null;
            return copy.ToJson();
        }

        // What is kept for a key: the global profile, or an app's own parts.
        private RemapProfile Stored(string key)
        {
            if (key == RemapProfile.GlobalKey) return Global();
            if (key == MouseLayouts.Key)
                return store.All().FirstOrDefault(p => p.Id == key) ?? MouseLayouts.Default(Localize);
            if (MouseLayouts.IsLayout(key))
            {
                var own = store.ForApp(key) ?? new RemapProfile { Id = key, Name = key, Apps = new List<string> { key } };
                if (own.Own == null) own.Own = new List<string>();
                return own;
            }
            var profile = store.ForApp(key);
            if (profile == null)
            {
                profile = RemapProfile.FromBackButtons(key, NameOf(key), LegacyButtons(key));
                var app = settings.GetCustomApp(key);
                if (app != null) profile.Executables = app.Executables.ToList();
            }
            // Before the global profile, whatever was not neutral was chosen.
            if (profile.Own == null) profile.Own = ProfileMerge.Items(profile);
            return profile;
        }

        // The profiles everything else is laid over.
        private static bool IsBase(string key)
        {
            return key == RemapProfile.GlobalKey || key == MouseLayouts.Key;
        }

        // What an app's parts are laid over: the global profile, or the global mouse layout.
        private RemapProfile Base(string key)
        {
            return MouseLayouts.IsLayout(key) ? Stored(MouseLayouts.Key) : Global();
        }

        private RemapProfile Defaulted(string key)
        {
            return MouseLayouts.IsLayout(key) ? MouseLayouts.Default(Localize) : Defaults(Localize);
        }

        private RemapProfile Effective(string key, RemapProfile stored)
        {
            return IsBase(key) ? stored : ProfileMerge.Merge(Base(key), stored);
        }

        // A copy of the profile that applies: for an app, the global one with its own parts.
        internal RemapProfile Read(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            return key == null ? null : Effective(key, Stored(key));
        }

        // A copy to change and apply. A first profile is named after the app,
        // not after its settings key.
        internal RemapProfile Edit(string keyOrTitle, string appName)
        {
            var next = Read(keyOrTitle);
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key != null && !IsBase(key) && !MouseLayouts.IsLayout(key) && appName != null && !HasProfile(key))
                next.Name = appName;
            return next;
        }

        // The parts an app sets itself; the rest is inherited. Empty for global.
        internal IList<string> OwnItems(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            return key == null || IsBase(key) ? new List<string>() : Stored(key).Own;
        }

        internal bool HasMouseLayout(string keyOrTitle)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            return key != null && key != RemapProfile.GlobalKey && OwnItems(MouseLayouts.For(key)).Count > 0;
        }

        internal bool IsInherited(string keyOrTitle, string item)
        {
            return !OwnItems(keyOrTitle).Contains(item);
        }

        // What giving one part (null: all of them) back to global would change.
        private RemapProfile Reset(string key, RemapProfile stored, string item)
        {
            var full = Effective(key, stored);
            var own = item == null ? new List<string>() : stored.Own.Where(o => o != item).ToList();
            // Giving a button back brings back the menu it opens there.
            if (item != null && item.StartsWith("map:", StringComparison.Ordinal))
                foreach (var mapping in Base(key).Mappings.Where(m => m.Action != null &&
                             m.Action.StartsWith("menu:", StringComparison.Ordinal) &&
                             ProfileMerge.MappingItem(m.Sources) == item))
                    if (full.FindMenu(mapping.Action.Substring(5)) == null) own.Remove(mapping.Action);
            // A menu only this app has goes away with the buttons that open it.
            if (item != null && item.StartsWith("menu:", StringComparison.Ordinal) &&
                Base(key).FindMenu(item.Substring(5)) == null)
                foreach (var mapping in full.Mappings.Where(m => m.Action == item))
                    own.Remove(ProfileMerge.MappingItem(mapping.Sources));
            return ProfileMerge.Difference(Base(key), full, own);
        }

        internal ProfilePreview PreviewReset(string keyOrTitle, string item = null)
        {
            var result = new ProfilePreview();
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null) { result.Errors.Add("No app was given."); return result; }
            var before = Read(key);
            var target = IsBase(key) ? Defaulted(key) : Reset(key, Stored(key), item);
            result.Changes = Differences(before, Effective(key, target));
            return result;
        }

        // Gives one part of an app's profile, or with no part all of it, back to global.
        internal ProfileResult ResetToGlobal(string keyOrTitle, string item = null)
        {
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || IsBase(key)) return ProfileResult.Failed("No app was given.");
            return Replace(key, stored => Reset(key, stored, item));
        }

        // Puts the global profile back to how the app came.
        internal ProfileResult RestoreDefaults()
        {
            return RestoreDefaults(RemapProfile.GlobalKey);
        }

        // Or the global mouse layout, with its key.
        internal ProfileResult RestoreDefaults(string key)
        {
            return Replace(key, stored => Defaulted(key));
        }

        private ProfileResult Replace(string key, Func<RemapProfile, RemapProfile> change)
        {
            ProfileResult result;
            lock (sync)
            {
                var stored = Stored(key);
                var target = change(stored);
                var changes = Differences(Effective(key, stored), Effective(key, target));
                if (changes.Count == 0 && SameOwn(stored, target)) return new ProfileResult { Success = true };
                result = Write(key, target, changes);
                if (!result.Success) return result;
                Push(undo, key, stored);
                redo.Remove(key);
            }
            Raise(key);
            return result;
        }

        private static bool SameOwn(RemapProfile a, RemapProfile b)
        {
            return a.Own == null || b.Own == null ||
                   a.Own.OrderBy(o => o, StringComparer.Ordinal).SequenceEqual(b.Own.OrderBy(o => o, StringComparer.Ordinal));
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
            actions.AddRange(ProfileText.TypeCommands.Select(t => "type:" + t));
            actions.Add("switcher");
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
            if (!IsBase(key) && !next.Apps.Contains(key, StringComparer.OrdinalIgnoreCase))
                next.Apps.Add(key);
            return next;
        }

        internal ProfilePreview Preview(string keyOrTitle, RemapProfile proposed)
        {
            var result = new ProfilePreview();
            var key = RemapProfile.AppKey(keyOrTitle);
            if (key == null || proposed == null) { result.Errors.Add("No app or no profile was given."); return result; }
            var current = Read(key);
            var next = Prepare(proposed, current, key);
            result.Errors = NewErrors(current, next);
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
                var errors = NewErrors(current, next);
                if (errors.Count > 0) return ProfileResult.Failed(errors.ToArray());
                var changes = Differences(current, next);
                if (changes.Count == 0) return new ProfileResult { Success = true };
                var stored = Stored(key);
                var target = next;
                if (IsBase(key)) target.Own = null;
                else target = ProfileMerge.Difference(Base(key), next,
                    ProfileMerge.Owned(Base(key), stored.Own, current, next));
                result = Write(key, target, changes);
                if (!result.Success) return result;
                Push(undo, key, stored);
                redo.Remove(key);
            }
            Raise(key);
            return result;
        }

        // What the change itself breaks. A conflict that was there already, such as
        // an inherited button that became the mode button, does not block other edits.
        private List<string> NewErrors(RemapProfile current, RemapProfile next)
        {
            var mode = ModeButton();
            var errors = ProfileText.Validate(next, mode);
            if (errors.Count == 0) return errors;
            var before = new HashSet<string>(ProfileText.Validate(current.Clone(), mode));
            return errors.Where(e => !before.Contains(e)).Concat(ProfileText.Validate(next)).Distinct().ToList();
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
                var current = Stored(key);
                result = Write(key, target, Differences(Effective(key, current), Effective(key, target)));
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
            if (IsBase(key) || MouseLayouts.IsLayout(key))
                return new ProfileResult { Success = true, Changes = changes };
            var buttons = Effective(key, profile).ToBackButtons();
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
            DescribeMenus(changes, before, after);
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

        private static void DescribeMenus(List<string> changes, RemapProfile before, RemapProfile after)
        {
            foreach (var id in before.Menus.Concat(after.Menus).Where(m => m != null).Select(m => m.Id).Distinct())
            {
                var was = before.FindMenu(id);
                var becomes = after.FindMenu(id);
                if (Json(was) == Json(becomes)) continue;
                if (was == null) changes.Add("Add the radial menu \"" + becomes.Name + "\": " + Entries(becomes) + ".");
                else if (becomes == null) changes.Add("Delete the radial menu \"" + was.Name + "\".");
                else changes.Add("Change the radial menu \"" + becomes.Name + "\": " + Entries(becomes) + ".");
            }
        }

        private static string Entries(RadialMenu menu)
        {
            return string.Join(", ", menu.Items.Select(i => (string.IsNullOrEmpty(i.Label) ? "" : i.Label + " ") + "(" +
                (i.IsSubmenu ? "submenu of " + i.Items.Count : KeyCatalogue.FormatAction(i.Action)) + ")").ToArray());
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
