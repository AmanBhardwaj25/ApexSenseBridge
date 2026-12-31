using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class BlockedEntry
    {
        internal string Name;
        // Every spelling the exclusion list holds it under.
        internal readonly List<string> Keys = new List<string>();
    }

    // The games the bridge must never run with. It is the settings' exclusion list, shown per game.
    internal sealed class BlockList
    {
        private readonly TraySettings settings;
        private readonly Func<IEnumerable<SupportedGame>> catalogue;

        internal BlockList(TraySettings settings, Func<IEnumerable<SupportedGame>> catalogue = null)
        {
            this.settings = settings;
            this.catalogue = catalogue ?? (() => new SupportedGame[0]);
        }

        internal IList<BlockedEntry> Entries()
        {
            var left = new List<string>(settings.ExcludedGames ?? new List<string>());
            var entries = new List<BlockedEntry>();
            foreach (var game in settings.GetCustomGames().Cast<SupportedGame>().Concat(catalogue()))
            {
                var keys = left.Where(key => Same(key, game.Normalized) ||
                    (!(game is CustomGame) && Same(key, game.Title))).ToList();
                if (keys.Count == 0) continue;
                var entry = new BlockedEntry { Name = game.Title };
                entry.Keys.AddRange(keys);
                left.RemoveAll(keys.Contains);
                entries.Add(entry);
            }
            foreach (var key in left)
            {
                var entry = new BlockedEntry { Name = key };
                entry.Keys.Add(key);
                entries.Add(entry);
            }
            return entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal bool Remove(BlockedEntry entry)
        {
            foreach (var key in entry.Keys) settings.SetGameExcluded(key, false);
            return settings.TrySave();
        }

        // A program from disk. Null on success, otherwise a localization key.
        internal string AddProgram(string path)
        {
            CustomGame existing;
            var id = settings.TryGetCustomGame(path, out existing) ? existing.Normalized : null;
            if (id == null)
            {
                string detail;
                var error = settings.TrySaveCustomApp(ref id, new CustomApp
                {
                    Name = Path.GetFileNameWithoutExtension(path),
                    Executables = new List<string> { path }
                }, out detail);
                if (error != null) return error;
            }
            settings.SetGameExcluded(id, true);
            return settings.TrySave() ? null : "Loc_CustomErrorSave";
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }
}
