using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The global profile every app inherits: what is being edited, where each
    // part comes from, and the ways back.
    internal sealed partial class ControllerSetupView
    {
        private readonly ContentControl scope = new ContentControl { Focusable = false };
        private ICollection<string> ownItems = new List<string>();
        // Redraws the origin marks after a save that keeps the page.
        private readonly List<Action> origins = new List<Action>();

        private bool Global { get { return app != null && app.Key == RemapProfile.GlobalKey; } }

        private AppChoice GlobalChoice()
        {
            return new AppChoice { Key = RemapProfile.GlobalKey, Name = LocalizationManager.Get("Loc_Global_Name") };
        }

        private void ReadOwn()
        {
            ownItems = app != null ? host.Profiles.OwnItems(EditKey) : new List<string>();
        }

        private void RefreshOrigins()
        {
            ReadOwn();
            foreach (var refresh in origins) refresh();
        }

        // After a save. The global profile belongs to no game's back-button settings.
        private void Saved(AppChoice target)
        {
            if (target.Key == RemapProfile.GlobalKey || Mouse) return;
            target.HasProfile = host.Profiles.HasProfile(target.Key);
            host.ProfileSaved(target);
        }

        private void Revert(Func<ProfileResult> change)
        {
            FlushPending();
            StopPressMode();
            applying = true;
            ProfileResult result;
            try { result = change(); }
            finally { applying = false; }
            error = result.Errors.Count > 0 ? text.ErrorList(result.Errors) : null;
            if (result.Success) Saved(app);
            picking = null;
            Reload();
            Render();
        }

        internal void ResetItem(string item)
        {
            if (app != null && !Global) Revert(() => host.Profiles.ResetToGlobal(EditKey, item));
        }

        internal void ResetApp()
        {
            if (app != null && !Global) Revert(() => host.Profiles.ResetToGlobal(EditKey));
        }

        internal void RestoreDefaults()
        {
            if (Global) Revert(() => host.Profiles.RestoreDefaults(EditKey));
        }

        private void BuildScope()
        {
            scope.Content = null;
            if (app == null || profile == null) return;
            var row = new DockPanel();
            Button button;
            if (Global)
                button = Id(SetupUi.Button(text.Get("Loc_Global_Restore"), RestoreDefaults), "restore-defaults");
            else
            {
                button = Id(SetupUi.Button(text.Get("Loc_Global_ResetApp"), ResetApp), "reset-app");
                button.IsEnabled = ownItems.Count > 0;
                var target = button;
                origins.Add(() => target.IsEnabled = ownItems.Count > 0);
            }
            button.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            var caption = SetupUi.Text(Global ? text.Get("Loc_Global_EditingGlobal")
                : text.Format("Loc_Global_EditingApp", app.Name), 12.5, Global ? "SetupWarn" : "TextSecondary",
                FontWeights.SemiBold);
            caption.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(caption);
            var card = SetupUi.Card(row, 6);
            card.Margin = new Thickness(0, 6, 0, 0);
            scope.Content = card;
        }

        private Border Mark(bool own)
        {
            var mark = new Border
            {
                Child = SetupUi.Text(text.Get(own ? "Loc_Global_ThisApp" : "Loc_Global_Badge"), 11,
                    own ? "SetupWarn" : "TextSecondary", FontWeights.SemiBold, wrap: false),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 1, 8, 2),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            mark.SetResourceReference(Border.BackgroundProperty, "SetupLine");
            return mark;
        }

        // Where one part of an app's profile comes from; null for the global profile.
        private FrameworkElement Origin(string item, string name = null)
        {
            if (app == null || Global) return null;
            var mark = new ContentControl { Focusable = false, Margin = new Thickness(0, 4, 0, 4) };
            Action fill = () =>
            {
                bool own = ownItems.Contains(item);
                var row = new WrapPanel();
                if (name != null)
                    row.Children.Add(SetupUi.At(SetupUi.Text(name, 11.5, "TextSecondary", wrap: false), 0, 0, 6));
                row.Children.Add(Mark(own));
                if (own)
                {
                    var reset = Id(SetupUi.Button(text.Get("Loc_Global_Reset"), () => ResetItem(item),
                        text.Get("Loc_Global_Reset") + (name != null ? ": " + name : string.Empty)), "reset-" + item);
                    reset.FontSize = 11.5;
                    reset.MinHeight = 24;
                    reset.Padding = new Thickness(8, 1, 8, 1);
                    row.Children.Add(reset);
                }
                mark.Content = row;
            };
            fill();
            origins.Add(fill);
            return mark;
        }

        // Inherited parts this app took away have no control of their own left.
        private IEnumerable<FrameworkElement> Removed(string prefix, Func<string, RemapProfile, string> nameOf)
        {
            if (app == null || Global) yield break;
            var items = ownItems.Where(i => i.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (items.Count == 0) yield break;
            var global = host.Profiles.Read(Mouse ? MouseLayouts.Key : RemapProfile.GlobalKey);
            foreach (var item in items)
            {
                var name = nameOf(item.Substring(prefix.Length), global);
                if (name == null) continue;
                var reset = Id(SetupUi.Button(text.Get("Loc_Global_Reset"), () => ResetItem(item),
                    text.Get("Loc_Global_Reset") + ": " + name), "reset-" + item);
                reset.Margin = new Thickness(10, 0, 0, 0);
                var line = SetupUi.Wrap(
                    SetupUi.At(SetupUi.Text(text.Format("Loc_Global_Removed", name), 12, "TextSecondary"), 0, 6),
                    reset);
                line.Margin = new Thickness(0, 6, 0, 0);
                yield return line;
            }
        }

        private IEnumerable<FrameworkElement> RemovedCombos()
        {
            return Removed("map:", (value, global) =>
            {
                var sources = value.Split('+');
                var item = ProfileMerge.MappingItem(sources);
                return sources.Length > 1 && !SetupModel.Combos(profile).Any(m => ProfileMerge.MappingItem(m.Sources) == item) &&
                       SetupModel.Combos(global).Any(m => ProfileMerge.MappingItem(m.Sources) == item)
                    ? text.ComboName(sources) : null;
            });
        }

        private IEnumerable<FrameworkElement> RemovedMenus()
        {
            return Removed("menu:", (id, global) =>
                profile.FindMenu(id) == null && global.FindMenu(id) != null ? global.FindMenu(id).Name : null);
        }
    }
}
