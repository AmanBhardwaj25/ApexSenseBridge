using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ApexSenseBridgeTray.Services
{
    // One JSON file per profile in the data folder.
    internal sealed class ProfileStore
    {
        private const long MaximumBytes = 1024 * 1024;
        private readonly object sync = new object();
        private readonly string directory;
        private Dictionary<string, RemapProfile> profiles;
        // Files that could not be moved aside or belong to a newer version.
        private readonly HashSet<string> blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> problems = new List<string>();

        internal ProfileStore(string directory = null)
        {
            this.directory = directory ?? Path.Combine(DataFolder.Root, "profiles");
        }

        internal string Folder { get { return directory; } }

        // Raised with the file name of a profile that could not be read.
        internal event Action<string> ProblemFound;

        internal IList<string> Problems { get { lock (sync) return problems.ToArray(); } }

        internal static string FileId(string id)
        {
            var safe = new string((id ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray())
                .ToLowerInvariant();
            if (safe.Length == 0 || safe.Length > 80 || !string.Equals(safe, id, StringComparison.OrdinalIgnoreCase))
            {
                uint hash = 2166136261;
                foreach (var c in id ?? string.Empty) hash = unchecked((hash ^ c) * 16777619);
                safe = safe.Substring(0, Math.Min(80, safe.Length)) + "-" + hash.ToString("x8");
            }
            // "con", "nul" and the like are not file names.
            return "p-" + safe;
        }

        internal string PathFor(string id)
        {
            return Path.Combine(directory, FileId(id) + ".json");
        }

        // Every saved profile, as copies.
        internal IList<RemapProfile> All()
        {
            lock (sync) return Loaded().Values.Select(p => p.Clone()).ToList();
        }

        // The app's active profile (lowest slot), or null when none was saved.
        internal RemapProfile ForApp(string appKey)
        {
            if (appKey == null) return null;
            lock (sync)
            {
                var found = Loaded().Values
                    .Where(p => p.Apps.Contains(appKey, StringComparer.OrdinalIgnoreCase))
                    .OrderBy(p => p.Slot).ThenBy(p => p.Id, StringComparer.Ordinal).FirstOrDefault();
                return found != null ? found.Clone() : null;
            }
        }

        // Written to a temporary file first, then swapped in.
        internal bool Save(RemapProfile profile, out string error)
        {
            error = null;
            if (profile == null || string.IsNullOrWhiteSpace(profile.Id)) { error = "The profile has no ID."; return false; }
            lock (sync)
            {
                Loaded();
                var path = PathFor(profile.Id);
                if (blocked.Contains(Path.GetFileName(path)))
                {
                    error = "The existing profile file cannot be read and is not overwritten.";
                    return false;
                }
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(temporary, profile.ToJson(), new UTF8Encoding(false));
                    // A file from before the global profile is kept as it was.
                    RemapProfile old;
                    var backup = path + ".before-global";
                    if (profile.Own != null && profiles.TryGetValue(profile.Id, out old) && old.Own == null &&
                        File.Exists(path) && !File.Exists(backup))
                        File.Copy(path, backup);
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                    profiles[profile.Id] = profile.Clone();
                    return true;
                }
                catch (Exception ex)
                {
                    error = "The profile could not be written (" + ex.GetType().Name + ").";
                    try { File.Delete(temporary); } catch { }
                    return false;
                }
            }
        }

        private Dictionary<string, RemapProfile> Loaded()
        {
            if (profiles != null) return profiles;
            profiles = new Dictionary<string, RemapProfile>(StringComparer.OrdinalIgnoreCase);
            string[] files;
            try
            {
                if (!Directory.Exists(directory)) return profiles;
                files = Directory.GetFiles(directory, "*.json");
            }
            catch { return profiles; }
            foreach (var path in files)
            {
                bool newer = false;
                try
                {
                    if (new FileInfo(path).Length > MaximumBytes) throw new FormatException("Too large.");
                    var profile = RemapProfile.FromJson(File.ReadAllText(path));
                    newer = profile.Version > RemapProfile.CurrentVersion;
                    if (ProfileText.Validate(profile).Count > 0 || string.IsNullOrWhiteSpace(profile.Id))
                        throw new FormatException("Not a usable profile.");
                    profiles[profile.Id] = profile;
                }
                catch (IOException) { Report(path, false); }
                catch (UnauthorizedAccessException) { Report(path, false); }
                catch { Report(path, !newer); }
            }
            return profiles;
        }

        // moveAside: rename a corrupt file so that it is kept and can be replaced.
        private void Report(string path, bool moveAside)
        {
            var name = Path.GetFileName(path);
            if (moveAside)
            {
                try { File.Move(path, path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")); }
                catch { blocked.Add(name); }
            }
            else blocked.Add(name);
            problems.Add(name);
            AppLog.WriteLine("tray_remap.log", "A profile file could not be read: " +
                (moveAside ? "kept aside as corrupt." : "left in place."));
            var handler = ProblemFound;
            if (handler != null) handler(name);
        }
    }
}
