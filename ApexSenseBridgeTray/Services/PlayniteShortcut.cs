using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    // Double tap of PS opens Playnite Fullscreen. Added to the global profile
    // once, so that removing it stays removed.
    internal static class PlayniteShortcut
    {
        internal const string ActionId = "open-playnite";

        // playnite: where Playnite.FullscreenApp.exe is, or null when it is not installed.
        internal static bool Offer(TraySettings settings, ProfileToolset profiles, Func<string> playnite)
        {
            if (settings.PlayniteShortcutOffered) return false;
            var path = playnite();
            if (path == null) return false;
            var global = profiles.Read(RemapProfile.GlobalKey);
            var added = false;
            if (!global.Mappings.Any(m => m.Activator == "double" && m.Sources.Count == 1 && m.Sources[0] == "PS"))
            {
                var id = ActionId;
                for (var i = 2; global.Actions.ContainsKey(id); i++) id = ActionId + "-" + i;
                global.Actions[id] = new TrayAction
                {
                    Type = "launch", Name = "Playnite", Path = path, OpenOrFocus = true, FocusIfRunning = true
                };
                global.Mappings.Add(new RemapMapping
                {
                    Sources = new List<string> { "PS" }, Activator = "double", Action = "run:" + id
                });
                // Not saved: tried again at the next start.
                if (!profiles.Apply(RemapProfile.GlobalKey, global).Success) return false;
                added = true;
            }
            settings.PlayniteShortcutOffered = true;
            settings.TrySave();
            return added;
        }
    }
}
