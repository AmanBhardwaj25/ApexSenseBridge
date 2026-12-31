using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace ApexSenseBridgeTray
{
    // A short message over whatever is in front. It never takes focus or clicks,
    // so a game keeps both. It does not show over exclusive fullscreen.
    internal sealed class ControllerNoticeWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x20;
        private const int WsExToolWindow = 0x80;
        private const int WsExLayered = 0x80000;
        private const int WsExNoActivate = 0x08000000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;
        private static readonly IntPtr Topmost_ = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after,
            int x, int y, int width, int height, uint flags);

        private readonly TextBlock text;
        private readonly DispatcherTimer hideTimer;

        internal ControllerNoticeWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            Left = Top = -32000;
            text = new TextBlock
            {
                Foreground = Brushes.White,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 460
            };
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(235, 28, 28, 30)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(24, 14, 24, 14),
                Child = text
            };
            hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            hideTimer.Tick += (s, e) => { hideTimer.Stop(); Hide(); };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GwlExStyle, GetWindowLong(handle, GwlExStyle) |
                WsExTransparent | WsExNoActivate | WsExToolWindow | WsExLayered);
        }

        internal void ShowMessage(string message)
        {
            var focused = Common.NativeMethods.GetForegroundWindow();
            text.Text = message;
            hideTimer.Stop();
            Show();
            UpdateLayout();
            Place(focused);
            hideTimer.Start();
        }

        // Lower middle of the focused window's monitor. Every value here is in this
        // process's pixels, so no DPI conversion is needed. Twice, because moving
        // to a monitor with another scale can change the window's size.
        private void Place(IntPtr focused)
        {
            var handle = new WindowInteropHelper(this).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(focused, MonitorDefaultToNearest), ref info)) return;
            for (int pass = 0; pass < 2; pass++)
            {
                Rect own;
                if (!GetWindowRect(handle, out own)) return;
                int width = own.Right - own.Left, height = own.Bottom - own.Top;
                int x = info.Work.Left + (info.Work.Right - info.Work.Left - width) / 2;
                int y = info.Work.Bottom - height - (info.Work.Bottom - info.Work.Top) / 8;
                SetWindowPos(handle, Topmost_, x, y, 0, 0, SwpNoSize | SwpNoActivate);
                UpdateLayout();
            }
        }
    }
}
