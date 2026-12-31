using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // One game as the Installed tab, its page and the quick settings panel see it.
    internal sealed class GameCard
    {
        // Null for a game that is not in the Playnite library.
        internal PlayniteGame Library;
        // Null until the user changes something for a game the Tray does not know.
        internal SupportedGame Target;

        internal string Key { get { return Target != null ? Target.Normalized : null; } }
        internal string Title { get { return Library != null ? Library.Name : Target.Title; } }
        internal bool Certified { get { return Target != null && !(Target is CustomGame); } }
        // The name settings are also filed under for catalogue games.
        internal string SettingsTitle { get { return Certified ? Target.Title : null; } }
        internal string Cover
        {
            get { return Library != null ? Library.Cover ?? Library.Icon : null; }
        }
        internal string Store { get { return Library != null ? Library.Source : null; } }
    }

    internal enum LibraryFilter { All, Certified, Changed, BridgeOn }

    // Reads and changes per-game settings. Every change goes through the same
    // settings, profile and session calls as the rest of the Tray.
    internal sealed class GameSettingsModel
    {
        // The switch for automatic mouse mode changed.
        internal Action AutomaticMouseChanged;
        internal readonly TraySettings Settings;
        internal readonly ProfileToolset Profiles;
        internal readonly PlayniteLibrary Library;
        private readonly CloudGameListService catalogue;
        // Null in tests and without a running app.
        internal EngineSessionManager Sessions;
        internal Func<string> ControllerModel = () => null;
        // Re-runs process detection after the bridge was switched on.
        internal Action Recheck;
        // Tells the running session on a worker thread.
        internal Action<Action> Dispatch = work => System.Threading.ThreadPool.QueueUserWorkItem(_ => work());
        internal Func<bool> Persist;
        // Raised after any change made here.
        internal event Action Changed;

        internal GameSettingsModel(TraySettings settings, ProfileToolset profiles, PlayniteLibrary library,
            CloudGameListService catalogue)
        {
            Settings = settings;
            Profiles = profiles;
            Library = library;
            this.catalogue = catalogue;
            Persist = settings.TrySave;
        }

        internal IList<GameCard> Installed()
        {
            if (Library == null) return new GameCard[0];
            return Library.MatchAll().Where(m => !m.Game.Hidden)
                .Select(m => new GameCard { Library = m.Game, Target = m.Target })
                .OrderBy(c => c.Library.SortingName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // The card for a catalogue game or entry key, or for a Playnite ID; null when neither is known.
        internal GameCard Find(string key, string playniteId = null)
        {
            var library = Library != null ? Library.Find(playniteId) : null;
            if (library != null)
            {
                var match = Library.Match(library);
                return new GameCard { Library = library, Target = match.Target };
            }
            if (key == null) return null;
            if (Library != null)
            {
                var found = Library.MatchAll().FirstOrDefault(m => Same(m.Key, key));
                if (found != null) return new GameCard { Library = found.Game, Target = found.Target };
            }
            SupportedGame target = Settings.GetCustomGames().FirstOrDefault(g => Same(g.Normalized, key));
            if (target == null && catalogue != null)
                target = catalogue.GetAllGames().FirstOrDefault(g => Same(g.Normalized, key));
            return target != null ? new GameCard { Target = target } : null;
        }

        internal static IList<GameCard> Filter(GameSettingsModel model, IEnumerable<GameCard> cards, LibraryFilter filter,
            string search, string store)
        {
            var wanted = (search ?? string.Empty).Trim();
            return cards.Where(card =>
                (wanted.Length == 0 || card.Title.IndexOf(wanted, StringComparison.CurrentCultureIgnoreCase) >= 0) &&
                (store == null || Same(card.Store, store)) &&
                (filter == LibraryFilter.All || (filter == LibraryFilter.Certified ? card.Certified
                    : filter == LibraryFilter.Changed ? model.IsChanged(card) : model.BridgeOn(card)))).ToList();
        }

        // Makes the card's settings entry if it has none yet; false when that failed.
        private bool Ensure(GameCard card)
        {
            if (card.Target != null) return true;
            if (card.Library == null || Library == null) return false;
            var key = Library.EnsureKey(card.Library);
            if (key == null) return false;
            var match = Library.Match(card.Library);
            card.Target = match.Target;
            return card.Target != null;
        }

        private void Done()
        {
            var handler = Changed;
            if (handler != null) handler();
        }

        // ── Use the bridge ──

        internal bool BridgeOn(GameCard card)
        {
            var custom = card.Target as CustomGame;
            if (custom != null) return custom.StartBridge && !Settings.IsGameExcluded(custom.Normalized);
            return card.Target != null && !Settings.IsGameExcluded(card.Target.Normalized) &&
                   !Settings.IsGameExcluded(card.Target.Title);
        }

        // ── Never use the bridge ──

        internal bool Blocked(GameCard card)
        {
            var target = card.Target;
            if (target == null) return false;
            return Settings.IsGameExcluded(target.Normalized) ||
                   (card.Certified && Settings.IsGameExcluded(target.Title));
        }

        internal bool SetBlocked(GameCard card, bool blocked)
        {
            if (card.Target == null && !blocked) return true;
            if (!Ensure(card)) return false;
            Settings.SetGameExcludedAliases(card.Target.Normalized, card.SettingsTitle, blocked);
            Persist();
            // Detection starts or stops sessions to match.
            if (Recheck != null) Recheck();
            Done();
            return true;
        }

        internal bool NeedsManualFix(GameCard card)
        {
            return card.Certified && card.Target.RequiresManualFix &&
                   !Settings.IsManualFixAllowed(card.Target.Normalized);
        }

        internal bool SetBridge(GameCard card, bool on)
        {
            if (!Apply(card, on)) return false;
            Persist();
            if (on && Recheck != null) Recheck();
            Done();
            return true;
        }

        private bool Apply(GameCard card, bool on)
        {
            if (card.Target == null && !on) return true;
            if (!Ensure(card)) return false;
            var custom = card.Target as CustomGame;
            if (custom == null)
            {
                Settings.SetGameExcludedAliases(card.Target.Normalized, card.Target.Title, !on);
                return true;
            }
            var id = custom.Normalized;
            var app = Settings.GetCustomApp(id);
            if (app == null) return false;
            app.StartBridge = on;
            string detail;
            if (Settings.TrySaveCustomApp(ref id, app, out detail) != null) return false;
            if (on) Settings.SetGameExcludedAliases(id, null, false);
            card.Target = new CustomGame(id, Settings.GetCustomApp(id));
            return true;
        }

        // What "Turn on for all" would change.
        internal IList<GameCard> OffCards(IEnumerable<GameCard> cards)
        {
            // A blocked game is only unblocked on purpose, one at a time.
            return cards.Where(card => !BridgeOn(card) && !Blocked(card)).ToList();
        }

        internal int TurnOn(IEnumerable<GameCard> cards)
        {
            var count = cards.Count(card => Apply(card, true));
            Persist();
            if (Recheck != null) Recheck();
            Done();
            return count;
        }

        // A profile of this game was saved; engines without the mapping channel need telling.
        internal void ProfileSaved(GameCard card)
        {
            var key = card.Key;
            if (key == null) return;
            var title = card.SettingsTitle;
            var manager = Sessions;
            if (manager != null) Dispatch(() => manager.ApplyLiveBackButtons(Settings, key, title));
            Done();
        }

        // ── Controller type ──

        internal string ControllerType(GameCard card)
        {
            return card.Key != null ? Settings.GetControllerType(card.Key) : null;
        }

        // type null: follow the default.
        internal bool SetControllerType(GameCard card, string type)
        {
            if (type == ControllerType(card)) return true;
            if (!Ensure(card)) return false;
            var key = card.Key;
            var title = card.SettingsTitle;
            Settings.SetControllerType(key, title, type);
            Persist();
            var manager = Sessions;
            if (manager != null) Dispatch(() => manager.ApplyLiveControllerType(Settings, key, title));
            Done();
            return true;
        }

        // ── Back buttons ──

        // The action of the button's single press for this game, or null.
        internal string BackButton(GameCard card, string button)
        {
            var mapping = Effective(card).Mappings.FirstOrDefault(m => IsSingle(m, button));
            return mapping != null ? mapping.Action : null;
        }

        internal RemapProfile Effective(GameCard card)
        {
            return Profiles.Read(card.Key ?? RemapProfile.GlobalKey);
        }

        internal bool IsOwnButton(GameCard card, string button)
        {
            return card.Key != null && Profiles.OwnItems(card.Key).Contains(ProfileMerge.MappingItem(new[] { button }));
        }

        private static bool IsSingle(RemapMapping mapping, string button)
        {
            return mapping != null && mapping.Sources.Count == 1 && mapping.Sources[0] == button &&
                   mapping.Activator == "single";
        }

        // action null: the global choice again.
        internal ProfileResult SetBackButton(GameCard card, string button, string action)
        {
            var result = new ProfileResult { Success = true };
            if (action == null)
            {
                if (IsOwnButton(card, button))
                    result = Profiles.ResetToGlobal(card.Key, ProfileMerge.MappingItem(new[] { button }));
            }
            else
            {
                if (!Ensure(card)) return ProfileResult.Failed("No app was given.");
                var profile = Profiles.Read(card.Key);
                if (card.Library != null && !card.Certified) profile.Name = card.Title;
                profile.Mappings.RemoveAll(m => IsSingle(m, button));
                if (action != "none") profile.Mappings.Add(RemapMapping.Single(button, action));
                result = Profiles.Apply(card.Key, profile);
            }
            if (result.Success) Done();
            return result;
        }

        // ── Trigger and vibration strength ──

        internal GameTuning Tuning(GameCard card)
        {
            return card.Key != null ? Settings.GetGameTuning(card.Key) : null;
        }

        internal GameTuning GlobalTuning()
        {
            var calibration = Settings.GetControllerCalibration(ControllerModel());
            return new GameTuning
            {
                TriggerStrengthPercent = calibration != null ? calibration.TriggerStrengthPercent : Settings.TriggerStrengthPercent,
                VibrationStrengthPercent = calibration != null ? calibration.VibrationStrengthPercent : Settings.VibrationStrengthPercent,
                HapticThresholdPercent = calibration != null ? calibration.HapticThresholdPercent : Settings.HapticThresholdPercent
            }.Clone();
        }

        internal int MaximumTrigger { get { return Limit(Settings.MaxTriggerPercent(ControllerModel())); } }
        internal int MaximumVibration { get { return Limit(Settings.MaxVibrationPercent(ControllerModel())); } }

        // The extended range needs the warning dialog of the full settings once.
        private int Limit(int maximum)
        {
            return Settings.ExtendedVibrationAcknowledged ? maximum : Math.Min(100, maximum);
        }

        // tuning null: the global strength again.
        internal bool SetTuning(GameCard card, GameTuning tuning)
        {
            if (tuning == null && Tuning(card) == null) return true;
            if (!Ensure(card)) return false;
            Settings.SetGameTuning(card.Key, card.SettingsTitle, tuning);
            Persist();
            var manager = Sessions;
            if (manager != null) Dispatch(() => manager.ApplyLiveTuning(Settings));
            Done();
            return true;
        }

        // ── What differs from the global settings ──

        internal IList<string> OwnItems(GameCard card)
        {
            return card.Key != null ? Profiles.OwnItems(card.Key) : new List<string>();
        }

        internal bool IsChanged(GameCard card)
        {
            if (card.Key == null) return false;
            var custom = card.Target as CustomGame;
            return ControllerType(card) != null || Tuning(card) != null || OwnItems(card).Count > 0 ||
                   (custom != null ? custom.StartBridge : !BridgeOn(card));
        }

        internal bool ResetItem(GameCard card, string item)
        {
            if (card.Key == null) return false;
            var result = Profiles.ResetToGlobal(card.Key, item);
            if (result.Success) Done();
            return result.Success;
        }

        internal void ResetAll(GameCard card)
        {
            if (card.Key == null) return;
            SetControllerType(card, null);
            SetTuning(card, null);
            if (OwnItems(card).Count > 0) ResetItem(card, null);
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }
}
