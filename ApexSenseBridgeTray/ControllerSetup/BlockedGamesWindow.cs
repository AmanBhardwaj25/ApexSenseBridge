using ApexSenseBridgeTray.Services;
using Microsoft.Win32;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // Every game the bridge never runs with, in one list.
    internal sealed class BlockedGamesWindow : Window
    {
        private readonly SetupText text = new SetupText(Common.LocalizationManager.Get, null, null);
        private readonly GameSettingsModel model;
        private readonly BlockList list;
        private readonly StackPanel rows = new StackPanel();
        private readonly ComboBox installed = new ComboBox { MinWidth = 320, VerticalAlignment = VerticalAlignment.Center };

        internal BlockedGamesWindow(GameSettingsModel model, BlockList list)
        {
            this.model = model;
            this.list = list;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/ApexSenseBridgeTray;component/ControllerSetup/SetupStyles.xaml", UriKind.Relative)
            });
            Title = text.Get("Loc_Block_List");
            Width = 620;
            Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Background = SetupUi.Color("#0B1430");

            var root = new DockPanel { Margin = new Thickness(16) };
            var hint = SetupUi.Text(text.Get("Loc_Block_Hint"), 12, "TextSecondary");
            hint.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(hint, Dock.Top);
            root.Children.Add(hint);

            var add = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            add.Children.Add(installed);
            var addGame = SetupUi.Button(text.Get("Loc_Block_Add"), AddGame);
            addGame.Margin = new Thickness(8, 0, 8, 0);
            add.Children.Add(addGame);
            add.Children.Add(SetupUi.Button(text.Get("Loc_Block_AddProgram"), AddProgram));
            DockPanel.SetDock(add, Dock.Bottom);
            root.Children.Add(add);

            root.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;
            Fill();
        }

        private void Fill()
        {
            rows.Children.Clear();
            var entries = list.Entries();
            if (entries.Count == 0) rows.Children.Add(SetupUi.Text(text.Get("Loc_Block_Empty")));
            foreach (var entry in entries)
            {
                var blocked = entry;
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var remove = SetupUi.Button(text.Get("Loc_Block_Remove"), () =>
                {
                    list.Remove(blocked);
                    Changed();
                }, text.Get("Loc_Block_Remove") + " " + blocked.Name);
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(SetupUi.Text(blocked.Name));
                rows.Children.Add(row);
            }
            installed.Items.Clear();
            foreach (var card in model.Installed().Where(card => !model.Blocked(card)))
                installed.Items.Add(new ComboBoxItem { Content = card.Title, Tag = card, Foreground = Brushes.Black });
        }

        private void AddGame()
        {
            var item = installed.SelectedItem as ComboBoxItem;
            if (item == null) return;
            model.SetBlocked((GameCard)item.Tag, true);
            Fill();
        }

        private void AddProgram()
        {
            var picker = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            var error = list.AddProgram(picker.FileName);
            if (error != null)
                MessageBox.Show(this, text.Get(error), "ApexSenseBridge", MessageBoxButton.OK, MessageBoxImage.Warning);
            Changed();
        }

        private void Changed()
        {
            // Detection starts or stops sessions to match.
            if (model.Recheck != null) model.Recheck();
            Fill();
        }
    }
}
