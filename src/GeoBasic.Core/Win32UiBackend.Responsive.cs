using System.Runtime.InteropServices;
using static GeoBasic.Core.UiResponsiveLayout;

namespace GeoBasic.Core;

internal sealed partial class Win32UiBackend
{
    /// <summary>Places the contents of a container using the sizing rules resolved on its snapshot.</summary>
    private static void ArrangeResponsive(UiControlSnapshot element, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        if (element.Kind == "Grid")
        {
            var (columns, columnGap) = FitResponsiveTracks(element, width, horizontal: true);
            Func<UiControlSnapshot, int>? heightInCell = element.HeightDependsOnWidth
                ? child => HeightAtWidth(child, WidthInCell(child, SpanSize(columns, child.Column, child.ColumnSpan, columnGap)))
                : null;
            var (rows, rowGap) = FitResponsiveTracks(element, height, horizontal: false, heightInCell);
            foreach (var child in LayoutChildren(element))
            {
                int left = columns.Take(child.Column).Sum() + columnGap * child.Column;
                int top = rows.Take(child.Row).Sum() + rowGap * child.Row;
                int cellWidth = columns.Skip(child.Column).Take(child.ColumnSpan).Sum() + columnGap * (child.ColumnSpan - 1);
                int cellHeight = rows.Skip(child.Row).Take(child.RowSpan).Sum() + rowGap * (child.RowSpan - 1);
                ArrangeInCell(child, x + left, y + top, cellWidth, cellHeight, enabled, visible, output);
            }
            return;
        }

        bool horizontal = element.Orientation == "Horizontal";
        int available = horizontal ? width : height;
        var children = LayoutChildren(element).ToArray();
        var visibleChildren = children.Where(child => child.Visible).ToArray();
        if (element.Wrap)
        {
            ArrangeWrapped(element, children, visibleChildren, x, y, width, height, enabled, visible, output);
            return;
        }
        var lengths = StackLengths(element, visibleChildren, available, horizontal, width);
        int cursor = 0, next = 0;
        foreach (var child in children)
        {
            // Hidden controls still need a native window, but take no space.
            int length = child.Visible ? Math.Clamp(lengths[next++], 0, Math.Max(0, available - cursor)) : 0;
            if (horizontal) ArrangeInCell(child, x + cursor, y, length, height, enabled, visible, output);
            else ArrangeInCell(child, x, y + cursor, width, length, enabled, visible, output);
            if (child.Visible) cursor += length + element.Spacing;
        }
    }

    private static int[] StackLengths(UiControlSnapshot element, UiControlSnapshot[] children, int available,
        bool horizontal, int width)
    {
        var natural = children.Select(child => horizontal ? PreferredSize(child, true, TextWidth) : HeightAtWidth(child, WidthInCell(child, width))).ToArray();
        var minimum = children.Select((child, index) => !horizontal && child.HeightDependsOnWidth
            ? natural[index] : MinimumSize(child, horizontal, TextWidth)).ToArray();
        return Distribute(natural, minimum, children.Select(child => child.Grow).ToArray(),
            available - Math.Max(0, children.Length - 1) * element.Spacing);
    }

    private static int WidthInCell(UiControlSnapshot child, int width) =>
        child.Flexible || child.Width == 0 ? width : Math.Min(child.Width, width);

    private static int SpanSize(int[] tracks, int start, int count, int gap) =>
        tracks.Skip(start).Take(count).Sum() + gap * (count - 1);

    private static int HeightAtWidth(UiControlSnapshot element, int width)
    {
        if (!element.HeightDependsOnWidth) return PreferredSize(element, false);
        var children = LayoutChildren(element).Where(child => child.Visible).ToArray();
        if (children.Length == 0) return element.Height;
        int natural;
        if (element.Kind == "Grid")
        {
            var (columns, gap) = FitResponsiveTracks(element, width, horizontal: true);
            var rows = Tracks(element, false, child => HeightAtWidth(child,
                WidthInCell(child, SpanSize(columns, child.Column, child.ColumnSpan, gap))));
            natural = rows.Sum() + element.Spacing * Math.Max(0, rows.Length - 1);
        }
        else if (element.Wrap)
        {
            var rows = MeasureWrappedRows(element, children, width);
            natural = rows.Sum(row => row.Height) + element.Spacing * (rows.Length - 1);
        }
        else if (element.Orientation == "Horizontal")
        {
            var lengths = StackLengths(element, children, width, true, width);
            natural = children.Select((child, index) => HeightAtWidth(child, WidthInCell(child, lengths[index]))).Max();
        }
        else
            natural = children.Sum(child => HeightAtWidth(child, WidthInCell(child, width))) + element.Spacing * (children.Length - 1);
        return Math.Max(element.Height, natural);
    }

    private sealed record WrappedRow(int First, int[] Widths, int Height, bool Grows);

    private static WrappedRow[] MeasureWrappedRows(UiControlSnapshot element, UiControlSnapshot[] children, int width)
    {
        var preferred = children.Select(child => PreferredSize(child, true, TextWidth)).ToArray();
        return WrapRows(preferred, width, element.Spacing).Select(row =>
        {
            var controls = children.AsSpan(row.First, row.Count).ToArray();
            var lengths = StackLengths(element, controls, width, true, width);
            for (int i = 0; i < lengths.Length; i++) lengths[i] = Math.Min(width, lengths[i]);
            int rowHeight = controls.Select((child, index) => HeightAtWidth(child, WidthInCell(child, lengths[index]))).Max();
            return new WrappedRow(row.First, lengths, rowHeight, element.Responsive && controls.Any(GrowsTall));
        }).ToArray();
    }

    private static void ArrangeWrapped(UiControlSnapshot element, UiControlSnapshot[] children, UiControlSnapshot[] visibleChildren,
        int x, int y, int width, int height, bool enabled, bool visible, List<Placement> output)
    {
        var rows = MeasureWrappedRows(element, visibleChildren, width);
        var natural = rows.Select(row => row.Height).ToArray();
        var heights = Distribute(natural, natural, rows.Select(row => row.Grows ? Math.Max(1, row.Height) : 0).ToArray(),
            height - element.Spacing * Math.Max(0, rows.Length - 1));
        var cells = new Dictionary<long, (int X, int Y, int Width, int Height)>();
        int top = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            int left = 0, rowHeight = Math.Min(heights[i], Math.Max(0, height - top));
            for (int j = 0; j < rows[i].Widths.Length; j++)
            {
                var child = visibleChildren[rows[i].First + j];
                int childWidth = rows[i].Widths[j];
                int childHeight = rows[i].Grows && GrowsTall(child) ? rowHeight :
                    Math.Min(rowHeight, HeightAtWidth(child, WidthInCell(child, childWidth)));
                cells.Add(child.Id, (left, top, childWidth, childHeight));
                left += childWidth + element.Spacing;
            }
            top += rowHeight + element.Spacing;
        }
        foreach (var child in children)
        {
            var cell = cells.GetValueOrDefault(child.Id);
            Arrange(child, x + cell.X, y + cell.Y, WidthInCell(child, cell.Width), cell.Height, enabled, visible, output);
        }
    }

    private static void ArrangeInCell(UiControlSnapshot child, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        // An ordinary control in an ordinary container keeps an explicit size, as it does in the other layouts.
        int childWidth = WidthInCell(child, width);
        int preferredHeight = Math.Min(height, HeightAtWidth(child, childWidth));
        bool natural = child.VerticalFit is Center or Top || child.Kind == "ComboBox" || !child.Flexible && child.Height > 0;
        int childHeight = natural ? preferredHeight : height;
        int offset = child.VerticalFit == Center ? (height - childHeight) / 2 : 0;
        Arrange(child, x, y + offset, childWidth, childHeight, enabled, visible, output);
    }

    private static (int[] Sizes, int Gap) FitResponsiveTracks(UiControlSnapshot grid, int available, bool horizontal,
        Func<UiControlSnapshot, int>? heightAtWidth = null)
    {
        var natural = Tracks(grid, horizontal, heightAtWidth ?? (child => PreferredSize(child, horizontal, TextWidth)));
        if (natural.Length == 0) return (natural, 0);
        int gap = natural.Length > 1 ? Math.Min(grid.Spacing, available / (natural.Length - 1)) : 0;
        var minimum = Tracks(grid, horizontal, child => child.HeightDependsOnWidth && heightAtWidth is not null
            ? heightAtWidth(child) : MinimumSize(child, horizontal, TextWidth));
        var weights = (horizontal ? grid.ColumnWeights : grid.RowWeights) ?? new int[natural.Length];
        return (Distribute(natural, minimum, weights, Math.Max(0, available - gap * (natural.Length - 1))), gap);
    }

    // A label or button beside a growing control keeps its own width, so that width must fit its text.
    private static int TextWidth(UiControlSnapshot element)
    {
        if (element.Text.Length == 0 || activeBackend?.appearance is not { } appearance) return 0;
        nint dc = GetDC(0);
        if (dc == 0) return 0;
        nint previous = SelectObject(dc, appearance.Font);
        try
        {
            if (!GetTextExtentPoint32W(dc, element.Text, element.Text.Length, out var extent)) return 0;
            int decoration = element.Kind switch { "Button" => 24, "CheckBox" => 24, _ => 4 };
            return appearance.Unscale(extent.Width) + decoration;
        }
        finally
        {
            SelectObject(dc, previous);
            ReleaseDC(0, dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextExtent { public int Width, Height; }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetTextExtentPoint32W(nint dc, string text, int length, out TextExtent extent);
}
