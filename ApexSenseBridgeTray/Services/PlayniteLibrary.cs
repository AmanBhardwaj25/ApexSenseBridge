using ApexSenseBridgeTray.Models;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace ApexSenseBridgeTray.Services
{
    internal sealed class PlayniteGame
    {
        internal string Id;
        internal string Name;
        internal string SortingName;
        internal string Source;
        internal string PluginId;
        internal string StoreId;
        internal string InstallDirectory;
        // InstallDirectory when it may own executables, otherwise null.
        internal string InstallFolder;
        internal string Cover;
        internal string Icon;
        internal bool Hidden;
        internal bool Emulated;
        internal DateTime? LastPlayedUtc;
    }

    // One installed game and whose settings it uses.
    internal sealed class PlayniteMatch
    {
        internal PlayniteGame Game;
        internal CustomGame Custom;
        internal SupportedGame Catalogue;

        internal SupportedGame Target { get { return (SupportedGame)Custom ?? Catalogue; } }
        // Null until the user changes something for a game the Tray does not know.
        internal string Key { get { return Target != null ? Target.Normalized : null; } }
    }

    internal enum PlayniteLibraryState { Missing, Ready, NewerVersion }

    // The installed games the Playnite add-on wrote down (research contract, version 1).
    // The file is untrusted: lengths are limited and paths are checked.
    internal sealed class PlayniteLibrary : IDisposable
    {
        internal const string FileName = "playnite-library.json";
        private const int Version = 1;
        private const long MaximumBytes = 32 * 1024 * 1024;
        private const int MaximumGames = 20000;
        private const string SteamPluginId = "cb91dfc9-b977-43bf-8e70-55f46e410fab";
        private static readonly PlayniteGame[] NoGames = new PlayniteGame[0];

        private sealed class Snapshot
        {
            internal PlayniteGame[] Games = NoGames;
            internal Dictionary<string, PlayniteGame> ById = new Dictionary<string, PlayniteGame>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class OwnedFolder
        {
            internal string Folder;
            internal string PlayniteId;
            internal SupportedGame Game;
        }

        private readonly string path;
        private readonly TraySettings settings;
        private readonly CloudGameListService catalogue;
        private readonly object sync = new object();
        private volatile Snapshot snapshot = new Snapshot();
        private volatile OwnedFolder[] owned;
        private volatile PlayniteLibraryState state = PlayniteLibraryState.Missing;
        private FileSystemWatcher watcher;
        private Timer debounce;
        private bool disposed;

        // Raised on a worker thread after the list or its matches changed.
        internal event Action Changed;

        internal PlayniteLibrary(string folder, TraySettings settings, CloudGameListService catalogue)
        {
            path = Path.Combine(folder, FileName);
            this.settings = settings;
            this.catalogue = catalogue;
            if (catalogue != null) catalogue.GamesUpdated += OnCatalogueUpdated;
        }

        internal PlayniteLibraryState State { get { return state; } }
        internal IList<PlayniteGame> Games { get { return snapshot.Games; } }

        internal PlayniteGame Find(string id)
        {
            PlayniteGame game;
            var wanted = CustomApp.NormalizePlayniteId(id);
            return wanted != null && snapshot.ById.TryGetValue(wanted, out game) ? game : null;
        }

        internal void Start()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                debounce = new Timer(_ => Reload(), null, Timeout.Infinite, Timeout.Infinite);
                watcher = new FileSystemWatcher(Path.GetDirectoryName(path), FileName);
                watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
                FileSystemEventHandler changed = (sender, e) => Schedule();
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Renamed += (sender, e) => Schedule();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception) { }
            Reload();
        }

        private void Schedule()
        {
            lock (sync)
                if (!disposed && debounce != null) debounce.Change(300, Timeout.Infinite);
        }

        // Keeps the last good list when the file is missing, being written or unusable.
        internal void Reload()
        {
            lock (sync)
            {
                if (disposed) return;
                string json;
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > MaximumBytes) return;
                    json = File.ReadAllText(path);
                }
                catch (IOException) { Schedule(); return; }
                catch (UnauthorizedAccessException) { return; }

                bool newer;
                var games = Parse(json, out newer);
                if (newer)
                {
                    if (state == PlayniteLibraryState.NewerVersion) return;
                    state = PlayniteLibraryState.NewerVersion;
                }
                else
                {
                    if (games == null) return;
                    var next = new Snapshot { Games = games };
                    foreach (var game in games) next.ById[game.Id] = game;
                    snapshot = next;
                    owned = null;
                    state = PlayniteLibraryState.Ready;
                }
            }
            SyncLinkedFolders();
            Raise();
        }

        // Null when the text is not a usable version 1 snapshot.
        internal static PlayniteGame[] Parse(string json, out bool newerVersion)
        {
            newerVersion = false;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 16 };
                var root = serializer.DeserializeObject(json) as IDictionary<string, object>;
                object value;
                if (root == null || !root.TryGetValue("version", out value) || !(value is int)) return null;
                if ((int)value > Version) { newerVersion = true; return null; }
                if ((int)value != Version || !root.TryGetValue("games", out value) || !(value is IList)) return null;
                var result = new List<PlayniteGame>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in (IList)value)
                {
                    var fields = item as IDictionary<string, object>;
                    if (fields == null) continue;
                    var game = ParseGame(fields);
                    if (game == null || !seen.Add(game.Id)) continue;
                    result.Add(game);
                    if (result.Count >= MaximumGames) break;
                }
                return result.ToArray();
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static PlayniteGame ParseGame(IDictionary<string, object> fields)
        {
            var id = CustomApp.NormalizePlayniteId(Text(fields, "id", 64));
            var name = Text(fields, "name", 256);
            if (id == null || name == null) return null;
            var directory = LocalPath(Text(fields, "installDirectory", 1024), true);
            var emulated = Flag(fields, "emulated");
            DateTime played;
            return new PlayniteGame
            {
                Id = id,
                Name = name,
                SortingName = Text(fields, "sortingName", 256) ?? name,
                Source = Text(fields, "source", 64),
                PluginId = Text(fields, "pluginId", 64),
                StoreId = Text(fields, "storeId", 128),
                InstallDirectory = directory,
                // A ROM folder says nothing about which program is running.
                InstallFolder = emulated ? null : InstallFolders.Normalize(directory),
                Cover = LocalPath(Text(fields, "cover", 1024), false),
                Icon = LocalPath(Text(fields, "icon", 1024), false),
                Hidden = Flag(fields, "hidden"),
                Emulated = emulated,
                LastPlayedUtc = DateTime.TryParse(Text(fields, "lastPlayedUtc", 64), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out played) ? played : (DateTime?)null
            };
        }

        private static string Text(IDictionary<string, object> fields, string name, int maximum)
        {
            object value;
            var text = fields.TryGetValue(name, out value) ? value as string : null;
            if (text == null) return null;
            text = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (text.Length == 0) return null;
            return text.Length <= maximum ? text : text.Substring(0, maximum);
        }

        private static bool Flag(IDictionary<string, object> fields, string name)
        {
            object value;
            return fields.TryGetValue(name, out value) && value is bool && (bool)value;
        }

        // A full path on a drive; a network share only where allowed.
        private static string LocalPath(string value, bool shareAllowed)
        {
            try
            {
                if (value == null || !Path.IsPathRooted(value)) return null;
                var full = Path.GetFullPath(value);
                if (full.Length > 2 && full[1] == ':') return full;
                return shareAllowed && full.StartsWith(@"\\", StringComparison.Ordinal) &&
                       !full.StartsWith(@"\\.", StringComparison.Ordinal) && !full.StartsWith(@"\\?", StringComparison.Ordinal)
                    ? full : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        internal PlayniteMatch Match(PlayniteGame game)
        {
            return Match(game, settings.GetCustomGames());
        }

        internal IList<PlayniteMatch> MatchAll()
        {
            var customs = settings.GetCustomGames();
            return snapshot.Games.Select(game => Match(game, customs)).ToList();
        }

        // First rule that applies: linked entry, Steam ID, title, an entry's executable inside the folder.
        private PlayniteMatch Match(PlayniteGame game, IList<CustomGame> customs)
        {
            if (game == null) return null;
            var match = new PlayniteMatch { Game = game };
            match.Custom = customs.FirstOrDefault(c => string.Equals(c.PlayniteId, game.Id, StringComparison.OrdinalIgnoreCase));
            if (match.Custom != null) return match;
            match.Catalogue = CatalogueGame(game);
            if (match.Catalogue != null || game.InstallFolder == null) return match;
            match.Custom = customs.FirstOrDefault(c => c.PlayniteId == null &&
                c.Executables.Any(path => path.StartsWith(game.InstallFolder, StringComparison.OrdinalIgnoreCase)));
            return match;
        }

        private SupportedGame CatalogueGame(PlayniteGame game)
        {
            if (catalogue == null) return null;
            SupportedGame found;
            int appId;
            bool steam = string.Equals(game.Source, "Steam", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(game.PluginId, SteamPluginId, StringComparison.OrdinalIgnoreCase);
            if (steam && int.TryParse(game.StoreId, NumberStyles.None, CultureInfo.InvariantCulture, out appId) &&
                catalogue.TryFindBySteamAppId(appId, out found) && found.SteamAppIdVerified) return found;
            return catalogue.TryFindExactGame(game.Name, out found) ? found : null;
        }

        // The catalogue game whose install folder holds the executable. Entries of the
        // user's own are looked up in the settings, which also works without Playnite.
        internal SupportedGame FindFolderOwner(string executablePath, out int folderLength)
        {
            folderLength = 0;
            var full = CustomApp.NormalizePath(executablePath);
            if (full == null) return null;
            var folders = owned;
            if (folders == null)
            {
                folders = snapshot.Games.Where(game => game.InstallFolder != null)
                    .Select(game => new OwnedFolder
                    {
                        Folder = game.InstallFolder, PlayniteId = game.Id, Game = CatalogueGame(game)
                    })
                    .Where(item => item.Game != null)
                    // Two games in one folder say nothing about which one runs.
                    .GroupBy(item => item.Folder, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Select(item => item.Game.Normalized).Distinct().Count() == 1)
                    .Select(group => group.First())
                    .OrderByDescending(item => item.Folder.Length).ToArray();
                owned = folders;
            }
            foreach (var item in folders)
            {
                if (!InstallFolders.Owns(item.Folder, full)) continue;
                if (settings.FindCustomGameByPlayniteId(item.PlayniteId) != null) continue;
                folderLength = item.Folder.Length;
                return item.Game;
            }
            return null;
        }

        // The key to store a change under; makes the linked entry on the first change.
        internal string EnsureKey(PlayniteGame game)
        {
            lock (sync)
            {
                var match = Match(game);
                if (match.Key != null) return match.Key;
                string id = null, detail;
                var error = settings.TrySaveCustomApp(ref id, new CustomApp
                {
                    Name = game.Name,
                    PlayniteId = game.Id,
                    InstallFolder = game.InstallFolder
                }, out detail);
                if (error != null) return null;
                settings.Save();
                return id;
            }
        }

        // A moved or renamed install folder follows the linked entry.
        private void SyncLinkedFolders()
        {
            bool changed = false;
            foreach (var custom in settings.GetCustomGames().Where(c => c.PlayniteId != null))
            {
                var game = Find(custom.PlayniteId);
                if (game == null || string.Equals(game.InstallFolder, custom.InstallFolder, StringComparison.OrdinalIgnoreCase))
                    continue;
                var id = custom.Normalized;
                var app = settings.GetCustomApp(id);
                if (app == null) continue;
                app.InstallFolder = game.InstallFolder;
                string detail;
                changed |= settings.TrySaveCustomApp(ref id, app, out detail) == null;
            }
            if (changed) settings.Save();
        }

        private void OnCatalogueUpdated()
        {
            owned = null;
            Raise();
        }

        private void Raise()
        {
            var handler = Changed;
            if (handler != null) handler();
        }

        public void Dispose()
        {
            if (catalogue != null) catalogue.GamesUpdated -= OnCatalogueUpdated;
            lock (sync)
            {
                disposed = true;
                if (watcher != null) watcher.Dispose();
                if (debounce != null) debounce.Dispose();
            }
        }
    }
}
