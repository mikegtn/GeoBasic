namespace GeoBasic.Core;

/// <summary>
/// The sizing rules behind <c>Responsive</c>. The rules are resolved once, on the
/// abstract tree, so every toolkit adapter shares the same decisions about which
/// elements grow, which keep their size and how the available space is divided.
/// </summary>
internal static class UiResponsiveLayout
{
    internal const string Fill = "Fill", Center = "Center", Top = "Top";

    // An element which can grow remains usable, rather than vanishing, in a small window.
    private const int MinimumGrowingSize = 48;

    // How well an element uses spare space. Spare space goes only to the elements
    // with the highest claim: a text box is worth widening before its label is.
    private enum Claim { None, Useful, First }

    private readonly record struct Claims(Claim Horizontal, Claim Vertical);

    /// <summary>Adds resolved sizing rules to a tree. A tree without responsive containers is unchanged.</summary>
    internal static UiControlSnapshot Resolve(UiControlSnapshot root) =>
        ContainsResponsive(root) ? Annotate(root, out _) : root;

    private static bool ContainsResponsive(UiControlSnapshot element) =>
        element.Responsive || element.Wrap || element.Children.Any(ContainsResponsive);

    internal static bool IsContainer(UiControlSnapshot element) => element.Kind is "Panel" or "StackPanel" or "Grid";

    internal static bool IsMenu(UiControlSnapshot element) => element.Kind is "MenuBar" or "Menu" or "MenuItem" or "Separator";

    internal static IEnumerable<UiControlSnapshot> LayoutChildren(UiControlSnapshot element) =>
        element.Children.Where(child => !IsMenu(child));

    private static UiControlSnapshot Annotate(UiControlSnapshot element, out Claims claims)
    {
        claims = LeafClaims(element.Kind);
        if (!IsContainer(element)) return element;

        var annotated = new UiControlSnapshot[element.Children.Count];
        var childClaims = new Claims[annotated.Length];
        for (int i = 0; i < annotated.Length; i++)
        {
            var child = Annotate(element.Children[i], out var found);
            // Controls placed directly in an ordinary container keep their ordinary size.
            bool participates = !IsMenu(child) && child.Visible && (element.Responsive || IsContainer(child));
            childClaims[i] = participates ? found : default;
            annotated[i] = child with { Flexible = IsContainer(child) ? child.Responsive : element.Responsive };
        }
        if (!element.Responsive && !element.Wrap && !annotated.Any(child => child.ResponsiveLayout))
        {
            claims = default;
            return element;
        }

        var horizontalClaim = childClaims.Select(item => item.Horizontal).DefaultIfEmpty().Max();
        var verticalClaim = childClaims.Select(item => item.Vertical).DefaultIfEmpty().Max();
        int[]? columnWeights = null, rowWeights = null;
        if (element.Kind == "Grid")
        {
            var layout = element with { Children = annotated };
            columnWeights = TrackWeights(layout, childClaims, horizontalClaim, horizontal: true);
            rowWeights = TrackWeights(layout, childClaims, verticalClaim, horizontal: false);
            if (element.Responsive)
                for (int i = 0; i < annotated.Length; i++)
                {
                    var child = annotated[i];
                    if (IsMenu(child)) continue;
                    bool tallRow = verticalClaim == Claim.First &&
                        Enumerable.Range(child.Row, child.RowSpan).Any(row => rowWeights[row] > 0);
                    annotated[i] = child with { VerticalFit = CellFit(child, childClaims[i].Vertical, tallRow) };
                }
            // A responsive Grid spreads its rows when nothing beside it has a better use for the height.
            if (element.Responsive && verticalClaim == Claim.None && LayoutChildren(layout).Any(child => child.Visible))
                verticalClaim = Claim.Useful;
        }
        else
        {
            bool horizontal = element.Orientation == "Horizontal";
            var claim = horizontal ? horizontalClaim : verticalClaim;
            for (int i = 0; i < annotated.Length; i++)
            {
                var child = annotated[i];
                if (IsMenu(child)) continue;
                var own = horizontal ? childClaims[i].Horizontal : childClaims[i].Vertical;
                bool besideTallNeighbour = horizontal && verticalClaim != Claim.None &&
                    childClaims[i].Vertical == Claim.None && !IsContainer(child);
                annotated[i] = child with
                {
                    Grow = claim != Claim.None && own == claim ? Math.Max(1, PreferredSize(child, horizontal)) : 0,
                    VerticalFit = !element.Responsive ? null : besideTallNeighbour ? Top : Fill
                };
            }
        }

        // An ordinary container with an explicit size stays that size, whatever it holds.
        claims = element.Responsive
            ? new Claims(horizontalClaim, verticalClaim)
            : new Claims(element.Width > 0 ? Claim.None : horizontalClaim, element.Height > 0 ? Claim.None : verticalClaim);
        return element with
        {
            Children = annotated, ResponsiveLayout = true, ColumnWeights = columnWeights, RowWeights = rowWeights,
            HeightDependsOnWidth = element.Wrap || annotated.Any(child => child.HeightDependsOnWidth)
        };
    }

    private static Claims LeafClaims(string kind) => kind switch
    {
        "ListBox" or "DataGrid" or "Canvas" => new(Claim.First, Claim.First),
        "TextBox" or "ComboBox" => new(Claim.First, Claim.None),
        "Label" or "Button" or "CheckBox" => new(Claim.Useful, Claim.None),
        _ => default
    };

    internal static bool GrowsTall(UiControlSnapshot element) =>
        LeafClaims(element.Kind).Vertical == Claim.First ||
        element.Responsive && LayoutChildren(element).Any(child => child.Visible && GrowsTall(child));

    internal static IEnumerable<(int First, int Count)> WrapRows(IReadOnlyList<int> widths, int available, int spacing)
    {
        int first = 0, length = 0;
        for (int index = 0; index < widths.Count; index++)
        {
            int width = widths[index];
            if (index > first && (long)length + spacing + width > available)
            {
                yield return (first, index - first);
                first = index;
                length = width;
            }
            else
                length += width + (index == first ? 0 : spacing);
        }
        if (first < widths.Count) yield return (first, widths.Count - first);
    }

    // Single-line controls gain nothing from extra height, so they keep it and are
    // aligned within the cell. Buttons fill a cell unless its row holds tall content.
    private static string CellFit(UiControlSnapshot child, Claim vertical, bool tallRow) =>
        IsContainer(child) || vertical != Claim.None ? Fill :
        tallRow ? Top :
        child.Kind == "Button" ? Fill : Center;

    private static int[] TrackWeights(UiControlSnapshot grid, Claims[] claims, Claim highest, bool horizontal)
    {
        var sizes = PreferredTracks(grid, horizontal);
        var weights = new int[sizes.Length];
        // Rows of single-line controls have no claim of their own but still spread evenly.
        if (highest == Claim.None && !grid.Responsive) return weights;
        var candidates = grid.Children.Select((child, index) => (child, claim: horizontal ? claims[index].Horizontal : claims[index].Vertical))
            .Where(item => !IsMenu(item.child) && item.child.Visible && item.claim == highest)
            .Select(item => horizontal ? (First: item.child.Column, Span: item.child.ColumnSpan) : (First: item.child.Row, Span: item.child.RowSpan))
            .OrderBy(item => item.Span);
        foreach (var (first, span) in candidates)
        {
            // A spanning element is satisfied when any track it covers already grows.
            if (span > 1 && weights.AsSpan(first, span).ContainsAnyExcept(0)) continue;
            for (int track = first; track < first + span; track++) weights[track] = Math.Max(1, sizes[track]);
        }
        return weights;
    }

    /// <summary>
    /// Divides space between elements. Elements with a weight share, in proportion to it, whatever the
    /// others leave. Elements without one keep their natural size until there is too little space.
    /// </summary>
    internal static int[] Distribute(IReadOnlyList<int> natural, IReadOnlyList<int> minimum, IReadOnlyList<int> weights, int available)
    {
        var sizes = natural.ToArray();
        var growing = Enumerable.Range(0, sizes.Length).Where(index => weights[index] > 0).ToList();
        int space = available - Enumerable.Range(0, sizes.Length).Where(index => weights[index] <= 0).Sum(index => sizes[index]);
        while (growing.Count > 0)
        {
            long total = growing.Sum(index => (long)weights[index]);
            var held = growing.Where(index => space * (long)weights[index] < minimum[index] * total).ToArray();
            if (held.Length == 0)
            {
                long passed = 0;
                foreach (int index in growing)
                {
                    int start = (int)(space * passed / total);
                    passed += weights[index];
                    sizes[index] = (int)(space * passed / total) - start;
                }
                break;
            }
            foreach (int index in held)
            {
                sizes[index] = minimum[index];
                space -= minimum[index];
                growing.Remove(index);
            }
        }

        int excess = sizes.Sum() - available;
        for (int index = 0; excess > 0 && index < sizes.Length; index++)
        {
            // Divide the shortfall by the remaining room, so rounding never leaves any behind.
            int remainingRoom = Enumerable.Range(index, sizes.Length - index).Sum(item => Math.Max(0, sizes[item] - minimum[item]));
            int room = Math.Max(0, sizes[index] - minimum[index]);
            if (room == 0) continue;
            int reduction = Math.Min(room, (int)(((long)excess * room + remainingRoom - 1) / remainingRoom));
            sizes[index] -= reduction;
            excess -= reduction;
        }
        return sizes;
    }

    /// <summary>The size an element asks for, using nominal sizes for controls without an explicit one.</summary>
    /// <param name="textWidth">Measures the text of a Label, Button or CheckBox, where the caller can.</param>
    internal static int PreferredSize(UiControlSnapshot element, bool horizontal, Func<UiControlSnapshot, int>? textWidth = null)
    {
        int requested = horizontal ? element.Width : element.Height;
        if (requested > 0) return requested;
        if (!IsContainer(element))
        {
            if (!horizontal) return element.Kind switch
            {
                "Label" => 24,
                "ListBox" => 120,
                "DataGrid" => 180,
                "Canvas" => element.CanvasHeight > 0 ? element.CanvasHeight : 180,
                _ => 30
            };
            return element.Kind switch
            {
                "TextBox" or "ComboBox" or "ListBox" => 160,
                "DataGrid" => 320,
                "Canvas" => element.CanvasWidth > 0 ? element.CanvasWidth : 320,
                _ => Math.Max(100, textWidth?.Invoke(element) ?? 0)
            };
        }
        if (element.Kind == "Grid")
        {
            var tracks = PreferredTracks(element, horizontal, textWidth);
            return tracks.Sum() + Math.Max(0, tracks.Length - 1) * element.Spacing;
        }
        return StackSize(element, horizontal, child => PreferredSize(child, horizontal, textWidth));
    }

    /// <summary>The smallest size at which an element in a responsive container remains usable.</summary>
    internal static int MinimumSize(UiControlSnapshot element, bool horizontal, Func<UiControlSnapshot, int>? textWidth = null)
    {
        int preferred = PreferredSize(element, horizontal, textWidth);
        if (!element.Flexible) return preferred;
        if (!IsContainer(element))
        {
            var claims = LeafClaims(element.Kind);
            return (horizontal ? claims.Horizontal : claims.Vertical) == Claim.First
                ? Math.Min(preferred, MinimumGrowingSize) : preferred;
        }
        int minimum;
        if (element.Kind == "Grid")
        {
            var tracks = Tracks(element, horizontal, child => MinimumSize(child, horizontal, textWidth));
            minimum = tracks.Sum() + Math.Max(0, tracks.Length - 1) * element.Spacing;
        }
        else if (horizontal && element.Wrap)
            minimum = LayoutChildren(element).Where(child => child.Visible)
                .Select(child => MinimumSize(child, true, textWidth)).DefaultIfEmpty().Max();
        else minimum = StackSize(element, horizontal, child => MinimumSize(child, horizontal, textWidth));
        return Math.Min(preferred, minimum);
    }

    private static int StackSize(UiControlSnapshot stack, bool horizontal, Func<UiControlSnapshot, int> size)
    {
        var visible = LayoutChildren(stack).Where(child => child.Visible).ToArray();
        if (visible.Length == 0) return 0;
        return (stack.Orientation == "Horizontal") == horizontal
            ? visible.Sum(size) + stack.Spacing * (visible.Length - 1) : visible.Max(size);
    }

    internal static int[] PreferredTracks(UiControlSnapshot grid, bool horizontal, Func<UiControlSnapshot, int>? textWidth = null)
    {
        var children = LayoutChildren(grid).ToArray();
        if (children.Length == 0) return [];
        var tracks = new int[children.Max(child => horizontal ? child.Column + child.ColumnSpan : child.Row + child.RowSpan)];
        foreach (var child in children.Where(child => child.Visible))
        {
            int first = horizontal ? child.Column : child.Row;
            int span = horizontal ? child.ColumnSpan : child.RowSpan;
            int desired = PreferredSize(child, horizontal, textWidth);
            int perTrack = (Math.Max(0, desired - grid.Spacing * (span - 1)) + span - 1) / span;
            for (int i = first; i < first + span; i++) tracks[i] = Math.Max(tracks[i], perTrack);
        }
        return tracks;
    }

    /// <summary>
    /// Track sizes for a responsive Grid. An element spanning several tracks widens those which
    /// grow, so a table below a form does not stretch the form's column of labels.
    /// </summary>
    internal static int[] Tracks(UiControlSnapshot grid, bool horizontal, Func<UiControlSnapshot, int> size)
    {
        var children = LayoutChildren(grid).ToArray();
        if (children.Length == 0) return [];
        var weights = horizontal ? grid.ColumnWeights : grid.RowWeights;
        var tracks = new int[children.Max(child => horizontal ? child.Column + child.ColumnSpan : child.Row + child.RowSpan)];
        foreach (var child in children.Where(child => child.Visible).OrderBy(child => horizontal ? child.ColumnSpan : child.RowSpan))
        {
            int first = horizontal ? child.Column : child.Row;
            int span = horizontal ? child.ColumnSpan : child.RowSpan;
            int missing = size(child) - grid.Spacing * (span - 1) - tracks.AsSpan(first, span).ToArray().Sum();
            if (missing <= 0) continue;
            var covered = Enumerable.Range(first, span).ToArray();
            var growing = covered.Where(track => weights?[track] > 0).ToArray();
            var share = Distribute(new int[span], new int[span],
                covered.Select(track => growing.Length == 0 ? 1 : weights![track]).ToArray(), missing);
            for (int i = 0; i < span; i++) tracks[first + i] += share[i];
        }
        return tracks;
    }
}
