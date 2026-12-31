using ApexSenseBridgeTray.Common;
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Small builders for the setup screen and its picker, and controller navigation over WPF focus.
    internal static class SetupUi
    {
        internal static Brush Brush(FrameworkElement owner, string key)
        {
            return owner.TryFindResource(key) as Brush ?? Brushes.White;
        }

        internal static Brush Color(string hex)
        {
            var brush = (Brush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze();
            return brush;
        }

        internal static TextBlock Text(string text, double size = 12.5, string brush = "TextPrimary",
            FontWeight? weight = null, bool wrap = true)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = size,
                TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            block.SetResourceReference(TextBlock.ForegroundProperty, brush);
            if (weight.HasValue) block.FontWeight = weight.Value;
            return block;
        }

        internal static Button Button(object content, Action click, string name = null)
        {
            var button = new Button { Content = content };
            button.SetResourceReference(FrameworkElement.StyleProperty, "SetupButton");
            if (click != null) button.Click += (s, e) => click();
            AutomationProperties.SetName(button, name ?? content as string ?? string.Empty);
            return button;
        }

        internal static void Primary(Control button, bool on)
        {
            if (on) button.SetResourceReference(Control.BackgroundProperty, "PlayStationBlue");
            else button.ClearValue(Control.BackgroundProperty);
        }

        // Chosen buttons are filled and outlined, so colour is not the only sign.
        internal static void Selected(Control button, bool on)
        {
            Primary(button, on);
            button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(button, on ? "selected" : string.Empty);
        }

        internal static CheckBox Switch(string label, bool value, Action<bool> changed)
        {
            var box = new CheckBox { Content = Text(label), IsChecked = value };
            box.SetResourceReference(FrameworkElement.StyleProperty, "SetupSwitch");
            AutomationProperties.SetName(box, label);
            if (changed != null) box.Click += (s, e) => changed(box.IsChecked == true);
            return box;
        }

        internal static TextBox Box(string value, string name)
        {
            var box = new TextBox { Text = value ?? string.Empty };
            box.SetResourceReference(FrameworkElement.StyleProperty, "SetupTextBox");
            AutomationProperties.SetName(box, name);
            return box;
        }

        internal static Border Frame(UIElement child)
        {
            var frame = new Border { Child = child };
            frame.SetResourceReference(FrameworkElement.StyleProperty, "SetupFocusFrame");
            return frame;
        }

        internal static Border Card(UIElement child, double padding = 12)
        {
            var card = new Border { Child = child, CornerRadius = new CornerRadius(12), Padding = new Thickness(padding) };
            card.SetResourceReference(Border.BackgroundProperty, "SetupCard");
            return card;
        }

        internal static StackPanel Stack(params UIElement[] children)
        {
            var panel = new StackPanel();
            foreach (var child in children) if (child != null) panel.Children.Add(child);
            return panel;
        }

        internal static WrapPanel Wrap(params UIElement[] children)
        {
            var panel = new WrapPanel();
            foreach (var child in children) if (child != null) panel.Children.Add(child);
            return panel;
        }

        internal static T At<T>(T element, double left, double top, double right = 0, double bottom = 0)
            where T : FrameworkElement
        {
            element.Margin = new Thickness(left, top, right, bottom);
            return element;
        }

        internal static ScrollViewer Scroll(UIElement content)
        {
            return new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false
            };
        }

        // ── Controller navigation over ordinary WPF focus ──

        internal static void Move(FrameworkElement root, FocusNavigationDirection direction)
        {
            var focused = Keyboard.FocusedElement as FrameworkElement;
            var combo = OpenCombo(focused);
            if (combo != null)
            {
                int step = direction == FocusNavigationDirection.Up ? -1 : direction == FocusNavigationDirection.Down ? 1 : 0;
                combo.SelectedIndex = Math.Max(0, Math.Min(combo.Items.Count - 1, combo.SelectedIndex + step));
                return;
            }
            if (focused == null || !root.IsAncestorOf(focused))
            {
                root.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                return;
            }
            var slider = focused as Slider;
            if (slider != null && (direction == FocusNavigationDirection.Left || direction == FocusNavigationDirection.Right))
            {
                slider.Value += direction == FocusNavigationDirection.Left ? -slider.SmallChange : slider.SmallChange;
                return;
            }
            if (!focused.MoveFocus(new TraversalRequest(direction)))
                focused.MoveFocus(new TraversalRequest(direction == FocusNavigationDirection.Up ||
                    direction == FocusNavigationDirection.Left
                        ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            var now = Keyboard.FocusedElement as FrameworkElement;
            if (now != null) now.BringIntoView();
        }

        private static ComboBox OpenCombo(DependencyObject element)
        {
            while (element != null && !(element is ComboBox))
                element = ItemsControl.ItemsControlFromItemContainer(element) ??
                          (element is Visual ? VisualTreeHelper.GetParent(element) : null);
            var combo = element as ComboBox;
            return combo != null && combo.IsDropDownOpen ? combo : null;
        }

        // What A does on the focused element.
        internal static void Activate()
        {
            var focused = Keyboard.FocusedElement as UIElement;
            var combo = OpenCombo(focused);
            if (combo != null) { combo.IsDropDownOpen = false; combo.Focus(); return; }
            if (focused is ComboBox) { ((ComboBox)focused).IsDropDownOpen = true; return; }
            if (focused is TextBox) { VirtualKeyboardService.Show(); return; }
            var item = focused as ListBoxItem;
            if (item != null)
            {
                item.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(item), 0, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent });
                return;
            }
            var button = focused as ButtonBase;
            if (button == null) return;
            // A switch saves on Click, which raising the event alone does not toggle.
            var toggle = button as ToggleButton;
            if (toggle != null) toggle.IsChecked = toggle.IsChecked != true;
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        // Closes an open dropdown; false when there was none.
        internal static bool CloseDropDown()
        {
            var combo = OpenCombo(Keyboard.FocusedElement as DependencyObject);
            if (combo == null) return false;
            combo.IsDropDownOpen = false;
            combo.Focus();
            return true;
        }
    }
}
