using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Where the strip sits and how fast it types in each app. Holds no typed text.
    internal sealed class KeyboardSettings
    {
        internal const string FileName = "keyboard.json";
        // Normal, slow, slower: hold and gap.
        internal static readonly int[][] Speeds = { new[] { 30, 20 }, new[] { 50, 40 }, new[] { 90, 70 } };

        private sealed class Stored
        {
            public bool Top { get; set; }
            public Dictionary<string, int[]> Apps { get; set; }
        }

        private readonly string path;
        private Stored stored;

        internal KeyboardSettings(string folder)
        {
            path = Path.Combine(folder, FileName);
            try
            {
                if (File.Exists(path))
                    stored = new JavaScriptSerializer().Deserialize<Stored>(File.ReadAllText(path));
            }
            // A damaged file means the defaults.
            catch (Exception) { }
            stored = stored ?? new Stored();
            var apps = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            if (stored.Apps != null)
                foreach (var app in stored.Apps)
                    if (app.Value != null && app.Value.Length == 2) apps[app.Key] = app.Value;
            stored.Apps = apps;
        }

        internal bool Top
        {
            get { return stored.Top; }
            set
            {
                stored.Top = value;
                Save();
            }
        }

        // app: the executable's file name.
        internal KeyTiming TimingFor(string app)
        {
            int[] value;
            if (string.IsNullOrEmpty(app) || !stored.Apps.TryGetValue(app, out value)) return new KeyTiming();
            return new KeyTiming
            {
                HoldMs = Math.Max(10, Math.Min(500, value[0])),
                GapMs = Math.Max(5, Math.Min(500, value[1]))
            };
        }

        // The preset at or next above an app's timing.
        internal int SpeedOf(string app)
        {
            var hold = TimingFor(app).HoldMs;
            for (var i = 0; i < Speeds.Length; i++)
                if (hold <= Speeds[i][0]) return i;
            return Speeds.Length - 1;
        }

        internal void CycleSpeed(string app)
        {
            if (string.IsNullOrEmpty(app)) return;
            var next = (SpeedOf(app) + 1) % Speeds.Length;
            if (next == 0) stored.Apps.Remove(app);
            else stored.Apps[app] = new[] { Speeds[next][0], Speeds[next][1] };
            Save();
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, new JavaScriptSerializer().Serialize(stored));
            }
            // Kept for this run.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
