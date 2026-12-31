using ApexSenseBridgeTray.Common;
using ApexSenseBridgeTray.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // The "Installed" tab: the Playnite library as covers, and one page per game.
    internal sealed class InstalledGamesView : UserControl
    {
        internal enum Zone { Toolbar, Grid, Page, Confirm }

        private const double TileWidth = 156, CoverHeight = 208, TileGap = 14, TitleHeight = 38;

        private sealed class RowData
        {
            internal InstalledGamesView View;
            internal int Start;
            internal int Count;
        }

        // One row of tiles. The list makes only the rows that are on screen and reuses them.
        private sealed class CoverRow : StackPanel
        {
            public CoverRow()
            {
                Orientation = Orientation.Horizontal;
                DataContextChanged += (s, e) => Build();
            }

            private void Build()
            {
                Children.Clear();
                var data = DataContext as RowData;
                if (data == null) return;
                var view = data.View;
                view.realized.Add(this);
                for (var i = data.Start; i < data.Start + data.Count && i < view.shown.Count; i++)
                    Children.Add(view.Tile(i));
            }
        }

        private readonly GameSettingsModel model;
        private readonly CoverLoader covers = new CoverLoader();
        private readonly HashSet<CoverRow> realized = new HashSet<CoverRow>();
        private readonly Grid root = new Grid();
        private readonly DockPanel browse = new DockPanel();
        private readonly Grid page = new Grid { Visibility = Visibility.Collapsed };
        private readonly ContentControl confirm = new ContentControl { Focusable = false, Visibility = Visibility.Collapsed };
        private readonly TextBox search;
        private readonly TextBlock searchHint;
        private readonly List<Button> toolbar = new List<Button>();
        private readonly Button[] filterButtons;
        private readonly Button storeButton, turnOn;
        private readonly Border searchFrame;
        private readonly TextBlock count, emptyTitle, emptyBody, warning;
        private readonly StackPanel empty;
        private readonly ListBox list;
        private readonly GameSettingsView settingsView;
        private readonly Border pageCover = new Border { Width = 220, Height = 293, CornerRadius = new CornerRadius(12) };
        private readonly TextBlock pageTitle, pageStore, pageFolder;

        private IList<GameCard> all = new List<GameCard>();
        private IList<GameCard> shown = new List<GameCard>();
        private IList<GameCard> pending;
        private LibraryFilter filter = LibraryFilter.All;
        private string store;
        private int columns = 5;
        private int selected;
        // 0 is the search box, then the buttons.
        private int toolbarIndex = 1;
        private int confirmIndex = 1;
        private Zone zone = Zone.Grid;
        private bool cursorShown;
        private bool saving;

        internal InstalledGamesView(GameSettingsModel model)
        {
            this.model = model;
            Focusable = false;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/ApexSenseBridgeTray;component/ControllerSetup/SetupStyles.xaml", UriKind.Relative) });

            // Toolbar: search, filters, store, bulk action.
            var bar = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var top = new DockPanel();
            count = SetupUi.Text(string.Empty, 11.5, "TextSecondary", wrap: false);
            count.Margin = new Thickness(12, 0, 4, 0);
            DockPanel.SetDock(count, Dock.Right);
            top.Children.Add(count);
            search = SetupUi.Box(string.Empty, Get("Loc_Lib_Search"));
            search.TextChanged += (s, e) => { searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Apply(true); };
            var box = new Grid();
            box.Children.Add(search);
            searchHint = SetupUi.Text(Get("Loc_Lib_Search"), 12.5, "TextMuted", wrap: false);
            searchHint.IsHitTestVisible = false;
            searchHint.Margin = new Thickness(10, 0, 0, 0);
            box.Children.Add(searchHint);
            searchFrame = SetupUi.Frame(box);
            top.Children.Add(searchFrame);
            bar.Children.Add(top);
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            filterButtons = new[] { "Loc_Lib_All", "Loc_Lib_Certified", "Loc_Lib_Changed", "Loc_Lib_BridgeOn" }
                .Select((key, index) => Tool(buttons, Get(key), () => SetFilter((LibraryFilter)index))).ToArray();
            storeButton = Tool(buttons, Get("Loc_Lib_AllStores"), NextStore);
            turnOn = Tool(buttons, Get("Loc_Lib_TurnOnAll"), AskTurnOn);
            bar.Children.Add(buttons);
            warning = SetupUi.Text(Get("Loc_Lib_Newer"), 12, "SetupWarn");
            warning.Margin = new Thickness(0, 8, 0, 0);
            bar.Children.Add(warning);
            DockPanel.SetDock(bar, Dock.Top);
            browse.Children.Add(bar);

            list = new ListBox
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Focusable = false
            };
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(CoverRow)) };
            var container = new Style(typeof(ListBoxItem));
            container.Setters.Add(new Setter(FocusableProperty, false));
            container.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(ListBoxItem))
            { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) }));
            list.ItemContainerStyle = container;

            emptyTitle = SetupUi.Text(string.Empty, 17, "TextPrimary", FontWeights.SemiBold);
            emptyTitle.TextAlignment = TextAlignment.Center;
            emptyBody = SetupUi.Text(string.Empty, 12.5, "TextSecondary");
            emptyBody.TextAlignment = TextAlignment.Center;
            emptyBody.Margin = new Thickness(0, 8, 0, 0);
            empty = SetupUi.Stack(emptyTitle, emptyBody);
            empty.MaxWidth = 460;
            empty.VerticalAlignment = VerticalAlignment.Center;
            var area = new Grid();
            area.Children.Add(list);
            area.Children.Add(empty);
            browse.Children.Add(area);
            area.SizeChanged += (s, e) =>
            {
                var next = Math.Max(1, (int)((e.NewSize.Width - 24) / (TileWidth + TileGap)));
                if (next == columns) return;
                columns = next;
                Rows();
            };

            // The page of one game.
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            page.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 720 });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var back = SetupUi.Button(Get("Loc_Lib_Back"), () => ClosePage());
            back.HorizontalAlignment = HorizontalAlignment.Left;
            back.Margin = new Thickness(0, 0, 0, 12);
            pageTitle = SetupUi.Text(string.Empty, 20, "TextPrimary", FontWeights.SemiBold);
            pageTitle.Margin = new Thickness(0, 12, 0, 4);
            pageStore = SetupUi.Text(string.Empty, 12, "TextSecondary");
            pageFolder = SetupUi.Text(string.Empty, 11, "TextMuted");
            pageCover.HorizontalAlignment = HorizontalAlignment.Left;
            var side = SetupUi.Stack(back, pageCover, pageTitle, pageStore, pageFolder);
            side.Margin = new Thickness(0, 0, 20, 0);
            page.Children.Add(SetupUi.Scroll(side));
            settingsView = new GameSettingsView(model, false);
            settingsView.Leave = ClosePage;
            Grid.SetColumn(settingsView, 1);
            page.Children.Add(settingsView);

            root.Children.Add(browse);
            root.Children.Add(page);
            root.Children.Add(confirm);
            Content = root;
            model.Changed += OnModelChanged;
            Reload();
        }

        internal Action<string> FullSetup { set { settingsView.FullSetup = value; } }
        internal GameSettingsView Page { get { return settingsView; } }
        internal Zone CurrentZone { get { return zone; } }
        internal IList<GameCard> Shown { get { return shown; } }
        internal GameCard Selected { get { return selected < shown.Count ? shown[selected] : null; } }
        internal int Columns { get { return columns; } }
        internal int RealizedTiles { get { return realized.Sum(row => row.Children.Count); } }
        internal bool Searching { get { return search.IsKeyboardFocused; } }
        internal string EmptyText { get { return empty.Visibility == Visibility.Visible ? emptyTitle.Text : null; } }
        internal IList<GameCard> Pending { get { return pending; } }

        private static string Get(string key) { return LocalizationManager.Get(key); }

        private Button Tool(Panel panel, string label, Action click)
        {
            var button = SetupUi.Button(label, click);
            button.Focusable = false;
            button.Margin = new Thickness(0, 0, 8, 4);
            toolbar.Add(button);
            panel.Children.Add(button);
            return button;
        }

        private void OnModelChanged()
        {
            // The page redraws itself; the list follows when it is back on screen.
            if (!saving) Reload();
        }

        // Reads the library again, keeping the selected game.
        internal void Reload()
        {
            var keep = Selected != null && Selected.Library != null ? Selected.Library.Id : null;
            all = model.Installed();
            Apply(false);
            var index = keep == null ? -1 : IndexOf(keep);
            if (index >= 0) selected = index;
            if (zone == Zone.Page && settingsView.Card != null && settingsView.Card.Library != null)
            {
                var id = settingsView.Card.Library.Id;
                var card = all.FirstOrDefault(c => c.Library.Id == id);
                // Uninstalled while its page was open.
                if (card == null) ClosePage();
                // The mode button may have been changed in Settings.
                else settingsView.Refresh();
            }
            Highlight(false);
        }

        private int IndexOf(string playniteId)
        {
            for (var i = 0; i < shown.Count; i++)
                if (shown[i].Library.Id == playniteId) return i;
            return -1;
        }

        internal void SetFilter(LibraryFilter value)
        {
            filter = value;
            Apply(true);
        }

        internal string Search { set { search.Text = value; } }

        private void NextStore()
        {
            var stores = all.Select(c => c.Store).Where(s => s != null).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.CurrentCultureIgnoreCase).ToList();
            var index = stores.FindIndex(s => string.Equals(s, store, StringComparison.OrdinalIgnoreCase));
            store = index + 1 < stores.Count ? stores[index + 1] : null;
            Apply(true);
        }

        private void Apply(bool fromStart)
        {
            shown = GameSettingsModel.Filter(model, all, filter, search.Text, store);
            selected = fromStart ? 0 : Math.Max(0, Math.Min(shown.Count - 1, selected));
            for (var i = 0; i < filterButtons.Length; i++) SetupUi.Selected(filterButtons[i], i == (int)filter);
            storeButton.Content = store ?? Get("Loc_Lib_AllStores");
            SetupUi.Selected(storeButton, store != null);
            count.Text = LocalizationManager.Format("Loc_Lib_Games", shown.Count);
            turnOn.IsEnabled = shown.Count > 0;
            var state = model.Library != null ? model.Library.State : PlayniteLibraryState.Missing;
            warning.Visibility = state == PlayniteLibraryState.NewerVersion ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (shown.Count == 0)
            {
                var missing = state == PlayniteLibraryState.Missing && all.Count == 0;
                emptyTitle.Text = Get(missing ? "Loc_Lib_NoAddonTitle"
                    : all.Count == 0 ? "Loc_Lib_NothingInstalled" : "Loc_Lib_NoResult");
                emptyBody.Text = missing ? Get("Loc_Lib_NoAddonBody") : string.Empty;
            }
            Rows();
        }

        private void Rows()
        {
            var rows = new List<RowData>();
            for (var start = 0; start < shown.Count; start += columns)
                rows.Add(new RowData { View = this, Start = start, Count = Math.Min(columns, shown.Count - start) });
            realized.Clear();
            list.ItemsSource = rows;
        }

        private FrameworkElement Tile(int index)
        {
            var card = shown[index];
            var picture = new Grid { Width = TileWidth - 8, Height = CoverHeight };
            var back = new Border { CornerRadius = new CornerRadius(10) };
            back.SetResourceReference(Border.BackgroundProperty, "SetupCard");
            var name = SetupUi.Text(card.Title, 13, "TextSecondary", FontWeights.SemiBold);
            name.TextAlignment = TextAlignment.Center;
            name.Margin = new Thickness(8);
            back.Child = name;
            picture.Children.Add(back);
            back.Tag = card;
            Picture(back, card.Cover, (int)TileWidth * 2, () => ReferenceEquals(back.Tag, card));
            if (model.BridgeOn(card))
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), Margin = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Background = SetupUi.Color("#E61E6FE8"),
                    Child = SetupUi.Text(Get("Loc_Lib_BridgeBadge"), 10.5, "TextPrimary", FontWeights.SemiBold, wrap: false)
                };
                picture.Children.Add(badge);
            }
            var title = SetupUi.Text(card.Title, 11.5, "TextPrimary");
            title.Height = TitleHeight;
            title.VerticalAlignment = VerticalAlignment.Top;
            title.Margin = new Thickness(2, 4, 2, 0);
            var tile = new Border
            {
                Child = SetupUi.Stack(picture, title), Width = TileWidth, Padding = new Thickness(2),
                Margin = new Thickness(0, 0, TileGap, 10), BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(13), Cursor = Cursors.Hand, Tag = index, Background = Brushes.Transparent
            };
            AutomationProperties.SetName(tile, card.Title);
            tile.MouseLeftButtonUp += (s, e) =>
            {
                selected = index;
                zone = Zone.Grid;
                OpenPage(card);
            };
            Mark(tile);
            return tile;
        }

        private void Picture(Border target, string path, int width, Func<bool> wanted)
        {
            var dispatcher = Dispatcher;
            covers.Load(path, width, dispatcher, () => true, image =>
            {
                if (!wanted()) return;
                target.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                target.Child = null;
            });
        }

        private void Mark(Border tile)
        {
            if (cursorShown && zone == Zone.Grid && (int)tile.Tag == selected)
                tile.SetResourceReference(Border.BorderBrushProperty, "PlayStationBlue");
            else tile.BorderBrush = Brushes.Transparent;
        }

        // The controller's cursor; hidden while the mouse is used.
        internal void ShowCursor(bool show)
        {
            cursorShown = show;
            Highlight(false);
        }

        private void Highlight(bool bring)
        {
            if (bring && zone == Zone.Grid && selected < shown.Count)
            {
                var rows = list.ItemsSource as List<RowData>;
                if (rows != null && selected / columns < rows.Count) list.ScrollIntoView(rows[selected / columns]);
            }
            foreach (var row in realized)
                foreach (Border tile in row.Children) Mark(tile);
            for (var i = 0; i <= toolbar.Count; i++)
            {
                var on = cursorShown && zone == Zone.Toolbar && toolbarIndex == i;
                if (i == 0)
                {
                    if (on) searchFrame.SetResourceReference(Border.BorderBrushProperty, "PlayStationBlue");
                    else searchFrame.ClearValue(Border.BorderBrushProperty);
                    continue;
                }
                var button = toolbar[i - 1];
                button.BorderThickness = new Thickness(2);
                if (on) button.BorderBrush = Brushes.White;
                else button.ClearValue(Control.BorderBrushProperty);
            }
        }

        // ── A game's page ──

        internal void OpenPage(GameCard card)
        {
            if (card == null) return;
            zone = Zone.Page;
            browse.Visibility = Visibility.Collapsed;
            page.Visibility = Visibility.Visible;
            pageTitle.Text = card.Title;
            pageStore.Text = card.Store ?? string.Empty;
            pageFolder.Text = card.Library != null ? card.Library.InstallDirectory ?? string.Empty : string.Empty;
            pageCover.Tag = card;
            pageCover.ClearValue(Border.BackgroundProperty);
            pageCover.SetResourceReference(Border.BackgroundProperty, "SetupCard");
            Picture(pageCover, card.Cover, 440, () => ReferenceEquals(pageCover.Tag, card));
            saving = true;
            try { settingsView.Show(card); }
            finally { saving = false; }
        }

        internal void ClosePage()
        {
            if (zone != Zone.Page) return;
            zone = Zone.Grid;
            page.Visibility = Visibility.Collapsed;
            browse.Visibility = Visibility.Visible;
            Reload();
            Highlight(true);
        }

        // ── Turn on for all ──

        internal void AskTurnOn()
        {
            pending = model.OffCards(shown);
            zone = Zone.Confirm;
            confirmIndex = 1;
            DrawConfirm();
        }

        private void DrawConfirm()
        {
            var names = new StackPanel();
            foreach (var card in pending) names.Children.Add(SetupUi.Text(card.Title, 12.5, "TextPrimary"));
            var title = SetupUi.Text(pending.Count == 0 ? Get("Loc_Lib_TurnOnNone")
                : LocalizationManager.Format("Loc_Lib_TurnOnConfirm", pending.Count), 15, "TextPrimary", FontWeights.SemiBold);
            var yes = SetupUi.Button(Get("Loc_Lib_TurnOn"), () => FinishTurnOn(true));
            var no = SetupUi.Button(Get("Loc_Cancel"), () => FinishTurnOn(false));
            yes.Visibility = pending.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (pending.Count == 0) confirmIndex = 1;
            var index = 0;
            foreach (var button in new[] { yes, no })
            {
                button.Focusable = false;
                button.Margin = new Thickness(8, 0, 0, 0);
                button.BorderThickness = new Thickness(2);
                if (index++ == confirmIndex) { button.BorderBrush = Brushes.White; SetupUi.Primary(button, true); }
            }
            var actions = SetupUi.Wrap(yes, no);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            var body = new DockPanel();
            title.Margin = new Thickness(0, 0, 0, 10);
            DockPanel.SetDock(title, Dock.Top);
            body.Children.Add(title);
            actions.Margin = new Thickness(0, 12, 0, 0);
            DockPanel.SetDock(actions, Dock.Bottom);
            body.Children.Add(actions);
            body.Children.Add(SetupUi.Scroll(names));
            var card2 = new Border
            {
                Child = body, Width = 460, MaxHeight = 460, Padding = new Thickness(20), CornerRadius = new CornerRadius(14),
                Background = SetupUi.Color("#FF101830"), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            confirm.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            confirm.VerticalContentAlignment = VerticalAlignment.Stretch;
            confirm.Content = new Grid { Background = SetupUi.Color("#B0060A16"), Children = { card2 } };
            confirm.Visibility = Visibility.Visible;
        }

        internal void FinishTurnOn(bool accepted)
        {
            var cards = pending;
            pending = null;
            confirm.Content = null;
            confirm.Visibility = Visibility.Collapsed;
            zone = Zone.Grid;
            if (accepted && cards != null && cards.Count > 0) model.TurnOn(cards);
            Highlight(false);
        }

        // ── Controller and keyboard ──

        // False when the command leaves this tab to the window.
        internal bool Handle(PadCommand command)
        {
            cursorShown = true;
            switch (zone)
            {
                case Zone.Page:
                    saving = true;
                    try { settingsView.Handle(command); }
                    finally { saving = false; }
                    return true;
                case Zone.Confirm:
                    if (command == PadCommand.Back) FinishTurnOn(false);
                    else if (command == PadCommand.Select) FinishTurnOn(confirmIndex == 0);
                    else if (pending.Count > 0 && (command == PadCommand.Left || command == PadCommand.Right))
                    {
                        confirmIndex = command == PadCommand.Left ? 0 : 1;
                        DrawConfirm();
                    }
                    return true;
                case Zone.Toolbar:
                    switch (command)
                    {
                        case PadCommand.Left: toolbarIndex = Math.Max(0, toolbarIndex - 1); break;
                        case PadCommand.Right: toolbarIndex = Math.Min(toolbar.Count, toolbarIndex + 1); break;
                        case PadCommand.Down: if (shown.Count > 0) zone = Zone.Grid; break;
                        case PadCommand.Select:
                            if (toolbarIndex == 0) FocusSearch();
                            else if (toolbar[toolbarIndex - 1].IsEnabled)
                                toolbar[toolbarIndex - 1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            break;
                        case PadCommand.Back: return false;
                    }
                    Highlight(false);
                    return true;
                default:
                    switch (command)
                    {
                        case PadCommand.Left: selected = Math.Max(0, selected - 1); break;
                        case PadCommand.Right: selected = Math.Max(0, Math.Min(shown.Count - 1, selected + 1)); break;
                        case PadCommand.Up:
                            if (selected < columns) zone = Zone.Toolbar;
                            else selected -= columns;
                            break;
                        case PadCommand.Down:
                            if (shown.Count > 0 && selected / columns < (shown.Count - 1) / columns)
                                selected = Math.Min(shown.Count - 1, selected + columns);
                            break;
                        case PadCommand.Select: OpenPage(Selected); break;
                        case PadCommand.Back: return false;
                    }
                    Highlight(true);
                    return true;
            }
        }

        // X: the bridge for the selected game.
        internal void ToggleBridge()
        {
            if (zone != Zone.Grid || Selected == null) return;
            var card = Selected;
            model.SetBridge(card, !model.BridgeOn(card));
        }

        // Y.
        internal void FocusSearch()
        {
            if (zone == Zone.Page || zone == Zone.Confirm) return;
            search.Focus();
            search.SelectAll();
            VirtualKeyboardService.Show();
        }

        // B in the search box clears it first.
        internal bool ClearSearch()
        {
            if (zone == Zone.Page || (search.Text.Length == 0 && !search.IsKeyboardFocused)) return false;
            search.Text = string.Empty;
            Keyboard.ClearFocus();
            return true;
        }

        internal void Scroll(double delta)
        {
            var viewer = Find<ScrollViewer>(zone == Zone.Page ? (DependencyObject)settingsView : list);
            if (viewer != null) viewer.ScrollToVerticalOffset(viewer.VerticalOffset + delta);
        }

        private static T Find<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var found = child as T ?? Find<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        internal void Detach()
        {
            model.Changed -= OnModelChanged;
        }
    }
}
