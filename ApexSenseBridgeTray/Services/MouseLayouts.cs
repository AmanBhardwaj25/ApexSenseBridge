using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    // Mouse and keyboard mode (research/mouseMode.md). A layout is kept like a profile:
    // "@mouse" for everyone, "@mouse:<app>" for what one app changes in it.
    internal static class MouseLayouts
    {
        internal const string Key = "@mouse";
        internal const string Toggle = "mousemode";
        internal const string Slow = "slow";
        internal const int DefaultSpeed = 50;
        internal const int DefaultDeadZone = 10;
        internal static readonly string[] Roles = { "pointer", "scroll", "wasd", "arrows", "off" };
        // A held wheel button notches this often.
        private const int WheelTurbo = 80;

        // False once a connected engine turns out not to know the mode.
        internal static Func<bool> Supported = () => true;

        internal static bool IsLayout(string key)
        {
            return key != null && (key == Key || key.StartsWith(Key + ":", StringComparison.Ordinal));
        }

        internal static string For(string appKey)
        {
            return appKey == null || appKey == RemapProfile.GlobalKey ? Key : Key + ":" + appKey;
        }

        internal static StickTuning DefaultStick(bool left)
        {
            return new StickTuning
            {
                Inner = DefaultDeadZone, Role = left ? "arrows" : "pointer",
                Speed = DefaultSpeed, Acceleration = left ? 0 : DefaultSpeed
            };
        }

        internal static RemapProfile Default(Func<string, string> get)
        {
            var layout = new RemapProfile { Id = Key, Name = get("Loc_Mouse_Mode") };
            layout.LeftStick = DefaultStick(true);
            layout.RightStick = DefaultStick(false);
            // reWASD's preset "Gamepad to Keyboard and Mouse".
            foreach (var pair in new[]
            {
                "R1 mouse:left", "L1 mouse:right",
                "R2 wheel:up", "L2 wheel:down", "Triangle wheel:up", "Cross wheel:down",
                "Circle " + ProfileText.Switcher,
                "Square key:12+73",     // Alt+F4
                "Create key:11+10+1B",  // Ctrl+Shift+Esc
                "Options key:5B+44",    // Win+D
                "L3 key:1B", "R3 key:0D",
                "DpadUp key:11+43", "DpadDown key:11+56", "DpadLeft key:11+5A", "DpadRight key:11+58"
            })
            {
                var parts = pair.Split(' ');
                var mapping = RemapMapping.Single(parts[0], parts[1]);
                if (parts[1].StartsWith("wheel:", StringComparison.Ordinal)) mapping.Turbo = WheelTurbo;
                layout.Mappings.Add(mapping);
            }
            return layout;
        }

        private static bool TogglesMode(RemapProfile profile, string action, HashSet<string> menus)
        {
            if (action == Toggle) return true;
            if (action == null || !action.StartsWith("menu:", StringComparison.Ordinal) || !menus.Add(action)) return false;
            var menu = profile.FindMenu(action.Substring(5));
            return menu != null && menu.Items.Where(i => i != null)
                .SelectMany(i => new[] { i }.Concat(i.Items ?? new List<RadialItem>()))
                .Any(i => i.Action == Toggle);
        }

        // True when the controller can still leave the mode. The engine takes the app's
        // back buttons, with their menus, and its own toggles into the mode.
        internal static bool HasWayOut(RemapProfile layout, RemapProfile app)
        {
            var back = app == null ? new List<RemapMapping>() : app.Mappings.Where(m => m != null &&
                m.Sources.Any(BackButtonMapping.ButtonNames.Contains)).ToList();
            if (app != null && app.Mappings.Any(m => m != null && m.Action == Toggle)) return true;
            if (back.Any(m => TogglesMode(app, m.Action, new HashSet<string>()))) return true;
            var taken = new HashSet<string>(back.Select(m => ProfileMerge.MappingItem(m.Sources)));
            return layout.Mappings.Any(m => m != null && m.Action == Toggle &&
                                            !taken.Contains(ProfileMerge.MappingItem(m.Sources)));
        }

        // For an engine without the mode: what would toggle it is left out.
        internal static RemapProfile Without(RemapProfile profile)
        {
            if (!profile.Mappings.Any(m => m != null && m.Action == Toggle) &&
                !profile.MenuEntries().Any(i => i.Action == Toggle)) return profile;
            var copy = profile.Clone();
            copy.Mappings.RemoveAll(m => m != null && m.Action == Toggle);
            foreach (var menu in copy.Menus.Where(m => m != null))
            {
                foreach (var items in new[] { menu.Items }.Concat(menu.Items.Where(i => i.IsSubmenu).Select(i => i.Items)))
                {
                    // A ring too small to be valid keeps the entry, doing nothing.
                    var minimum = items == menu.Items ? RadialMenu.MinimumItems : 1;
                    for (var i = items.Count - 1; i >= 0; i--)
                        if (items[i] != null && items[i].Action == Toggle)
                        {
                            if (items.Count > minimum) items.RemoveAt(i);
                            else items[i].Action = "none";
                        }
                }
            }
            return copy;
        }
    }

    // Games and Playnite are used with the controller, everything else with the mouse.
    // A window counts once it has stayed in front for half a second. Our own windows are
    // never reported to it.
    internal sealed class FrontAppWatcher
    {
        internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
        private readonly ForegroundDebouncer<IntPtr> debouncer = new ForegroundDebouncer<IntPtr>(Settle);
        private readonly Func<IntPtr, bool> isController;

        internal FrontAppWatcher(Func<IntPtr, bool> isController) { this.isController = isController; }

        internal void Observe(IntPtr window, DateTime now)
        {
            lock (debouncer) debouncer.Push(window, now);
        }

        // Null while nothing new has settled; true: a game or Playnite.
        internal bool? Poll(DateTime now)
        {
            IntPtr window;
            lock (debouncer)
                if (!debouncer.TryTake(now, out window)) return null;
            return isController(window);
        }

        internal static bool IsController(string fileName, bool game, bool coversScreen)
        {
            if (string.Equals(fileName, "Playnite.FullscreenApp.exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "Playnite.DesktopApp.exe", StringComparison.OrdinalIgnoreCase)) return true;
            // The desktop covers the screen too.
            return !CustomAppRules.IsShellProcess(fileName ?? string.Empty) && (game || coversScreen);
        }
    }
}
