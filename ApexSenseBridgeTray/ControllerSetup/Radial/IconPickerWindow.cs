using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Services;
using Microsoft.Win32;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // An entry's icon: a built-in one, a picture file or the program's own.
    internal sealed class IconPickerWindow : Window
    {
        private readonly SetupText text;
        private readonly string current;
        private readonly string dataRoot;
        private readonly TextBox search;
        private readonly WrapPanel icons = new WrapPanel();
        private readonly TextBlock error;

        // The chosen icon value, "" for automatic; null when nothing was chosen.
        internal string Result { get; private set; }

        internal IconPickerWindow(SetupText text, string current, string dataRoot)
        {
            this.text = text;
            this.current = current ?? string.Empty;
            this.dataRoot = dataRoot;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/ControllerSetup/SetupStyles.xaml", UriKind.Relative) });
            Title = text.Get("Loc_Radial_Icon");
            Width = 720;
            Height = 580;
            MinWidth = 520;
            MinHeight = 420;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = SetupUi.Color("#0B1430");
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI, sans-serif");
            WindowChrome.SetWindowChrome(this, new WindowChrome
            { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0) });

            var head = new DockPanel();
            var close = SetupUi.Button("\u2715", Close, text.Get("Loc_Cancel"));
            DockPanel.SetDock(close, Dock.Right);
            search = SetupUi.Box(null, text.Get("Loc_Radial_SearchIcons"));
            search.Width = 220;
            search.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(search, Dock.Right);
            foreach (var element in new FrameworkElement[] { close, search }) WindowChrome.SetIsHitTestVisibleInChrome(element, true);
            head.Children.Add(close);
            head.Children.Add(search);
            var label = SetupUi.Text(text.Get("Loc_Radial_SearchIcons"), 11.5, "TextSecondary", wrap: false);
            label.HorizontalAlignment = HorizontalAlignment.Right;
            label.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(label, Dock.Right);
            head.Children.Add(label);
            head.Children.Add(SetupUi.Text(text.Get("Loc_Radial_Icon"), 16, weight: FontWeights.SemiBold, wrap: false));

            var sources = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
            sources.Children.Add(SourceButton("Loc_Radial_IconAuto", this.current.Length == 0, () => Choose(string.Empty)));
            sources.Children.Add(SourceButton("Loc_Radial_IconApp", this.current == RadialIcons.App,
                () => Choose(RadialIcons.App)));
            sources.Children.Add(SourceButton("Loc_Radial_IconBrowse",
                this.current.StartsWith(RadialIcons.FilePrefix, StringComparison.Ordinal), Browse));
            error = SetupUi.Text(string.Empty, 12, "SetupError");

            var top = SetupUi.Stack(head, sources, SetupUi.Text(text.Get("Loc_Radial_IconAppHint"), 11.5, "TextSecondary"),
                error);
            var dock = new DockPanel { Margin = new Thickness(16, 10, 16, 12) };
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            dock.Children.Add(SetupUi.Scroll(icons));
            Content = new Border { Child = dock, BorderThickness = new Thickness(1), BorderBrush = SetupUi.Color("#3B82F6") };

            search.TextChanged += (s, e) => Fill();
            Fill();
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
            WindowCorners.ApplyRounded(this);
            Loaded += (s, e) => search.Focus();
            StartGamepad();
        }

        private Button SourceButton(string key, bool on, Action click)
        {
            var button = SetupUi.Button(text.Get(key), click);
            button.Margin = new Thickness(0, 0, 8, 6);
            SetupUi.Selected(button, on);
            return button;
        }

        private void Fill()
        {
            icons.Children.Clear();
            foreach (var icon in RadialIcons.All.Where(i => i[0] != "nothing"))
            {
                var value = icon[0];
                var name = text.Get("Loc_Radial_Icon_" + value);
                if (!SetupModel.Matches(name + " " + value, search.Text)) continue;
                var drawing = RadialDrawing.Icon(icon[1], 30, Brushes.White);
                var holder = new Border { Child = drawing, Width = 30, Height = 30 };
                var button = SetupUi.Button(holder, () => Choose(value), name);
                button.Width = button.Height = 56;
                button.Padding = new Thickness(0);
                button.Margin = new Thickness(0, 0, 6, 6);
                button.ToolTip = name;
                AutomationProperties.SetAutomationId(button, "icon-" + value);
                SetupUi.Selected(button, value == current);
                icons.Children.Add(button);
            }
            if (icons.Children.Count == 0)
                icons.Children.Add(SetupUi.Text(text.Get("Loc_Setup_NothingFound"), 13, "TextSecondary"));
        }

        internal void Choose(string value)
        {
            Result = value;
            if (IsVisible) DialogResult = true;
        }

        private void Browse()
        {
            var dialog = new OpenFileDialog
            { Filter = "Images|" + string.Join(";", RadialIcons.ImageExtensions.Select(e => "*" + e).ToArray()) };
            if (dialog.ShowDialog(this) != true) return;
            var value = RadialIcons.Import(dataRoot, dialog.FileName);
            if (value == null) error.Text = text.Get("Loc_Radial_IconBad");
            else Choose(value);
        }

        private void StartGamepad()
        {
            var pad = new GamepadNavigationService(this);
            var root = (FrameworkElement)Content;
            pad.UpPressed += () => SetupUi.Move(root, FocusNavigationDirection.Up);
            pad.DownPressed += () => SetupUi.Move(root, FocusNavigationDirection.Down);
            pad.LeftPressed += () => SetupUi.Move(root, FocusNavigationDirection.Left);
            pad.RightPressed += () => SetupUi.Move(root, FocusNavigationDirection.Right);
            pad.ActionPressed += action =>
            {
                if (action == GamepadButtonAction.Select) SetupUi.Activate();
                else if (action == GamepadButtonAction.ActionY) { search.Focus(); VirtualKeyboardService.Show(); }
                else if (action == GamepadButtonAction.Back) Close();
            };
        }
    }
}
