using ApexSenseBridgeTray.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Models
{
    // An app or game the user added. Lives only in the tray settings file.
    public sealed class CustomApp
    {
        // The prefix keeps an ID apart from every catalogue identifier.
        internal const string IdPrefix = "custom-";

        public string Name { get; set; }
        public List<string> Executables { get; set; }
        public bool StartBridge { get; set; }
        // Set for an entry made from the Playnite library.
        public string PlayniteId { get; set; }
        // Every executable below it belongs to the entry (see InstallFolders).
        public string InstallFolder { get; set; }

        public CustomApp()
        {
            Name = string.Empty;
            Executables = new List<string>();
        }

        internal static string NewId()
        {
            return IdPrefix + Guid.NewGuid().ToString("N");
        }

        internal static string NormalizePath(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                path = path.Trim();
                if (!Path.IsPathRooted(path) ||
                    !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)) return null;
                return Path.GetFullPath(path);
            }
            catch { return null; }
        }

        internal static string NormalizePlayniteId(string id)
        {
            Guid parsed;
            return Guid.TryParse(id, out parsed) && parsed != Guid.Empty ? parsed.ToString("D") : null;
        }

        internal CustomApp Clone()
        {
            return new CustomApp
            {
                Name = Name, StartBridge = StartBridge, Executables = new List<string>(Executables),
                PlayniteId = PlayniteId, InstallFolder = InstallFolder
            };
        }

        // Reads whatever the settings file held: anything unusable is dropped
        // instead of failing the whole load. An executable keeps one owner.
        internal static Dictionary<string, CustomApp> ParseTable(object stored)
        {
            var result = new Dictionary<string, CustomApp>(StringComparer.OrdinalIgnoreCase);
            var table = stored as IDictionary;
            if (table == null) return result;
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry item in table)
            {
                var id = item.Key as string;
                if (id == null || !id.StartsWith(IdPrefix, StringComparison.Ordinal)) continue;
                var app = Parse(item.Value);
                if (app == null) continue;
                app.Executables = app.Executables.Select(NormalizePath)
                    .Where(path => path != null && taken.Add(path)).ToList();
                app.PlayniteId = NormalizePlayniteId(app.PlayniteId);
                app.InstallFolder = InstallFolders.Normalize(app.InstallFolder);
                if (app.Executables.Count == 0 && app.PlayniteId == null) continue;
                app.Name = !string.IsNullOrWhiteSpace(app.Name) ? app.Name.Trim()
                    : app.Executables.Count > 0 ? Path.GetFileNameWithoutExtension(app.Executables[0]) : app.PlayniteId;
                result[id] = app;
            }
            return result;
        }

        private static CustomApp Parse(object value)
        {
            var typed = value as CustomApp;
            if (typed != null)
            {
                var copy = typed.Clone();
                return copy;
            }
            var fields = value as IDictionary;
            if (fields == null) return null;
            var app = new CustomApp
            {
                Name = fields["Name"] as string,
                StartBridge = fields["StartBridge"] is bool && (bool)fields["StartBridge"],
                PlayniteId = fields["PlayniteId"] as string,
                InstallFolder = fields["InstallFolder"] as string
            };
            var paths = fields["Executables"] as IEnumerable;
            if (paths != null && !(paths is string)) app.Executables = paths.OfType<string>().ToList();
            return app;
        }
    }

    // A custom entry as detection, the list and the details page see it.
    public sealed class CustomGame : SupportedGame
    {
        public bool StartBridge { get; private set; }
        public string PlayniteId { get; private set; }
        public string InstallFolder { get; private set; }

        internal CustomGame(string id, CustomApp app)
        {
            Title = app.Name;
            Normalized = id;
            StartBridge = app.StartBridge && !CustomAppRules.IsLauncher(app.Executables);
            Executables = app.Executables.ToArray();
            PlayniteId = app.PlayniteId;
            InstallFolder = app.InstallFolder;
        }
    }

    public partial class TraySettings
    {
        // Untyped on purpose: a damaged or newer value here must not make Load()
        // throw and reset every other setting. Always read through CustomAppTable.
        public object CustomApps { get; set; }

        // The one entry used when the focused app has none of its own. Untyped for
        // the same reason as CustomApps.
        public object DefaultCustomApp { get; set; }

        internal event Action CustomAppsChanged;

        internal string DefaultCustomAppId
        {
            get
            {
                var id = DefaultCustomApp as string;
                return id != null && CustomAppTable().ContainsKey(id) ? id : null;
            }
        }

        internal CustomGame GetDefaultCustomGame()
        {
            var id = DefaultCustomAppId;
            var app = GetCustomApp(id);
            return app != null ? new CustomGame(id, app) : null;
        }

        // Marking an entry unmarks any other one.
        internal void SetDefaultCustomApp(string id, bool isDefault)
        {
            lock (this)
            {
                if (id == null || !CustomAppTable().ContainsKey(id)) return;
                if (isDefault) DefaultCustomApp = id;
                else if (string.Equals(DefaultCustomApp as string, id, StringComparison.OrdinalIgnoreCase))
                    DefaultCustomApp = null;
                else return;
            }
            var changed = CustomAppsChanged;
            if (changed != null) changed();
        }

        // The table is replaced, never mutated: detection reads it from other threads.
        private Dictionary<string, CustomApp> CustomAppTable()
        {
            lock (this)
            {
                var table = CustomApps as Dictionary<string, CustomApp>;
                if (table != null) return table;
                table = CustomApp.ParseTable(CustomApps);
                CustomApps = table;
                return table;
            }
        }

        internal IList<CustomGame> GetCustomGames()
        {
            return CustomAppTable().Select(item => new CustomGame(item.Key, item.Value)).ToList();
        }

        internal CustomApp GetCustomApp(string id)
        {
            CustomApp app;
            return id != null && CustomAppTable().TryGetValue(id, out app) ? app.Clone() : null;
        }

        internal bool TryGetCustomGame(string executablePath, out CustomGame game)
        {
            game = null;
            var path = CustomApp.NormalizePath(executablePath);
            if (path == null) return false;
            foreach (var item in CustomAppTable())
            {
                if (!item.Value.Executables.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                game = new CustomGame(item.Key, item.Value);
                return true;
            }
            return false;
        }

        // The entry whose install folder holds the executable; the longest folder wins.
        internal CustomGame FindCustomGameByFolder(string executablePath, out int folderLength)
        {
            folderLength = 0;
            var path = CustomApp.NormalizePath(executablePath);
            if (path == null) return null;
            CustomGame best = null;
            foreach (var item in CustomAppTable())
            {
                var folder = item.Value.InstallFolder;
                if (folder == null || folder.Length <= folderLength || !InstallFolders.Owns(folder, path)) continue;
                best = new CustomGame(item.Key, item.Value);
                folderLength = folder.Length;
            }
            return best;
        }

        internal CustomGame FindCustomGameByPlayniteId(string playniteId)
        {
            var wanted = CustomApp.NormalizePlayniteId(playniteId);
            if (wanted == null) return null;
            foreach (var item in CustomAppTable())
                if (string.Equals(item.Value.PlayniteId, wanted, StringComparison.OrdinalIgnoreCase))
                    return new CustomGame(item.Key, item.Value);
            return null;
        }

        // Who already owns the executable: a custom entry's name, or the game
        // the user associated it with. Null when it is free.
        internal string FindExecutableOwner(string executablePath, string exceptCustomId)
        {
            var path = CustomApp.NormalizePath(executablePath);
            if (path == null) return null;
            foreach (var item in CustomAppTable())
            {
                if (!string.Equals(item.Key, exceptCustomId, StringComparison.OrdinalIgnoreCase) &&
                    item.Value.Executables.Contains(path, StringComparer.OrdinalIgnoreCase))
                    return item.Value.Name;
            }
            var associations = GameExecutables;
            if (associations != null)
                foreach (var item in associations)
                    if (string.Equals(path, CustomApp.NormalizePath(item.Value), StringComparison.OrdinalIgnoreCase))
                        return item.Key;
            return null;
        }

        // id null creates an entry. Returns null and the id on success, otherwise
        // a localization key; detail is the {0} of that message.
        internal string TrySaveCustomApp(ref string id, CustomApp app, out string detail)
        {
            detail = null;
            if (app == null || string.IsNullOrWhiteSpace(app.Name)) return "Loc_CustomErrorName";
            var paths = new List<string>();
            foreach (var raw in app.Executables ?? new List<string>())
            {
                detail = raw;
                var refusal = CustomAppRules.RefusalKey(raw);
                if (refusal != null) return refusal;
                var path = CustomApp.NormalizePath(raw);
                if (paths.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
                var owner = FindExecutableOwner(path, id);
                if (owner != null)
                {
                    detail = owner;
                    return "Loc_CustomErrorConflict";
                }
                paths.Add(path);
            }
            detail = null;
            var playniteId = CustomApp.NormalizePlayniteId(app.PlayniteId);
            // A library entry can own its install folder alone.
            if (paths.Count == 0 && playniteId == null) return "Loc_CustomErrorNoExecutable";
            if (id == null) id = CustomApp.NewId();
            lock (this)
            {
                var next = new Dictionary<string, CustomApp>(CustomAppTable(), StringComparer.OrdinalIgnoreCase);
                next[id] = new CustomApp
                {
                    Name = app.Name.Trim(),
                    StartBridge = app.StartBridge && !CustomAppRules.IsLauncher(paths),
                    Executables = paths,
                    PlayniteId = playniteId,
                    InstallFolder = InstallFolders.Normalize(app.InstallFolder)
                };
                CustomApps = next;
            }
            var changed = CustomAppsChanged;
            if (changed != null) changed();
            return null;
        }

        internal void RemoveCustomApp(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            lock (this)
            {
                var next = new Dictionary<string, CustomApp>(CustomAppTable(), StringComparer.OrdinalIgnoreCase);
                if (!next.Remove(id)) return;
                CustomApps = next;
                if (string.Equals(DefaultCustomApp as string, id, StringComparison.OrdinalIgnoreCase))
                    DefaultCustomApp = null;
                SetBackButtonMapping(id, null, null);
                SetControllerType(id, null, null);
                SetGameTuning(id, null, null);
                SetApexProfileSlot(id, 0);
            }
            var changed = CustomAppsChanged;
            if (changed != null) changed();
        }
    }
}
