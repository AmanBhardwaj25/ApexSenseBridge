using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The mouse and keyboard layout, edited with the button, combination and stick pages.
    internal sealed partial class ControllerSetupView
    {
        private Section mouseTab = Section.Buttons;

        private bool Mouse { get { return section == Section.Mouse; } }

        private bool Shows(Section value) { return (Mouse ? mouseTab : section) == value; }

        // What is read and written: the app's profile, or its mouse layout.
        private string EditKey { get { return Mouse ? MouseLayouts.For(app.Key) : app.Key; } }

        internal void SetMouseTab(Section value)
        {
            FlushPending();
            StopPressMode();
            mouseTab = value;
            picking = null;
            error = null;
            Render();
        }

        // The tabs, the automatic switch and the warning above the page.
        private void FrameMouse()
        {
            var top = new StackPanel { Margin = new Thickness(0, 0, 8, 6) };
            var tabs = new WrapPanel();
            foreach (var value in new[] { Section.Buttons, Section.Combos, Section.Sticks })
            {
                var target = value;
                var button = Id(SetupUi.Button(text.Get("Loc_Setup_Section_" + value), () => SetMouseTab(target)),
                    "mouse-" + value);
                button.Margin = new Thickness(0, 0, 6, 4);
                SetupUi.Selected(button, value == mouseTab);
                tabs.Children.Add(button);
            }
            top.Children.Add(tabs);
            top.Children.Add(SetupUi.Text(text.Get("Loc_Mouse_Hint"), 11.5, "TextSecondary"));
            if (Global)
            {
                var auto = Id(SetupUi.Switch(text.Get("Loc_Mouse_Auto"), host.Settings.MouseModeAutomatic, on =>
                {
                    host.Settings.MouseModeAutomatic = on;
                    host.Settings.TrySave();
                    var coordinator = host.Remapping;
                    if (coordinator != null) coordinator.ApplyAutomaticMouse();
                }), "mouse-auto");
                auto.Margin = new Thickness(0, 6, 0, 0);
                top.Children.Add(auto);
                top.Children.Add(SetupUi.Text(text.Get("Loc_Mouse_AutoHint"), 11.5, "TextSecondary"));
            }
            if (!MouseLayouts.HasWayOut(profile, host.Profiles.Read(app.Key)))
                top.Children.Add(Id(SetupUi.Text("\u26A0 " + text.Get("Loc_Mouse_NoWayOut"), 12.5, "SetupWarn",
                    FontWeights.SemiBold), "mouse-no-way-out"));

            var content = page.Content as UIElement;
            page.Content = null;
            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            if (content != null) dock.Children.Add(content);
            page.Content = dock;
        }
    }
}
