using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // "Choose an action": the visual picker and the pages for Tray actions.
    internal sealed class ActionPickerWindow : Window
    {
        private enum Page { Visual, Media, App, Focus, Script, Website, System, Menu, Controller, Nothing }

        private readonly SetupText text;
        private readonly PickerState state = new PickerState();
        private readonly KeyCapture capture = new KeyCapture();
        private readonly InputChooser chooser;
        private readonly Dictionary<Page, Button> tabs = new Dictionary<Page, Button>();
        private readonly ContentControl body = new ContentControl { Focusable = false };
        private readonly WrapPanel chips = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock notice;
        private readonly TextBlock error;
        private readonly TextBox search;
        private readonly Button use;
        private readonly Border captureBox;
        private readonly TextBlock captureText;
        private KeyCaptureHook hook;
        private Page page = Page.Visual;
        private readonly RemapProfile profile;
        // True while choosing what a menu entry does: it cannot open a menu.
        private readonly bool forMenu;
        // Choosing for the mouse layout, which has no menus but a slow pointer.
        private bool Layout { get { return profile != null && MouseLayouts.IsLayout(profile.Id); } }

        // Form fields of the app, script and website pages.
        private TextBox pathBox, argumentBox, folderBox, urlBox;
        private CheckBox hiddenBox, focusBox;

        internal ActionChoice Result { get; private set; }

        internal ActionPickerWindow(SetupText text, string context, string action, RemapProfile profile,
            bool forMenu = false)
        {
            this.text = text;
            this.profile = profile;
            this.forMenu = forMenu;
            Resources.MergedDictionaries.Add(Load("ControllerSetup/SetupStyles.xaml"));
            Title = text.Get("Loc_Setup_ChooseAction");
            Width = 1100;
            Height = 760;
            MinWidth = 900;
            MinHeight = 560;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = SetupUi.Color("#0B1430");
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, sans-serif");
            WindowChrome.SetWindowChrome(this, new WindowChrome
            { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0) });
            state.Load(action, profile);

            var root = new Grid { Margin = new Thickness(16, 10, 16, 12) };
            foreach (var height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                root.RowDefinitions.Add(new RowDefinition { Height = height });

            var head = new DockPanel();
            var close = SetupUi.Button("\u2715", Close, text.Get("Loc_Cancel"));
            DockPanel.SetDock(close, Dock.Right);
            search = SetupUi.Box(null, text.Get("Loc_Setup_SearchActions"));
            search.Width = 260;
            search.Margin = new Thickness(0, 0, 10, 0);
            search.TextChanged += (s, e) => ShowPage();
            var searchHint = SetupUi.Text(text.Get("Loc_Setup_SearchActions"), 12, "TextSecondary", wrap: false);
            searchHint.IsHitTestVisible = false;
            searchHint.Margin = new Thickness(12, 0, 0, 0);
            search.TextChanged += (s, e) => searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var searchHost = new Grid();
            searchHost.Children.Add(search);
            searchHost.Children.Add(searchHint);
            DockPanel.SetDock(searchHost, Dock.Right);
            foreach (var element in new FrameworkElement[] { close, searchHost }) WindowChrome.SetIsHitTestVisibleInChrome(element, true);
            head.Children.Add(close);
            head.Children.Add(searchHost);
            head.Children.Add(SetupUi.Text(text.Get("Loc_Setup_ChooseAction") + "  \u00B7  " + context, 16, weight: FontWeights.SemiBold, wrap: false));
            Add(root, head, 0);

            var strip = new WrapPanel { Margin = new Thickness(0, 10, 0, 8) };
            foreach (var value in Pages())
            {
                var target = value;
                var tab = SetupUi.Button(text.Get("Loc_Setup_Page_" + value), () => { search.Text = string.Empty; Go(target); });
                tab.Margin = new Thickness(0, 0, 6, 0);
                tabs[value] = tab;
                strip.Children.Add(tab);
            }
            Add(root, strip, 1);

            captureText = SetupUi.Text(text.Get("Loc_Setup_CaptureIdle"), 12);
            captureText.TextAlignment = TextAlignment.Center;
            captureBox = new Border
            {
                Child = captureText,
                Width = 270,
                MinHeight = 40,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(2),
                Background = SetupUi.Color("#0A1230"),
                BorderBrush = SetupUi.Color("#3B82F6"),
                Cursor = Cursors.IBeam,
                Focusable = true,
                FocusVisualStyle = null
            };
            AutomationProperties.SetName(captureBox, text.Get("Loc_Setup_CaptureName"));
            captureBox.MouseLeftButtonDown += (s, e) => { captureBox.Focus(); e.Handled = true; };
            captureBox.IsKeyboardFocusedChanged += (s, e) => SetCapturing(captureBox.IsKeyboardFocused);
            captureBox.PreviewKeyDown += (s, e) => OnCaptureKey(e, true);
            captureBox.PreviewKeyUp += (s, e) => OnCaptureKey(e, false);
            notice = SetupUi.Text(string.Empty, 12, "SetupWarn");
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(captureBox, Dock.Right);
            bar.Children.Add(captureBox);
            bar.Children.Add(SetupUi.Stack(chips, notice));
            Add(root, bar, 2);

            Add(root, body, 3);

            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            use = SetupUi.Button(text.Get("Loc_Setup_Use"), Accept);
            SetupUi.Primary(use, true);
            use.MinWidth = 130;
            var cancel = SetupUi.Button(text.Get("Loc_Cancel"), Close);
            cancel.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(use, Dock.Right);
            DockPanel.SetDock(cancel, Dock.Right);
            error = SetupUi.Text(string.Empty, 12, "SetupError");
            footer.Children.Add(use);
            footer.Children.Add(cancel);
            footer.Children.Add(error);
            Add(root, footer, 4);
            Content = new Border { Child = root, BorderThickness = new Thickness(1), BorderBrush = SetupUi.Color("#3B82F6") };

            chooser = new InputChooser(text);
            chooser.InputChosen += choice => { state.Toggle(choice); Refresh(); };
            if (state.Other != null) page = PageOf(state.Other);
            ShowPage();

            PreviewKeyDown += (s, e) =>
            {
                if (captureBox.IsKeyboardFocused) return;
                if (e.Key == Key.Escape && !SetupUi.CloseDropDown()) { Close(); e.Handled = true; }
                else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); e.Handled = true; }
            };
            // The mouse way out of the capture box.
            PreviewMouseDown += (s, e) => { if (captureBox.IsKeyboardFocused && !captureBox.IsMouseOver) tabs[page].Focus(); };
            Deactivated += (s, e) => SetCapturing(false);
            Activated += (s, e) => { if (captureBox.IsKeyboardFocused) SetCapturing(true); };
            Closed += (s, e) => SetCapturing(false);
            WindowCorners.ApplyRounded(this);
            Loaded += (s, e) => tabs[page].Focus();
            StartGamepad();
        }

        private static ResourceDictionary Load(string path)
        {
            return new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/" + path, UriKind.Relative) };
        }

        private static void Add(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        private void StartGamepad()
        {
            var pad = new GamepadNavigationService(this);
            var root = (FrameworkElement)Content;
            pad.UpPressed += () => SetupUi.Move(root, FocusNavigationDirection.Up);
            pad.DownPressed += () => SetupUi.Move(root, FocusNavigationDirection.Down);
            pad.LeftPressed += () => SetupUi.Move(root, FocusNavigationDirection.Left);
            pad.RightPressed += () => SetupUi.Move(root, FocusNavigationDirection.Right);
            pad.TabCycleRequested += delta =>
            {
                var pages = Pages();
                search.Text = string.Empty;
                Go(pages[(Array.IndexOf(pages, page) + delta + pages.Length) % pages.Length]);
                tabs[page].Focus();
            };
            pad.ActionPressed += action =>
            {
                if (action == GamepadButtonAction.Select) SetupUi.Activate();
                else if (action == GamepadButtonAction.ActionY) { search.Focus(); VirtualKeyboardService.Show(); }
                else if (action == GamepadButtonAction.ActionX) { if (use.IsEnabled) Accept(); }
                else if (action == GamepadButtonAction.Back && !SetupUi.CloseDropDown())
                {
                    if (captureBox.IsKeyboardFocused) tabs[page].Focus();
                    else Close();
                }
            };
        }

        private Page[] Pages()
        {
            return ((Page[])Enum.GetValues(typeof(Page))).Where(p => p != Page.Menu || (!forMenu && !Layout)).ToArray();
        }

        private Page PageOf(ActionChoice choice)
        {
            if (choice.Tray == null)
                return choice.Action.StartsWith("menu:", StringComparison.Ordinal) && !forMenu ? Page.Menu
                    : choice.Action.StartsWith("type:", StringComparison.Ordinal) ? Page.Controller
                    : choice.Action == ProfileText.Switcher || choice.Action == MouseLayouts.Toggle ||
                      choice.Action == MouseLayouts.Slow ? Page.System : Page.Nothing;
            switch (choice.Tray.Type)
            {
                case "launch": return choice.Tray.OpenOrFocus ? Page.Focus : Page.App;
                case "script": return Page.Script;
                case "url": return Page.Website;
                case "media": return Page.Media;
                default: return Page.System;
            }
        }

        private void Go(Page target)
        {
            page = target;
            ShowPage();
        }

        private void ShowPage()
        {
            pathBox = argumentBox = folderBox = urlBox = null;
            hiddenBox = focusBox = null;
            foreach (var tab in tabs) SetupUi.Selected(tab.Value, tab.Key == page && search.Text.Length == 0);
            var visual = search.Text.Length == 0 && page == Page.Visual;
            captureBox.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
            var parent = chooser.Parent as Panel;
            if (parent != null) parent.Children.Remove(chooser);
            if (search.Text.Length > 0) body.Content = SearchPage();
            else if (page == Page.Visual)
            {
                body.Content = null;
                body.Content = chooser;
            }
            else if (page == Page.Media) body.Content = MediaPage();
            else if (page == Page.System) body.Content = SystemPage();
            else if (page == Page.Website) body.Content = WebsitePage();
            else if (page == Page.Nothing) body.Content = NothingPage();
            else if (page == Page.Menu) body.Content = MenuPage();
            else if (page == Page.Controller) body.Content = ControllerPage();
            else body.Content = ProgramPage(page == Page.Script, page == Page.Focus);
            Refresh();
        }

        private void Refresh()
        {
            chips.Children.Clear();
            var label = SetupUi.Text(text.Get("Loc_Setup_Chosen"), 12, "TextSecondary", wrap: false);
            label.Margin = new Thickness(0, 0, 8, 0);
            chips.Children.Add(label);
            foreach (var choice in state.Chosen)
            {
                var item = choice;
                var name = NameOf(item);
                var chip = SetupUi.Button(name + "  \u2715", () => { state.Remove(item); Refresh(); },
                    text.Format("Loc_Setup_Remove", name));
                chip.Margin = new Thickness(0, 0, 6, 0);
                SetupUi.Primary(chip, true);
                chips.Children.Add(chip);
            }
            var other = state.Other;
            if (other != null)
                chips.Children.Add(SetupUi.Text(other.Tray != null ? text.TrayText(other.Tray)
                    : text.ActionText(other.Action, profile),
                    13, weight: FontWeights.SemiBold, wrap: false));
            if (state.IsEmpty) chips.Children.Add(SetupUi.Text(text.Get("Loc_Setup_NothingChosen"), 12, "TextSecondary", wrap: false));

            notice.Text = state.Notice == PickerNotice.TooManyKeys ? text.Get("Loc_Setup_TooManyKeys")
                : state.Notice == PickerNotice.TooManyButtons ? text.Get("Loc_Setup_TooManyButtons")
                : state.Notice == PickerNotice.Replaced && state.Replaced.HasValue
                    ? text.Format("Loc_Setup_Replaced", text.Get("Loc_Setup_Kind_" + state.Replaced.Value)) : string.Empty;
            notice.Visibility = notice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            chooser.SetLit(state.IsSelected);
            var problem = other != null && other.Tray != null ? ProfileText.CheckTrayAction(other.Tray) : null;
            error.Text = problem == null ? string.Empty : text.Error(problem);
            use.IsEnabled = state.Result() != null && problem == null;
        }

        private string NameOf(InputChoice choice)
        {
            switch (choice.Kind)
            {
                case InputKind.Key: return text.KeyName(choice.Token);
                case InputKind.Mouse: return text.Get("Loc_Setup_Mouse_" + choice.Token);
                case InputKind.Wheel: return text.Get("Loc_Setup_Wheel_" + choice.Token);
                default: return text.OutputName(choice.Token);
            }
        }

        private void Accept()
        {
            var result = state.Result();
            if (result == null || (result.Tray != null && ProfileText.CheckTrayAction(result.Tray) != null)) return;
            Result = result;
            if (IsVisible) DialogResult = true;
        }

        private void OnCaptureKey(KeyEventArgs e, bool down)
        {
            // Only when the hook could not be installed.
            var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            var token = KeyCapture.Token(KeyInterop.VirtualKeyFromKey(key), false);
            e.Handled = true;
            if (hook == null && token != null) Typed(token, down);
        }

        private void Typed(string token, bool down)
        {
            if (!down) { capture.Up(token); return; }
            state.SetKeys(capture.Down(token));
            Refresh();
        }

        private void SetCapturing(bool on)
        {
            if (hook != null) { hook.Dispose(); hook = null; }
            capture.Reset();
            if (on && IsActive)
            {
                hook = new KeyCaptureHook(new WindowInteropHelper(this).Handle, Typed);
                if (!hook.Installed) hook = null;
            }
            captureText.Text = text.Get(on ? "Loc_Setup_CaptureActive" : "Loc_Setup_CaptureIdle");
            captureBox.Background = SetupUi.Color(on ? "#1E3A8A" : "#0A1230");
            captureBox.BorderBrush = on ? Brushes.White : SetupUi.Color("#3B82F6");
        }

        // ── The other pages ──

        private Button Option(string label, bool selected, Action click)
        {
            var button = SetupUi.Button(label, () => { click(); Refresh(); });
            button.Margin = new Thickness(0, 0, 8, 8);
            button.MinWidth = 180;
            button.MinHeight = 40;
            SetupUi.Selected(button, selected);
            return button;
        }

        // The page is rebuilt so that the chosen option is shown.
        private void Pick(Action change)
        {
            change();
            ShowPage();
        }

        private UIElement MediaPage()
        {
            var panel = new WrapPanel();
            foreach (var pair in SetupModel.MediaKeys)
            {
                var token = pair[0];
                panel.Children.Add(Option(text.Get("Loc_Setup_Media_" + pair[1]),
                    state.IsSelected(new InputChoice(InputKind.Key, token)),
                    () => Pick(() => state.SetKeys(new[] { token }))));
            }
            return SetupUi.Scroll(panel);
        }

        private bool IsSystem(string command)
        {
            return state.Other != null && state.Other.Tray != null && state.Other.Tray.Type == "system" &&
                   state.Other.Tray.Command == command;
        }

        private UIElement SystemPage()
        {
            var manager = Option(text.Get("Loc_Setup_System_taskManager") + "   Ctrl + Shift + Esc",
                state.Result() != null && state.Result().Action == "key:11+10+1B",
                () => Pick(() => state.SetKeys(new[] { "11", "10", "1B" })));
            manager.FontSize = 16;
            manager.MinHeight = 56;
            manager.Padding = new Thickness(24, 6, 24, 6);
            manager.HorizontalAlignment = HorizontalAlignment.Left;
            var panel = new WrapPanel();
            foreach (var command in ProfileText.SystemCommands.Where(c => c != "taskManager"))
            {
                var value = command;
                panel.Children.Add(Option(text.Get("Loc_Setup_System_" + value), IsSystem(value),
                    () => Pick(() => state.SetOther(ActionChoice.Run(new TrayAction { Type = "system", Command = value })))));
            }
            var content = SetupUi.Stack(manager);
            // A menu entry cannot hold a button down, so it cannot be the switcher.
            if (!forMenu)
            {
                var switcher = Option(text.Get("Loc_Setup_Switcher"), IsOther(ProfileText.Switcher),
                    () => Pick(() => state.SetOther(ActionChoice.Of(ProfileText.Switcher))));
                switcher.FontSize = 16;
                switcher.MinHeight = 56;
                switcher.Padding = new Thickness(24, 6, 24, 6);
                switcher.HorizontalAlignment = HorizontalAlignment.Left;
                content.Children.Add(switcher);
                content.Children.Add(SetupUi.At(SetupUi.Text(text.Get("Loc_Setup_SwitcherHint"), 12, "TextSecondary"),
                    0, 0, 0, 10));
            }
            foreach (var value in MouseActions())
            {
                var action = value;
                var option = Option(text.ActionText(action, profile), IsOther(action),
                    () => Pick(() => state.SetOther(ActionChoice.Of(action))));
                option.HorizontalAlignment = HorizontalAlignment.Left;
                content.Children.Add(option);
            }
            content.Children.Add(panel);
            content.Children.Add(SetupUi.Text(text.Get("Loc_Setup_SystemConfirm"), 12, "TextSecondary"));
            return SetupUi.Scroll(content);
        }

        private UIElement NothingPage()
        {
            var button = Option(text.Get("Loc_Setup_DoNothing"), state.Other != null && state.Other.Action == "none",
                () => Pick(() => state.SetOther(ActionChoice.Of("none"))));
            button.HorizontalAlignment = HorizontalAlignment.Left;
            return SetupUi.Stack(button, SetupUi.Text(text.Get("Loc_Setup_NothingHint"), 12, "TextSecondary"));
        }

        private IEnumerable<string> MouseActions()
        {
            if (!MouseLayouts.Supported()) yield break;
            yield return MouseLayouts.Toggle;
            if (Layout && !forMenu) yield return MouseLayouts.Slow;
        }

        private bool IsOther(string action)
        {
            return state.Other != null && state.Other.Action == action;
        }

        private UIElement MenuPage()
        {
            var panel = new WrapPanel();
            foreach (var menu in profile != null ? profile.Menus : new List<RadialMenu>())
            {
                var action = RadialModel.MenuAction + menu.Id;
                panel.Children.Add(Option(menu.Name, IsOther(action),
                    () => Pick(() => state.SetOther(ActionChoice.Of(action)))));
            }
            if (panel.Children.Count == 0)
                return SetupUi.Text(text.Get("Loc_Radial_PickerNoMenus"), 13, "TextSecondary");
            return SetupUi.Scroll(SetupUi.Stack(panel,
                SetupUi.Text(text.Get("Loc_Radial_PickerMenuHint"), 12, "TextSecondary")));
        }

        private UIElement ControllerPage()
        {
            var panel = new WrapPanel();
            foreach (var command in ProfileText.TypeCommands)
            {
                var action = "type:" + command;
                panel.Children.Add(Option(text.ActionText(action, profile), IsOther(action),
                    () => Pick(() => state.SetOther(ActionChoice.Of(action)))));
            }
            return SetupUi.Scroll(SetupUi.Stack(panel,
                SetupUi.Text(text.Get("Loc_Radial_PickerTypeHint"), 12, "TextSecondary")));
        }

        private UIElement WebsitePage()
        {
            var current = Current("url");
            urlBox = SetupUi.Box(current != null ? current.Url : "https://", text.Get("Loc_Setup_Address"));
            urlBox.TextChanged += (s, e) =>
            {
                var url = urlBox.Text.Trim();
                if (url.Length == 0 || url == "https://") state.Clear();
                else state.SetOther(ActionChoice.Run(new TrayAction { Type = "url", Url = url }));
                Refresh();
            };
            var panel = SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_Address")), urlBox);
            panel.MaxWidth = 700;
            panel.HorizontalAlignment = HorizontalAlignment.Stretch;
            return panel;
        }

        private TrayAction Current(string type)
        {
            var other = state.Other;
            return other != null && other.Tray != null && other.Tray.Type == type ? other.Tray : null;
        }

        private UIElement ProgramPage(bool script, bool focus)
        {
            var current = Current(script ? "script" : "launch");
            // "Open an app" and "Open or focus an app" keep their own forms.
            if (current != null && !script && current.OpenOrFocus != focus) current = null;
            var form = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            Func<string, TextBox, Action<TextBox>, UIElement> field = (label, box, browse) =>
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 8) };
                if (browse != null)
                {
                    var button = SetupUi.Button(text.Get("Loc_Setup_Browse"), () => browse(box), label);
                    button.Margin = new Thickness(8, 0, 0, 0);
                    DockPanel.SetDock(button, Dock.Right);
                    row.Children.Add(button);
                }
                row.Children.Add(box);
                return SetupUi.Stack(SetupUi.Text(label), row);
            };

            pathBox = SetupUi.Box(current != null ? current.Path : null, text.Get("Loc_Setup_File"));
            argumentBox = SetupUi.Box(current != null && current.Arguments != null
                ? string.Join(Environment.NewLine, current.Arguments.ToArray()) : null, text.Get("Loc_Setup_Arguments"));
            argumentBox.AcceptsReturn = true;
            argumentBox.MinHeight = 60;
            argumentBox.VerticalContentAlignment = VerticalAlignment.Top;
            folderBox = SetupUi.Box(current != null ? current.WorkingDirectory : null, text.Get("Loc_Setup_Folder"));
            hiddenBox = SetupUi.Switch(text.Get("Loc_Setup_Hidden"), current != null && current.Hidden, v => FormChanged(script, focus));
            focusBox = SetupUi.Switch(text.Get("Loc_Setup_FocusRunning"),
                current == null || current.FocusIfRunning, v => FormChanged(script, focus));
            foreach (var box in new[] { pathBox, argumentBox, folderBox }) box.TextChanged += (s, e) => FormChanged(script, focus);

            form.Children.Add(field(text.Get(script ? "Loc_Setup_ScriptFile" : "Loc_Setup_File"), pathBox, box =>
            {
                var dialog = new OpenFileDialog
                {
                    Filter = script ? "Scripts|*.ps1;*.bat;*.cmd;*.py;*.ahk" : "Programs|*.exe;*.lnk",
                    DereferenceLinks = false
                };
                if (dialog.ShowDialog(this) == true) box.Text = dialog.FileName;
            }));
            form.Children.Add(field(text.Get("Loc_Setup_Arguments"), argumentBox, null));
            form.Children.Add(field(text.Get("Loc_Setup_Folder"), folderBox, box =>
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = dialog.SelectedPath;
            }));
            form.Children.Add(hiddenBox);
            if (!script)
            {
                if (focus) form.Children.Add(SetupUi.Text(text.Get("Loc_Setup_OpenOrFocusHint"), 12, "TextSecondary"));
                else
                {
                    focusBox.Margin = new Thickness(0, 6, 0, 0);
                    form.Children.Add(focusBox);
                }
                return Two(SetupUi.Scroll(form), RunningList());
            }
            form.MaxWidth = 760;
            return SetupUi.Scroll(form);
        }

        private static Grid Two(UIElement left, UIElement right)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(left);
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            return grid;
        }

        private UIElement RunningList()
        {
            var list = new ListBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                DisplayMemberPath = "Name",
                ItemContainerStyle = (Style)FindResource("SetupListItem")
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list, text.Get("Loc_Setup_RunningPrograms"));
            list.SelectionChanged += (s, e) =>
            {
                var program = list.SelectedItem as RunningProgram;
                if (program != null && pathBox != null) pathBox.Text = program.Path;
            };
            var dispatcher = Dispatcher;
            // Listing opens every program with a window; not on the UI thread.
            if (IsLoaded)
                Task.Run(() => RunningProgramsService.List()).ContinueWith(task =>
                {
                    if (!task.IsFaulted) dispatcher.BeginInvoke(new Action(() => list.ItemsSource = task.Result));
                });
            var dock = new DockPanel();
            var title = SetupUi.Text(text.Get("Loc_Setup_RunningPrograms"));
            DockPanel.SetDock(title, Dock.Top);
            dock.Children.Add(title);
            dock.Children.Add(list);
            return SetupUi.Card(dock, 10);
        }

        private void FormChanged(bool script, bool focus)
        {
            var path = pathBox.Text.Trim().Trim('"');
            if (path.Length == 0) state.Clear();
            else
                state.SetOther(ActionChoice.Run(new TrayAction
                {
                    Type = script ? "script" : "launch",
                    Path = path,
                    Arguments = SetupModel.Arguments(argumentBox.Text),
                    WorkingDirectory = folderBox.Text.Trim().Length > 0 ? folderBox.Text.Trim() : null,
                    Hidden = hiddenBox.IsChecked == true,
                    FocusIfRunning = !script && (focus || focusBox.IsChecked == true),
                    OpenOrFocus = focus
                }));
            Refresh();
        }

        private UIElement SearchPage()
        {
            var query = search.Text;
            var found = new List<Tuple<string, string, bool, Action>>();
            Action<string, InputKind, string> input = (kind, type, token) =>
            {
                var choice = new InputChoice(type, token);
                found.Add(Tuple.Create(kind, NameOf(choice), state.IsSelected(choice), (Action)(() => state.Toggle(choice))));
            };
            foreach (var key in KeyCatalogue.Keys)
                input(text.Get("Loc_Setup_Kind_Key"), InputKind.Key, key.Token);
            foreach (var button in ProfileText.MouseButtons) input(text.Get("Loc_Setup_Kind_Mouse"), InputKind.Mouse, button);
            foreach (var direction in ProfileText.WheelDirections) input(text.Get("Loc_Setup_Kind_Wheel"), InputKind.Wheel, direction);
            foreach (var source in ProfileText.Sources.Where(s => !BackButtonMapping.ButtonNames.Contains(s)))
                if (text.ControllerType != ControllerTypes.Xbox || source != "TouchpadClick")
                    input(text.Get("Loc_Setup_Kind_Pad"), InputKind.Pad, source);
            if (text.ControllerType == ControllerTypes.DualSense) input(text.Get("Loc_Setup_Kind_Pad"), InputKind.Pad, ProfileText.Mute);
            var system = text.Get("Loc_Setup_Page_System");
            found.Add(Tuple.Create(system, text.Get("Loc_Setup_System_taskManager") + " (Ctrl + Shift + Esc)", false,
                (Action)(() => state.SetKeys(new[] { "11", "10", "1B" }))));
            foreach (var command in ProfileText.SystemCommands.Where(c => c != "taskManager"))
            {
                var value = command;
                found.Add(Tuple.Create(system, text.Get("Loc_Setup_System_" + value), IsSystem(value),
                    (Action)(() => state.SetOther(ActionChoice.Run(new TrayAction { Type = "system", Command = value })))));
            }

            foreach (var value in MouseActions())
            {
                var action = value;
                found.Add(Tuple.Create(system, text.ActionText(action, profile), IsOther(action),
                    (Action)(() => state.SetOther(ActionChoice.Of(action)))));
            }
            if (!forMenu)
                found.Add(Tuple.Create(system, text.Get("Loc_Setup_Switcher"), IsOther(ProfileText.Switcher),
                    (Action)(() => state.SetOther(ActionChoice.Of(ProfileText.Switcher)))));
            foreach (var command in ProfileText.TypeCommands)
            {
                var action = "type:" + command;
                found.Add(Tuple.Create(text.Get("Loc_Setup_Page_Controller"), text.ActionText(action, profile),
                    IsOther(action), (Action)(() => state.SetOther(ActionChoice.Of(action)))));
            }
            if (!forMenu && profile != null && !Layout)
                foreach (var menu in profile.Menus)
                {
                    var action = RadialModel.MenuAction + menu.Id;
                    found.Add(Tuple.Create(text.Get("Loc_Setup_Page_Menu"), menu.Name, IsOther(action),
                        (Action)(() => state.SetOther(ActionChoice.Of(action)))));
                }

            var panel = new WrapPanel();
            foreach (var item in found.Where(f => SetupModel.SearchHit(f.Item1, f.Item2, query)).Take(80))
            {
                var action = item.Item4;
                panel.Children.Add(Option(item.Item1 + ": " + item.Item2, item.Item3, () => { action(); ShowPage(); }));
            }
            if (panel.Children.Count == 0) panel.Children.Add(SetupUi.Text(text.Get("Loc_Setup_NothingFound"), 13, "TextSecondary"));
            return SetupUi.Scroll(panel);
        }
    }
}
