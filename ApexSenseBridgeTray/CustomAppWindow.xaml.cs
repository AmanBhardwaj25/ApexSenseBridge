using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray
{
    // Adds or edits a custom entry. Saves into the settings object; the caller
    // writes the settings file.
    public partial class CustomAppWindow : Window
    {
        private readonly TraySettings settings;
        private readonly GamepadNavigationService gamepadNav;
        private readonly List<string> paths = new List<string>();
        private readonly List<Button> removeButtons = new List<Button>();
        private string suggestedName = string.Empty;
        private FrameworkElement highlighted;
        private int navIndex = -1;

        internal string SavedId { get; private set; }

        internal CustomAppWindow(TraySettings settings, string id)
        {
            InitializeComponent();
            this.settings = settings;
            SavedId = id;
            var app = settings.GetCustomApp(id);
            Title = LocalizationManager.Get(app != null ? "Loc_CustomEditTitle" : "Loc_CustomAdd");
            TxtTitle.Text = Title;
            if (app != null)
            {
                TxtName.Text = app.Name;
                ChkBridge.IsChecked = app.StartBridge;
                paths.AddRange(app.Executables);
            }
            RebuildPaths();

            gamepadNav = new GamepadNavigationService(this);
            gamepadNav.UpPressed += () => Move(-1);
            gamepadNav.DownPressed += () => Move(1);
            gamepadNav.LeftPressed += () => Move(-1);
            gamepadNav.RightPressed += () => Move(1);
            gamepadNav.ActionPressed += OnGamepadAction;
            gamepadNav.ScrollRequested += OnGamepadScroll;
            gamepadNav.DirectionNavigated += direction => { };
            gamepadNav.InputModeChanged += gamepad => { if (!gamepad) ClearHighlight(); };
            PreviewKeyDown += OnPreviewKeyDown;
            GotKeyboardFocus += OnKeyboardFocusMoved;
        }

        private void RebuildPaths()
        {
            ClearHighlight();
            PnlPaths.Children.Clear();
            removeButtons.Clear();
            foreach (var path in paths)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var remove = new Button
                {
                    Style = (Style)FindResource("BtnRound"),
                    Content = "✕",
                    Focusable = true,
                    Margin = new Thickness(10, 0, 0, 0),
                    Tag = path,
                    ToolTip = LocalizationManager.Get("Loc_CustomRemoveProgram")
                };
                System.Windows.Automation.AutomationProperties.SetName(remove, (string)remove.ToolTip + " " + path);
                remove.Click += OnRemovePathClick;
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(new TextBlock
                {
                    Text = path,
                    ToolTip = path,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary")
                });
                removeButtons.Add(remove);
                PnlPaths.Children.Add(row);
            }
            bool launcher = CustomAppRules.IsLauncher(paths);
            ChkBridge.IsEnabled = !launcher;
            if (launcher) ChkBridge.IsChecked = false;
            TxtBridgeHint.Text = LocalizationManager.Get(
                launcher ? "Loc_CustomLauncherNoBridge" : "Loc_CustomStartBridgeHint");
        }

        private void ShowError(string key, string detail)
        {
            TxtError.Visibility = key != null ? Visibility.Visible : Visibility.Collapsed;
            TxtError.Text = key != null ? LocalizationManager.Format(key, detail ?? string.Empty) : string.Empty;
        }

        internal void AddExecutable(string path, string description = null)
        {
            var normalized = CustomApp.NormalizePath(path);
            var refusal = CustomAppRules.RefusalKey(path);
            if (refusal != null)
            {
                ShowError(refusal, path);
                return;
            }
            var owner = settings.FindExecutableOwner(normalized, SavedId);
            if (owner != null)
            {
                ShowError("Loc_CustomErrorConflict", owner);
                return;
            }
            ShowError(null, null);
            if (paths.Contains(normalized, StringComparer.OrdinalIgnoreCase)) return;
            paths.Add(normalized);
            if (paths.Count == 1 && (string.IsNullOrWhiteSpace(TxtName.Text) || TxtName.Text == suggestedName))
            {
                suggestedName = description ?? RunningProgramsService.DescribeExecutable(normalized);
                TxtName.Text = suggestedName;
            }
            RebuildPaths();
        }

        private void OnRemovePathClick(object sender, RoutedEventArgs e)
        {
            paths.Remove((string)((Button)sender).Tag);
            ShowError(null, null);
            RebuildPaths();
        }

        private void OnBrowseClick(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", CheckFileExists = true, Multiselect = true };
            if (picker.ShowDialog(this) != true) return;
            foreach (var file in picker.FileNames) AddExecutable(file);
        }

        private void OnRunningClick(object sender, RoutedEventArgs e)
        {
            ShowRunningPrograms(RunningProgramsService.List());
        }

        internal void ShowRunningPrograms(IList<RunningProgram> programs)
        {
            ClearHighlight();
            PnlRunningRows.Children.Clear();
            foreach (var program in programs)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = program.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock
                {
                    Text = program.Path,
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondary")
                });
                var row = new Button
                {
                    Style = (Style)FindResource("BtnSecondary"),
                    Content = text,
                    Tag = program,
                    ToolTip = program.Path,
                    Focusable = true,
                    Padding = new Thickness(16, 6, 16, 6),
                    Margin = new Thickness(0, 0, 0, 8),
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                row.Click += OnRunningRowClick;
                PnlRunningRows.Children.Add(row);
            }
            if (programs.Count == 0)
                PnlRunningRows.Children.Add(new TextBlock
                {
                    Text = LocalizationManager.Get("Loc_CustomRunningEmpty"),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextMuted")
                });
            SetRunningVisible(true);
            navIndex = -1;
            if (gamepadNav.IsGamepadActive) Move(1);
        }

        private void SetRunningVisible(bool visible)
        {
            PnlRunning.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ScrollForm.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            PnlFooter.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnRunningRowClick(object sender, RoutedEventArgs e)
        {
            var program = (RunningProgram)((Button)sender).Tag;
            LeaveRunning();
            AddExecutable(program.Path, program.Name);
        }

        private void OnRunningBackClick(object sender, RoutedEventArgs e)
        {
            LeaveRunning();
        }

        private void LeaveRunning()
        {
            ClearHighlight();
            SetRunningVisible(false);
            navIndex = -1;
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            var id = SavedId;
            string detail;
            var error = settings.TrySaveCustomApp(ref id, new CustomApp
            {
                Name = TxtName.Text,
                StartBridge = ChkBridge.IsChecked == true,
                Executables = paths.ToList()
            }, out detail);
            if (error != null)
            {
                ShowError(error, detail);
                return;
            }
            SavedId = id;
            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            Close();
        }

        // ── Controller navigation ──
        private List<FrameworkElement> NavElements()
        {
            var items = new List<FrameworkElement>();
            if (PnlRunning.Visibility == Visibility.Visible)
            {
                items.AddRange(PnlRunningRows.Children.OfType<Button>());
                items.Add(BtnRunningBack);
                return items;
            }
            items.Add(BrdName);
            items.AddRange(removeButtons);
            items.AddRange(new FrameworkElement[] { BtnBrowse, BtnRunning, RowBridge, BtnCancel, BtnSave });
            return items;
        }

        private void Move(int delta)
        {
            var items = NavElements();
            ClearHighlight();
            navIndex = Math.Max(0, Math.Min(items.Count - 1, navIndex + delta));
            Highlight(items[navIndex]);
        }

        private void Highlight(FrameworkElement element)
        {
            highlighted = element;
            element.BringIntoView();
            FocusRingAdorner.Show(element);
        }

        private void ClearHighlight()
        {
            if (highlighted != null) FocusRingAdorner.Hide(highlighted);
            highlighted = null;
        }

        private void OnGamepadAction(GamepadButtonAction action)
        {
            if (action == GamepadButtonAction.Back)
            {
                if (PnlRunning.Visibility == Visibility.Visible) LeaveRunning();
                else Close();
                return;
            }
            if (action != GamepadButtonAction.Select || highlighted == null) return;
            var button = highlighted as Button;
            if (button != null) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else if (highlighted == RowBridge && ChkBridge.IsEnabled) ChkBridge.IsChecked = ChkBridge.IsChecked != true;
            else if (highlighted == BrdName)
            {
                TxtName.Focus();
                VirtualKeyboardService.Show();
            }
        }

        private void OnGamepadScroll(double delta)
        {
            var scroll = PnlRunning.Visibility == Visibility.Visible ? ScrollRunning : ScrollForm;
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset + delta);
        }

        // Keyboard users move with Tab; show the same ring as the rest of the app.
        private void OnKeyboardFocusMoved(object sender, KeyboardFocusChangedEventArgs e)
        {
            var element = e.NewFocus as FrameworkElement;
            if (element == null || !(InputManager.Current.MostRecentInputDevice is KeyboardDevice)) return;
            ClearHighlight();
            var items = NavElements();
            var target = element == TxtName ? BrdName : element == ChkBridge ? RowBridge : element;
            navIndex = items.IndexOf(target);
            if (navIndex >= 0) Highlight(target);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                OnGamepadAction(GamepadButtonAction.Back);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && TxtName.IsKeyboardFocused)
            {
                OnSaveClick(BtnSave, null);
                e.Handled = true;
            }
        }

        private void OnWindowDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            gamepadNav.Dispose();
            base.OnClosed(e);
        }
    }
}
