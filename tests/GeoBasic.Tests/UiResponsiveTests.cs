using GeoBasic.Core;

/// <summary>Checks which elements resize inside a Responsive container, and by how much.</summary>
internal static class UiResponsiveTests
{
    private const string Library = """
        <Window Title="Library" Width="624" Height="424" Responsive="True">
          <StackPanel Name="page" Spacing="10">
            <StackPanel Name="search" Orientation="Horizontal" Spacing="10">
              <Label Name="caption" Text="Find" Width="50"/>
              <TextBox Name="query"/>
              <Button Name="go" Text="Search" Width="80"/>
            </StackPanel>
            <StackPanel Name="content" Orientation="Horizontal" Spacing="10">
              <ListBox Name="shelves" Width="100"/>
              <DataGrid Name="books" Width="300" Height="200"/>
              <Button Name="refresh" Text="Refresh" Width="80"/>
            </StackPanel>
            <Label Name="status"/>
          </StackPanel>
        </Window>
        """;

    public static void PropertyAndMarkup()
    {
        var name = "UIResponsive_" + Guid.NewGuid().ToString("N");
        var snapshots = new List<UiWindowSnapshot>();
        UiBackends.Register(name, () => new RecordingBackend(snapshots));
        using var output = new StringWriter();
        BasicEngine.Run($$"""
            Class Model
                Public Stretch As Boolean
            End Class
            Dim window = New UIWindow("Responsive", "{{name}}")
            Print window.Responsive
            window.LoadXml("<Window Responsive=""true""><StackPanel Name=""outer""><Grid Name=""grid""/><Panel Name=""fixed"" Responsive=""False""><StackPanel Name=""inner""/></Panel></StackPanel></Window>")
            Print window.Responsive
            Print window.Root.Responsive
            Print window.Find("outer").Responsive
            Print window.Find("grid").Responsive
            Print window.Find("fixed").Responsive
            Print window.Find("inner").Responsive
            window.Find("fixed").Responsive = True
            Print window.Find("inner").Responsive
            window.LoadXml("<StackPanel Name=""replacement""/>")
            Print window.Find("replacement").Responsive
            window.LoadXml("<Window Responsive=""False""><StackPanel Name=""replacement""/></Window>")
            Print window.Find("replacement").Responsive
            window.Show()
            window.Responsive = True
            Dim model = New Model()
            window.Find("replacement").Bind(model, "Stretch", "Responsive")
            Print window.Find("replacement").Responsive
            window.Close()
            """, output);
        var lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Require(lines.SequenceEqual(["False", "True", "True", "True", "True", "False", "False", "True", "True", "False", "False"]),
            "Unexpected Responsive values: " + string.Join(", ", lines));
        Require(!snapshots[0].Root.ResponsiveLayout && snapshots[^1].Root.ResponsiveLayout,
            "Changing Responsive while a window is open did not reach its backend.");

        ExpectRunError("Dim item = New UIElement(\"Button\")\nitem.Responsive = True", "Responsive is only valid");
        ExpectRunError("Dim item = New UIElement(\"MenuBar\")\nitem.Responsive = True", "Responsive is only valid");
        ExpectRunError("Dim window = New UIWindow(\"T\", \"Headless\")\nwindow.LoadXml(\"<Window Responsive=\"\"yes\"\"/>\")", "requires True or False");
        ExpectRunError("Dim window = New UIWindow(\"T\", \"Headless\")\nwindow.LoadXml(\"<Window><TextBox Responsive=\"\"True\"\"/></Window>\")", "Responsive is only valid");
    }

    public static void WindowsLayout()
    {
        var small = Place(Library, 624, 424);
        // The search box takes what its label and button leave; the row spans the window.
        Expect(small, "caption", 12, 12, 50, 30);
        Expect(small, "query", 72, 12, 450, 30);
        Expect(small, "go", 532, 12, 80, 30);
        // The list and table divide the rest of their row 1:3, and the row takes the spare height.
        Expect(small, "shelves", 12, 52, 125, 326);
        Expect(small, "books", 147, 52, 375, 326);
        Expect(small, "refresh", 532, 52, 80, 30);
        Expect(small, "status", 12, 388, 600, 24);

        var large = Place(Library, 1224, 824);
        Expect(large, "query", 72, 12, 1050, 30);
        Expect(large, "go", 1132, 12, 80, 30);
        Expect(large, "shelves", 12, 52, 275, 726);
        Expect(large, "books", 297, 52, 825, 726);
        Expect(large, "status", 12, 788, 1200, 24);

        // Nothing leaves the window while its fixed controls still fit.
        foreach (var item in Place(Library, 330, 200).Values)
            Require(item.Width > 0 && item.Height > 0 && item.X + item.Width <= 318 && item.Y + item.Height <= 188,
                $"{item.Name} does not fit a small window: {item}.");
        foreach (var item in Place(Library, 40, 30).Values)
            Require(item.Width >= 0 && item.Height >= 0, $"{item.Name} has a negative size.");

        // Without the attribute, the same markup is laid out as it was in earlier versions.
        var plain = Place(Library.Replace(" Responsive=\"True\"", ""), 1224, 824);
        Expect(plain, "books", 122, 52, 300, 200);
        Require(!Parse(Library.Replace(" Responsive=\"True\"", "")).Root.ResponsiveLayout, "An ordinary window uses responsive rules.");
    }

    public static void GridsAndNesting()
    {
        // The label column keeps its width, the table's row takes the height and single lines stay single.
        const string form = """
            <Window Responsive="True"><Grid Spacing="10">
              <Label Name="caption" Text="Name" Width="60"/><TextBox Name="name" Column="1"/>
              <Label Name="lines" Text="Lines" Row="1"/><DataGrid Name="table" Row="1" Column="1"/>
              <DataGrid Name="wide" Row="2" ColumnSpan="2" Height="90"/>
            </Grid></Window>
            """;
        var placed = Place(form, 624, 484);
        Expect(placed, "caption", 12, 15, 100, 24);
        Expect(placed, "name", 122, 12, 490, 30);
        Expect(placed, "lines", 12, 52, 100, 24);
        Expect(placed, "table", 122, 52, 490, 273);
        Expect(placed, "wide", 12, 335, 600, 137);

        // A Grid of buttons, such as a keypad, scales as a whole. Explicit sizes are starting points.
        const string keypad = """
            <Window Responsive="True"><Grid Spacing="0" Width="200" Height="100">
              <Button Name="one" Width="100" Height="50"/><Button Name="two" Column="1" Width="100" Height="50"/>
              <TextBox Name="entry" Row="1" ColumnSpan="2" Height="50"/>
            </Grid></Window>
            """;
        placed = Place(keypad, 424, 324);
        Expect(placed, "one", 12, 12, 200, 150);
        Expect(placed, "two", 212, 12, 200, 150);
        Expect(placed, "entry", 12, 212, 400, 50);

        // One responsive panel in an ordinary window takes the spare space around ordinary controls.
        const string nested = """
            <Window><StackPanel Spacing="10"><Button Name="before" Height="30" Width="90"/>
              <StackPanel Name="panel" Responsive="True"><ListBox Name="list" Width="50" Height="40"/></StackPanel>
              <Button Name="after" Height="30"/></StackPanel></Window>
            """;
        placed = Place(nested, 424, 324);
        Expect(placed, "before", 12, 12, 90, 30);
        Expect(placed, "list", 12, 52, 400, 220);
        Expect(placed, "after", 12, 282, 400, 30);

        // Responsive="False" keeps a toolbar's sizes inside a responsive window.
        const string toolbar = """
            <Window Responsive="True"><StackPanel Orientation="Horizontal" Responsive="False" Spacing="10">
              <Button Name="save" Width="90"/><Button Name="cancel" Width="80"/></StackPanel>
              <Canvas Name="drawing" Width="60" Height="40"/><Button Name="hidden" Visible="False"/></Window>
            """;
        placed = Place(toolbar, 424, 324);
        Expect(placed, "save", 12, 12, 90, 30);
        Expect(placed, "cancel", 112, 12, 80, 30);
        Expect(placed, "drawing", 12, 48, 400, 264);
        Require(!placed["hidden"].Visible, "A hidden control became visible.");

        Require(UiResponsiveLayout.Distribute([100, 50, 10], [48, 50, 10], [3, 1, 0], 210).SequenceEqual([150, 50, 10]) &&
            UiResponsiveLayout.Distribute([100, 100], [48, 48], [1, 3], 150).SequenceEqual([48, 102]) &&
            UiResponsiveLayout.Distribute([100, 100], [20, 60], [0, 0], 140).SequenceEqual([60, 80]) &&
            UiResponsiveLayout.Distribute([10, 10, 10], [0, 0, 0], [1, 1, 1], 100).Sum() == 100,
            "Space is not divided by weight within the minimum sizes.");
    }

    public static void TerminalLayout()
    {
        var window = Parse(Library);
        var items = Enumerable.Range(1, 40).Select(index => $"Item {index}").ToArray();
        window = window with { Root = Fill(window.Root) };
        var small = TerminalUiLayout.Build(window.Root, 60, null, 0, 0, 0, 10);
        var large = TerminalUiLayout.Build(window.Root, 120, null, 0, 0, 0, 40);
        Require(large.Lines.Count == 40, $"The terminal layout used {large.Lines.Count} of 40 lines.");
        Require(small.Lines.Count == 10 && large.Lines[0].TrimEnd().EndsWith("[Search]", StringComparison.Ordinal),
            "The terminal search row does not fit its window.");
        Require(Shown(large) == 38 && Shown(small) == 8, $"The terminal list shows {Shown(large)} and {Shown(small)} rows.");
        Require(large.Lines.All(line => line.Length <= 120) && Stop(large, "books").Width > Stop(large, "shelves").Width * 2,
            "The terminal columns do not keep their proportions.");
        // Every element is still laid out when there is no room for columns.
        Require(TerminalUiLayout.Build(window.Root, 10, null, 0, 0, 0, 10).Stops.Count == 5, "A narrow terminal lost controls.");

        TerminalUiLayout.Stop Stop(TerminalUiLayout.View view, string name) => view.Stops.Single(item => item.Control.Name == name);
        int Shown(TerminalUiLayout.View view) => view.Lines.Count(line => line.Contains("Item ", StringComparison.Ordinal));
        UiControlSnapshot Fill(UiControlSnapshot element) => element with
        {
            Children = element.Children.Select(Fill).ToArray(), Items = element.Kind == "ListBox" ? items : element.Items
        };
    }

    internal static void WrappedRows()
    {
        const string markup = """
            <Window><StackPanel Spacing="4">
              <StackPanel Name="row" Wrap="True" Orientation="Horizontal" Spacing="10">
                <Button Name="one" Width="100" Height="25"/>
                <Button Name="hidden" Width="90" Visible="False"/>
                <Button Name="two" Width="100" Height="35"/>
                <Button Name="three" Width="100" Height="25"/>
              </StackPanel>
              <Label Name="after" Height="20"/>
            </StackPanel></Window>
            """;
        var wide = Place(markup, 344, 250);
        Require(wide["one"].Y == wide["three"].Y && wide["after"].Y == wide["one"].Y + 35 + 4,
            "At the exact-fit width, all visible controls must fit on one line.");
        var narrow = Place(markup, 343, 250);
        Require(narrow["two"].X == narrow["one"].X + 110 && narrow["three"].X == narrow["one"].X &&
            narrow["three"].Y == narrow["one"].Y + 45 && narrow["after"].Y == narrow["three"].Y + 25 + 4,
            "At one unit below exact fit, the last child must wrap and move the sibling below the row.");
        Require(!narrow["hidden"].Visible, "A hidden wrap child must not occupy space.");
        var tight = Place(markup, 100, 250);
        Require(tight["one"].Width == 76 && tight["two"].Y > tight["one"].Y && tight["three"].Y > tight["two"].Y,
            "A child wider than the available width must occupy its own clipped row.");

        const string fixedWidthGrid = """
            <Window Responsive="True"><Grid Spacing="10">
              <StackPanel Responsive="False" Width="220" Wrap="True" Orientation="Horizontal" Spacing="10">
                <Button Name="first" Width="100" Height="25"/>
                <Button Name="second" Width="100" Height="25"/>
                <Button Name="third" Width="100" Height="25"/>
              </StackPanel>
              <DataGrid Name="below" Row="1" Height="80" Columns="Name"/>
            </Grid></Window>
            """;
        var grid = Place(fixedWidthGrid, 624, 324);
        Require(grid["third"].Y == grid["first"].Y + 35 && grid["third"].Height == 25 &&
            grid["below"].Y == grid["third"].Y + 35,
            "A responsive Grid must measure an ordinary wrapping stack at its fixed width before laying out the next row.");

        var terminal = TerminalUiLayout.Build(Parse(fixedWidthGrid).Root, 75, null, 0, 0, 0, 20);
        int Line(string name) => terminal.Stops.Single(stop => stop.Control.Name == name).Line;
        Require(Line("second") == Line("first") && Line("third") == Line("first") + 2 &&
            Line("below") > Line("third"),
            "A fixed-width wrapping stack in a terminal Grid must wrap at its own width and move the row below it.");
    }

    private static UiWindowSnapshot Parse(string markup)
    {
        var description = UiMarkup.Parse(markup, default);
        return new UiWindowSnapshot("", description.Width ?? 520, description.Height ?? 320,
            UiResponsiveLayout.Resolve(description.Root.Snapshot()));
    }

    private sealed record Box(string Name, int X, int Y, int Width, int Height, bool Visible);

    private static Dictionary<string, Box> Place(string markup, int width, int height)
    {
#pragma warning disable CA1416 // The arithmetic is portable; only applying it needs Windows.
        var placements = new List<Win32UiBackend.Placement>();
        Win32UiBackend.Arrange(Parse(markup).Root, 12, 12, Math.Max(0, width - 24), Math.Max(0, height - 24), true, true, placements);
        return placements.Select(item => new Box(item.Element.Name, item.X, item.Y, item.Width, item.Height, item.Visible))
            .ToDictionary(item => item.Name);
#pragma warning restore CA1416
    }

    private static void Expect(Dictionary<string, Box> placed, string name, int x, int y, int width, int height)
    {
        var actual = placed[name];
        Require((actual.X, actual.Y, actual.Width, actual.Height) == (x, y, width, height),
            $"{name} is at {actual.X},{actual.Y} sized {actual.Width}x{actual.Height}, not {x},{y} sized {width}x{height}.");
    }

    private static void ExpectRunError(string source, string message)
    {
        try { BasicEngine.Run(source, TextWriter.Null); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected UI runtime error '{message}'.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class RecordingBackend(List<UiWindowSnapshot> snapshots) : IUiBackend
    {
        public void Open(UiWindowSnapshot window) => snapshots.Add(window);
        public void Update(UiWindowSnapshot window) => snapshots.Add(window);
        public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken) => null;
        public void Close() { }
        public void Dispose() { }
    }
}
