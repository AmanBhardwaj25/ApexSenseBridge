using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Radial menus, edited on the ring itself.
    internal sealed partial class FullSetupView
    {
        private static readonly string[] EntryColours =
        { "#3B82F6", "#8B5CF6", "#14B8A6", "#22C55E", "#F59E0B", "#F97316", "#E11D48", "#64748B" };

        private string menuId;
        // An entry is being moved round the ring.
        private bool moving;
        private int movingRing;

        internal string SelectedMenu { get { return menuId; } }
        internal bool IsMoving { get { return moving; } }

        private UIElement BuildRadial(int submenu)
        {
            var menu = profile.FindMenu(menuId) ?? profile.Menus.FirstOrDefault();
            menuId = menu != null ? menu.Id : null;
            var panel = new DockPanel();
            var tabs = new WrapPanel();
            DockPanel.SetDock(tabs, Dock.Top);
            panel.Children.Add(tabs);
            if (submenu == 0)
            {
                for (var i = 0; i < profile.Menus.Count; i++)
                {
                    var target = profile.Menus[i];
                    var tab = Chip(target.Name, target.Id == menuId);
                    tabs.Children.Add(tab);
                    Add(new Item { Id = "menu:" + target.Id, X = i * 130, Y = 0, Press = () => { menuId = target.Id; Render(); } }, tab);
                }
                var add = Chip("+ " + Get("Loc_Full_AddMenu"));
                tabs.Children.Add(add);
                Add(new Item { Id = "menu-add", X = profile.Menus.Count * 130, Y = 0, Press = AddMenu }, add);
            }
            var ring = menu != null ? RadialModel.Ring(menu, submenu) : null;
            if (ring == null)
            {
                panel.Children.Add(Line(Get("Loc_Radial_About"), BodyText, "#C7D0E6"));
                return panel;
            }

            if (submenu == 0)
            {
                var side = Column(560);
                DockPanel.SetDock(side, Dock.Right);
                panel.Children.Add(side);
                Row(side, "menu-settings", Get("Loc_Radial_TabMenu"), "\u203A", () => MenuSettings(menu.Id), 2000);
                Row(side, "menu-openers", Get("Loc_Radial_OpenedBy"), "\u203A", () => Openers(menu.Id), 2000);
                if (RadialModel.Openers(profile, menu.Id).Count == 0)
                    side.Children.Add(Line("\u26A0 " + Get("Loc_Radial_NotOpened"), SmallText, "#FCD34D"));
                var item = "menu:" + menu.Id;
                if (!global && model.Profiles.OwnItems(Key).Contains(item))
                    Row(side, "menu-reset", Get("Loc_Global_Reset"), null, () =>
                    {
                        Saved(() => model.Profiles.ResetToGlobal(Key, item));
                        Render();
                    }, 2000, Get("Loc_Global_ThisApp"));
            }

            const double shown = 720;
            var scale = shown / RadialDrawing.Size;
            var stage = new Grid { Width = shown, Height = shown, HorizontalAlignment = HorizontalAlignment.Center };
            var drawn = new Grid { Width = RadialDrawing.Size, Height = RadialDrawing.Size };
            stage.Children.Add(new Viewbox { Child = drawn });
            var targets = new Canvas { Width = shown, Height = shown };
            stage.Children.Add(targets);
            panel.Children.Add(stage);
            Action<int> draw = highlight =>
            {
                drawn.Children.Clear();
                drawn.Children.Add(RadialFrame.Build(profile, menu, submenu, highlight, text, DataFolder.Root).Menu);
            };
            draw(0);
            var layout = RadialModel.Measure(ring.Count);
            var size = layout.Bubble * RadialModel.Grow * 2 * scale;
            for (var i = 0; i < ring.Count; i++)
            {
                var index = i;
                var at = RadialDrawing.Position(layout.Ring, RadialModel.Angle(i, ring.Count));
                var target = new Border
                {
                    Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(5),
                    BorderBrush = Brushes.Transparent, Background = Brushes.Transparent
                };
                Canvas.SetLeft(target, at.X * scale - size / 2);
                Canvas.SetTop(target, at.Y * scale - size / 2);
                targets.Children.Add(target);
                Add(new Item
                {
                    Id = "entry:" + index, X = 500 + at.X * 2, Y = 100 + at.Y * 2,
                    Mark = on =>
                    {
                        target.BorderBrush = on ? SetupUi.Color(moving ? "#FF6EE7B7" : "#FFFFD54A") : Brushes.Transparent;
                        if (on) draw(index + 1);
                    },
                    Press = () => EditEntry(menu.Id, submenu, index),
                    Extra = () => RemoveEntry(submenu, index),
                    Add = () => AddEntry(submenu, index),
                    Hold = () =>
                    {
                        moving = true;
                        movingRing = submenu;
                        message = Get("Loc_Full_Moving");
                        Render();
                    }
                }, target);
            }
            return panel;
        }

        private void AddMenu()
        {
            var depth = layers.Count;
            Push(Get("Loc_Full_AddMenu"), () =>
            {
                var column = Column();
                Action<bool> add = general =>
                {
                    RadialMenu added = null;
                    Commit(p => added = RadialModel.Add(p, general, Get));
                    if (added == null) message = Get("Loc_Radial_Error_TooMany");
                    else menuId = added.Id;
                    PopTo(depth);
                };
                Row(column, "general", Get("Loc_Radial_AddGeneral"), null, () => add(true));
                Row(column, "empty", Get("Loc_Radial_AddEmpty"), null, () => add(false));
                return column;
            });
        }

        private void AddEntry(int submenu, int after)
        {
            var id = menuId;
            var added = -1;
            Commit(p =>
            {
                var menu = p.FindMenu(id);
                if (menu != null) added = RadialModel.AddEntry(menu, submenu, after);
            });
            if (added >= 0) layers[layers.Count - 1].Cursor = "entry:" + added;
            Render();
        }

        private void RemoveEntry(int submenu, int index)
        {
            var id = menuId;
            var menu = profile.FindMenu(id);
            var last = submenu != 0 && RadialModel.Ring(menu, submenu).Count == 1;
            // The last entry of a submenu takes the submenu with it.
            if (last) layers.RemoveAt(layers.Count - 1);
            Commit(p =>
            {
                var own = p.FindMenu(id);
                if (own != null) RadialModel.RemoveEntry(p, own, submenu, index);
            });
            Render();
        }

        private void MoveEntry(int by)
        {
            if (current == null || !current.Id.StartsWith("entry:", StringComparison.Ordinal)) return;
            var from = int.Parse(current.Id.Substring(6));
            var id = menuId;
            var menu = profile.FindMenu(id);
            var count = RadialModel.Ring(menu, movingRing).Count;
            var to = (from + by + count) % count;
            Commit(p =>
            {
                var own = p.FindMenu(id);
                if (own != null) RadialModel.MoveEntry(own, movingRing, from, to);
            });
            layers[layers.Count - 1].Cursor = "entry:" + to;
            message = Get("Loc_Full_Moving");
            Render();
        }

        private void ChangeEntry(string id, int submenu, int index, Action<RemapProfile, RadialItem> change)
        {
            Commit(p =>
            {
                var menu = p.FindMenu(id);
                var ring = menu != null ? RadialModel.Ring(menu, submenu) : null;
                if (ring != null && index < ring.Count) change(p, ring[index]);
            });
        }

        private void EditEntry(string id, int submenu, int index)
        {
            var depth = layers.Count;
            var ring = RadialModel.Ring(profile.FindMenu(id), submenu);
            var title = Format(submenu == 0 ? "Loc_Radial_EntryOf" : "Loc_Radial_SubEntryOf", index + 1, ring.Count);
            Push(title, () =>
            {
                var column = Column();
                var menu = profile.FindMenu(id);
                var entries = menu != null ? RadialModel.Ring(menu, submenu) : null;
                if (entries == null || index >= entries.Count) return column;
                var item = entries[index];
                var sector = RadialDrawing.Sector(profile, item, text, DataFolder.Root);
                Action<Action<RemapProfile, RadialItem>> change = edit =>
                {
                    ChangeEntry(id, submenu, index, edit);
                    Render();
                };
                if (item.IsSubmenu)
                {
                    Row(column, "open", Get("Loc_Radial_OpenSubmenu"),
                        Format("Loc_Radial_SubmenuCount", item.Items.Count), () => OpenSubmenu(depth, index));
                    Row(column, "drop", Get("Loc_Radial_RemoveSubmenu"), null,
                        () => change((p, i) => RadialModel.RemoveSubmenu(p, i)));
                }
                else
                    Row(column, "action", Get("Loc_Radial_Does"), item.Action == null || item.Action == "none"
                        ? Get("Loc_Radial_NothingAssigned") : text.ActionText(item.Action, profile),
                        () => ChooseAction(title, item.Action, true,
                            choice => ChangeEntry(id, submenu, index, (p, i) => RadialModel.SetAction(p, i, choice))));
                Row(column, "label", Get("Loc_Radial_Label"), item.Label ?? sector.Name, () =>
                    EditName(Get("Loc_Radial_Label"), item.Label, value =>
                        ChangeEntry(id, submenu, index, (p, i) => i.Label = value.Length > 0 ? value : null)));
                Row(column, "icon", Get("Loc_Radial_Icon"), IconName(item.Icon), () => ChooseIcon(id, submenu, index));
                Row(column, "colour", Get("Loc_Radial_Colour"), ColourName(EntryColours, item.Color), null).Step =
                    by => change((p, i) => i.Color = NextColour(EntryColours, i.Color, by, true));
                if (!item.IsSubmenu)
                {
                    if (submenu == 0)
                        Row(column, "submenu", Get("Loc_Radial_MakeSubmenu"), null, () =>
                        {
                            ChangeEntry(id, submenu, index, (p, i) => RadialModel.MakeSubmenu(i));
                            OpenSubmenu(depth, index);
                        });
                    var repeat = RadialModel.CanRepeat(item);
                    Row(column, "turbo", Get("Loc_Setup_Turbo"), OnOff(item.Turbo != 0),
                        () => { if (repeat) change((p, i) => i.Turbo = i.Turbo == 0 ? SetupModel.DefaultTurbo : 0); },
                        dim: !repeat);
                    Row(column, "toggle", Get("Loc_Setup_Toggle"), OnOff(item.Toggle),
                        () => { if (repeat) change((p, i) => i.Toggle = !i.Toggle); }, dim: !repeat);
                }
                return Scroller(column);
            });
        }

        // The submenu's ring takes the place of the entry's list.
        private void OpenSubmenu(int depth, int index)
        {
            layers.RemoveRange(depth, layers.Count - depth);
            Push(profile.FindMenu(menuId).Items[index].Label ?? Get("Loc_Radial_Submenu"),
                () => BuildRadial(index + 1), "Loc_Full_HintRadial");
        }

        private void EditName(string title, string value, Action<string> done)
        {
            swallowed = PadButton.A;
            entry.EditText(new TextRequest { Title = title, Text = value ?? string.Empty, MaximumLength = RadialMenu.MaximumText },
                typed =>
                {
                    if (typed != null) done(typed.Trim());
                    Render();
                });
        }

        private static string IconName(string icon)
        {
            if (string.IsNullOrEmpty(icon)) return Get("Loc_Radial_IconAuto");
            if (icon == RadialIcons.App) return Get("Loc_Radial_IconApp");
            if (icon.StartsWith(RadialIcons.FilePrefix, StringComparison.Ordinal)) return Get("Loc_Radial_IconFile");
            return RadialIcons.PathData(icon) != null ? Get("Loc_Radial_Icon_" + icon) : Get("Loc_Radial_IconAuto");
        }

        private static string ColourName(string[] colours, string colour)
        {
            var at = Array.FindIndex(colours, c => string.Equals(c, colour, StringComparison.OrdinalIgnoreCase));
            return at < 0 ? Get("Loc_Radial_ColourDefault") : Format("Loc_Radial_ColourNumber", at + 1);
        }

        private static string NextColour(string[] colours, string colour, int by, bool withDefault)
        {
            var all = (withDefault ? new string[] { null } : new string[0]).Concat(colours).ToList();
            var at = all.FindIndex(c => string.Equals(c, colour, StringComparison.OrdinalIgnoreCase));
            return all[((Math.Max(0, at) + Math.Sign(by)) % all.Count + all.Count) % all.Count];
        }

        private void ChooseIcon(string id, int submenu, int index)
        {
            var depth = layers.Count;
            Push(Get("Loc_Radial_Icon"), () =>
            {
                const int across = 8;
                var grid = new WrapPanel { Width = across * 220, HorizontalAlignment = HorizontalAlignment.Left };
                var names = new[] { string.Empty, RadialIcons.App }.Concat(RadialIcons.All.Select(i => i[0])).ToList();
                for (var i = 0; i < names.Count; i++)
                {
                    var name = names[i];
                    var content = new StackPanel();
                    var data = RadialIcons.PathData(name);
                    if (data != null)
                    {
                        var path = RadialDrawing.Icon(data, 48, Brushes.White);
                        path.HorizontalAlignment = HorizontalAlignment.Center;
                        content.Children.Add(path);
                    }
                    var label = Line(IconName(name), SmallText, "#F4F6FB");
                    label.TextAlignment = TextAlignment.Center;
                    content.Children.Add(label);
                    var cell = new Border
                    {
                        Child = content, Width = 210, MinHeight = 108, Margin = new Thickness(4), Padding = new Thickness(6),
                        CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(4),
                        BorderBrush = Brushes.Transparent, Background = SetupUi.Color("#FF172243")
                    };
                    grid.Children.Add(cell);
                    Add(new Item
                    {
                        Id = "icon:" + name, X = i % across * 100, Y = i / across * 100,
                        Press = () =>
                        {
                            ChangeEntry(id, submenu, index, (p, item) => item.Icon = name.Length > 0 ? name : null);
                            PopTo(depth);
                        }
                    }, cell);
                }
                return Scroller(grid);
            });
        }

        // ── The whole menu ──

        private void MenuSettings(string id)
        {
            var depth = layers.Count;
            Push(Get("Loc_Radial_TabMenu"), () =>
            {
                var column = Column();
                var menu = profile.FindMenu(id);
                if (menu == null) return column;
                Action<Action<RadialMenu>> change = edit =>
                {
                    Commit(p =>
                    {
                        var own = p.FindMenu(id);
                        if (own != null) edit(own);
                    });
                    Render();
                };
                Action<string, string, string, Action<int>> value = (key, label, shown, step) =>
                {
                    var row = Row(column, key, label, shown, null);
                    row.Step = step;
                    row.Press = () => step(1);
                };
                Row(column, "name", Get("Loc_Radial_Name"), menu.Name, () => EditName(Get("Loc_Radial_Name"), menu.Name,
                    typed => { if (typed.Length > 0) change(m => m.Name = typed); }));
                value("mode", Get("Loc_Radial_Mode"),
                    Get(menu.Mode == "toggle" ? "Loc_Radial_ModeToggle" : "Loc_Radial_ModeHold"),
                    by => change(m => m.Mode = m.Mode == "toggle" ? "hold" : "toggle"));
                value("stick", Get("Loc_Radial_Stick"),
                    Get(menu.Stick == "left" ? "Loc_Setup_LeftStick" : "Loc_Setup_RightStick"),
                    by => change(m => m.Stick = m.Stick == "left" ? "right" : "left"));
                value("run", Get("Loc_Radial_Run"),
                    Get(menu.Run == "button" ? "Loc_Radial_RunButton" : "Loc_Radial_RunRelease"),
                    by => change(m => m.Run = m.Run == "button" ? "release" : "button"));
                var accents = RadialDrawing.Accents.Select(a => a[1]).ToArray();
                value("accent", Get("Loc_Radial_Accent"), ColourName(accents, menu.Accent ?? accents[0]),
                    by => change(m => m.Accent = NextColour(accents, m.Accent ?? accents[0], by, false)));
                value("size", Get("Loc_Radial_Size"), menu.Size + " %",
                    by => change(m => m.Size = Math.Max(60, Math.Min(100, m.Size + by * 5))));
                value("tint", Get("Loc_Radial_Tint"), menu.Tint + " %",
                    by => change(m => m.Tint = Math.Max(0, Math.Min(80, m.Tint + by * 5))));
                value("zone", Get("Loc_Radial_Zone"), menu.Zone + " %",
                    by => change(m => m.Zone = Math.Max(10, Math.Min(90, m.Zone + by * 5))));
                value("apply", Get("Loc_Radial_ApplyButton"), text.ShortName(menu.Apply),
                    by => change(m => RadialModel.SetMenuButton(m, true, NextButton(m.Apply, by))));
                value("back", Get("Loc_Radial_BackButton"), text.ShortName(menu.Back),
                    by => change(m => RadialModel.SetMenuButton(m, false, NextButton(m.Back, by))));
                value("close", Get("Loc_Radial_CloseAfter"), OnOff(menu.Close), by => change(m => m.Close = !m.Close));
                value("keep", Get("Loc_Radial_Keep"), OnOff(menu.Keep), by => change(m => m.Keep = !m.Keep));
                value("subopen", Get("Loc_Radial_SubOpen"),
                    Get(menu.SubOpen == "delay" ? "Loc_Radial_SubOpenDelay" : "Loc_Radial_SubOpenButton"),
                    by => change(m => m.SubOpen = m.SubOpen == "delay" ? "button" : "delay"));
                if (menu.SubOpen == "delay")
                    value("subdelay", Get("Loc_Radial_SubDelay"), menu.SubDelay + " ms",
                        by => change(m => m.SubDelay = Math.Max(0, Math.Min(2000, m.SubDelay + by * 50))));
                Row(column, "duplicate", Get("Loc_Full_Duplicate"), null, () =>
                {
                    RadialMenu copy = null;
                    Commit(p => copy = RadialModel.Duplicate(p, id));
                    if (copy == null) message = Get("Loc_Radial_Error_TooMany");
                    else menuId = copy.Id;
                    PopTo(depth);
                });
                Row(column, "delete", Get("Loc_Full_DeleteMenu"), null, () => Confirm(Get("Loc_Full_DeleteMenu"), () =>
                {
                    Commit(p => RadialModel.Delete(p, id));
                    menuId = null;
                }, depth));
                return Scroller(column);
            }, "Loc_Full_HintValues");
        }

        private string NextButton(string from, int by)
        {
            var buttons = SetupModel.Controls.Where(c => c != ModeButton).ToList();
            var at = buttons.IndexOf(from);
            return buttons[((at + Math.Sign(by)) % buttons.Count + buttons.Count) % buttons.Count];
        }

        private void Openers(string id)
        {
            var depth = layers.Count;
            Action<IList<string>> opener = sources => ChoosePress(id, sources, depth + 1);
            Push(Get("Loc_Radial_OpenedBy"), () =>
            {
                var column = Column();
                var openers = RadialModel.Openers(profile, id);
                for (var i = 0; i < openers.Count; i++)
                {
                    var sources = openers[i].Sources.ToList();
                    var activator = openers[i].Activator;
                    Action remove = () =>
                    {
                        Commit(p => SetupModel.Clear(p, sources, activator));
                        Render();
                    };
                    Row(column, "opener:" + i, text.ComboName(sources) + ", " + text.ActivatorName(activator),
                        "X " + Get("Loc_Full_Clear"), remove).Extra = remove;
                }
                Row(column, "record", Get("Loc_Full_Record"), null,
                    () => StartRecording(Recording.Buttons, chosen =>
                    {
                        var picked = new List<string>();
                        var refused = false;
                        foreach (var source in chosen.Where(SetupModel.Controls.Contains))
                            refused |= !SetupModel.ToggleComboButton(picked, source, ModeButton);
                        if (refused || picked.Count == 0)
                        {
                            message = Get("Loc_Full_ComboRefused");
                            Render();
                        }
                        else opener(picked);
                    }));
                Row(column, "choose", Get("Loc_Full_ChooseOnPicture"), null, () => ChooseButtons(1, opener));
                return Scroller(column);
            }, "Loc_Full_HintList");
        }

        private void ChoosePress(string id, IList<string> sources, int depth)
        {
            var name = sources.Count == 1 ? text.SourceName(sources[0]) : text.ComboName(sources);
            Push(name, () =>
            {
                var column = Column();
                // The mode button's own tap cannot open a menu.
                var allowed = sources.Count == 1 && sources[0] == ModeButton
                    ? new string[0] : SetupModel.Activators(sources, ModeButton).ToArray();
                if (allowed.Length == 0)
                    column.Children.Add(Line(Get("Loc_Radial_Error_ModeButton"), BodyText, "#FCD34D"));
                foreach (var value in allowed)
                {
                    var activator = value;
                    var existing = SetupModel.Find(profile, sources, activator);
                    Row(column, "press:" + activator, text.ActivatorName(activator),
                        existing != null ? Format("Loc_Radial_Replaces", text.ActionText(existing.Action, profile)) : null,
                        () =>
                        {
                            Commit(p => RadialModel.SetOpener(p, id, sources, activator, ModeButton));
                            PopTo(depth);
                        });
                }
                return column;
            });
        }
    }
}
