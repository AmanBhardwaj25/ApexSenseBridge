using ApexSenseBridgeTray.Models;
using ApexSenseBridgeTray.Services;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // All mappings: searchable, with the warnings of validation.
    internal sealed partial class ControllerSetupView
    {
        private string filter = string.Empty;

        private static Grid Columns(params UIElement[] cells)
        {
            var grid = new Grid();
            var widths = new[] { 2.0, 1.1, 2.6, 1.3 };
            for (int i = 0; i < widths.Length; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i], GridUnitType.Star) });
                var cell = (FrameworkElement)cells[i];
                cell.Margin = new Thickness(0, 0, 8, 0);
                Grid.SetColumn(cell, i);
                grid.Children.Add(cell);
            }
            return grid;
        }

        private void Jump(MappingRow row)
        {
            if (row.BuiltIn || row.Sources.Count > 1) { SetSection(Section.Combos); return; }
            press = row.Activator;
            SetSection(Section.Buttons);
            selected = row.Sources[0];
            Render();
        }

        private void BuildMappings()
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 8, 0) };
            var head = new DockPanel();
            var search = Id(SetupUi.Box(filter, text.Get("Loc_Setup_Filter")), "filter");
            search.Width = 220;
            DockPanel.SetDock(search, Dock.Right);
            var label = SetupUi.Text(text.Get("Loc_Setup_Filter"), 12, "TextSecondary");
            label.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(label, Dock.Right);
            head.Children.Add(search);
            head.Children.Add(label);
            head.Children.Add(SetupUi.Stack(SetupUi.Text(text.Get("Loc_Setup_Section_Mappings"), 18, weight: FontWeights.SemiBold),
                SetupUi.Text(app.Name, 12, "TextSecondary")));
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);

            var warnings = ProfileText.Validate(profile.Clone(), ModeButton());
            if (warnings.Count > 0 || error != null)
            {
                var panel = SetupUi.Stack(SetupUi.Text("\u26A0 " + text.Get("Loc_Setup_Conflicts"), 13, "SetupWarn", FontWeights.SemiBold));
                foreach (var warning in warnings) panel.Children.Add(SetupUi.Text(text.Error(warning), 12));
                if (error != null) panel.Children.Add(SetupUi.Text(error, 12, "SetupError"));
                var card = SetupUi.Card(panel, 10);
                card.Margin = new Thickness(0, 8, 0, 0);
                DockPanel.SetDock(card, Dock.Top);
                dock.Children.Add(card);
            }

            var titles = Columns(
                SetupUi.Text(text.Get("Loc_Setup_Column_Control"), 11.5, "TextSecondary", FontWeights.SemiBold),
                SetupUi.Text(text.Get("Loc_Setup_PressType"), 11.5, "TextSecondary", FontWeights.SemiBold),
                SetupUi.Text(text.Get("Loc_Setup_Column_Does"), 11.5, "TextSecondary", FontWeights.SemiBold),
                SetupUi.Text(text.Get("Loc_Setup_Column_Options"), 11.5, "TextSecondary", FontWeights.SemiBold));
            titles.Margin = new Thickness(12, 10, 12, 4);
            DockPanel.SetDock(titles, Dock.Top);
            dock.Children.Add(titles);
            var note = SetupUi.Text(text.Get("Loc_Setup_Unlisted"), 11.5, "TextSecondary");
            note.Margin = new Thickness(0, 6, 0, 0);
            DockPanel.SetDock(note, Dock.Bottom);
            dock.Children.Add(note);

            var list = new StackPanel();
            var rows = SetupModel.Rows(profile, text);
            if (!Global)
                foreach (var row in rows.Where(r => !r.BuiltIn))
                {
                    var from = text.Get(ownItems.Contains(ProfileMerge.MappingItem(row.Sources))
                        ? "Loc_Global_ThisApp" : "Loc_Global_Badge");
                    row.Options = string.IsNullOrEmpty(row.Options) ? from : row.Options + ", " + from;
                }
            System.Action fill = () =>
            {
                list.Children.Clear();
                var index = 0;
                foreach (var item in SetupModel.Filter(rows, filter))
                {
                    var row = item;
                    var button = Id(SetupUi.Button(Columns(SetupUi.Text(row.Control, 13, weight: FontWeights.SemiBold),
                            SetupUi.Text(row.Press), SetupUi.Text(row.Does), SetupUi.Text(row.Options, 11.5, "TextSecondary")),
                        () => Jump(row), string.Join(", ", new[] { row.Control, row.Press, row.Does, row.Options }
                            .Where(s => s.Length > 0).ToArray())), "row" + index++);
                    button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    button.Margin = new Thickness(0, 0, 0, 4);
                    button.MinHeight = 36;
                    list.Children.Add(button);
                }
                if (list.Children.Count == 0)
                    list.Children.Add(SetupUi.Text(text.Get("Loc_Setup_NothingFound"), 13, "TextSecondary"));
            };
            search.TextChanged += (s, e) => { filter = search.Text; fill(); };
            fill();
            dock.Children.Add(SetupUi.Scroll(list));
            page.Content = dock;
        }
    }
}
