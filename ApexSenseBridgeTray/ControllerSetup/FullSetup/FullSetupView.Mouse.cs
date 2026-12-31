using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The mouse and keyboard layout: the button, combination and stick pages of it.
    internal sealed partial class FullSetupView
    {
        private Page mouseTab = Page.Buttons;

        private bool Mouse { get { return page == Page.Mouse; } }

        private string BaseKey { get { return global ? RemapProfile.GlobalKey : card.Key; } }

        private Layer MouseLayer()
        {
            return new Layer
            {
                Build = BuildMouse,
                Hint = mouseTab == Page.Buttons ? "Loc_Full_HintButtons"
                    : mouseTab == Page.Sticks ? "Loc_Full_HintSticks" : "Loc_Full_HintList"
            };
        }

        private UIElement BuildMouse()
        {
            var panel = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);
            var row = new WrapPanel();
            top.Children.Add(row);
            var number = 0;
            foreach (var value in new[] { Page.Buttons, Page.Combos, Page.Sticks })
            {
                var target = value;
                var tab = Chip(PageName(value), value == mouseTab);
                row.Children.Add(tab);
                Add(new Item
                {
                    Id = "mouse:" + value, X = number++ * 200, Y = -50,
                    Press = () => { mouseTab = target; Show(Page.Mouse); }
                }, tab);
            }
            if (global)
            {
                var on = model.Settings.MouseModeAutomatic;
                var auto = Chip(Get("Loc_Mouse_Auto") + ": " + OnOff(on), on);
                row.Children.Add(auto);
                Add(new Item
                {
                    Id = "mouse-auto", X = 900, Y = -50, Press = () =>
                    {
                        model.Settings.MouseModeAutomatic = !on;
                        model.Settings.TrySave();
                        if (model.AutomaticMouseChanged != null) model.AutomaticMouseChanged();
                        Render();
                    }
                }, auto);
            }
            var question = Get(global ? "Loc_Global_Restore" : "Loc_Global_ResetApp");
            var reset = Chip(question);
            row.Children.Add(reset);
            Add(new Item
            {
                Id = "mouse-reset", X = 1600, Y = -50,
                Press = () => Confirm(question, () => Saved(() => global
                    ? model.Profiles.RestoreDefaults(Key) : model.Profiles.ResetToGlobal(Key)), 1)
            }, reset);
            top.Children.Add(Line(Get("Loc_Mouse_Hint"), SmallText, "#C7D0E6"));
            if (global) top.Children.Add(Line(Get("Loc_Mouse_AutoHint"), SmallText, "#C7D0E6"));
            if (!MouseLayouts.HasWayOut(profile, model.Profiles.Read(BaseKey)))
                top.Children.Add(Line("\u26A0 " + Get("Loc_Mouse_NoWayOut"), SmallText, "#FCD34D", FontWeights.SemiBold));
            panel.Children.Add(mouseTab == Page.Buttons ? BuildButtons()
                : mouseTab == Page.Combos ? BuildCombos() : BuildSticks());
            return panel;
        }

        private void ResetMouseStick(RemapProfile p)
        {
            if (LeftSide) p.LeftStick = MouseLayouts.DefaultStick(true);
            else p.RightStick = MouseLayouts.DefaultStick(false);
        }

        // What the stick drives in mouse mode.
        private void MouseRole(Panel column)
        {
            var role = Stick(profile).Role ?? "off";
            var item = Row(column, "role", Get("Loc_Mouse_Role"), Get("Loc_Mouse_Role_" + role), null);
            item.Step = by =>
            {
                var at = Array.IndexOf(MouseLayouts.Roles, role);
                var next = MouseLayouts.Roles[(at + Math.Sign(by) + MouseLayouts.Roles.Length) % MouseLayouts.Roles.Length];
                Commit(p =>
                {
                    var own = Stick(p);
                    own.Role = next;
                    if (own.Speed < 1) own.Speed = MouseLayouts.DefaultSpeed;
                });
                Render();
            };
            item.Press = () => item.Step(1);
        }
    }
}
