using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Path = System.Windows.Shapes.Path;
using System.Windows.Shapes;

namespace ApexSenseBridgeTray.ControllerSetup
{
    // One sector as it is drawn.
    internal sealed class RadialSector
    {
        internal string Name;
        internal string Detail;
        internal string Icon;
        internal ImageSource Image;
        internal Color? Colour;
        internal bool Submenu;
        internal bool Empty;
    }

    // The "floating icons" look. The overlay and the editor's preview both draw
    // with this, in the units of the preview the look was chosen from.
    internal static class RadialDrawing
    {
        // The square that holds the whole menu, and its middle.
        internal const double Size = 2 * (RadialModel.Radius + 8);
        internal const double Middle = RadialModel.Radius + 8;

        internal static readonly string[][] Accents =
        {
            new[] { "Blue", "#3B82F6" }, new[] { "Violet", "#8B5CF6" }, new[] { "Teal", "#14B8A6" },
            new[] { "Amber", "#F59E0B" }, new[] { "Rose", "#E11D48" }
        };

        private static readonly Color White = Colors.White;

        internal static Color Parse(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            try { return (Color)ColorConverter.ConvertFromString(hex); }
            catch (FormatException) { return fallback; }
        }

        internal static Color Accent(RadialMenu menu)
        {
            return Parse(menu.Accent, Color.FromRgb(0x3B, 0x82, 0xF6));
        }

        // White on dark colours, near black on light ones.
        internal static Color Ink(Color fill)
        {
            return 0.299 * fill.R + 0.587 * fill.G + 0.114 * fill.B > 140 ? Color.FromRgb(0x10, 0x14, 0x1F) : White;
        }

        private static Brush Solid(Color color, double opacity = 1)
        {
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }

        private static Brush Solid(string hex, double opacity = 1) { return Solid(Parse(hex, White), opacity); }

        internal static Point Position(double radius, double angle)
        {
            return new Point(Middle + radius * Math.Sin(angle), Middle - radius * Math.Cos(angle));
        }

        // ── Content ──

        // The sectors of the main ring (submenu 0) or of an entry's submenu.
        internal static IList<RadialSector> Sectors(RemapProfile profile, RadialMenu menu, int submenu,
            SetupText text, string dataRoot)
        {
            var ring = RadialModel.Ring(menu, submenu) ?? menu.Items;
            return ring.Select(item => Sector(profile, item, text, dataRoot)).ToList();
        }

        internal static RadialSector Sector(RemapProfile profile, RadialItem item, SetupText text, string dataRoot)
        {
            bool nothing = item.Action == null || item.Action == "none";
            var action = item.IsSubmenu ? text.Format("Loc_Radial_SubmenuCount", item.Items.Count)
                : nothing ? text.Get("Loc_Radial_NothingAssigned") : text.ActionText(item.Action, profile);
            var sector = new RadialSector
            {
                Submenu = item.IsSubmenu,
                Empty = !item.IsSubmenu && nothing && string.IsNullOrEmpty(item.Label) && string.IsNullOrEmpty(item.Icon)
            };
            if (!string.IsNullOrEmpty(item.Label))
            {
                sector.Name = item.Label;
                // "Ctrl + Shift + Esc (Task Manager)" under "Task Manager" need not repeat the name.
                var hint = " (" + item.Label + ")";
                sector.Detail = action.EndsWith(hint, StringComparison.CurrentCultureIgnoreCase)
                    ? action.Substring(0, action.Length - hint.Length) : action;
                if (string.Equals(sector.Detail, item.Label, StringComparison.CurrentCultureIgnoreCase)) sector.Detail = null;
            }
            else if (sector.Empty) { sector.Name = text.Get("Loc_Radial_Empty"); sector.Detail = action; }
            else
            {
                sector.Name = item.IsSubmenu ? text.Get("Loc_Radial_Submenu") : action;
                sector.Detail = item.IsSubmenu ? action : null;
            }
            if (!string.IsNullOrEmpty(item.Color)) sector.Colour = Parse(item.Color, White);

            var program = RadialIcons.ProgramPath(item, profile);
            var file = RadialIcons.ImagePath(dataRoot, item.Icon);
            if (file != null) sector.Image = LoadImage(file);
            else if (program != null) sector.Image = ProgramIcon(program);
            sector.Icon = RadialIcons.PathData(item.Icon) ??
                          RadialIcons.PathData(item.IsSubmenu ? "folder" : RadialIcons.Automatic(item.Action, profile)) ??
                          RadialIcons.PathData("star");
            return sector;
        }

        private static readonly Dictionary<string, ImageSource> images = new Dictionary<string, ImageSource>();

        private static ImageSource Cached(string key, Func<ImageSource> load)
        {
            ImageSource found;
            lock (images)
            {
                if (images.TryGetValue(key, out found)) return found;
                try { found = load(); }
                // A missing or broken picture falls back to a built-in icon.
                catch (Exception) { found = null; }
                if (images.Count > 200) images.Clear();
                if (found != null) images[key] = found;
                return found;
            }
        }

        internal static ImageSource LoadImage(string path)
        {
            return Cached(path, () =>
            {
                if (!File.Exists(path) || new FileInfo(path).Length > RadialIcons.MaximumImageBytes) return null;
                var bitmap = new BitmapImage();
                using (var stream = File.OpenRead(path))
                {
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 128;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                }
                bitmap.Freeze();
                return bitmap;
            });
        }

        internal static ImageSource ProgramIcon(string path)
        {
            // Never a network path: opening the menu must not wait for one.
            if (string.IsNullOrEmpty(path) || path.StartsWith("\\\\", StringComparison.Ordinal)) return null;
            return Cached("program:" + path, () =>
            {
                if (!File.Exists(path)) return null;
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    if (icon == null) return null;
                    var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle,
                        Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    return source;
                }
            });
        }

        // ── Drawing ──

        private static T Add<T>(Canvas canvas, T element, double left = 0, double top = 0) where T : UIElement
        {
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
            canvas.Children.Add(element);
            return element;
        }

        private static Ellipse Circle(Canvas canvas, Point centre, double radius, Brush fill, Brush stroke = null,
            double thickness = 1)
        {
            var circle = new Ellipse
            {
                Width = radius * 2 + (stroke != null ? thickness : 0),
                Height = radius * 2 + (stroke != null ? thickness : 0),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = thickness
            };
            return Add(canvas, circle, centre.X - circle.Width / 2, centre.Y - circle.Height / 2);
        }

        internal static Path Icon(string data, double size, Brush stroke)
        {
            return new Path
            {
                Data = Geometry.Parse(data),
                Stroke = stroke,
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Width = 24,
                Height = 24,
                RenderTransform = new ScaleTransform(size / 24, size / 24)
            };
        }

        // highlight is numbered from 1, 0 for none; title is what the middle says then.
        internal static Canvas Draw(IList<RadialSector> sectors, int highlight, Color accent, string title,
            string detail, string emptyText)
        {
            var canvas = new Canvas { Width = Size, Height = Size, FlowDirection = FlowDirection.LeftToRight };
            var layout = RadialModel.Measure(sectors.Count);
            var centre = new Point(Middle, Middle);
            var selected = highlight > 0 && highlight <= sectors.Count ? sectors[highlight - 1] : null;
            var mark = selected != null && selected.Colour.HasValue ? selected.Colour.Value : accent;

            Circle(canvas, centre, layout.Disc, Solid("#0A1230", 0.93), Solid("#33477F"));
            if (selected != null)
            {
                var angle = RadialModel.Angle(highlight - 1, sectors.Count);
                var from = Position(layout.Disc, angle);
                var to = Position(layout.Ring - layout.Bubble * RadialModel.Grow - 4, angle);
                Add(canvas, new Line
                {
                    X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = Solid(mark), StrokeThickness = 3,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                });
                var figure = new PathFigure { StartPoint = Position(layout.Disc, angle - 0.22) };
                figure.Segments.Add(new ArcSegment(Position(layout.Disc, angle + 0.22),
                    new Size(layout.Disc, layout.Disc), 0, false, SweepDirection.Clockwise, true));
                Add(canvas, new Path
                {
                    Data = new PathGeometry(new[] { figure }), Stroke = Solid(mark), StrokeThickness = 4,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                });
            }

            for (int i = 0; i < sectors.Count; i++)
                Bubble(canvas, sectors[i], i, sectors.Count, i == highlight - 1, layout, accent, emptyText);

            Label(canvas, selected != null ? selected.Name : title, selected != null ? selected.Detail : detail,
                layout.Disc * 1.64, layout.Disc * 1.4);
            return canvas;
        }

        private static void Bubble(Canvas canvas, RadialSector sector, int index, int count, bool on,
            RadialModel.Layout layout, Color accent, string emptyText)
        {
            var at = Position(layout.Ring, RadialModel.Angle(index, count));
            var radius = on ? layout.Bubble * RadialModel.Grow : layout.Bubble;
            var fill = sector.Colour ?? accent;
            var ink = on ? Ink(fill) : White;

            Circle(canvas, new Point(at.X, at.Y + 3), radius + 1, Solid(Colors.Black, 0.28));
            var body = Circle(canvas, at, radius, on ? Solid(fill) : Solid("#12214C", sector.Empty ? 0.75 : 1),
                Solid(on ? White : Parse("#48609F", White)), on ? 2 : 1.2);
            if (sector.Empty)
            {
                body.StrokeDashArray = new DoubleCollection { 4 / body.StrokeThickness, 3 / body.StrokeThickness };
                var empty = Text(emptyText, layout.Bubble < 20 ? 10 : 11, on ? Solid(ink) : Solid("#AFBBDD"),
                    FontWeights.Normal);
                empty.Width = radius * 2;
                empty.TextTrimming = TextTrimming.CharacterEllipsis;
                empty.TextWrapping = TextWrapping.NoWrap;
                empty.Measure(new Size(empty.Width, double.PositiveInfinity));
                Add(canvas, empty, at.X - radius, at.Y - empty.DesiredSize.Height / 2);
                return;
            }
            var size = radius * 1.15;
            if (sector.Image != null)
            {
                var side = radius * 1.2;
                var picture = new Image { Source = sector.Image, Width = side, Height = side };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                Add(canvas, picture, at.X - side / 2, at.Y - side / 2);
            }
            else
            {
                // An entry's own colour tints its icon, lightened to stay readable.
                var tint = on || !sector.Colour.HasValue ? ink : Mix(sector.Colour.Value, White, 0.35);
                Add(canvas, Icon(sector.Icon, size, Solid(tint)), at.X - size / 2, at.Y - size / 2);
            }
            if (!sector.Submenu) return;
            var badge = new Point(at.X + radius * 0.74, at.Y - radius * 0.74);
            var mark = Math.Max(6, layout.Bubble * 0.27);
            var badgeInk = Solid(on ? Color.FromRgb(0x0E, 0x1A, 0x3E) : Ink(accent));
            Circle(canvas, badge, mark, Solid(on ? White : accent), badgeInk, 1.2);
            var scale = mark / 8;
            Add(canvas, new Path
            {
                Data = Geometry.Parse("M-2 -4L2.5 0L-2 4"), Stroke = badgeInk, StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round, RenderTransform = new ScaleTransform(scale, scale)
            }, badge.X, badge.Y);
        }

        private static Color Mix(Color a, Color b, double amount)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * amount), (byte)(a.G + (b.G - a.G) * amount),
                (byte)(a.B + (b.B - a.B) * amount));
        }

        private static TextBlock Text(string value, double size, Brush brush, FontWeight weight)
        {
            return new TextBlock
            {
                Text = value ?? string.Empty,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = size,
                FontWeight = weight,
                Foreground = brush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
        }

        // Name over detail, centred, shrinking until it fits.
        private static void Label(Canvas canvas, string name, string detail, double width, double height)
        {
            var title = Text(name, 18, Solid(White), FontWeights.SemiBold);
            var sub = Text(detail, 13, Solid("#C3CEEC"), FontWeights.Normal);
            var panel = new StackPanel { Width = width };
            panel.Children.Add(title);
            if (!string.IsNullOrEmpty(detail))
            {
                sub.Margin = new Thickness(0, 4, 0, 0);
                panel.Children.Add(sub);
            }
            while (true)
            {
                panel.Measure(new Size(width, double.PositiveInfinity));
                if ((panel.DesiredSize.Height <= height && Fits(title, width) && Fits(sub, width)) ||
                    title.FontSize <= 12) break;
                title.FontSize -= 1;
                sub.FontSize = Math.Max(10.5, sub.FontSize - 0.5);
            }
            // What still does not fit at the smallest size is cut off with an ellipsis.
            title.MaxHeight = height * 0.6;
            sub.MaxHeight = height * 0.4;
            title.TextTrimming = sub.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Measure(new Size(width, double.PositiveInfinity));
            Add(canvas, panel, Middle - width / 2, Middle - panel.DesiredSize.Height / 2);
        }

        // False when a single word is wider than the space.
        private static bool Fits(TextBlock block, double width)
        {
            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
            return block.Text.Split(' ').All(word => new FormattedText(word, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, block.FontSize, Brushes.White).Width <= width);
        }

        // The "A Apply" and "B Back" pills under the menu.
        internal static StackPanel Hints(string applyGlyph, string apply, string backGlyph, string back)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            panel.Children.Add(Pill(applyGlyph, apply));
            panel.Children.Add(Pill(backGlyph, back));
            return panel;
        }

        private static Border Pill(string glyph, string label)
        {
            var mark = new Border
            {
                MinWidth = 20,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Brushes.White,
                Padding = new Thickness(glyph.Length > 1 ? 4 : 0, 0, glyph.Length > 1 ? 4 : 0, 0),
                Child = Text(glyph, 11, Brushes.White, FontWeights.Bold)
            };
            ((TextBlock)mark.Child).VerticalAlignment = VerticalAlignment.Center;
            var words = Text(label, 13, Brushes.White, FontWeights.Normal);
            words.VerticalAlignment = VerticalAlignment.Center;
            words.Margin = new Thickness(8, 0, 0, 0);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(mark);
            row.Children.Add(words);
            return new Border
            {
                Child = row,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(6, 5, 14, 5),
                Margin = new Thickness(5, 0, 5, 0),
                Background = Solid("#0A1230", 0.88),
                BorderBrush = Solid("#42568F"),
                BorderThickness = new Thickness(1)
            };
        }
    }

    // What a menu looks like at one moment: its sectors, middle label and hints.
    internal sealed class RadialFrame
    {
        internal IList<RadialSector> Sectors;
        internal Canvas Menu;
        internal StackPanel Hints;

        internal static RadialFrame Build(RemapProfile profile, RadialMenu menu, int submenu, int highlight,
            SetupText text, string dataRoot)
        {
            var parent = submenu > 0 && RadialModel.Ring(menu, submenu) != null ? menu.Items[submenu - 1] : null;
            var sectors = RadialDrawing.Sectors(profile, menu, parent != null ? submenu : 0, text, dataRoot);
            var title = parent != null ? RadialDrawing.Sector(profile, parent, text, dataRoot).Name : menu.Name;
            // With Apply as the only way in, a lit submenu says what Apply does.
            var opens = parent == null && menu.SubOpen != "delay" && highlight > 0 && highlight <= sectors.Count &&
                        sectors[highlight - 1].Submenu;
            return new RadialFrame
            {
                Sectors = sectors,
                Menu = RadialDrawing.Draw(sectors, highlight, RadialDrawing.Accent(menu), title,
                    text.Get("Loc_Radial_PointToChoose"), text.Get("Loc_Radial_Empty")),
                Hints = RadialDrawing.Hints(
                    RadialModel.Glyph(menu.Apply, text.ControllerType, text), text.Get(opens ? "Loc_Radial_Open" : "Loc_Radial_Apply"),
                    RadialModel.Glyph(menu.Back, text.ControllerType, text), text.Get("Loc_Radial_Back"))
            };
        }
    }
}
