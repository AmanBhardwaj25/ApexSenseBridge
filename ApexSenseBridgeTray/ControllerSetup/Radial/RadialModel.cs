using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Edits of radial menus as the editor makes them. Nothing here saves.
    internal static class RadialModel
    {
        internal const string MenuAction = "menu:";

        private static string NewId(string prefix)
        {
            return prefix + Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        // ── Menus ──

        // A menu to start from. get looks up a language key. Null when the profile is full.
        internal static RadialMenu Add(RemapProfile profile, bool general, Func<string, string> get)
        {
            if (profile.Menus.Count >= RadialMenu.MaximumMenus) return null;
            var menu = new RadialMenu
            {
                Id = NewId("m"),
                Name = UniqueName(profile, get(general ? "Loc_Radial_General" : "Loc_Radial_NewName"))
            };
            profile.Menus.Add(menu);
            if (!general)
            {
                for (int i = 0; i < 4; i++) menu.Items.Add(new RadialItem());
                return menu;
            }
            GlobalDefaults.AddGeneral(profile, menu, get, command => NewId("a"));
            return menu;
        }

        private static string UniqueName(RemapProfile profile, string name)
        {
            var result = Short(name);
            for (int i = 2; profile.Menus.Any(m => m.Name == result); i++) result = Short(name) + " " + i;
            return result;
        }

        private static string Short(string name)
        {
            const int limit = RadialMenu.MaximumText - 4;
            name = name ?? string.Empty;
            return name.Length > limit ? name.Substring(0, limit) : name;
        }

        internal static RadialMenu Duplicate(RemapProfile profile, string id)
        {
            var menu = profile.FindMenu(id);
            return menu != null ? Copy(profile, menu, profile) : null;
        }

        // Copies a menu, with the Tray actions its entries run, into a profile.
        // Null when that profile is full.
        internal static RadialMenu Copy(RemapProfile from, RadialMenu menu, RemapProfile to)
        {
            if (to.Menus.Count >= RadialMenu.MaximumMenus) return null;
            var holder = new RemapProfile();
            holder.Menus.Add(menu);
            var copy = holder.Clone().Menus[0];
            if (to.FindMenu(copy.Id) != null) copy.Id = NewId("m");
            copy.Name = UniqueName(to, copy.Name);
            var probe = new RemapProfile();
            probe.Menus.Add(copy);
            foreach (var item in probe.MenuEntries())
            {
                TrayAction tray;
                if (item.Action == null || !item.Action.StartsWith("run:", StringComparison.Ordinal) ||
                    !from.Actions.TryGetValue(item.Action.Substring(4), out tray) || tray == null) continue;
                var id = NewId("a");
                to.Actions[id] = tray;
                item.Action = "run:" + id;
            }
            to.Menus.Add(copy);
            return copy;
        }

        // The mappings that open the menu go with it.
        internal static void Delete(RemapProfile profile, string id)
        {
            profile.Menus.RemoveAll(m => m != null && m.Id == id);
            profile.Mappings.RemoveAll(m => m != null && m.Action == MenuAction + id);
            SetupModel.CollectActions(profile);
        }

        internal static List<RemapMapping> Openers(RemapProfile profile, string id)
        {
            return profile.Mappings.Where(m => m != null && m.Action == MenuAction + id).ToList();
        }

        // Replaces whatever that press did.
        internal static void SetOpener(RemapProfile profile, string id, IList<string> sources, string activator,
            string modeButton)
        {
            SetupModel.SetAction(profile, sources, activator, ActionChoice.Of(MenuAction + id), modeButton);
        }

        // The button that applies or goes back. Taking the other one's place swaps them.
        internal static void SetMenuButton(RadialMenu menu, bool apply, string button)
        {
            if (apply)
            {
                if (button == menu.Back) menu.Back = menu.Apply;
                menu.Apply = button;
            }
            else
            {
                if (button == menu.Apply) menu.Apply = menu.Back;
                menu.Back = button;
            }
        }

        // Turbo and toggle of an entry.
        internal static bool CanRepeat(RadialItem item)
        {
            return item.Action != null && item.Action != "none" && ProfileText.Repeats(item.Action);
        }

        // ── Entries ──

        // The main ring (submenu 0) or the ring of an entry's submenu; null when it has none.
        internal static List<RadialItem> Ring(RadialMenu menu, int submenu)
        {
            if (submenu == 0) return menu.Items;
            return submenu > 0 && submenu <= menu.Items.Count && menu.Items[submenu - 1].IsSubmenu
                ? menu.Items[submenu - 1].Items : null;
        }

        // The new entry's index, or -1 when the ring is full.
        internal static int AddEntry(RadialMenu menu, int submenu, int after)
        {
            var ring = Ring(menu, submenu);
            if (ring == null || ring.Count >= (submenu == 0 ? RadialMenu.MaximumItems : RadialMenu.MaximumSubItems))
                return -1;
            int index = Math.Max(0, Math.Min(ring.Count, after + 1));
            ring.Insert(index, new RadialItem());
            return index;
        }

        // A menu keeps 3 entries. The last entry of a submenu takes the submenu with it.
        internal static bool RemoveEntry(RemapProfile profile, RadialMenu menu, int submenu, int index)
        {
            var ring = Ring(menu, submenu);
            if (ring == null || index < 0 || index >= ring.Count ||
                (submenu == 0 && ring.Count <= RadialMenu.MinimumItems)) return false;
            ring.RemoveAt(index);
            SetupModel.CollectActions(profile);
            return true;
        }

        internal static bool MoveEntry(RadialMenu menu, int submenu, int from, int to)
        {
            var ring = Ring(menu, submenu);
            if (ring == null || from < 0 || from >= ring.Count || to < 0 || to >= ring.Count || from == to) return false;
            var item = ring[from];
            ring.RemoveAt(from);
            ring.Insert(to, item);
            return true;
        }

        // The entry's own action becomes the first entry of its submenu.
        internal static void MakeSubmenu(RadialItem item)
        {
            if (item.IsSubmenu) return;
            item.Items.Add(new RadialItem { Action = item.Action ?? "none", Turbo = item.Turbo, Toggle = item.Toggle });
            item.Action = "none";
            item.Turbo = 0;
            item.Toggle = false;
        }

        internal static void RemoveSubmenu(RemapProfile profile, RadialItem item)
        {
            item.Items.Clear();
            SetupModel.CollectActions(profile);
        }

        internal static void SetAction(RemapProfile profile, RadialItem item, ActionChoice choice)
        {
            if (choice.Tray != null)
            {
                var id = NewId("a");
                profile.Actions[id] = choice.Tray;
                item.Action = "run:" + id;
            }
            else item.Action = choice.Action;
            if (item.Action == "none" || !ProfileText.Repeats(item.Action))
            {
                item.Turbo = 0;
                item.Toggle = false;
            }
            // Only once the entry is in the profile; a new one is not yet.
            if (profile.MenuEntries().Contains(item)) SetupModel.CollectActions(profile);
        }

        // ── Geometry, in the units of the preview the look was chosen from ──

        internal const double Radius = 214;
        internal const double Grow = 1.28;

        internal struct Layout
        {
            // Radii of a bubble, of the circle the bubbles sit on and of the centre disc.
            internal double Bubble, Ring, Disc;
        }

        internal static Layout Measure(int count)
        {
            var bubble = Math.Min(Radius * 0.17, 36);
            bubble = Math.Min(bubble, 2 * Math.PI * (Radius - bubble * 1.3) / Math.Max(1, count) * 0.41);
            var ring = Radius - bubble * 1.3;
            return new Layout { Bubble = bubble, Ring = ring, Disc = Math.Min(ring - bubble - 20, Radius * 0.52) };
        }

        // Radians clockwise from the top.
        internal static double Angle(int index, int count) { return index * 2 * Math.PI / count; }

        // The sector a point lies in, seen from the centre; y grows downwards.
        internal static int SectorAt(double dx, double dy, int count)
        {
            var angle = (Math.Atan2(dx, -dy) + 2 * Math.PI) % (2 * Math.PI);
            return (int)Math.Round(angle / (2 * Math.PI / count)) % count;
        }

        // Device pixels per drawing unit on a monitor of this size: at full size the
        // menu takes 70% of the height, and it never leaves a narrow screen.
        internal static double Unit(double width, double height, int size)
        {
            var diameter = Math.Min(height * 0.70, width * 0.92) * size / 100.0;
            return diameter / (2 * Radius);
        }

        // The chosen display if it is still there, else the one of the app in front.
        internal static string ChooseMonitor(IList<string> present, string wanted, string foreground)
        {
            return !string.IsNullOrEmpty(wanted) && present.Contains(wanted) ? wanted : foreground;
        }

        // The mark of a button as the current controller type prints it.
        internal static string Glyph(string source, string controllerType, SetupText text)
        {
            if (controllerType != ControllerTypes.Xbox)
            {
                if (source == "Cross") return "\u2715";
                if (source == "Circle") return "\u25CB";
                if (source == "Square") return "\u25A1";
                if (source == "Triangle") return "\u25B3";
                if (source == "L1" || source == "R1" || source == "L2" || source == "R2") return source;
            }
            return text.ShortName(source);
        }
    }
}
