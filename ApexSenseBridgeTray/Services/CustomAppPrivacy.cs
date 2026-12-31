using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ApexSenseBridgeTray.Services
{
    // Custom names and paths never leave the computer. Logs can be attached to a
    // bug report, so they name an entry by ID, and report text is also redacted.
    internal static class CustomAppPrivacy
    {
        private const string Placeholder = "<custom-app>";

        // The settings whose entries are redacted from report text.
        internal static TraySettings Source = null;

        internal static string LogName(SupportedGame game)
        {
            if (game == null) return string.Empty;
            return game is CustomGame ? "custom entry " + game.Normalized : game.Title;
        }

        internal static string LogPath(SupportedGame game, string path)
        {
            return game is CustomGame ? Placeholder : path;
        }

        internal static string Redact(string text, TraySettings settings = null)
        {
            settings = settings ?? Source;
            if (settings == null || string.IsNullOrEmpty(text)) return text;
            var secrets = new List<string>();
            foreach (var game in settings.GetCustomGames())
            {
                secrets.Add(game.Title);
                if (game.InstallFolder != null)
                {
                    secrets.Add(game.InstallFolder.TrimEnd('\\'));
                    secrets.Add(Path.GetFileName(game.InstallFolder.TrimEnd('\\')));
                }
                foreach (var path in game.Executables)
                {
                    secrets.Add(path);
                    secrets.Add(Path.GetFileName(path));
                    secrets.Add(Path.GetFileNameWithoutExtension(path));
                }
            }
            // Longest first, so a path goes before the file name inside it. One or
            // two characters would blank out unrelated words.
            foreach (var secret in secrets.Where(item => item != null && item.Length >= 3)
                         .OrderByDescending(item => item.Length))
            {
                // Whole words only: an entry called "app" must not blank out "application".
                text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(secret) + @"(?!\w)", Placeholder,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            return text;
        }
    }
}
