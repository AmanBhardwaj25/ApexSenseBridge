using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // What the screen needs from the window around it.
    internal interface ISetupHost
    {
        TraySettings Settings { get; }
        ProfileToolset Profiles { get; }
        // Null when the app runs without remapping.
        RemappingCoordinator Remapping { get; }
        IList<AppChoice> Apps();
        string SelectedAppKey { get; }
        void SetControllerType(AppChoice app, string type);
        // The profile was saved; engines without the mapping channel need telling.
        void ProfileSaved(AppChoice app);
        // Shows a menu over the screen for a few seconds; false when it cannot.
        bool PreviewMenu(RemapProfile profile, RadialMenu menu, SetupText text);
    }

    // The "Controller setup" tab: profile bar, pages and the selected control.
    internal sealed partial class ControllerSetupView : UserControl
    {
        internal enum Section { Buttons, Combos, Sticks, Radial, Mappings, Mouse }

        private static string lastAppKey;
        private readonly ISetupHost host;
        private SetupText text;
        private Section section = Section.Buttons;
        private IList<AppChoice> apps = new List<AppChoice>();
        private AppChoice app;
        private RemapProfile profile;
        private string selected = "M4";
        private string press = "single";
        // Shown next to the control that was being changed.
        private string error;
        private bool applying;

        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly Debouncer debouncer = new Debouncer(TimeSpan.FromMilliseconds(150));
        private readonly PressSelector selector = new PressSelector();
        private RemapProfile draft;
        private bool active;
        private bool streaming;
        private int ticks;
        private uint buttons;
        private MappingInput lastInput;
        private int inputQueued;

        private readonly ContentControl bar = new ContentControl { Focusable = false };
        private readonly StackPanel nav = new StackPanel();
        private readonly ContentControl page = new ContentControl { Focusable = false };
        private readonly ContentControl side = new ContentControl { Focusable = false };
        private readonly ColumnDefinition navColumn = new ColumnDefinition { Width = new GridLength(150) };
        private readonly ColumnDefinition sideColumn = new ColumnDefinition { Width = new GridLength(270) };
        private TextBlock status;
        private Button resume, undo, redo, appButton;
        private Popup appPopup;
        private ListBox appList;

        // Opens the picker; replaced in tests.
        internal Func<ActionPickerWindow, bool> ShowPicker = picker => picker.ShowDialog() == true;
        internal DateTime PickerClosed;

        internal ControllerSetupView(ISetupHost host)
        {
            this.host = host;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/ControllerSetup/SetupStyles.xaml", UriKind.Relative) });

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.Children.Add(bar);
            Grid.SetRow(scope, 1);
            root.Children.Add(scope);
            var body = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            body.ColumnDefinitions.Add(navColumn);
            body.ColumnDefinitions.Add(new ColumnDefinition());
            body.ColumnDefinitions.Add(sideColumn);
            nav.Margin = new Thickness(0, 0, 10, 0);
            body.Children.Add(nav);
            Grid.SetColumn(page, 1);
            body.Children.Add(page);
            Grid.SetColumn(side, 2);
            body.Children.Add(side);
            Grid.SetRow(body, 2);
            root.Children.Add(body);
            Content = root;

            SizeChanged += (s, e) => SetColumns(e.NewSize.Width);
            timer.Tick += (s, e) => OnTick(DateTime.UtcNow);
            host.Profiles.ProfileChanged += OnProfileChanged;
        }

        internal Section CurrentSection { get { return section; } }
        internal string AppKey { get { return app != null ? app.Key : null; } }
        internal string SelectedSource { get { return selected; } }
        internal bool IsPressMode { get { return selector.Active; } }

        private void SetColumns(double width)
        {
            navColumn.Width = new GridLength(width < 1100 ? 130 : 180);
            sideColumn.Width = Shows(Section.Buttons) || section == Section.Radial
                ? new GridLength(width < 1100 ? 246 : 320) : new GridLength(0);
        }

        private string ModeButton()
        {
            var mode = host.Settings.GetModeButton();
            return mode == ControllerTypes.ModeButtonOff ? null : mode;
        }

        // Shows the given app, or the running or last edited one.
        internal void Open(string key = null)
        {
            FlushPending();
            apps = new[] { GlobalChoice() }.Concat(host.Apps()).ToList();
            var coordinator = host.Remapping;
            app = SetupModel.Initial(apps, key, coordinator != null ? coordinator.ActiveAppKey : null,
                lastAppKey, host.SelectedAppKey);
            error = null;
            Reload();
            Render();
        }

        private void Reload()
        {
            if (Mouse && !MouseLayouts.Supported()) section = Section.Buttons;
            profile = app != null ? host.Profiles.Read(EditKey) : null;
            if (app != null) lastAppKey = app.Key;
            ReadOwn();
            text = new SetupText(LocalizationManager.Get,
                app != null ? host.Settings.EffectiveControllerType(app.Key) : host.Settings.GetDefaultControllerType(),
                ModeButton()) { Layout = Mouse };
        }

        internal void SetSection(Section value)
        {
            FlushPending();
            StopPressMode();
            bool layout = Mouse || value == Section.Mouse;
            section = value;
            picking = null;
            error = null;
            ResetMenuPage();
            if (layout) Reload();
            Render();
        }

        private void SelectApp(AppChoice choice)
        {
            FlushPending();
            app = choice;
            picking = null;
            error = null;
            ResetMenuPage();
            menuId = null;
            Reload();
            Render();
        }

        // ── Frame ──

        internal void Render()
        {
            var focus = FocusId();
            if (text == null) Reload();
            SetColumns(ActualWidth > 0 ? ActualWidth : 1200);
            BuildBar();
            BuildNav();
            origins.Clear();
            BuildScope();
            stage = null;
            sticks = null;
            side.Content = null;
            if (profile == null) page.Content = SetupUi.Text(text.Get("Loc_Setup_NoApps"), 14, "TextSecondary");
            else if (Shows(Section.Buttons)) BuildButtons();
            else if (Shows(Section.Combos)) BuildCombos();
            else if (Shows(Section.Sticks)) BuildSticks();
            else if (section == Section.Radial) BuildRadial();
            else BuildMappings();
            if (Mouse && profile != null) FrameMouse();
            UpdateStatus();
            Restore(focus);
        }

        private string FocusId()
        {
            var focused = Keyboard.FocusedElement as DependencyObject;
            if (focused == null || !IsKeyboardFocusWithin) return null;
            return AutomationProperties.GetAutomationId(focused);
        }

        private void Restore(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            UpdateLayout();
            var found = Descendants<FrameworkElement>(this)
                .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id && e.IsEnabled && e.Focusable);
            if (found != null) found.Focus();
        }

        internal static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T) yield return (T)child;
                foreach (var deeper in Descendants<T>(child)) yield return deeper;
            }
        }

        private static T Id<T>(T element, string id) where T : DependencyObject
        {
            AutomationProperties.SetAutomationId(element, id);
            return element;
        }

        private void BuildBar()
        {
            if (appPopup != null) appPopup.IsOpen = false;
            var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

            var caption = new DockPanel();
            var chevron = SetupUi.Text("\u25BE", 12, "TextSecondary", wrap: false);
            chevron.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(chevron, Dock.Right);
            caption.Children.Add(chevron);
            caption.Children.Add(SetupUi.Text(app != null ? app.Name : "-", 13.5, weight: FontWeights.SemiBold, wrap: false));
            appButton = Id(SetupUi.Button(caption, ToggleApps,
                text.Get("Loc_Setup_App") + ": " + (app != null ? app.Name : "-")), "app");
            appButton.Width = 230;
            appButton.Height = 34;
            appButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            appButton.Margin = new Thickness(0, 0, 8, 4);
            left.Children.Add(appButton);
            BuildAppPopup();

            if (app != null && app.IsDefault)
            {
                var tag = new Border
                {
                    Child = SetupUi.Text(text.Get("Loc_Setup_Default"), 11, "BadgeStandbyFg", wrap: false),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 2, 9, 2),
                    Margin = new Thickness(0, 0, 8, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = text.Get("Loc_Setup_DefaultHint")
                };
                tag.SetResourceReference(Border.BackgroundProperty, "BadgeStandbyBg");
                left.Children.Add(tag);
            }

            if (app != null && !Global)
            {
                var own = host.Settings.GetControllerType(app.Key);
                var options = new[] { (string)null }.Concat(ControllerTypes.Names).Select(type => new Option
                {
                    Value = type,
                    Label = type != null ? ControllerTypes.DisplayName(type) : text.Format("Loc_ControllerTypeDefault",
                        ControllerTypes.DisplayName(host.Settings.GetDefaultControllerType()))
                }).ToList();
                var types = Combo(options, own, text.Get("Loc_ControllerType"), value =>
                {
                    host.SetControllerType(app, value);
                    Reload();
                    Render();
                });
                Id(types, "type");
                types.Width = 190;
                var frame = SetupUi.Frame(types);
                frame.Margin = new Thickness(0, -2, 8, 2);
                left.Children.Add(frame);
            }

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            undo = Id(SetupUi.Button(text.Get("Loc_Setup_Undo"), Undo), "undo");
            redo = Id(SetupUi.Button(text.Get("Loc_Setup_Redo"), Redo), "redo");
            undo.ToolTip = text.Get("Loc_Setup_Undo") + " (Ctrl+Z)";
            redo.ToolTip = text.Get("Loc_Setup_Redo") + " (Ctrl+Y)";
            undo.Margin = new Thickness(0, 0, 6, 0);
            redo.Margin = new Thickness(0, 0, 10, 0);
            resume = Id(SetupUi.Button(text.Get("Loc_Setup_Resume"), () =>
            {
                var coordinator = host.Remapping;
                if (coordinator != null) ThreadPool.QueueUserWorkItem(_ => coordinator.Resume());
            }), "resume");
            SetupUi.Primary(resume, true);
            resume.Margin = new Thickness(8, 0, 0, 0);
            status = SetupUi.Text(string.Empty, 11.5, "TextSecondary");
            status.MaxWidth = 210;
            right.Children.Add(undo);
            right.Children.Add(redo);
            right.Children.Add(status);
            right.Children.Add(resume);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(left);
            Grid.SetColumn(right, 1);
            right.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(right);
            bar.Content = grid;
        }

        private sealed class Option
        {
            public string Value { get; set; }
            public string Label { get; set; }
        }

        private static ComboBox Combo(IList<Option> options, string value, string name, Action<string> changed)
        {
            var combo = new ComboBox { ItemsSource = options, DisplayMemberPath = "Label" };
            combo.SetResourceReference(FrameworkElement.StyleProperty, "SetupCombo");
            var found = options.Select((o, i) => new { o, i }).FirstOrDefault(p => p.o.Value == value);
            combo.SelectedIndex = found != null ? found.i : 0;
            AutomationProperties.SetName(combo, name);
            combo.SelectionChanged += (s, e) =>
            {
                var option = combo.SelectedItem as Option;
                // A list browsed with the controller counts once it is closed.
                if (option != null && !combo.IsDropDownOpen) changed(option.Value);
            };
            combo.DropDownClosed += (s, e) =>
            {
                var option = combo.SelectedItem as Option;
                if (option != null && option.Value != value) changed(option.Value);
            };
            return combo;
        }

        private sealed class AppItem
        {
            internal AppChoice App;
            public string Label { get; set; }
        }

        private void BuildAppPopup()
        {
            var search = SetupUi.Box(null, text.Get("Loc_Setup_SearchApps"));
            appList = new ListBox
            {
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Height = 320,
                DisplayMemberPath = "Label",
                ItemContainerStyle = (Style)FindResource("SetupListItem")
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(appList, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(appList, text.Get("Loc_Setup_App"));
            Action fill = () => appList.ItemsSource = SetupModel.FilterApps(apps, search.Text).Select(a => new AppItem
            {
                App = a,
                Label = a.Name + (a.IsDefault ? "  \u00B7  " + text.Get("Loc_Setup_Default") : string.Empty) +
                        (a.HasProfile ? "  \u00B7  " + text.Get("Loc_Setup_HasProfile") : string.Empty)
            }).ToList();
            search.TextChanged += (s, e) => fill();
            Action choose = () =>
            {
                var item = appList.SelectedItem as AppItem ?? appList.Items.OfType<AppItem>().FirstOrDefault();
                if (item == null) return;
                appPopup.IsOpen = false;
                SelectApp(item.App);
                appButton.Focus();
            };
            appList.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { choose(); e.Handled = true; } };
            appList.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var element = e.OriginalSource as DependencyObject;
                if (element != null && ItemsControl.ContainerFromElement(appList, element) is ListBoxItem) choose();
            };
            search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && appList.Items.Count > 0) { FocusApp(0); e.Handled = true; }
                else if (e.Key == Key.Enter) { choose(); e.Handled = true; }
            };
            var panel = SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_SearchApps"), 11.5, "TextSecondary"), search, appList);
            var shell = new Border
            {
                Child = panel,
                Width = 360,
                Padding = new Thickness(10),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1)
            };
            shell.SetResourceReference(Border.BackgroundProperty, "FloatingSurface");
            shell.SetResourceReference(Border.BorderBrushProperty, "SetupLine");
            appPopup = new Popup
            {
                Child = shell,
                PlacementTarget = appButton,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true
            };
            // Resources are looked up through the logical tree.
            ((Grid)Content).Children.Remove(popupHost);
            popupHost.Child = appPopup;
            ((Grid)Content).Children.Add(popupHost);
            appPopup.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { appPopup.IsOpen = false; appButton.Focus(); e.Handled = true; }
            };
            appPopup.Opened += (s, e) => { search.Text = string.Empty; fill(); search.Focus(); };
        }

        private readonly Decorator popupHost = new Decorator();

        private void FocusApp(int index)
        {
            appList.SelectedIndex = index;
            appList.ScrollIntoView(appList.SelectedItem);
            appList.UpdateLayout();
            var item = appList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
            if (item != null) item.Focus();
        }

        internal void ToggleApps()
        {
            if (appPopup != null) appPopup.IsOpen = !appPopup.IsOpen;
        }

        private void BuildNav()
        {
            nav.Children.Clear();
            foreach (Section value in Enum.GetValues(typeof(Section)))
            {
                var target = value;
                if (value == Section.Mouse && !MouseLayouts.Supported()) continue;
                var label = text.Get("Loc_Setup_Section_" + value);
                var button = Id(SetupUi.Button(SetupUi.Text(label, 13), () => SetSection(target), label), "nav-" + value);
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.MinHeight = 38;
                button.Margin = new Thickness(0, 0, 0, 4);
                SetupUi.Selected(button, value == section);
                if (value != section) button.Background = System.Windows.Media.Brushes.Transparent;
                nav.Children.Add(button);
            }
        }

        // ── Saving ──

        private bool Commit(Action<RemapProfile> change)
        {
            FlushPending();
            if (app == null) return false;
            var next = Edited(EditKey);
            change(next);
            return Apply(next);
        }

        private RemapProfile Edited(string key)
        {
            return host.Profiles.Edit(key, app.Name);
        }

        private bool Apply(RemapProfile next)
        {
            applying = true;
            ProfileResult result;
            try { result = host.Profiles.Apply(EditKey, next); }
            finally { applying = false; }
            error = result.Errors.Count > 0 ? text.ErrorList(result.Errors) : null;
            if (result.Success) Saved(app);
            ReadOwn();
            return result.Success;
        }

        // Slider and curve changes wait here until they rest.
        private void Draft(Action<RemapProfile> change)
        {
            if (app == null) return;
            if (draft == null) draft = Edited(EditKey);
            change(draft);
            profile = draft;
            debouncer.Touch(DateTime.UtcNow);
            UpdateHistory();
        }

        internal void FlushPending()
        {
            if (!debouncer.Flush() || draft == null) return;
            SaveDraft();
        }

        private void SaveDraft()
        {
            var next = draft;
            draft = null;
            var ok = Apply(next);
            profile = host.Profiles.Read(EditKey);
            // A refused value is put back; the page is rebuilt to show that.
            if (!ok) Render();
            else
            {
                UpdateSticksAfterSave();
                RefreshOrigins();
            }
        }

        internal void OnTick(DateTime now)
        {
            if (debouncer.Due(now) && draft != null) SaveDraft();
            if (selector.Expire(now)) OnPressModeChanged();
            else if (selector.Active && ticks % 10 == 0) UpdatePressHint(now);
            if (++ticks % 20 == 0) UpdateStatus();
        }

        internal void Undo() { Step(true); }
        internal void Redo() { Step(false); }

        private void Step(bool back)
        {
            FlushPending();
            if (app == null || !(back ? host.Profiles.CanUndo(EditKey) : host.Profiles.CanRedo(EditKey))) return;
            applying = true;
            ProfileResult result;
            try { result = back ? host.Profiles.Undo(EditKey) : host.Profiles.Redo(EditKey); }
            finally { applying = false; }
            error = result.Errors.Count > 0 ? text.ErrorList(result.Errors) : null;
            if (result.Success) Saved(app);
            Reload();
            Render();
        }

        private void UpdateHistory()
        {
            if (undo == null) return;
            undo.IsEnabled = app != null && (debouncer.Pending || host.Profiles.CanUndo(EditKey));
            redo.IsEnabled = app != null && !debouncer.Pending && host.Profiles.CanRedo(EditKey);
        }

        private void OnProfileChanged(string key)
        {
            if (applying) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // A change of the global profile shows in every app that inherits it.
                if (!active || app == null || (EditKey != key && app.Key != key && key != RemapProfile.GlobalKey &&
                                               !(Mouse && key == MouseLayouts.Key)) || draft != null) return;
                Reload();
                Render();
            }));
        }

        // ── Status ──

        internal void UpdateStatus()
        {
            UpdateHistory();
            if (status == null) return;
            var coordinator = host.Remapping;
            bool session = coordinator != null && coordinator.SessionActive;
            bool stopped = session && coordinator.IsStopped;
            var liveKey = session ? coordinator.ActiveAppKey : null;
            var live = apps.FirstOrDefault(a => a.Key == liveKey);
            var value = stopped ? text.Get("Loc_Setup_Stopped")
                : !session ? text.Get("Loc_Setup_SavedIdle")
                : text.Format("Loc_Setup_Live", live != null ? live.Name : liveKey ?? "-");
            if (status.Text != value) status.Text = value;
            status.SetResourceReference(TextBlock.ForegroundProperty,
                stopped ? "SetupWarn" : session ? "SetupOk" : "TextSecondary");
            resume.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
        }

        // ── Live input ──

        // Call when the tab is shown in the active window, and when that ends.
        internal void SetActive(bool value)
        {
            if (active == value) return;
            active = value;
            var coordinator = host.Remapping;
            if (value)
            {
                timer.Start();
                UpdateStatus();
            }
            else
            {
                FlushPending();
                StopPressMode();
                if (appPopup != null) appPopup.IsOpen = false;
                timer.Stop();
                buttons = 0;
                ShowPressed();
            }
            if (coordinator == null || streaming == value) return;
            streaming = value;
            if (value) coordinator.InputReceived += OnInput;
            else coordinator.InputReceived -= OnInput;
            coordinator.SetInputStreaming(value);
        }

        // On the channel's thread; only the newest line is drawn.
        private void OnInput(MappingInput input)
        {
            lastInput = input;
            if (Interlocked.Exchange(ref inputQueued, 1) == 1) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref inputQueued, 0);
                if (active) ShowInput(lastInput);
            }));
        }

        internal void ShowInput(MappingInput input)
        {
            lastInput = input;
            bool changed = buttons != input.Buttons;
            buttons = input.Buttons;
            var chord = selector.Feed(buttons, DateTime.UtcNow);
            if (chord != null) OnPressChord(chord);
            if (changed) ShowPressed();
            UpdateLive(input);
        }

        private void ShowPressed()
        {
            if (stage != null) stage.SetState(Selection(), PressSelector.Pressed(buttons));
        }

        private ICollection<string> Selection()
        {
            return picking != null ? (ICollection<string>)picking : new[] { selected };
        }

        private bool CanPressSelect()
        {
            var coordinator = host.Remapping;
            return coordinator != null && coordinator.ChannelReady;
        }

        internal void TogglePressMode()
        {
            if (selector.Active) selector.Stop();
            else selector.Start(DateTime.UtcNow, buttons);
            OnPressModeChanged();
        }

        internal void StopPressMode()
        {
            if (!selector.Active) return;
            selector.Stop();
            OnPressModeChanged();
        }

        // The controller must not move the app's focus while it picks buttons.
        private void OnPressModeChanged()
        {
            GamepadNavigationService.IsNavigationSuspended = selector.Active;
            if (pressToggle == null) return;
            SetupUi.Selected(pressToggle, selector.Active);
            UpdatePressHint(DateTime.UtcNow);
        }

        private void OnPressChord(IList<string> chord)
        {
            if (Shows(Section.Buttons) && SetupModel.Controls.Contains(chord[chord.Count - 1]))
                Select(chord[chord.Count - 1]);
            else if (picking != null && chord.Count > 1)
            {
                var next = new List<string>();
                foreach (var source in chord.Where(SetupModel.Controls.Contains))
                    SetupModel.ToggleComboButton(next, source, ModeButton());
                if (next.Count < 2) return;
                picking.Clear();
                picking.AddRange(next);
                Render();
            }
        }

        // ── Picker ──

        private ActionChoice Pick(string context, string action, bool forMenu = false)
        {
            StopPressMode();
            var picker = new ActionPickerWindow(text, context, action, profile, forMenu);
            var owner = Window.GetWindow(this);
            if (owner != null && owner.IsVisible)
            {
                picker.Owner = owner;
                picker.Width = Math.Max(picker.MinWidth, Math.Min(1280, owner.ActualWidth - 24));
                picker.Height = Math.Max(picker.MinHeight, Math.Min(860, owner.ActualHeight - 24));
            }
            var chosen = ShowPicker(picker);
            PickerClosed = DateTime.UtcNow;
            return chosen ? picker.Result : null;
        }

        // ── Keyboard and controller ──

        internal void Move(FocusNavigationDirection direction)
        {
            if (appPopup != null && appPopup.IsOpen)
            {
                if (direction == FocusNavigationDirection.Up && appList.SelectedIndex > 0) FocusApp(appList.SelectedIndex - 1);
                else if (direction == FocusNavigationDirection.Down && appList.SelectedIndex < appList.Items.Count - 1)
                    FocusApp(appList.SelectedIndex + 1);
                return;
            }
            if (MoveCurvePoint(direction)) return;
            SetupUi.Move(this, direction);
        }

        internal void FocusFirst()
        {
            var first = nav.Children.OfType<Button>().ElementAtOrDefault((int)section);
            if (first != null) first.Focus();
        }

        internal void Activate()
        {
            if (appPopup != null && appPopup.IsOpen)
            {
                var item = appList.SelectedItem as AppItem;
                if (item == null) return;
                appPopup.IsOpen = false;
                SelectApp(item.App);
                appButton.Focus();
            }
            else if (!ToggleCurveAdjust()) SetupUi.Activate();
        }

        // True when something on the screen was closed or cancelled.
        internal bool Back()
        {
            if ((DateTime.UtcNow - PickerClosed).TotalMilliseconds < 400) return true;
            if (appPopup != null && appPopup.IsOpen) { appPopup.IsOpen = false; appButton.Focus(); return true; }
            if (SetupUi.CloseDropDown()) return true;
            if (selector.Active) { StopPressMode(); return true; }
            if (StopCurveAdjust()) return true;
            if (BackInMenu()) return true;
            if (picking != null) { picking = null; Render(); return true; }
            return false;
        }

        internal void Scroll(double delta)
        {
            var viewer = Descendants<ScrollViewer>(this)
                .FirstOrDefault(v => v.ScrollableHeight > 0 && v.IsKeyboardFocusWithin)
                ?? Descendants<ScrollViewer>(page).FirstOrDefault(v => v.ScrollableHeight > 0);
            if (viewer != null) viewer.ScrollToVerticalOffset(viewer.VerticalOffset + delta);
        }

        internal void Close()
        {
            SetActive(false);
            host.Profiles.ProfileChanged -= OnProfileChanged;
        }
    }
}
