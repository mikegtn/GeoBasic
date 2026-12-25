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
            var (rows, rowGap) = FitResponsiveTracks(element, height, horizontal: false);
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
        var lengths = Distribute(visibleChildren.Select(child => PreferredSize(child, horizontal, TextWidth)).ToArray(),
            visibleChildren.Select(child => MinimumSize(child, horizontal, TextWidth)).ToArray(),
            visibleChildren.Select(child => child.Grow).ToArray(),
            available - Math.Max(0, visibleChildren.Length - 1) * element.Spacing);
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

    private static void ArrangeInCell(UiControlSnapshot child, int x, int y, int width, int height,
        bool enabled, bool visible, List<Placement> output)
    {
        // An ordinary control in an ordinary container keeps an explicit size, as it does in the other layouts.
        int childWidth = child.Flexible || child.Width == 0 ? width : Math.Min(child.Width, width);
        int preferredHeight = Math.Min(height, PreferredSize(child, horizontal: false));
        bool natural = child.VerticalFit is Center or Top || child.Kind == "ComboBox" || !child.Flexible && child.Height > 0;
        int childHeight = natural ? preferredHeight : height;
        int offset = child.VerticalFit == Center ? (height - childHeight) / 2 : 0;
        Arrange(child, x, y + offset, childWidth, childHeight, enabled, visible, output);
    }

    private static (int[] Sizes, int Gap) FitResponsiveTracks(UiControlSnapshot grid, int available, bool horizontal)
    {
        var natural = Tracks(grid, horizontal, child => PreferredSize(child, horizontal, TextWidth));
        if (natural.Length == 0) return (natural, 0);
        int gap = natural.Length > 1 ? Math.Min(grid.Spacing, available / (natural.Length - 1)) : 0;
        var minimum = Tracks(grid, horizontal, child => MinimumSize(child, horizontal, TextWidth));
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
