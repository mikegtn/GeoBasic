using System.Globalization;
using System.Text;
using SkiaSharp;

namespace GeoBasic.Core;

internal static class TerminalUiLayout
{
    // Rows of a list or table shown at once, unless a responsive container has space for more.
    private const int PreviewRows = 4;

    internal sealed record Stop(UiControlSnapshot Control, int Line, int Width, int Height);
    internal sealed record View(List<string> Lines, List<Stop> Stops);
    private sealed record Tile(View Content, int X, int Y, int Width);
    private readonly record struct Cursor(long? Focused, int Text, int X, int Y);

    /// <param name="height">Lines available on screen, which responsive containers fill.</param>
    internal static View Build(UiControlSnapshot root, int width, long? focused, int text, int x, int y, int height = 0) =>
        Build(root, width, enabled: true, new Cursor(focused, text, x, y), height);

    private static View Build(UiControlSnapshot node, int width, bool enabled, Cursor cursor, int height = 0)
    {
        if (!node.Visible) return new([], []);
        if (node.Wrap && !node.Responsive && node.Width > 0)
            width = Math.Min(width, Math.Max(1, node.Width / 8));
        enabled &= node.Enabled;
        var children = node.Children.Where(child => child.Visible).ToArray();
        switch (node.Kind)
        {
            case "Grid" or "Panel" or "StackPanel" when node.ResponsiveLayout:
                return Responsive(node, children, width, height, enabled, cursor);
            case "Grid":
                return Grid(children, width, enabled, cursor);
            case "Panel" or "StackPanel" or "MenuBar":
                return Stack(children, width, enabled, cursor, node.Orientation == "Horizontal" || node.Kind == "MenuBar");
            case "Menu":
                return Compose([new(new View([node.Text], []), 0, 0, width),
                    new(Stack(children, Math.Max(1, width - 2), enabled, cursor, horizontal: false), 2, 1, Math.Max(1, width - 2))]);
            case "Separator":
                return new([new string('-', width)], []);
            default:
                return Control(node, width, enabled, cursor, height);
        }
    }

    private static View Responsive(UiControlSnapshot node, UiControlSnapshot[] children, int width, int height,
        bool enabled, Cursor cursor)
    {
        bool grid = node.Kind == "Grid", horizontal = !grid && node.Orientation == "Horizontal";
        if (children.Length == 0) return new([], []);
        if (node.Wrap) return Wrapped(node, children, width, height, enabled, cursor);
        // Lay a stack out as a Grid with a single row or column.
        var cells = children.Select((child, index) => grid ? child : child with
        {
            Row = horizontal ? 0 : index, Column = horizontal ? index : 0, RowSpan = 1, ColumnSpan = 1
        }).OrderBy(child => child.Row).ThenBy(child => child.Column).ToArray();
        int columnCount = cells.Max(child => child.Column + child.ColumnSpan);
        if (columnCount > 1 && columnCount > width / 4)
            return Stack(cells, width, enabled, cursor, horizontal: false);

        int[] stackWeights = children.Select(child => child.Grow).ToArray();
        var layout = node with
        {
            Children = cells, Spacing = 1,
            ColumnWeights = grid ? node.ColumnWeights : horizontal ? stackWeights : [1],
            RowWeights = grid ? node.RowWeights : horizontal ? [1] : stackWeights
        };
        var natural = UiResponsiveLayout.Tracks(layout, horizontal: true, CellWidth);
        int[] columns = UiResponsiveLayout.Distribute(natural, natural.Select(size => Math.Min(size, 3)).ToArray(),
            layout.ColumnWeights!, width - columnCount + 1);
        int Left(int column) => columns.Take(column).Sum() + column;
        int Span(UiControlSnapshot child) => Math.Max(1, columns.Skip(child.Column).Take(child.ColumnSpan).Sum() + child.ColumnSpan - 1);

        var views = cells.Select(child => Build(child, Span(child), enabled, cursor)).ToArray();
        int[] rows = UiResponsiveLayout.Tracks(layout with { Spacing = 0 }, horizontal: false,
            child => Math.Max(1, views[Array.FindIndex(cells, cell => ReferenceEquals(cell, child))].Lines.Count));
        if (height > rows.Sum() && layout.RowWeights!.Any(weight => weight > 0))
        {
            rows = UiResponsiveLayout.Distribute(rows, rows, layout.RowWeights!, height);
            for (int i = 0; i < cells.Length; i++)
                views[i] = Build(cells[i], Span(cells[i]), enabled, cursor, rows.Skip(cells[i].Row).Take(cells[i].RowSpan).Sum());
        }
        return Compose(cells.Select((child, i) =>
            new Tile(views[i], Left(child.Column), rows.Take(child.Row).Sum(), Span(child))).ToArray());
    }

    private static View Wrapped(UiControlSnapshot node, UiControlSnapshot[] children, int width, int height,
        bool enabled, Cursor cursor)
    {
        int gap = node.Spacing == 0 ? 0 : Math.Max(1, node.Spacing / 8);
        var natural = children.Select(CellWidth).ToArray();
        var rows = UiResponsiveLayout.WrapRows(natural, width, gap).ToArray();
        var views = new View[children.Length];
        var lengths = new int[children.Length];
        var rowHeights = new int[rows.Length];
        var rowWeights = new int[rows.Length];
        for (int row = 0; row < rows.Length; row++)
        {
            var (first, count) = rows[row];
            var sizes = natural.AsSpan(first, count).ToArray();
            var widths = UiResponsiveLayout.Distribute(sizes, sizes.Select(size => Math.Min(size, 3)).ToArray(),
                children.AsSpan(first, count).ToArray().Select(child => child.Grow).ToArray(), width - gap * (count - 1));
            for (int column = 0; column < count; column++)
            {
                int index = first + column;
                lengths[index] = Math.Max(1, Math.Min(width, widths[column]));
                views[index] = Build(children[index], lengths[index], enabled, cursor);
                rowHeights[row] = Math.Max(rowHeights[row], views[index].Lines.Count);
                if (node.Responsive && UiResponsiveLayout.GrowsTall(children[index])) rowWeights[row] = 1;
            }
        }
        var arrangedHeights = UiResponsiveLayout.Distribute(rowHeights, rowHeights, rowWeights,
            height - gap * Math.Max(0, rows.Length - 1));
        var tiles = new List<Tile>();
        int top = 0;
        for (int row = 0; row < rows.Length; row++)
        {
            var (first, count) = rows[row];
            int left = 0;
            for (int index = first; index < first + count; index++)
            {
                var view = arrangedHeights[row] > rowHeights[row] && UiResponsiveLayout.GrowsTall(children[index])
                    ? Build(children[index], lengths[index], enabled, cursor, arrangedHeights[row])
                    : views[index];
                tiles.Add(new(view, left, top, lengths[index]));
                left += lengths[index] + gap;
            }
            top += arrangedHeights[row] + gap;
        }
        return Compose(tiles);
    }

    // Text beside a growing control keeps its own width, so that width must fit its text and markers.
    private static int CellWidth(UiControlSnapshot child)
    {
        int text = child.Text.EnumerateRunes().Sum(CellWidth) + (child.Kind == "CheckBox" ? 6 : child.Kind == "Label" ? 0 : 4);
        return child.Width > 0 && child.Kind is not ("Label" or "Button" or "CheckBox") ? Math.Max(4, child.Width / 8) :
            child.Kind is "Label" or "Button" or "CheckBox" ? Math.Max(text, child.Width / 8) :
            Math.Max(4, UiResponsiveLayout.PreferredSize(child, horizontal: true) / 8);
    }

    private static View Stack(UiControlSnapshot[] children, int width, bool enabled, Cursor cursor, bool horizontal)
    {
        var tiles = new List<Tile>();
        int y = 0;
        if (horizontal && width >= children.Length * 4)
        {
            int space = width - Math.Max(0, children.Length - 1);
            int[] preferred = children.Select(child => child.Width > 0 ? Math.Max(4, child.Width / 8) : 16).ToArray();
            int total = preferred.Sum();
            int remainingWeight = total;
            int x = 0;
            for (int i = 0; i < children.Length; i++)
            {
                int available = space - 3 * (children.Length - i - 1);
                int desired = total <= width && children[i].Width > 0 ? preferred[i] :
                    Math.Max(3, (int)((long)space * preferred[i] / remainingWeight));
                int cellWidth = Math.Clamp(desired, 3, available);
                tiles.Add(new(Build(children[i], cellWidth, enabled, cursor), x, 0, cellWidth));
                x += cellWidth + 1;
                space -= cellWidth;
                remainingWeight -= preferred[i];
            }
        }
        else
        {
            foreach (var child in children)
            {
                var view = Build(child, width, enabled, cursor);
                tiles.Add(new(view, 0, y, width));
                y += view.Lines.Count;
            }
        }
        return Compose(tiles);
    }

    private static View Grid(UiControlSnapshot[] children, int width, bool enabled, Cursor cursor)
    {
        if (children.Length == 0) return new([], []);
        var ordered = children.OrderBy(child => child.Row).ThenBy(child => child.Column).ToArray();
        int columns = ordered.Max(child => child.Column + child.ColumnSpan);
        if (columns > width / 4)
            return Stack(ordered, width, enabled, cursor, horizontal: false);

        int trackWidth = (width - columns + 1) / columns;
        int extra = (width - columns + 1) % columns;
        int ColumnX(int column) => column * (trackWidth + 1) + Math.Min(extra, column);
        int[] heights = Enumerable.Repeat(1, ordered.Max(child => child.Row + child.RowSpan)).ToArray();
        var views = ordered.Select(child =>
        {
            int x = ColumnX(child.Column);
            int childWidth = ColumnX(child.Column + child.ColumnSpan) - x - 1;
            return new Tile(Build(child, childWidth, enabled, cursor), x, 0, childWidth);
        }).ToArray();

        for (int i = 0; i < ordered.Length; i++)
        {
            var child = ordered[i];
            int end = child.Row + child.RowSpan;
            int needed = views[i].Content.Lines.Count - heights[child.Row..end].Sum();
            if (needed > 0) heights[end - 1] += needed;
        }

        var rowTops = new int[heights.Length];
        for (int row = 1; row < rowTops.Length; row++)
            rowTops[row] = rowTops[row - 1] + heights[row - 1];
        return Compose(views.Select((tile, i) => tile with { Y = rowTops[ordered[i].Row] }).ToArray());
    }

    private static View Compose(IReadOnlyList<Tile> tiles)
    {
        if (tiles.Count == 0) return new([], []);
        int height = tiles.Max(tile => tile.Y + tile.Content.Lines.Count);
        var lines = new StringBuilder[height];
        var columns = new int[height];
        var stops = new List<Stop>();
        foreach (var tile in tiles.OrderBy(tile => tile.X))
        {
            var drawn = new bool[tile.Content.Lines.Count];
            for (int i = 0; i < tile.Content.Lines.Count; i++)
            {
                int index = i + tile.Y;
                if (tile.X < columns[index]) continue;
                var line = lines[index] ??= new StringBuilder();
                line.Append(' ', tile.X - columns[index]);
                line.Append(Fit(tile.Content.Lines[i], tile.Width));
                columns[index] = tile.X + tile.Width;
                drawn[i] = true;
            }
            stops.AddRange(tile.Content.Stops.Where(stop => drawn[stop.Line]).Select(stop => stop with { Line = stop.Line + tile.Y }));
        }
        return new(lines.Select(line => line?.ToString() ?? "").ToList(), stops.OrderBy(stop => stop.Line).ToList());
    }

    private static View Control(UiControlSnapshot node, int width, bool enabled, Cursor cursor, int height)
    {
        bool focused = node.Id == cursor.Focused;
        bool interactive = node.Kind is "TextBox" or "CheckBox" or "Button" or "MenuItem" or "ListBox" or "ComboBox" or "DataGrid";
        if (node.Kind == "Canvas" && node.CanvasPng is not null && node.CanvasWebUrl is null && node.CanvasWebHtml is null)
            return Raster(node, width, enabled, cursor);
        string prefix = enabled ? focused ? "> " : "  " : "- ";
        string text = node.Text;
        int contentWidth = Math.Max(1, width - 2);
        var lines = node.Kind switch
        {
            "Label" => Wrap(text, width),
            "Button" or "MenuItem" => [prefix + "[" + text + "]"],
            "CheckBox" => [prefix + (node.Checked ? "[x] " : "[ ] ") + text],
            "TextBox" => [prefix + "[" + (focused ? EditPreview(text, cursor.Text, Math.Max(1, contentWidth - 2)) : Clip(text, Math.Max(1, contentWidth - 2))) + "]"],
            "ComboBox" => [prefix + "< " + SelectionText(node) + " >"],
            "ListBox" => ListPreview(node.Items ?? [], node.SelectedIndex, prefix, Math.Max(PreviewRows, height)),
            "DataGrid" => TablePreview(node, prefix, Math.Max(PreviewRows, height - (node.Columns?.Count > 0 ? 1 : 0))),
            "Canvas" => node.CanvasWebUrl is not null || node.CanvasWebHtml is not null ? ["[Web canvas]"] : ["[Canvas]"],
            _ => [text]
        };
        return new(lines, interactive && enabled ? [new Stop(node, 0, width, lines.Count)] : []);
    }

    private static string SelectionText(UiControlSnapshot node) =>
        node.Items is { } items && node.SelectedIndex >= 0 && node.SelectedIndex < items.Count ? items[node.SelectedIndex] : "Choose";

    private static List<string> ListPreview(IReadOnlyList<string> items, int selected, string prefix, int limit)
    {
        if (items.Count == 0) return [prefix + "(empty)"];
        int start = Math.Clamp(selected - 1, 0, Math.Max(0, items.Count - limit));
        var lines = new List<string>();
        for (int i = start; i < Math.Min(start + limit, items.Count); i++)
            lines.Add((i == selected || (selected < 0 && i == start) ? prefix : "  ") + (i == selected ? "* " : "  ") + items[i]);
        return lines;
    }

    private static List<string> TablePreview(UiControlSnapshot node, string prefix, int limit)
    {
        var headings = node.Columns ?? [];
        var rows = node.Rows ?? [];
        var labels = new List<string>();
        if (headings.Count > 0) labels.Add("    " + string.Join(" | ", headings));
        int first = Math.Clamp(node.SelectedIndex - 1, 0, Math.Max(0, rows.Count - limit));
        if (rows.Count == 0) labels.Add(prefix + "(empty)");
        for (int i = first; i < Math.Min(first + limit, rows.Count); i++)
            labels.Add((i == node.SelectedIndex || (node.SelectedIndex < 0 && i == first) ? prefix : "  ") +
                (i == node.SelectedIndex ? "* " : "  ") + string.Join(" | ", rows[i]));
        return labels;
    }

    private static View Raster(UiControlSnapshot node, int width, bool enabled, Cursor cursor)
    {
        const string intensities = "@%#*+=-:. ";
        using var image = SKBitmap.Decode(Convert.FromBase64String(node.CanvasPng!));
        if (image is null || image.Width < 1 || image.Height < 1) return new(["[Canvas unavailable]"], []);
        int columns = Math.Min(width, image.Width);
        int rows = Math.Clamp((int)Math.Round((double)columns * image.Height / image.Width / 2), 1, 24);
        var lines = new List<string>(rows);
        bool focused = enabled && node.Id == cursor.Focused;
        int cursorX = Math.Clamp(cursor.X, 0, columns - 1);
        int cursorY = Math.Clamp(cursor.Y, 0, rows - 1);
        for (int y = 0; y < rows; y++)
        {
            var line = new StringBuilder();
            for (int x = 0; x < columns; x++)
            {
                var pixel = image.GetPixel((2 * x + 1) * image.Width / (2 * columns), (2 * y + 1) * image.Height / (2 * rows));
                int gray = (pixel.Red * 30 + pixel.Green * 59 + pixel.Blue * 11) / 100;
                int light = (gray * pixel.Alpha + 255 * (255 - pixel.Alpha)) / 255;
                line.Append(focused && x == cursorX && y == cursorY ? '+' : intensities[light * (intensities.Length - 1) / 255]);
            }
            lines.Add(line.ToString());
        }
        return new(lines, enabled ? [new Stop(node, 0, columns, rows)] : []);
    }

    internal static string EditPreview(string value, int cursor, int width)
    {
        cursor = AlignCursor(value, cursor);
        string left = Clean(value[..cursor]);
        string right = Clean(value[cursor..]);
        var start = left.EnumerateRunes().ToArray();
        int first = start.Length;
        int size = 0;
        while (first > 0 && size + CellWidth(start[first - 1]) < width)
            size += CellWidth(start[--first]);
        return string.Concat(start.Skip(first).Select(rune => rune.ToString())) + "|" + Clip(right, width - size - 1);
    }

    internal static int AlignCursor(string value, int cursor)
    {
        cursor = Math.Clamp(cursor, 0, value.Length);
        return cursor > 0 && cursor < value.Length && char.IsSurrogatePair(value, cursor - 1) ? cursor - 1 : cursor;
    }

    internal static List<string> Wrap(string text, int width)
    {
        var output = new List<string>();
        foreach (var part in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = new StringBuilder();
            int size = 0;
            foreach (var rune in Clean(part).EnumerateRunes())
            {
                int cellWidth = CellWidth(rune);
                if (cellWidth > width) continue;
                if (size + cellWidth > width)
                {
                    output.Add(line.ToString());
                    line.Clear();
                    size = 0;
                }
                line.Append(rune.ToString());
                size += cellWidth;
            }
            output.Add(line.ToString());
        }
        return output;
    }

    internal static string Fit(string text, int width)
    {
        string value = Clip(text, width);
        int count = value.EnumerateRunes().Sum(CellWidth);
        return value + new string(' ', Math.Max(0, width - count));
    }

    private static string Clip(string text, int width)
    {
        var output = new StringBuilder();
        int size = 0;
        foreach (var rune in Clean(text).EnumerateRunes())
        {
            size += CellWidth(rune);
            if (size > width) break;
            output.Append(rune.ToString());
        }
        return output.ToString();
    }

    private static string Clean(string text)
    {
        var safe = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                safe.Append(' ');
            else if (category != UnicodeCategory.Format)
                safe.Append(rune.ToString());
        }
        return safe.ToString();
    }

    private static int CellWidth(Rune rune)
    {
        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark) return 0;
        return rune.Value is >= 0x1100 and <= 0x115f or >= 0x2e80 and <= 0xa4cf or >= 0xac00 and <= 0xd7a3
            or >= 0xf900 and <= 0xfaff or >= 0xfe10 and <= 0xfe6f or >= 0xff00 and <= 0xff60 or >= 0xffe0 and <= 0xffe6
            or >= 0x1f300 and <= 0x1faff or >= 0x20000 and <= 0x3fffd ? 2 : 1;
    }
}
