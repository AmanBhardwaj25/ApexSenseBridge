using ApexSenseBridgeTray.Common;
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // A one-second note saying that mouse mode went on or off. It never takes focus
    // and clicks go through it.
    internal sealed class MouseNote : Window
    {
        private const int ExtendedStyle = -20;
        private const int Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
        private static MouseNote shown;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);

        internal static string TextFor(bool on)
        {
            return LocalizationManager.Get(on ? "Loc_Mouse_NoteOn" : "Loc_Mouse_NoteOff");
        }

        internal static void Display(bool on)
        {
            if (shown != null) shown.Close();
            var note = shown = new MouseNote(TextFor(on));
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                note.Close();
            };
            note.Show();
            timer.Start();
        }

        internal MouseNote(string message)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            IsHitTestVisible = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x0B, 0x12, 0x26)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(28, 14, 28, 14),
                Child = new TextBlock { Text = message, FontSize = 24, Foreground = Brushes.White }
            };
            SourceInitialized += (s, e) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowLong(handle, ExtendedStyle,
                    GetWindowLong(handle, ExtendedStyle) | Transparent | ToolWindow | NoActivate);
            };
            // Near the bottom of the main screen.
            SizeChanged += (s, e) =>
            {
                var area = SystemParameters.WorkArea;
                Left = area.Left + (area.Width - ActualWidth) / 2;
                Top = area.Bottom - ActualHeight - 48;
            };
            Closed += (s, e) => { if (shown == this) shown = null; };
        }
    }
}
