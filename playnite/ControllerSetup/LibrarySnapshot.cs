using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace ApexSense.ControllerSetup
{
    // Writes the installed games for the Tray. Playnite objects are read on its UI thread in
    // small batches; paths, files and JSON are handled on a background thread.
    internal sealed class LibrarySnapshot : IDisposable
    {
        public const string FileName = "playnite-library.json";
        private const int BatchSize = 50;

        private static readonly Regex WrittenUtc = new Regex("\"writtenUtc\":\"[^\"]*\",");

        private readonly IPlayniteAPI api;
        private readonly string folder;
        private readonly int debounceMs;
        private readonly object sync = new object();
        private readonly Timer timer;
        private bool writing;
        private bool again;
        private volatile bool disposed;

        public LibrarySnapshot(IPlayniteAPI api, string folder, int debounceMs)
        {
            this.api = api;
            this.folder = folder;
            this.debounceMs = debounceMs;
            timer = new Timer(_ => Run(), null, Timeout.Infinite, Timeout.Infinite);
        }

        internal int Writes { get; private set; }

        internal int Runs { get; private set; }

        // Each call pushes the write back.
        public void Request()
        {
            lock (sync)
            {
                if (!disposed)
                {
                    timer.Change(debounceMs, Timeout.Infinite);
                }
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                disposed = true;
                timer.Dispose();
            }
        }

        private void Run()
        {
            lock (sync)
            {
                if (writing)
                {
                    again = true;
                    return;
                }

                writing = true;
            }

            try
            {
                Write();
            }
            catch (Exception exception)
            {
                LogManager.GetLogger().Error(exception, "Could not write the game list for ApexSense.");
            }
            finally
            {
                bool repeat;
                lock (sync)
                {
                    writing = false;
                    repeat = again;
                    again = false;
                }

                if (repeat)
                {
                    Request();
                }
            }
        }

        internal void Write()
        {
            var games = Read();
            if (games == null)
            {
                return;
            }

            var entries = new List<object>(games.Count);
            foreach (var game in games.OrderBy(g => g.Id))
            {
                entries.Add(ToEntry(game));
            }

            var snapshot = new Dictionary<string, object>
            {
                { "version", 1 },
                { "writtenUtc", Utc(DateTime.UtcNow) },
                { "playniteVersion", PlayniteVersion() },
                { "games", entries }
            };
            var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(snapshot);
            Runs++;

            var path = Path.Combine(folder, FileName);
            if (SameContent(path, json))
            {
                return;
            }

            Directory.CreateDirectory(folder);
            Replace(path, json);
            Writes++;
        }

        private sealed class RawGame
        {
            public Guid Id;
            public Guid PluginId;
            public string Name;
            public string SortingName;
            public string Source;
            public string StoreId;
            public string InstallDirectory;
            public List<KeyValuePair<string, string>> PlayActions = new List<KeyValuePair<string, string>>();
            public string Cover;
            public string Icon;
            public bool Hidden;
            public bool Emulated;
            public DateTime? LastPlayed;
        }

        // Null when Playnite is shutting down.
        private List<RawGame> Read()
        {
            var ids = new List<Guid>();
            if (!OnUiThread(() => ids.AddRange(api.Database.Games.Where(g => g.IsInstalled).Select(g => g.Id))))
            {
                return null;
            }

            var games = new List<RawGame>(ids.Count);
            for (var start = 0; start < ids.Count; start += BatchSize)
            {
                var first = start;
                var read = OnUiThread(() =>
                {
                    for (var i = first; i < Math.Min(first + BatchSize, ids.Count); i++)
                    {
                        try
                        {
                            var game = api.Database.Games.Get(ids[i]);
                            if (game != null && game.IsInstalled)
                            {
                                games.Add(ReadGame(game));
                            }
                        }
                        catch (Exception exception)
                        {
                            LogManager.GetLogger().Warn(exception, "Skipped a game in the ApexSense list.");
                        }
                    }
                });
                if (!read)
                {
                    return null;
                }
            }

            return games;
        }

        private RawGame ReadGame(Game game)
        {
            var raw = new RawGame
            {
                Id = game.Id,
                PluginId = game.PluginId,
                Name = game.Name,
                SortingName = game.SortingName,
                Source = game.SourceId == Guid.Empty ? null : api.Database.Sources.Get(game.SourceId)?.Name,
                StoreId = game.GameId,
                InstallDirectory = string.IsNullOrEmpty(game.InstallDirectory)
                    ? null : api.ExpandGameVariables(game, game.InstallDirectory),
                Cover = FullFilePath(game.CoverImage),
                Icon = FullFilePath(game.Icon),
                Hidden = game.Hidden,
                Emulated = game.Roms?.Count > 0 ||
                    game.GameActions?.Any(a => a.IsPlayAction && a.Type == GameActionType.Emulator) == true,
                LastPlayed = game.LastActivity
            };
            foreach (var action in game.GameActions ?? Enumerable.Empty<GameAction>())
            {
                if (action.IsPlayAction && action.Type == GameActionType.File)
                {
                    var expanded = api.ExpandGameVariables(game, action);
                    raw.PlayActions.Add(new KeyValuePair<string, string>(expanded.Path, expanded.WorkingDir));
                }
            }

            return raw;
        }

        private string FullFilePath(string image)
        {
            // Web addresses are not local files.
            if (string.IsNullOrEmpty(image) || image.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return api.Database.GetFullFilePath(image);
        }

        private Dictionary<string, object> ToEntry(RawGame game)
        {
            var install = Absolute(game.InstallDirectory, api.Paths.ApplicationPath);
            var executables = game.PlayActions
                .Select(a => Absolute(a.Key, Absolute(a.Value, install) ?? install))
                .Where(p => p != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new Dictionary<string, object>
            {
                { "id", game.Id.ToString() },
                { "name", game.Name },
                { "sortingName", game.SortingName },
                { "source", game.Source },
                { "pluginId", game.PluginId.ToString() },
                { "storeId", game.StoreId },
                { "installDirectory", install },
                { "playExecutables", executables },
                { "cover", ExistingFile(game.Cover) },
                { "icon", ExistingFile(game.Icon) },
                { "hidden", game.Hidden },
                { "emulated", game.Emulated },
                { "lastPlayedUtc", game.LastPlayed.HasValue ? Utc(game.LastPlayed.Value.ToUniversalTime()) : null }
            };
        }

        // Null when the path cannot be made absolute without guessing.
        internal static string Absolute(string path, string baseFolder)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            path = path.Trim().Trim('"').Replace('/', '\\');
            var full = IsFull(path);
            if (!full)
            {
                // "\folder" and "C:file" depend on the current drive or folder.
                if (path.Length == 0 || path[0] == '\\' || path.IndexOf(':') >= 0 ||
                    baseFolder == null || !IsFull(baseFolder))
                {
                    return null;
                }

                path = baseFolder.TrimEnd('\\') + "\\" + path;
            }

            try
            {
                return Path.GetFullPath(path);
            }
            catch (PathTooLongException)
            {
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsFull(string path)
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\');
        }

        private static string ExistingFile(string path)
        {
            var full = Absolute(path, null);
            return full != null && File.Exists(full) ? full : null;
        }

        private string PlayniteVersion()
        {
            var version = api.ApplicationInfo.ApplicationVersion;
            return version == null ? null : version.ToString(2);
        }

        private static string Utc(DateTime value)
        {
            return value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        private static bool SameContent(string path, string json)
        {
            try
            {
                return File.Exists(path) &&
                    WrittenUtc.Replace(File.ReadAllText(path), "", 1) == WrittenUtc.Replace(json, "", 1);
            }
            catch (IOException)
            {
                return false;
            }
        }

        private static void Replace(string path, string json)
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.Replace(temporary, path, null);
                    }
                    else
                    {
                        File.Move(temporary, path);
                    }

                    return;
                }
                catch (Exception exception) when (attempt < 10 &&
                    (exception is IOException || exception is UnauthorizedAccessException))
                {
                    // A reader may hold the old file for a moment.
                    Thread.Sleep(100);
                }
            }
        }

        private bool OnUiThread(Action action)
        {
            if (disposed)
            {
                return false;
            }

            var dispatcher = api.MainView.UIDispatcher;
            var operation = dispatcher.InvokeAsync(action, DispatcherPriority.Background);
            while (operation.Wait(TimeSpan.FromMilliseconds(200)) != DispatcherOperationStatus.Completed)
            {
                if (disposed || dispatcher.HasShutdownStarted ||
                    operation.Status == DispatcherOperationStatus.Aborted)
                {
                    operation.Abort();
                    return false;
                }
            }

            // Surfaces an exception from the action.
            operation.Task.GetAwaiter().GetResult();
            return true;
        }
    }
}
