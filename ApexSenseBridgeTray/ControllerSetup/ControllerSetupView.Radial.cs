using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The Radial menu page: the menus, a live preview and what the selection does.
    internal sealed partial class ControllerSetupView
    {
        private static readonly string[] EntryColours =
        { "#3B82F6", "#8B5CF6", "#14B8A6", "#22C55E", "#F59E0B", "#F97316", "#E11D48", "#64748B" };

        private string menuId;
        // The main entry whose submenu is shown (from 1), or 0.
        private int menuSubmenu;
        private int menuEntry;
        private bool menuTab;
        // "add" or "delete" while that asks its question.
        private string menuAsk;
        private string menuNotice;
        private string openerA, openerB, openerPress = "single";
        private Grid menuPreview;

        // Opens the icon picker; replaced in tests.
        internal Func<IconPickerWindow, bool> ShowIconPicker = picker => picker.ShowDialog() == true;

        internal string SelectedMenu { get { return menuId; } }
        internal int SelectedEntry { get { return menuEntry; } }
        internal int OpenSubmenuIndex { get { return menuSubmenu; } }

        private RadialMenu CurrentMenu()
        {
            var menu = profile.FindMenu(menuId) ?? profile.Menus.FirstOrDefault();
            if (menu == null) return null;
            if (menu.Id != menuId)
            {
                menuId = menu.Id;
                menuSubmenu = 0;
                menuEntry = 0;
            }
            // An undo may have taken the selection away.
            if (RadialModel.Ring(menu, menuSubmenu) == null) menuSubmenu = 0;
            var ring = RadialModel.Ring(menu, menuSubmenu);
            menuEntry = Math.Max(0, Math.Min(menuEntry, ring.Count - 1));
            return menu;
        }

        private void ResetMenuPage()
        {
            menuSubmenu = 0;
            menuEntry = 0;
            menuAsk = null;
            menuNotice = null;
            openerA = openerB = null;
            openerPress = "single";
        }

        private bool BackInMenu()
        {
            if (section != Section.Radial) return false;
            if (menuAsk != null) { menuAsk = null; Render(); return true; }
            if (menuSubmenu == 0) return false;
            CloseSubmenu();
            return true;
        }

        internal void SelectMenu(string id)
        {
            FlushPending();
            menuId = id;
            ResetMenuPage();
            error = null;
            Render();
        }

        internal void SelectEntry(int index)
        {
            FlushPending();
            menuEntry = index;
            menuTab = false;
            error = null;
            menuNotice = null;
            Render();
        }

        internal void OpenSubmenu()
        {
            var menu = CurrentMenu();
            if (menu == null || menuSubmenu != 0 || !menu.Items[menuEntry].IsSubmenu) return;
            menuSubmenu = menuEntry + 1;
            menuEntry = 0;
            menuTab = false;
            Render();
        }

        internal void CloseSubmenu()
        {
            if (menuSubmenu == 0) return;
            menuEntry = menuSubmenu - 1;
            menuSubmenu = 0;
            Render();
        }

        // Saves a change of the shown menu and rebuilds the page.
        private bool ChangeMenu(Action<RemapProfile, RadialMenu> change)
        {
            var id = menuId;
            var ok = Commit(p =>
            {
                var menu = p.FindMenu(id);
                if (menu != null) change(p, menu);
            });
            Reload();
            Render();
            return ok;
        }

        private void ChangeEntry(Action<RemapProfile, RadialItem> change)
        {
            int submenu = menuSubmenu, index = menuEntry;
            ChangeMenu((p, menu) =>
            {
                var ring = RadialModel.Ring(menu, submenu);
                if (ring != null && index < ring.Count) change(p, ring[index]);
            });
        }

        // For values that change while typing or sliding: saved once they rest.
        private void DraftMenu(Action<RadialMenu> change)
        {
            var id = menuId;
            Draft(p =>
            {
                var menu = p.FindMenu(id);
                if (menu != null) change(menu);
            });
            DrawMenuPreview();
        }

        internal void AddMenu(bool general)
        {
            RadialMenu added = null;
            Commit(p => added = RadialModel.Add(p, general, text.Get));
            Added(added);
        }

        private void Added(RadialMenu menu)
        {
            menuAsk = null;
            Reload();
            ResetMenuPage();
            if (menu == null) error = text.Get("Loc_Radial_Error_TooMany");
            else
            {
                menuId = menu.Id;
                menuTab = true;
            }
            Render();
        }

        internal void DuplicateMenu()
        {
            var id = menuId;
            RadialMenu copy = null;
            Commit(p => copy = RadialModel.Duplicate(p, id));
            Added(copy);
        }

        internal void DeleteMenu(bool confirmed)
        {
            if (!confirmed && RadialModel.Openers(profile, menuId).Count > 0)
            {
                menuAsk = "delete";
                Render();
                return;
            }
            var id = menuId;
            Commit(p => RadialModel.Delete(p, id));
            Reload();
            ResetMenuPage();
            menuId = null;
            Render();
        }

        internal bool CopyMenu(AppChoice target)
        {
            FlushPending();
            var menu = CurrentMenu();
            if (menu == null || target == null) return false;
            var next = host.Profiles.Read(target.Key);
            if (target.Key != RemapProfile.GlobalKey && !host.Profiles.HasProfile(target.Key)) next.Name = target.Name;
            if (RadialModel.Copy(profile, menu, next) == null)
            {
                error = text.Get("Loc_Radial_Error_TooMany");
                Render();
                return false;
            }
            applying = true;
            ProfileResult result;
            try { result = host.Profiles.Apply(target.Key, next); }
            finally { applying = false; }
            error = result.Errors.Count > 0 ? text.ErrorList(result.Errors) : null;
            if (result.Success)
            {
                Saved(target);
                ReadOwn();
                menuNotice = text.Format("Loc_Radial_Copied", target.Name);
            }
            Render();
            return result.Success;
        }

        internal void AddEntry()
        {
            int submenu = menuSubmenu, after = menuEntry, added = -1;
            var id = menuId;
            Commit(p =>
            {
                var menu = p.FindMenu(id);
                if (menu != null) added = RadialModel.AddEntry(menu, submenu, after);
            });
            Reload();
            if (added >= 0) menuEntry = added;
            menuTab = false;
            Render();
        }

        internal void RemoveEntry()
        {
            int submenu = menuSubmenu, index = menuEntry;
            var menu = CurrentMenu();
            var last = submenu != 0 && RadialModel.Ring(menu, submenu).Count == 1;
            if (last) CloseSubmenu();
            ChangeMenu((p, m) => RadialModel.RemoveEntry(p, m, submenu, index));
        }

        // The entry keeps the selection.
        internal void MoveEntry(int from, int to)
        {
            var menu = CurrentMenu();
            if (menu == null) return;
            var ring = RadialModel.Ring(menu, menuSubmenu);
            to = (to % ring.Count + ring.Count) % ring.Count;
            if (from == to) return;
            var submenu = menuSubmenu;
            menuEntry = to;
            ChangeMenu((p, m) => RadialModel.MoveEntry(m, submenu, from, to));
        }

        // ── Page ──

        private void BuildRadial()
        {
            var menu = CurrentMenu();
            if (menu == null) { BuildNoMenus(); return; }

            var dock = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
            var head = SetupUi.Stack(MenuBar(menu), MenuQuestion(menu), Origin("menu:" + menu.Id, menu.Name));
            foreach (var removed in RemovedMenus()) head.Children.Add(removed);
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            var tools = EntryBar(menu);
            DockPanel.SetDock(tools, Dock.Bottom);
            dock.Children.Add(tools);

            menuPreview = new Grid { Width = RadialDrawing.Size, Height = RadialDrawing.Size };
            var box = new Viewbox { Child = menuPreview, Margin = new Thickness(4), MaxHeight = 520 };
            var stageBack = new Border { Child = box, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 6, 0, 6) };
            stageBack.Background = SetupUi.Color("#33000000");
            dock.Children.Add(stageBack);
            page.Content = dock;
            DrawMenuPreview();
            side.Content = MenuSide(menu);
        }

        private void BuildNoMenus()
        {
            var general = Id(SetupUi.Button(text.Get("Loc_Radial_AddGeneral"), () => AddMenu(true)), "menu-add-general");
            SetupUi.Primary(general, true);
            general.Margin = new Thickness(0, 0, 8, 8);
            var empty = Id(SetupUi.Button(text.Get("Loc_Radial_AddEmpty"), () => AddMenu(false)), "menu-add-empty");
            empty.Margin = new Thickness(0, 0, 8, 8);
            var about = SetupUi.Text(text.Get("Loc_Radial_About"), 13, "TextSecondary");
            about.Margin = new Thickness(0, 6, 0, 12);
            var panel = SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_Section_Radial"), 18, weight: FontWeights.SemiBold),
                about, SetupUi.Wrap(general, empty), ErrorText());
            foreach (var removed in RemovedMenus()) panel.Children.Add(removed);
            panel.MaxWidth = 620;
            panel.HorizontalAlignment = HorizontalAlignment.Left;
            page.Content = SetupUi.Scroll(panel);
            side.Content = null;
        }

        private static T Gap<T>(T element) where T : FrameworkElement
        {
            element.Margin = new Thickness(0, 0, 6, 6);
            return element;
        }

        private FrameworkElement MenuBar(RadialMenu menu)
        {
            var options = profile.Menus.Select(m => new Option { Value = m.Id, Label = m.Name }).ToList();
            var choose = Id(Combo(options, menu.Id, text.Get("Loc_Radial_Menu"), SelectMenu), "menu-choose");
            choose.Width = 190;
            var frame = SetupUi.Frame(choose);
            frame.Margin = new Thickness(-2, -2, 4, 4);

            var add = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_Add"), () => Ask("add")), "menu-add"));
            var duplicate = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_Duplicate"), DuplicateMenu), "menu-duplicate"));
            var delete = Gap(Id(SetupUi.Button(text.Get("Loc_Setup_Delete"), () => DeleteMenu(false),
                text.Get("Loc_Setup_Delete") + ": " + menu.Name), "menu-delete"));
            var copy = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_CopyTo"), () => Ask("copy")), "menu-copy"));
            copy.IsEnabled = apps.Count > 1;
            return SetupUi.Wrap(frame, add, duplicate, delete, copy);
        }

        private void Ask(string question)
        {
            menuAsk = menuAsk == question ? null : question;
            menuNotice = null;
            Render();
        }

        // What Add, Delete and Copy ask before they act.
        private FrameworkElement MenuQuestion(RadialMenu menu)
        {
            var panel = new StackPanel();
            if (menuAsk == "add")
            {
                var general = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_AddGeneral"), () => AddMenu(true)),
                    "menu-add-general"));
                var empty = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_AddEmpty"), () => AddMenu(false)),
                    "menu-add-empty"));
                panel.Children.Add(SetupUi.Wrap(general, empty));
            }
            else if (menuAsk == "delete")
            {
                var openers = RadialModel.Openers(profile, menu.Id)
                    .Select(m => text.ComboName(m.Sources) + ", " + text.ActivatorName(m.Activator)).ToArray();
                panel.Children.Add(SetupUi.Text(text.Format("Loc_Radial_DeleteOpened", string.Join("; ", openers)),
                    12.5, "SetupWarn"));
                var yes = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_DeleteBoth"), () => DeleteMenu(true)),
                    "menu-delete-yes"));
                var no = Gap(Id(SetupUi.Button(text.Get("Loc_Cancel"), () => Ask("delete")), "menu-delete-no"));
                panel.Children.Add(SetupUi.At(SetupUi.Wrap(yes, no), 0, 4));
            }
            else if (menuAsk == "copy")
            {
                var options = new[] { new Option { Value = null, Label = text.Get("Loc_Radial_ChooseApp") } }
                    .Concat(SetupModel.FilterApps(apps, null).Where(a => a.Key != app.Key)
                        .Select(a => new Option { Value = a.Key, Label = a.Name })).ToList();
                var target = Id(Combo(options, null, text.Get("Loc_Radial_CopyTo"), key =>
                {
                    if (key == null) return;
                    menuAsk = null;
                    CopyMenu(apps.FirstOrDefault(a => a.Key == key));
                }), "menu-copy-app");
                target.Width = 260;
                var frame = SetupUi.Frame(target);
                frame.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(frame);
                panel.Children.Add(SetupUi.Text(text.Get("Loc_Radial_CopyNote"), 11.5, "TextSecondary"));
            }
            if (menuNotice != null) panel.Children.Add(SetupUi.Text(menuNotice, 12, "SetupOk"));
            var problem = ErrorText();
            if (problem != null) panel.Children.Add(problem);
            return panel;
        }

        private FrameworkElement EntryBar(RadialMenu menu)
        {
            var ring = RadialModel.Ring(menu, menuSubmenu);
            var earlier = Gap(Id(SetupUi.Button("\u21B6 " + text.Get("Loc_Radial_MoveBack"),
                () => MoveEntry(menuEntry, menuEntry - 1)), "entry-earlier"));
            var later = Gap(Id(SetupUi.Button("\u21B7 " + text.Get("Loc_Radial_MoveOn"),
                () => MoveEntry(menuEntry, menuEntry + 1)), "entry-later"));
            var add = Gap(Id(SetupUi.Button("+ " + text.Get("Loc_Radial_AddEntry"), AddEntry), "entry-add"));
            add.IsEnabled = ring.Count < (menuSubmenu == 0 ? RadialMenu.MaximumItems : RadialMenu.MaximumSubItems);
            var remove = Gap(Id(SetupUi.Button("\u2212 " + text.Get("Loc_Radial_RemoveEntry"), RemoveEntry),
                "entry-remove"));
            remove.IsEnabled = menuSubmenu != 0 || ring.Count > RadialMenu.MinimumItems;
            Button submenu = null;
            if (menuSubmenu != 0)
                submenu = Gap(Id(SetupUi.Button("\u2190 " + text.Get("Loc_Radial_MainRing"), CloseSubmenu), "submenu-close"));
            else if (menu.Items[menuEntry].IsSubmenu)
                submenu = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_OpenSubmenu") + " \u2192", OpenSubmenu), "submenu-open"));
            var show = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_Show"), ShowOnScreen), "menu-show"));
            SetupUi.Primary(show, true);
            var hint = SetupUi.Text(text.Get("Loc_Radial_ReorderHint"), 11.5, "TextSecondary");
            var panel = SetupUi.Stack(SetupUi.Wrap(earlier, later, add, remove, submenu, show), hint);
            return panel;
        }

        internal void ShowOnScreen()
        {
            FlushPending();
            var menu = CurrentMenu();
            if (menu == null) return;
            menuNotice = text.Get(host.PreviewMenu(profile, menu, text) ? "Loc_Radial_Showing" : "Loc_Radial_CannotShow");
            Render();
        }

        // ── Preview ──

        private void DrawMenuPreview()
        {
            if (section != Section.Radial || menuPreview == null) return;
            var menu = profile.FindMenu(menuId);
            if (menu == null) return;
            var ring = RadialModel.Ring(menu, menuSubmenu);
            if (ring == null) return;
            var frame = RadialFrame.Build(profile, menu, menuSubmenu, menuEntry + 1, text, DataFolder.Root);
            // Only the drawing is replaced, so the focused sector stays focused.
            if (menuPreview.Children.Count > 0 && menuPreview.Children[0] is Canvas &&
                menuPreview.Children.Count == 2 && ((Canvas)menuPreview.Children[1]).Children.Count >= ring.Count)
            {
                menuPreview.Children.RemoveAt(0);
                menuPreview.Children.Insert(0, frame.Menu);
                return;
            }
            menuPreview.Children.Clear();
            menuPreview.Children.Add(frame.Menu);
            menuPreview.Children.Add(HitTargets(ring, frame.Sectors));
        }

        // Buttons over the drawn sectors: select, drag to reorder, Ctrl+arrows.
        private Canvas HitTargets(IList<RadialItem> ring, IList<RadialSector> sectors)
        {
            var canvas = new Canvas { Width = RadialDrawing.Size, Height = RadialDrawing.Size };
            var layout = RadialModel.Measure(ring.Count);
            var radius = layout.Bubble * RadialModel.Grow + 3;
            for (int i = 0; i < ring.Count; i++)
            {
                int index = i;
                var at = RadialDrawing.Position(layout.Ring, RadialModel.Angle(i, ring.Count));
                var name = (i + 1).ToString(CultureInfo.CurrentCulture) + ": " + sectors[i].Name +
                           (sectors[i].Submenu ? ", " + text.Get("Loc_Radial_Submenu") : string.Empty);
                var button = Id(new Button { Width = radius * 2, Height = radius * 2, ToolTip = name }, "sector-" + i);
                button.SetResourceReference(FrameworkElement.StyleProperty, "SetupRadialHit");
                AutomationProperties.SetName(button, name);
                AutomationProperties.SetItemStatus(button, i == menuEntry ? "selected" : string.Empty);
                Point? start = null;
                bool dragged = false;
                button.PreviewMouseLeftButtonDown += (s, e) => { start = e.GetPosition(canvas); dragged = false; };
                button.PreviewMouseMove += (s, e) =>
                {
                    if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                    if ((e.GetPosition(canvas) - start.Value).Length > 10) dragged = true;
                    if (dragged) button.Cursor = Cursors.SizeAll;
                };
                button.PreviewMouseLeftButtonUp += (s, e) =>
                {
                    if (!dragged) return;
                    var to = e.GetPosition(canvas);
                    e.Handled = true;
                    button.ReleaseMouseCapture();
                    start = null;
                    MoveEntry(index, RadialModel.SectorAt(to.X - RadialDrawing.Middle, to.Y - RadialDrawing.Middle, ring.Count));
                };
                button.Click += (s, e) => { if (!dragged) SelectEntry(index); };
                button.MouseDoubleClick += (s, e) => OpenSubmenu();
                button.PreviewKeyDown += (s, e) =>
                {
                    if (Keyboard.Modifiers != ModifierKeys.Control ||
                        (e.Key != Key.Left && e.Key != Key.Right)) return;
                    e.Handled = true;
                    menuEntry = index;
                    MoveEntry(index, index + (e.Key == Key.Right ? 1 : -1));
                    var moved = Descendants<Button>(menuPreview)
                        .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "sector-" + menuEntry);
                    if (moved != null) moved.Focus();
                };
                Canvas.SetLeft(button, at.X - radius);
                Canvas.SetTop(button, at.Y - radius);
                canvas.Children.Add(button);
            }
            return canvas;
        }

        // ── Side panel ──

        private FrameworkElement MenuSide(RadialMenu menu)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            var tabs = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            foreach (var value in new[] { false, true })
            {
                var whole = value;
                var label = text.Get(whole ? "Loc_Radial_TabMenu" : "Loc_Radial_TabEntry");
                var tab = Id(SetupUi.Button(label, () => { FlushPending(); menuTab = whole; Render(); }),
                    whole ? "tab-menu" : "tab-entry");
                tab.Margin = new Thickness(0, 0, 4, 8);
                SetupUi.Selected(tab, whole == menuTab);
                tabs.Children.Add(tab);
            }
            panel.Children.Add(tabs);
            if (menuTab) MenuSettings(panel, menu);
            else EntrySettings(panel, menu);
            return SetupUi.Scroll(panel);
        }

        private static TextBlock Heading(string value)
        {
            var block = SetupUi.Text(value, 11.5, "TextSecondary", FontWeights.SemiBold);
            block.Margin = new Thickness(0, 10, 0, 4);
            return block;
        }

        // A name or label: the preview follows each letter, the save waits for a pause.
        private TextBox NameBox(string value, string name, string id, Action<string> change)
        {
            var box = Id(SetupUi.Box(value, name), id);
            box.MaxLength = RadialMenu.MaximumText;
            box.TextChanged += (s, e) => change(box.Text);
            box.LostKeyboardFocus += (s, e) => FlushPending();
            return box;
        }

        private void EntrySettings(Panel panel, RadialMenu menu)
        {
            var ring = RadialModel.Ring(menu, menuSubmenu);
            var item = ring[menuEntry];
            int submenu = menuSubmenu, index = menuEntry;
            panel.Children.Add(SetupUi.Text(text.Format(submenu == 0 ? "Loc_Radial_EntryOf" : "Loc_Radial_SubEntryOf",
                index + 1, ring.Count), 16, weight: FontWeights.SemiBold));

            panel.Children.Add(Heading(text.Get("Loc_Radial_Label")));
            var id = menuId;
            panel.Children.Add(NameBox(item.Label, text.Get("Loc_Radial_Label"), "entry-label", value =>
            {
                Draft(p =>
                {
                    var own = p.FindMenu(id);
                    var entries = own != null ? RadialModel.Ring(own, submenu) : null;
                    if (entries != null && index < entries.Count) entries[index].Label = value.Length > 0 ? value : null;
                });
                DrawMenuPreview();
            }));
            panel.Children.Add(SetupUi.Text(text.Get("Loc_Radial_LabelHint"), 11, "TextSecondary"));

            panel.Children.Add(Heading(text.Get("Loc_Radial_Icon")));
            var sector = RadialDrawing.Sector(profile, item, text, DataFolder.Root);
            FrameworkElement picture;
            if (sector.Image != null) picture = new Image { Source = sector.Image, Width = 24, Height = 24 };
            else
            {
                var path = RadialDrawing.Icon(sector.Icon, 24, Brushes.White);
                picture = path;
            }
            var iconRow = new StackPanel { Orientation = Orientation.Horizontal };
            iconRow.Children.Add(picture);
            iconRow.Children.Add(SetupUi.At(SetupUi.Text(IconName(item.Icon), 12.5), 10, 0));
            var icon = Id(SetupUi.Button(iconRow, ChooseIcon,
                text.Get("Loc_Radial_Icon") + ": " + IconName(item.Icon)), "entry-icon");
            icon.HorizontalContentAlignment = HorizontalAlignment.Left;
            icon.MinHeight = 40;
            panel.Children.Add(icon);

            panel.Children.Add(Heading(text.Get("Loc_Radial_Colour")));
            panel.Children.Add(Swatches("colour", new[] { (string)null }.Concat(EntryColours), item.Color,
                value => ChangeEntry((p, i) => i.Color = value)));

            if (item.IsSubmenu)
            {
                var card = SetupUi.Card(SetupUi.Text(text.Format("Loc_Radial_SubmenuCount", item.Items.Count), 14,
                    weight: FontWeights.SemiBold), 10);
                card.Margin = new Thickness(0, 12, 0, 8);
                panel.Children.Add(card);
                var open = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_OpenSubmenu"), OpenSubmenu), "entry-open"));
                SetupUi.Primary(open, true);
                var drop = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_RemoveSubmenu"),
                    () => ChangeEntry((p, i) => RadialModel.RemoveSubmenu(p, i))), "entry-drop-submenu"));
                panel.Children.Add(SetupUi.Wrap(open, drop));
                return;
            }

            var does = item.Action == null || item.Action == "none"
                ? text.Get("Loc_Radial_NothingAssigned") : text.ActionText(item.Action, profile);
            var assigned = SetupUi.Card(SetupUi.Stack(SetupUi.Text(text.Get("Loc_Radial_Does"), 11.5, "TextSecondary"),
                SetupUi.Text(does, 15, weight: FontWeights.SemiBold)), 10);
            assigned.Margin = new Thickness(0, 12, 0, 8);
            panel.Children.Add(assigned);
            var change = Gap(Id(SetupUi.Button(text.Get("Loc_Setup_Change"), ChangeEntryAction), "entry-change"));
            SetupUi.Primary(change, true);
            Button make = null;
            if (submenu == 0)
                make = Gap(Id(SetupUi.Button(text.Get("Loc_Radial_MakeSubmenu"), () =>
                {
                    ChangeEntry((p, i) => RadialModel.MakeSubmenu(i));
                    OpenSubmenu();
                }), "entry-make-submenu"));
            panel.Children.Add(SetupUi.Wrap(change, make));

            bool repeat = item.Action != null && item.Action != "none" && ProfileText.Repeats(item.Action);
            var turbo = Id(SetupUi.Switch(text.Get("Loc_Setup_Turbo"), item.Turbo != 0,
                on => ChangeEntry((p, i) => i.Turbo = on ? SetupModel.DefaultTurbo : 0)), "entry-turbo");
            turbo.IsEnabled = repeat;
            turbo.ToolTip = text.Get("Loc_Setup_TurboHint");
            turbo.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(turbo);
            if (repeat && item.Turbo != 0)
                panel.Children.Add(Slider("turbo", text.Get("Loc_Setup_TurboPeriod"), item.Turbo, 40, 2000, "",
                    (p, v) =>
                    {
                        var own = p.FindMenu(id);
                        var entries = own != null ? RadialModel.Ring(own, submenu) : null;
                        if (entries != null && index < entries.Count) entries[index].Turbo = v;
                        return v;
                    }));
            var toggle = Id(SetupUi.Switch(text.Get("Loc_Setup_Toggle"), item.Toggle,
                on => ChangeEntry((p, i) => i.Toggle = on)), "entry-toggle");
            toggle.IsEnabled = repeat;
            toggle.ToolTip = text.Get("Loc_Setup_ToggleHint");
            toggle.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(toggle);
        }

        private void ChangeEntryAction()
        {
            var menu = CurrentMenu();
            var item = RadialModel.Ring(menu, menuSubmenu)[menuEntry];
            var choice = Pick(menu.Name + ", " + text.Format("Loc_Radial_EntryOf", menuEntry + 1,
                RadialModel.Ring(menu, menuSubmenu).Count), item.Action, true);
            if (choice == null) return;
            ChangeEntry((p, i) => RadialModel.SetAction(p, i, choice));
        }

        private string IconName(string icon)
        {
            if (string.IsNullOrEmpty(icon)) return text.Get("Loc_Radial_IconAuto");
            if (icon == RadialIcons.App) return text.Get("Loc_Radial_IconApp");
            if (icon.StartsWith(RadialIcons.FilePrefix, StringComparison.Ordinal)) return text.Get("Loc_Radial_IconFile");
            return RadialIcons.PathData(icon) != null ? text.Get("Loc_Radial_Icon_" + icon) : text.Get("Loc_Radial_IconAuto");
        }

        private void ChooseIcon()
        {
            FlushPending();
            var item = RadialModel.Ring(CurrentMenu(), menuSubmenu)[menuEntry];
            var picker = new IconPickerWindow(text, item.Icon, DataFolder.Root);
            var owner = Window.GetWindow(this);
            if (owner != null && owner.IsVisible) picker.Owner = owner;
            var chosen = ShowIconPicker(picker);
            PickerClosed = DateTime.UtcNow;
            if (!chosen || picker.Result == null) return;
            var value = picker.Result;
            ChangeEntry((p, i) => i.Icon = value.Length > 0 ? value : null);
        }

        // Colour circles; null stands for the default.
        private FrameworkElement Swatches(string id, IEnumerable<string> colours, string current, Action<string> chosen)
        {
            var panel = new WrapPanel();
            int number = 0;
            foreach (var colour in colours)
            {
                var value = colour;
                bool on = string.Equals(value, current, StringComparison.OrdinalIgnoreCase);
                var name = value == null ? text.Get("Loc_Radial_ColourDefault")
                    : text.Format("Loc_Radial_ColourNumber", number);
                var dot = new Border
                {
                    Width = 18,
                    Height = 18,
                    CornerRadius = new CornerRadius(9),
                    Background = value != null ? SetupUi.Color(value) : Brushes.Transparent,
                    Child = on || value == null
                        ? new TextBlock
                        {
                            Text = on ? "\u2713" : "\u2715",
                            Foreground = Brushes.White,
                            FontSize = 11,
                            FontWeight = FontWeights.Bold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                        : null
                };
                var button = Id(SetupUi.Button(dot, () => chosen(value), name), id + "-" + number++);
                button.Padding = new Thickness(2);
                button.ToolTip = name;
                button.Margin = new Thickness(0, 0, 2, 2);
                if (on) button.BorderBrush = Brushes.White;
                AutomationProperties.SetItemStatus(button, on ? "selected" : string.Empty);
                panel.Children.Add(button);
            }
            return panel;
        }

        private FrameworkElement Choice(string label, string id, IList<Option> options, string value, Action<string> changed)
        {
            var combo = Id(Combo(options, value, label, changed), id);
            return SetupUi.Stack(Heading(label), SetupUi.Frame(combo));
        }

        private IList<Option> Options(params string[] pairs)
        {
            var list = new List<Option>();
            for (int i = 0; i < pairs.Length; i += 2)
                list.Add(new Option { Value = pairs[i], Label = text.Get(pairs[i + 1]) });
            return list;
        }

        private CheckBox Flag(string label, string id, bool value, Action<bool> changed)
        {
            var box = Id(SetupUi.Switch(text.Get(label), value, changed), id);
            box.Margin = new Thickness(0, 8, 0, 0);
            return box;
        }

        private void MenuSettings(Panel panel, RadialMenu menu)
        {
            panel.Children.Add(Heading(text.Get("Loc_Radial_Name")));
            panel.Children.Add(NameBox(menu.Name, text.Get("Loc_Radial_Name"), "menu-name",
                value => DraftMenu(m => m.Name = value)));

            panel.Children.Add(Heading(text.Get("Loc_Radial_OpenedBy")));
            OpenedBy(panel, menu);

            panel.Children.Add(Heading(text.Get("Loc_Radial_Look")));
            var id = menuId;
            Func<Action<RadialMenu>, RemapProfile, bool> set = (change, p) =>
            {
                var own = p.FindMenu(id);
                if (own != null) change(own);
                return true;
            };
            panel.Children.Add(Slider("size", text.Get("Loc_Radial_Size"), menu.Size, 60, 100, "%",
                (p, v) => { set(m => m.Size = v, p); return v; }, DrawMenuPreview));
            panel.Children.Add(Slider("tint", text.Get("Loc_Radial_Tint"), menu.Tint, 0, 80, "%",
                (p, v) => { set(m => m.Tint = v, p); return v; }, DrawMenuPreview));
            panel.Children.Add(Heading(text.Get("Loc_Radial_Accent")));
            panel.Children.Add(Swatches("accent", RadialDrawing.Accents.Select(a => a[1]),
                menu.Accent ?? RadialDrawing.Accents[0][1], value => ChangeMenu((p, m) => m.Accent = value)));

            var monitors = new List<Option> { new Option { Value = null, Label = text.Get("Loc_Radial_GameMonitor") } };
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
                monitors.Add(new Option
                {
                    Value = screens[i].DeviceName,
                    Label = text.Format("Loc_Radial_MonitorNumber", i + 1) +
                            (screens[i].Primary ? " \u00B7 " + text.Get("Loc_Radial_MainMonitor") : string.Empty)
                });
            if (menu.Monitor != null && monitors.All(o => o.Value != menu.Monitor))
                monitors.Add(new Option { Value = menu.Monitor, Label = text.Get("Loc_Radial_MonitorGone") });
            panel.Children.Add(Choice(text.Get("Loc_Radial_Monitor"), "menu-monitor", monitors, menu.Monitor,
                value => ChangeMenu((p, m) => m.Monitor = value)));

            panel.Children.Add(Choice(text.Get("Loc_Radial_Mode"), "menu-mode",
                Options("hold", "Loc_Radial_ModeHold", "toggle", "Loc_Radial_ModeToggle"), menu.Mode,
                value => ChangeMenu((p, m) => m.Mode = value)));
            panel.Children.Add(Choice(text.Get("Loc_Radial_Stick"), "menu-stick",
                Options("right", "Loc_Setup_RightStick", "left", "Loc_Setup_LeftStick"), menu.Stick,
                value => ChangeMenu((p, m) => m.Stick = value)));
            panel.Children.Add(SetupUi.At(Slider("zone", text.Get("Loc_Radial_Zone"), menu.Zone, 10, 90, "%",
                (p, v) => { set(m => m.Zone = v, p); return v; }), 0, 8));
            panel.Children.Add(Choice(text.Get("Loc_Radial_Run"), "menu-run",
                Options("release", "Loc_Radial_RunRelease", "button", "Loc_Radial_RunButton"), menu.Run,
                value => ChangeMenu((p, m) => m.Run = value)));

            var mode = ModeButton();
            // A button in use stays listed, so that a conflict with the mode button shows.
            var buttons = SetupModel.Controls.Where(c => c != mode || c == menu.Apply || c == menu.Back)
                .Select(c => new Option { Value = c, Label = text.ShortName(c) }).ToList();
            if (mode != null && (menu.Apply == mode || menu.Back == mode))
                panel.Children.Add(SetupUi.At(SetupUi.Text("\u26A0 " + text.Get("Loc_Radial_Error_ModeButton"), 12,
                    "SetupWarn"), 0, 10));
            panel.Children.Add(Choice(text.Get("Loc_Radial_ApplyButton"), "menu-apply", buttons, menu.Apply,
                value => ChangeMenu((p, m) =>
                {
                    // Taking the other button's place swaps them.
                    if (value == m.Back) m.Back = m.Apply;
                    m.Apply = value;
                })));
            panel.Children.Add(Choice(text.Get("Loc_Radial_BackButton"), "menu-back", buttons, menu.Back,
                value => ChangeMenu((p, m) =>
                {
                    if (value == m.Apply) m.Apply = m.Back;
                    m.Back = value;
                })));

            panel.Children.Add(Flag("Loc_Radial_CloseAfter", "menu-close", menu.Close,
                on => ChangeMenu((p, m) => m.Close = on)));
            panel.Children.Add(Flag("Loc_Radial_Keep", "menu-keep", menu.Keep,
                on => ChangeMenu((p, m) => m.Keep = on)));
            panel.Children.Add(SetupUi.At(Slider("subdelay", text.Get("Loc_Radial_SubDelay"), menu.SubDelay, 0, 2000, " ms",
                (p, v) => { set(m => m.SubDelay = v, p); return v; }), 0, 10));

            panel.Children.Add(Heading(text.Get("Loc_Radial_AllMenus")));
            panel.Children.Add(Flag("Loc_Radial_HideAll", "menu-hide", host.Settings.HideRadialMenus, on =>
            {
                host.Settings.HideRadialMenus = on;
                host.Settings.Save();
                if (host.Remapping != null) host.Remapping.Refresh();
                Render();
            }));
        }

        private void OpenedBy(Panel panel, RadialMenu menu)
        {
            var openers = RadialModel.Openers(profile, menu.Id);
            if (openers.Count == 0)
                panel.Children.Add(SetupUi.Text("\u26A0 " + text.Get("Loc_Radial_NotOpened"), 12, "SetupWarn"));
            for (int i = 0; i < openers.Count; i++)
            {
                var sources = openers[i].Sources.ToList();
                var activator = openers[i].Activator;
                var name = text.ComboName(sources) + ", " + text.ActivatorName(activator);
                var remove = Id(SetupUi.Button("\u2715", () =>
                {
                    Commit(p => SetupModel.Clear(p, sources, activator));
                    Reload();
                    Render();
                }, text.Format("Loc_Setup_Remove", name)), "opener-remove-" + i);
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(SetupUi.Text(name, 13, weight: FontWeights.SemiBold));
                panel.Children.Add(row);
            }

            var mode = ModeButton();
            var controls = SetupModel.Controls.Where(c => c != mode)
                .Select(c => new Option { Value = c, Label = text.ShortName(c) }).ToList();
            var first = new[] { new Option { Value = null, Label = text.Get("Loc_Radial_ChooseButton") } }
                .Concat(controls).ToList();
            var second = new[] { new Option { Value = null, Label = text.Get("Loc_Radial_NoSecond") } }
                .Concat(controls.Where(o => o.Value != openerA)).ToList();
            var sourcesNow = new[] { openerA, openerB == openerA ? null : openerB }.Where(s => s != null).ToArray();
            var allowed = SetupModel.Activators(sourcesNow.Length > 0 ? sourcesNow : new[] { "M1" }, mode)
                .Where(a => sourcesNow.Length < 2 || a != "triple").ToList();
            if (!allowed.Contains(openerPress)) openerPress = "single";

            var a1 = Id(Combo(first, openerA, text.Get("Loc_Radial_OpenButton"), value =>
            {
                openerA = value;
                if (openerB == value) openerB = null;
                Render();
            }), "opener-first");
            var a2 = Id(Combo(second, openerB, text.Get("Loc_Radial_SecondButton"), value => { openerB = value; Render(); }),
                "opener-second");
            var press1 = Id(Combo(allowed.Select(a => new Option { Value = a, Label = text.ActivatorName(a) }).ToList(),
                openerPress, text.Get("Loc_Setup_PressType"), value => { openerPress = value; Render(); }), "opener-press");
            panel.Children.Add(SetupUi.At(SetupUi.Frame(a1), 0, 4));
            panel.Children.Add(SetupUi.Frame(a2));
            panel.Children.Add(SetupUi.Frame(press1));

            var existing = sourcesNow.Length > 0 ? SetupModel.Find(profile, sourcesNow, openerPress) : null;
            if (existing != null && existing.Action != RadialModel.MenuAction + menu.Id)
                panel.Children.Add(SetupUi.Text(text.Format("Loc_Radial_Replaces",
                    text.ActionText(existing.Action, profile)), 12, "SetupWarn"));
            var add = Id(SetupUi.Button(text.Get("Loc_Radial_AddOpener"), () => SetOpener(sourcesNow, openerPress)),
                "opener-add");
            add.IsEnabled = sourcesNow.Length > 0;
            add.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(SetupUi.At(add, 0, 4));
        }

        internal void SetOpener(IList<string> sources, string activator)
        {
            var id = menuId;
            var mode = ModeButton();
            if (Commit(p => RadialModel.SetOpener(p, id, sources, activator, mode))) openerA = openerB = null;
            Reload();
            Render();
        }
    }
}
