using ApexSenseBridgeTray.Common;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The fallback for real keyboards: a field, or a key press to copy. With a
    // controller A keeps what is there and B cancels.
    internal sealed class PlainTextEntry : ITextEntry
    {
        private readonly Grid view = new Grid { Visibility = Visibility.Collapsed, Background = SetupUi.Color("#D0050A16") };
        private readonly TextBlock title = new TextBlock();
        private readonly ContentControl field = new ContentControl { Focusable = false };
        private readonly KeyCapture capture = new KeyCapture();
        private readonly List<string> keys = new List<string>();
        private Func<string> value;
        private Action<string> finished;

        internal PlainTextEntry()
        {
            title.Foreground = SetupUi.Color("#F4F6FB");
            title.FontSize = 28;
            title.TextWrapping = TextWrapping.Wrap;
            title.Margin = new Thickness(0, 0, 0, 16);
            var stack = new StackPanel
            { Width = 640, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(title);
            stack.Children.Add(field);
            view.Children.Add(stack);
        }

        public FrameworkElement View { get { return view; } }
        public bool IsOpen { get { return finished != null; } }

        public void EditText(TextRequest request, Action<string> done)
        {
            var box = request.Hide ? (Control)new PasswordBox { Password = request.Text, MaxLength = request.MaximumLength }
                : new TextBox { Text = request.Text, MaxLength = request.MaximumLength };
            box.FontSize = 28;
            box.Padding = new Thickness(10, 6, 10, 6);
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter && e.Key != Key.Escape) return;
                e.Handled = true;
                Finish(e.Key == Key.Enter ? value() : null);
            };
            var password = box as PasswordBox;
            var text = box as TextBox;
            value = () => password != null ? password.Password : text.Text;
            Open(request.Title, box, done);
        }

        public void PickKey(string heading, Action<string> done)
        {
            capture.Reset();
            keys.Clear();
            var target = new TextBox { IsReadOnly = true, FontSize = 28, Padding = new Thickness(10, 6, 10, 6) };
            target.PreviewKeyDown += (s, e) =>
            {
                e.Handled = true;
                var token = Token(e);
                if (token == null || e.IsRepeat) return;
                keys.Clear();
                keys.AddRange(capture.Down(token));
                target.Text = string.Join(" + ", keys.ToArray());
            };
            target.PreviewKeyUp += (s, e) =>
            {
                e.Handled = true;
                var token = Token(e);
                if (token != null) capture.Up(token);
                // The first release ends it: the combination is complete then.
                if (keys.Count > 0) Finish(value());
            };
            value = () => keys.Count > 0 ? "key:" + string.Join("+", keys.ToArray()) : null;
            Open(heading, target, done);
        }

        public void Handle(PadEvent input)
        {
            if (!IsOpen || input.Phase != PadPhase.Press) return;
            if (input.Button == PadButton.B) Finish(null);
            else if (input.Button == PadButton.A) Finish(value());
        }

        public void Cancel()
        {
            Finish(null);
        }

        private static string Token(KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var code = KeyInterop.VirtualKeyFromKey(key);
            return code > 0 ? KeyCapture.Token(code, false) : null;
        }

        private void Open(string heading, Control control, Action<string> done)
        {
            Cancel();
            title.Text = heading ?? string.Empty;
            field.Content = control;
            finished = done;
            view.Visibility = Visibility.Visible;
            control.Focus();
        }

        private void Finish(string result)
        {
            var done = finished;
            if (done == null) return;
            finished = null;
            field.Content = null;
            view.Visibility = Visibility.Collapsed;
            done(result);
        }
    }
}
