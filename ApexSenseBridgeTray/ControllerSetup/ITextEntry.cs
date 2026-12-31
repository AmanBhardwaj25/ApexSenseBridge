using System;
using System.Windows;

namespace ApexSenseBridgeTray.ControllerSetup
{
    internal sealed class TextRequest
    {
        internal string Title;
        internal string Text = string.Empty;
        internal int MaximumLength = 256;
        // Shown as dots, for passwords.
        internal bool Hide;
    }

    // Typing inside one of our own views. The view puts View on top of its content,
    // passes it every pad event while IsOpen, and never sees the text before done.
    // Both requests call done once, on the UI thread, with null when cancelled.
    internal interface ITextEntry
    {
        FrameworkElement View { get; }
        bool IsOpen { get; }
        void EditText(TextRequest request, Action<string> done);
        // One key or combination in a profile's form, for example "key:11+10+1B".
        void PickKey(string title, Action<string> done);
        void Handle(PadEvent input);
        void Cancel();
    }

    internal static class TextEntries
    {
        // The on-screen keyboard replaces the plain fields for real keyboards here.
        internal static Func<ITextEntry> Create = () => new PlainTextEntry();
    }
}
