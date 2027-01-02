using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace GeoBasic.Core;

// Binding operations are supplied by the current interpreter execution, so a
// window shared with an Async worker never invokes a stale interpreter stack.
internal interface IUiBindingContext
{
    object? ReadBinding(object target, string member, SourceSpan span);
    void WriteBinding(object target, string member, object? value, SourceSpan span);
    CsvTable ReadRows(object target, string member, string[] columns, SourceSpan span);
#if !GEOBASIC_BROWSER
    UiQueryResult? ReadQuery(BasicDatabase database, DatabaseQuery query, bool skipBusy, SourceSpan span,
        DatabaseUiEditBinding? editing = null, IDatabaseConnection? expectedConnection = null);
    bool CommitDatabaseUiEdit(BasicDatabase database, IDatabaseConnection expectedConnection, DatabaseUiEdit edit,
        DatabaseValue? overrideValue, SourceSpan span);
    bool CommitDatabaseUiRecord(BasicDatabase database, IDatabaseConnection expectedConnection, DatabaseUiEditBinding binding,
        DatabaseRow? originalRow, DatabaseRecordAction action, IReadOnlyDictionary<string, DatabaseValue> values, SourceSpan span);
#endif
}

internal sealed partial class BasicUiElement
{
    internal static readonly object TreeGate = new();
    private static long nextId;
    private readonly List<BasicUiElement> children = [];
    private readonly Dictionary<string, UiBinding> bindings = new(StringComparer.OrdinalIgnoreCase);
    private string text = string.Empty;
    private bool enabled = true, visible = true, isChecked;
    // Unset follows the enclosing container, so one setting covers everything inside it.
    private bool? responsive;
    private bool wrap;
    private string orientation = "Vertical";
    private int width, height, row, column, rowSpan = 1, columnSpan = 1, spacing = 6, selectedIndex = -1;
    private long selectionRevision;
    private string[] items = [], columns = [];
    private CsvTable? data;
#if GEOBASIC_BROWSER
    // An ITableView can replace its typed rows without changing their display strings.
    private long boundTableRevision;
#else
    private bool trackInput;
    private BasicUiCanvas? canvas;
#endif

    public long Id { get; } = Interlocked.Increment(ref nextId);
    public string Kind { get; }
    public string Name { get; }
    internal BasicUiElement? Parent { get; private set; }
    internal BasicUiWindow? Owner { get; private set; }

    internal sealed record UiBinding(BasicUiElement Element, string Property, object Target, string Member, bool TwoWay,
        bool ProjectRows = false, string? DisplayMember = null);

    public BasicUiElement(string kind, string name, SourceSpan span)
    {
        Kind = kind.ToUpperInvariant() switch
        {
            "PANEL" => "Panel",
            "STACKPANEL" => "StackPanel",
            "GRID" => "Grid",
            "LABEL" => "Label",
            "TEXTBOX" => "TextBox",
            "BUTTON" => "Button",
            "CHECKBOX" => "CheckBox",
            "LISTBOX" => "ListBox",
            "COMBOBOX" => "ComboBox",
            "DATAGRID" => "DataGrid",
#if GEOBASIC_BROWSER
            // A reviewed browser form can expose a bounded vector click surface.
            // Native canvas creation, bitmap methods and file access stay unavailable.
            "CANVAS" => BrowserUi.Active ? "Canvas" : throw BrowserHost.Unavailable(span),
#else
            "CANVAS" => "Canvas",
#endif
            "MENUBAR" => "MenuBar",
            "MENU" => "Menu",
            "MENUITEM" => "MenuItem",
            "SEPARATOR" => "Separator",
            _ => throw new BasicException(span, $"Unknown UI element kind '{kind}'.")
        };
        if (name.Length > 128 || name.Any(char.IsControl))
            throw new BasicException(span, "UI element names may contain at most 128 printable characters.");
        Name = name;
    }

    internal bool IsLayoutContainer => Kind is "Panel" or "StackPanel" or "Grid";
    internal bool IsStackContainer => Kind is "Panel" or "StackPanel";
    private bool IsContainer => IsLayoutContainer || Kind is "MenuBar" or "Menu";
    private bool IsResponsive => IsLayoutContainer && (responsive ?? Parent?.IsResponsive ?? false);
    internal bool IsSelectionControl => Kind is "ListBox" or "ComboBox" or "DataGrid";
    private int SelectionCount => Kind == "DataGrid" ? data?.Rows ?? 0 : items.Length;
    private string SelectedText => selectedIndex < 0 || selectedIndex >= SelectionCount ? string.Empty :
        Kind == "DataGrid" ? data!.Cell(selectedIndex, 0, default) : items[selectedIndex];

    internal object? ReadMember(string name, SourceSpan span)
    {
        lock (TreeGate)
            return name.ToUpperInvariant() switch
            {
                "KIND" => Kind,
                "NAME" => Name,
                "TEXT" => text,
                "ENABLED" => enabled,
                "VISIBLE" => visible,
                "CHECKED" => isChecked,
                "ORIENTATION" => orientation,
                "WIDTH" => (long)width,
                "HEIGHT" => (long)height,
                "ROW" => (long)row,
                "COLUMN" => (long)column,
                "ROWSPAN" => (long)rowSpan,
                "COLUMNSPAN" => (long)columnSpan,
                "SPACING" => (long)spacing,
                "SELECTEDINDEX" => (long)selectedIndex,
                "SELECTEDTEXT" => SelectedText,
                "ITEMS" => BasicArray.FromValues("String", items, span),
                "COLUMNS" => BasicArray.FromValues("String", columns, span),
                "DATA" => data,
#if GEOBASIC_BROWSER
                "CANVAS" or "TRACKINPUT" => throw BrowserHost.Unavailable(span),
#else
                "CANVAS" => Kind == "Canvas" ? canvas : throw new BasicException(span, "Canvas is only valid on a Canvas element."),
                "TRACKINPUT" => Kind == "Canvas" ? trackInput : throw new BasicException(span, "TrackInput is only valid on a Canvas element."),
#endif
                "RESPONSIVE" => IsLayoutContainer ? IsResponsive : throw new BasicException(span, ResponsiveOwners),
                "WRAP" => IsStackContainer ? wrap : throw new BasicException(span, WrapOwners),
#if GEOBASIC_BROWSER
                "EDITABLE" or "FORMDIRTY" => false,
                "EDITABLECOLUMNS" => BasicArray.FromValues("String", [], span),
                "FORMMODE" => "Empty",
#else
                "EDITABLE" => IsEditableGrid,
                "EDITABLECOLUMNS" => BasicArray.FromValues("String", EditableGridHeadings, span),
                "FORMDIRTY" => IsFormDirty,
                "FORMMODE" => FormMode,
#endif
                "CHILDREN" => BasicArray.FromValues("UIElement", children.Cast<object?>().ToArray(), span),
                _ => throw new BasicException(span, $"UIElement has no property '{name}'.")
            };
    }

    internal static string? PropertyType(string name) => name.ToUpperInvariant() switch
    {
        "TEXT" or "ORIENTATION" => "String",
        "CHECKED" or "ENABLED" or "VISIBLE" or "TRACKINPUT" or "RESPONSIVE" or "WRAP" => "Boolean",
        "WIDTH" or "HEIGHT" or "ROW" or "COLUMN" or "ROWSPAN" or "COLUMNSPAN" or "SPACING" or "SELECTEDINDEX" => "Integer",
        "ITEMS" or "COLUMNS" => "String[]",
        "DATA" => "CsvTable",
        "CANVAS" => UiBindings.CanvasType,
        _ => null
    };

    // Only hosts with query bindings compile the implementations in BasicUiQuery.
    partial void CheckCollectionWrite(string property, bool refresh, SourceSpan span);
    partial void BumpEditableRevision();
    partial void RefreshDependentForms(SourceSpan span);
    partial void ReplaceQueryBinding(string property, SourceSpan span);

    internal void SetMember(string name, object? value, SourceSpan span, bool refresh = true)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (tableBound && GridProperty(name))
                throw new BasicException(span, "Unbind the read-only table before changing Data or Columns.");
            switch (name.ToUpperInvariant())
            {
                case "TEXT" when value is string newText:
                    if (newText.Contains('\0')) throw new BasicException(span, "UI text cannot contain NUL characters.");
                    if (IsLayoutContainer || Kind is "MenuBar" or "Separator" or "Canvas") throw new BasicException(span, "This UI element has no text.");
                    if (text == newText) return;
                    text = newText;
                    break;
                case "ENABLED" when value is bool newEnabled:
                    if (enabled == newEnabled) return;
                    enabled = newEnabled;
                    break;
                case "VISIBLE" when value is bool newVisible:
                    if (visible == newVisible) return;
                    visible = newVisible;
                    break;
                case "CHECKED" when value is bool newChecked:
                    if (Kind != "CheckBox") throw new BasicException(span, "Checked is only valid on a CheckBox.");
                    if (isChecked == newChecked) return;
                    isChecked = newChecked;
                    break;
                case "ORIENTATION" when value is string newOrientation:
                    if (Kind is not ("Panel" or "StackPanel")) throw new BasicException(span, "Orientation is only valid on a stack container.");
                    string canonical = newOrientation.ToUpperInvariant() switch
                    {
                        "VERTICAL" => "Vertical",
                        "HORIZONTAL" => "Horizontal",
                        _ => throw new BasicException(span, "UI orientation must be Vertical or Horizontal.")
                    };
                    if (orientation == canonical) return;
                    orientation = canonical;
                    break;
                case "WIDTH" when value is long newWidth:
                    int checkedWidth = Dimension(newWidth, span);
                    if (width == checkedWidth) return;
                    width = checkedWidth;
                    break;
                case "HEIGHT" when value is long newHeight:
                    int checkedHeight = Dimension(newHeight, span);
                    if (height == checkedHeight) return;
                    height = checkedHeight;
                    break;
                case "ROW" when value is long newRow:
                    row = GridDimension(newRow, 0, span); break;
                case "COLUMN" when value is long newColumn:
                    column = GridDimension(newColumn, 0, span); break;
                case "ROWSPAN" when value is long newRowSpan:
                    rowSpan = GridDimension(newRowSpan, 1, span); break;
                case "COLUMNSPAN" when value is long newColumnSpan:
                    columnSpan = GridDimension(newColumnSpan, 1, span); break;
                case "SPACING" when value is long newSpacing && IsLayoutContainer:
                    spacing = Dimension(newSpacing, span); break;
                case "ITEMS" when Kind is "ListBox" or "ComboBox":
                    CheckCollectionWrite("Items", refresh, span);
                    items = ReadStrings(value, span);
                    if (selectedIndex >= items.Length) selectedIndex = -1;
                    break;
                case "COLUMNS" when Kind == "DataGrid":
                    CheckCollectionWrite("Columns", refresh, span);
                    var newColumns = ReadStrings(value, span);
                    ValidateGridColumns(newColumns, data, span);
                    columns = newColumns;
                    BumpEditableRevision();
                    break;
                case "DATA" when Kind == "DataGrid" && (value is null || value is CsvTable):
                    CheckCollectionWrite("Data", refresh, span);
                    var newData = (CsvTable?)value;
                    ValidateGridData(columns, newData, span);
                    data = newData;
                    BumpEditableRevision();
                    if (selectedIndex >= SelectionCount) selectedIndex = -1;
                    break;
#if GEOBASIC_BROWSER
                case "CANVAS" or "TRACKINPUT": throw BrowserHost.Unavailable(span);
#else
                case "CANVAS" when Kind == "Canvas" && (value is null || value is BasicUiCanvas):
                    if (ReferenceEquals(canvas, value)) return;
                    canvas = (BasicUiCanvas?)value;
                    break;
                case "TRACKINPUT" when Kind == "Canvas" && value is bool newTrackInput:
                    if (trackInput == newTrackInput) return;
                    trackInput = newTrackInput;
                    break;
#endif
                case "RESPONSIVE" when value is bool newResponsive:
                    if (!IsLayoutContainer) throw new BasicException(span, ResponsiveOwners);
                    if (responsive == newResponsive) return;
                    responsive = newResponsive;
                    break;
                case "WRAP" when value is bool newWrap:
                    if (!IsStackContainer) throw new BasicException(span, WrapOwners);
                    if (wrap == newWrap) return;
                    wrap = newWrap;
                    break;
                case "SELECTEDINDEX" when value is long newIndex && IsSelectionControl:
                    if (newIndex < -1) throw new BasicException(span, "SelectedIndex must be -1 or non-negative.");
                    int selection = newIndex >= SelectionCount ? -1 : (int)newIndex;
                    if (selection == selectedIndex) return;
                    selectedIndex = selection;
                    RefreshDependentForms(span);
                    break;
                default:
                    throw new BasicException(span, $"Cannot set UIElement property '{name}' to that value.");
            }
            owner = Owner;
        }
        if (refresh) owner?.PushSnapshot(span);
    }

    private const string ResponsiveOwners = "Responsive is only valid on a window, Panel, StackPanel or Grid.";
    private const string WrapOwners = "Wrap is only valid on a Panel or StackPanel.";

    // A window keeps its setting when markup which does not mention it replaces the root.
    internal void InheritResponsive(BasicUiElement previous) => responsive ??= previous.responsive;

    internal static int Dimension(long value, SourceSpan span, int min = 0)
    {
        if (value < min || value > 10_000)
            throw new BasicException(span, $"UI dimensions must be between {min} and 10000 pixels.");
        return (int)value;
    }

    private static int GridDimension(long value, int min, SourceSpan span)
    {
        if (value < min || value > 1000) throw new BasicException(span, $"UI grid coordinates and spans must be between {min} and 1000.");
        return (int)value;
    }

    internal static string[] ReadStrings(object? value, SourceSpan span)
    {
        if (value is null) return [];
        IEnumerable<object?> values = value switch
        {
            BasicArray { ElementType: "String" } array => array.Values,
            BasicList { ElementType: "String" } list => list.Values,
            _ => throw new BasicException(span, "UI collections require a String array or List(Of String).")
        };
        return values.Select(item => item is string text && !text.Contains('\0') ? text :
            throw new BasicException(span, "UI collection strings cannot contain NUL characters.")).ToArray();
    }

    private static void ValidateGridColumns(string[] headings, CsvTable? table, SourceSpan span)
    {
        if (headings.Length > 0 && table is { Columns: > 0 } && table.Columns != headings.Length)
            throw new BasicException(span, "DataGrid column count must match its data.");
    }

    private static void ValidateGridData(string[] headings, CsvTable? table, SourceSpan span)
    {
        ValidateGridColumns(headings, table, span);
        if (table is not null && table.SnapshotRows().Any(row => row.Any(cell => cell.Contains('\0'))))
            throw new BasicException(span, "DataGrid cells cannot contain NUL characters.");
    }

    // An immutable table owns both grid properties until either is unbound.
    // Validate the complete replacement before changing any part of the grid.
    private bool tableBound;

    private static bool GridProperty(string property) =>
        property.Equals("Columns", StringComparison.OrdinalIgnoreCase) ||
        property.Equals("Data", StringComparison.OrdinalIgnoreCase);

    internal void BindTable(string[] headings, CsvTable table, SourceSpan span)
    {
        if (Kind != "DataGrid") throw new BasicException(span, "BindTable requires a DataGrid.");
        if (headings.Length == 0 || headings.Length != table.Columns ||
            headings.Any(string.IsNullOrWhiteSpace) || headings.Distinct(StringComparer.Ordinal).Count() != headings.Length)
            throw new BasicException(span, "BindTable requires a distinct, nonempty heading for every column.");
        ValidateGridData(headings, table, span);
        BasicUiWindow? owner;
        lock (TreeGate)
        {
#if GEOBASIC_BROWSER
            boundTableRevision++;
#else
            if (queryBinding is not null)
                throw new BasicException(span, "Unbind the database query before using BindTable.");
#endif
            bindings.Remove("Columns");
            bindings.Remove("Data");
            if (!ReferenceEquals(data, table)) selectedIndex = -1;
            columns = headings;
            data = table;
            tableBound = true;
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal void RefreshPairedGridBinding(string[] headings, UiBinding dataBinding, IUiBindingContext context, SourceSpan span)
    {
        if (dataBinding.ProjectRows && headings.Length == 0)
            throw new BasicException(span, "BindRows requires DataGrid.Columns containing public member names.");
        object? value = dataBinding.ProjectRows
            ? context.ReadRows(dataBinding.Target, dataBinding.Member, headings, span)
            : context.ReadBinding(dataBinding.Target, dataBinding.Member, span);
        if (value is not (null or CsvTable))
            throw new BasicException(span, "DataGrid.Data requires a CsvTable.");
        var newData = (CsvTable?)value;
        ValidateGridData(headings, newData, span);
        lock (TreeGate)
        {
            columns = headings;
            data = newData;
            if (selectedIndex >= SelectionCount) selectedIndex = -1;
        }
    }

    internal void Add(BasicUiElement? child, SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (!IsContainer) throw new BasicException(span, "Only UI containers can contain children.");
            if (child is null) throw new BasicException(span, "Cannot add Nothing to a UI container.");
            if (Kind == "MenuBar" && child.Kind != "Menu" ||
                Kind == "Menu" && child.Kind is not ("Menu" or "MenuItem" or "Separator") ||
                IsLayoutContainer && child.Kind is "Menu" or "MenuItem" or "Separator")
                throw new BasicException(span, $"A {child.Kind} cannot be added to a {Kind}.");
            if (child.Parent is not null || child.Owner is not null)
                throw new BasicException(span, "The UI element already belongs to a parent or window.");
            BasicUiElement root = this;
            while (root.Parent is not null) root = root.Parent;
            if (ReferenceEquals(root, child))
                throw new BasicException(span, "A UI tree cannot contain a cycle.");
            var names = new HashSet<string>(root.Descendants().Where(item => item.Name != string.Empty)
                .Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
            var incoming = child.Descendants().ToArray();
            if (incoming.Any(element => element.Kind == "MenuBar" && !ReferenceEquals(element, child)) ||
                child.Kind == "MenuBar" && (Parent is not null || root.Descendants().Any(element => element.Kind == "MenuBar")))
                throw new BasicException(span, "A window may contain one MenuBar as a direct child of its root.");
            if (root.Descendants().Count() + incoming.Length > 1000)
                throw new BasicException(span, "A UI tree may contain at most 1000 elements.");
            foreach (var element in incoming)
                if (element.Name != string.Empty && !names.Add(element.Name))
                    throw new BasicException(span, $"Duplicate UI element name '{element.Name}'.");
            int depth = 0;
            for (BasicUiElement? current = this; current is not null; current = current.Parent) depth++;
            if (depth + child.Depth() > 64)
                throw new BasicException(span, "A UI tree may be at most 64 elements deep.");
            child.Parent = this;
            child.Attach(Owner);
            children.Add(child);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal bool Remove(BasicUiElement? child, SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (child is null || !children.Remove(child)) return false;
            child.Parent = null;
            child.Attach(null);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
        return true;
    }

    private int Depth() => children.Count == 0 ? 1 : 1 + children.Max(child => child.Depth());

    private IEnumerable<BasicUiElement> Descendants()
    {
        yield return this;
        foreach (var child in children)
            foreach (var item in child.Descendants()) yield return item;
    }

    internal BasicUiElement? Find(string name)
    {
        lock (TreeGate)
            return name.Length == 0 ? null : Descendants().FirstOrDefault(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    internal BasicUiElement? Find(long id)
    {
        lock (TreeGate) return Descendants().FirstOrDefault(child => child.Id == id);
    }

    internal void Attach(BasicUiWindow? owner)
    {
        lock (TreeGate)
            foreach (var element in Descendants()) element.Owner = owner;
    }

    internal void Bind(string property, object target, string member, bool twoWay, IUiBindingContext context, SourceSpan span)
    {
        if (PropertyType(property) is null)
            throw new BasicException(span, $"UI property '{property}' cannot be bound.");
        if (twoWay && !(Kind == "TextBox" && property.Equals("Text", StringComparison.OrdinalIgnoreCase)) &&
            !(Kind == "CheckBox" && property.Equals("Checked", StringComparison.OrdinalIgnoreCase)) &&
            !(IsSelectionControl && property.Equals("SelectedIndex", StringComparison.OrdinalIgnoreCase)))
            throw new BasicException(span, "Two-way binding is supported for TextBox.Text, CheckBox.Checked and selection controls' SelectedIndex.");
        var initial = context.ReadBinding(target, member, span);
        BasicUiWindow? owner;
        lock (TreeGate)
        {
#if !GEOBASIC_BROWSER
            if (BoundFormField() is { } field && (property.Equals("Enabled", StringComparison.OrdinalIgnoreCase) ||
                property.Equals(field.Control.Kind == "CheckBox" ? "Checked" : "Text", StringComparison.OrdinalIgnoreCase)))
                throw new BasicException(span, "Unbind the database form before binding this field property.");
#endif
            SetMember(property, initial, span, refresh: false);
            ReplaceQueryBinding(property, span);
            bindings[property] = new UiBinding(this, property, target, member, twoWay);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal void BindRows(object target, string member, IUiBindingContext context, SourceSpan span)
    {
        if (Kind != "DataGrid") throw new BasicException(span, "BindRows is only valid on a DataGrid.");
        var initial = context.ReadRows(target, member, ColumnsForProjection(span), span);
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            SetMember("Data", initial, span, refresh: false);
            ReplaceQueryBinding("Data", span);
            bindings["Data"] = new UiBinding(this, "Data", target, member, false, ProjectRows: true);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal string[] ColumnsForProjection(SourceSpan span)
    {
        lock (TreeGate)
        {
            if (columns.Length == 0)
                throw new BasicException(span, "BindRows requires DataGrid.Columns containing public member names.");
            return (string[])columns.Clone();
        }
    }

    internal void BindItems(object target, string member, string displayMember, IUiBindingContext context, SourceSpan span)
    {
        if (Kind is not ("ListBox" or "ComboBox")) throw new BasicException(span, "BindItems requires a ListBox or ComboBox.");
        var initial = ProjectItems(context, target, member, displayMember, span);
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            SetMember("Items", initial, span, refresh: false);
            ReplaceQueryBinding("Items", span);
            bindings["Items"] = new UiBinding(this, "Items", target, member, false, DisplayMember: displayMember);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal static BasicArray ProjectItems(IUiBindingContext context, object target, string member,
        string displayMember, SourceSpan span)
    {
        var table = context.ReadRows(target, member, [displayMember], span);
        return BasicArray.FromValues("String", table.SnapshotRows().Select(row => (object?)row[0]).ToArray(), span);
    }

    internal bool Unbind(string property, SourceSpan span)
    {
        bool removed;
        BasicUiWindow? owner;
        lock (TreeGate)
        {
#if !GEOBASIC_BROWSER
            if (property.Equals("Form", StringComparison.OrdinalIgnoreCase) && recordForm is not null)
            {
                RestoreFormControls();
                removed = true;
                owner = Owner;
            }
            else
#endif
            {
#if GEOBASIC_BROWSER
                removed = bindings.Remove(property);
#else
                removed = bindings.Remove(property) | UnbindDatabaseProperty(property);
#endif
                if (tableBound && GridProperty(property))
                {
                    tableBound = false;
                    removed = true;
                }
                owner = removed ? Owner : null;
                if (removed) RefreshDependentForms(span);
            }
        }
        owner?.PushSnapshot(span);
        return removed;
    }

    internal UiBinding[] AllBindings()
    {
        lock (TreeGate) return Descendants().SelectMany(element => element.bindings.Values).ToArray();
    }

    internal bool ApplyInput(string property, object value, IUiBindingContext context, SourceSpan span,
        bool validateFieldRevision = false, long? revision = null)
    {
        UiBinding? binding;
        lock (TreeGate)
        {
#if !GEOBASIC_BROWSER
            if (validateFieldRevision && !AcceptFieldInput(revision, span)) return false;
#endif
            SetMember(property, value, span, refresh: false);
            bindings.TryGetValue(property, out binding);
        }
        if (binding is { TwoWay: true })
            context.WriteBinding(binding.Target, binding.Member,
                property.Equals("SelectedIndex", StringComparison.OrdinalIgnoreCase) ? ReadMember(property, span) : value, span);
        return true;
    }

    internal void AcknowledgeSelection(long revision)
    {
        lock (TreeGate) selectionRevision = Math.Max(selectionRevision, revision);
    }

    internal UiControlSnapshot Snapshot()
    {
        lock (TreeGate)
        {
            IReadOnlyList<string>? headings = Kind != "DataGrid" ? null :
                columns.Length > 0 ? columns : Enumerable.Range(1, data?.Columns ?? 0).Select(index => $"Column {index}").ToArray();
#if !GEOBASIC_BROWSER
            var image = canvas?.GetPresentationSnapshot();
#endif
            return new UiControlSnapshot(Id, Kind, Name, text, enabled, visible, isChecked,
                orientation, width, height, children.Select(child => child.Snapshot()).ToArray(),
                row, column, rowSpan, columnSpan, spacing, Kind is "ListBox" or "ComboBox" ? items : null,
                headings, Kind == "DataGrid" ? data?.SnapshotRows() ?? [] : null, selectedIndex, selectionRevision,
#if GEOBASIC_BROWSER
                GridRevision: tableBound ? boundTableRevision : 0) { Responsive = IsResponsive, Wrap = wrap && orientation == "Horizontal" };
#else
                EditableGridIndices, gridRevision, image?.Png, image?.Revision ?? 0, image?.Width ?? 0, image?.Height ?? 0,
                image?.WebUrl, image?.WebHtml, trackInput) { Responsive = IsResponsive, Wrap = wrap && orientation == "Horizontal" };
#endif
        }
    }
}

internal sealed class BasicUiEvent(string kind, BasicUiElement? target, string text, bool isChecked, int selectedIndex = -1,
    int rowIndex = -1, int columnIndex = -1, string oldText = "",
#if !GEOBASIC_BROWSER
    DatabaseUiEdit? edit = null, DatabaseUiRecordProposal? recordProposal = null, object? bindingToken = null,
#endif
    int? x = null, int? y = null, long? canvasRevision = null,
    string button = "", string key = "", bool shift = false, bool control = false, bool alt = false,
    double deltaX = 0, double deltaY = 0, long hoverId = 0, IUiBackend? hoverBackend = null,
    int? clientWidth = null, int? clientHeight = null)
{
    internal BasicUiElement? Target => target;
    internal long HoverId => hoverId;
    internal IUiBackend? HoverBackend => hoverBackend;
#if !GEOBASIC_BROWSER
    internal DatabaseUiEdit? DatabaseEdit => edit;
    internal DatabaseUiRecordProposal? DatabaseRecord => recordProposal;
    internal object? BindingToken => bindingToken;
#endif
    internal object? ReadMember(string name, SourceSpan span) => name.ToUpperInvariant() switch
    {
        "KIND" => kind,
        "TARGET" => target,
        "NAME" => target?.Name ?? string.Empty,
        "TEXT" => text,
        "CHECKED" => isChecked,
        "SELECTEDINDEX" => (long)selectedIndex,
        "ROWINDEX" => (long)rowIndex,
        "COLUMNINDEX" => (long)columnIndex,
        "OLDTEXT" => oldText,
#if GEOBASIC_BROWSER
        "COLUMNNAME" => string.Empty,
        "OLDVALUE" => null,
#else
        "COLUMNNAME" => edit?.ColumnName ?? string.Empty,
        "OLDVALUE" => edit?.OldValue,
#endif
        "X" => (long?)x,
        "Y" => (long?)y,
        "CANVASREVISION" => canvasRevision,
        "BUTTON" => button,
        "KEY" => key,
        "SHIFT" => shift,
        "CONTROL" => control,
        "ALT" => alt,
        "DELTAX" => deltaX,
        "DELTAY" => deltaY,
        "CLIENTWIDTH" => (long?)clientWidth,
        "CLIENTHEIGHT" => (long?)clientHeight,
        _ => throw new BasicException(span, $"UIEvent has no property '{name}'.")
    };
}

internal sealed partial class BasicUiWindow : IDisposable
{
    private readonly object backendGate = new();
    private readonly string requestedBackend;
    private IUiBackend? backend;
    private int disposed;
    private string title;
    private int width = 520, height = 320;
    private bool trackResize;
    private BasicUiElement root;

    public BasicUiWindow(string title, string backend, SourceSpan span)
    {
#if GEOBASIC_BROWSER
        if (!string.Equals(backend, "Headless", StringComparison.OrdinalIgnoreCase) &&
            !(BrowserUi.Active && string.Equals(backend, "Browser", StringComparison.OrdinalIgnoreCase)))
            throw BrowserHost.Unavailable(span);
#endif
        if (title.Contains('\0')) throw new BasicException(span, "UI window titles cannot contain NUL characters.");
        if (string.IsNullOrWhiteSpace(backend)) throw new BasicException(span, "A UI backend name is required.");
        this.title = title;
        requestedBackend = backend;
        root = new BasicUiElement("StackPanel", string.Empty, span);
        root.Attach(this);
    }

    internal BasicUiElement Root
    {
        get { lock (BasicUiElement.TreeGate) return root; }
    }

    internal object ReadMember(string name, SourceSpan span)
    {
        if (name.Equals("IsOpen", StringComparison.OrdinalIgnoreCase))
        {
            lock (backendGate) return backend is not null;
        }
        lock (BasicUiElement.TreeGate)
            return name.ToUpperInvariant() switch
            {
                "ROOT" => root,
                "TITLE" => title,
                "WIDTH" => (long)width,
                "HEIGHT" => (long)height,
                "RESPONSIVE" => root.ReadMember("Responsive", span)!,
                "TRACKRESIZE" => trackResize,
                "BACKEND" => requestedBackend,
                _ => throw new BasicException(span, $"UIWindow has no property '{name}'.")
            };
    }

    internal void SetMember(string name, object? value, SourceSpan span)
    {
        lock (BasicUiElement.TreeGate)
        {
            switch (name.ToUpperInvariant())
            {
                case "TITLE" when value is string newTitle && !newTitle.Contains('\0'):
                    title = newTitle;
                    break;
                case "WIDTH" when value is long newWidth: width = BasicUiElement.Dimension(newWidth, span, 1); break;
                case "HEIGHT" when value is long newHeight: height = BasicUiElement.Dimension(newHeight, span, 1); break;
                case "RESPONSIVE" when value is bool: root.SetMember("Responsive", value, span, refresh: false); break;
                case "TRACKRESIZE" when value is bool tracking: trackResize = tracking; break;
                default: throw new BasicException(span, $"Cannot assign UIWindow property '{name}' to that value.");
            }
        }
        PushSnapshot(span);
    }

    internal void LoadXml(string xml, SourceSpan span)
    {
        var description = UiMarkup.Parse(xml, span);
        lock (BasicUiElement.TreeGate)
        {
            root.Attach(null);
            description.Root.InheritResponsive(root);
            root = description.Root;
            root.Attach(this);
            title = description.Title ?? title;
            width = description.Width ?? width;
            height = description.Height ?? height;
            trackResize = description.TrackResize ?? trackResize;
        }
        PushSnapshot(span);
    }

#if !GEOBASIC_BROWSER
    internal void LoadFile(string path, SourceSpan span)
    {
        try
        {
            using var reader = new StreamReader(path, new System.Text.UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            var text = new char[UiMarkup.MaxDocumentLength + 1];
            int count = reader.ReadBlock(text, 0, text.Length);
            if (count > UiMarkup.MaxDocumentLength)
                throw new BasicException(span, "UI markup exceeds its size limit.");
            LoadXml(new string(text, 0, count), span);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, $"Cannot read UI markup: {error.Message}");
        }
    }

#endif
    internal void Show(IUiBindingContext context, SourceSpan span)
    {
        RefreshBindings(context, span);
        lock (backendGate)
        {
            if (Volatile.Read(ref disposed) != 0) throw new BasicException(span, "The UI window has been disposed.");
            if (backend is not null)
            {
                InvokeBackend(() => backend.Update(Snapshot()), span);
                return;
            }
            IUiBackend? created = null;
            InvokeBackend(() =>
            {
                created = UiBackends.Create(requestedBackend);
                try
                {
                    created.Open(Snapshot());
                    backend = created;
                }
                catch
                {
                    try { created.Dispose(); }
                    catch (Exception) { /* Preserve the original backend startup error. */ }
                    throw;
                }
            }, span);
        }
    }

    internal void Refresh(IUiBindingContext context, SourceSpan span, bool skipBusyQueries = false)
    {
        RefreshBindings(context, span, skipBusyQueries);
        PushSnapshot(span);
    }

    private void RefreshBindings(IUiBindingContext context, SourceSpan span, bool skipBusyQueries = false)
    {
        // Establish collection contents and column definitions before applying a selection.
#if !GEOBASIC_BROWSER
        RefreshDatabaseQueries(context, span, force: true, skipBusy: skipBusyQueries);
#endif
        var bindings = Root.AllBindings();
        var boundDataGrids = bindings.Where(binding => binding.Element.Kind == "DataGrid" &&
            binding.Property.Equals("Data", StringComparison.OrdinalIgnoreCase)).Select(binding => binding.Element).ToHashSet();
        var stagedColumns = new Dictionary<BasicUiElement, string[]>();
        foreach (var binding in bindings.OrderBy(binding =>
            binding.Property.Equals("SelectedIndex", StringComparison.OrdinalIgnoreCase) ? 2 :
            binding.Property.Equals("Data", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            if (binding.Property.Equals("Columns", StringComparison.OrdinalIgnoreCase) && boundDataGrids.Contains(binding.Element))
            {
                // A width change must update both headings and data together.
                // Project rows against the new headings, preserving the old valid
                // grid until the new rectangular table has been validated.
                stagedColumns[binding.Element] = BasicUiElement.ReadStrings(context.ReadBinding(binding.Target, binding.Member, span), span);
                continue;
            }
            if (binding.Property.Equals("Data", StringComparison.OrdinalIgnoreCase) && stagedColumns.TryGetValue(binding.Element, out var headings))
            {
                binding.Element.RefreshPairedGridBinding(headings, binding, context, span);
                continue;
            }
            object? value = binding.ProjectRows
                ? context.ReadRows(binding.Target, binding.Member, binding.Element.ColumnsForProjection(span), span)
                : binding.DisplayMember is string displayMember
                ? BasicUiElement.ProjectItems(context, binding.Target, binding.Member, displayMember, span)
                : context.ReadBinding(binding.Target, binding.Member, span);
            binding.Element.SetMember(binding.Property, value, span, refresh: false);
        }
#if !GEOBASIC_BROWSER
        // A bound SelectedIndex may have changed while restoring the ordinary
        // object bindings. Resolve any newly selected master before the UI
        // snapshot and load clean forms from the resulting detail rows.
        RefreshDatabaseQueries(context, span, force: false, skipBusy: skipBusyQueries, detailOnly: true);
        Root.RefreshForms(span);
#endif
    }

#if !GEOBASIC_BROWSER
    internal void ShowTooltip(BasicUiEvent? hovered, string text, SourceSpan span)
    {
        if (hovered is not { HoverId: > 0, Target: { } target })
            throw new BasicException(span, "ShowTooltip requires a Canvas Hover event.");
        if (text.Contains('\0'))
            throw new BasicException(span, "Tooltip text cannot contain NUL characters.");
        lock (backendGate)
        {
            if (backend is not { } current || !ReferenceEquals(current, hovered.HoverBackend) || target.Owner != this)
                return;
            InvokeBackend(() => current.ShowTooltip(new UiTooltipRequest(target.Id, hovered.HoverId, text)), span);
        }
    }

    internal string ShowDialog(string kind, string title, string message, CancellationToken cancellation, SourceSpan span)
    {
        cancellation.ThrowIfCancellationRequested();
        string canonical = kind.ToUpperInvariant() switch
        {
            "MESSAGE" => "Message",
            "CONFIRM" => "Confirm",
            "OPENFILE" => "OpenFile",
            "SAVEFILE" => "SaveFile",
            _ => throw new BasicException(span, $"Unknown UI dialog kind '{kind}'.")
        };
        if (title.Contains('\0') || message.Contains('\0'))
            throw new BasicException(span, "UI dialog text cannot contain NUL characters.");
        lock (backendGate)
        {
            if (backend is null) throw new BasicException(span, "Show the UI window before opening a dialog.");
            string result = string.Empty;
            try
            {
                InvokeBackend(() => result = backend.ShowDialog(new UiDialogRequest(canonical, title, message, cancellation)), span);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // A toolkit may have shut down its modal event loop to honour cancellation.
                try { Close(span); }
                catch (BasicException) { }
                throw;
            }
            return result;
        }
    }

    internal string? ShowSecret(string title, string message, string mask, bool individualCells, bool conceal,
        CancellationToken cancellation, SourceSpan span)
    {
        cancellation.ThrowIfCancellationRequested();
        var request = UiInputMask.Create(title, message, mask, individualCells, conceal, cancellation, span);
        lock (backendGate)
        {
            if (backend is null) throw new BasicException(span, "Show the UI window before opening a dialog.");
            string? result;
            try
            {
                result = backend.ShowSecret(request);
                cancellation.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                try { Close(span); }
                catch (Exception) { /* Preserve cancellation without exposing backend errors. */ }
                throw;
            }
            catch (Exception)
            {
                // A custom adapter or native process may include input in diagnostic text.
                throw new BasicException(span, "The UI secret dialog failed.");
            }
            if (result is not null && !request.IsValid(result))
                throw new BasicException(span, "The UI backend returned a secret value that does not satisfy the input mask.");
            return result;
        }
    }

    internal BasicUiEvent? NextEvent(TimeSpan timeout, CancellationToken cancellation, IUiBindingContext context,
        SourceSpan span, Action? whileWaiting = null)
    {
        if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new BasicException(span, "UI event timeout must be a non-negative duration within the supported range.");
        cancellation.ThrowIfCancellationRequested();
        lock (backendGate)
            if (backend is null) return null;
        var watch = Stopwatch.StartNew();
        Refresh(context, span, skipBusyQueries: true);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            whileWaiting?.Invoke();
            IUiBackend? current;
            lock (backendGate) current = backend;
            if (current is null) return null;
            if (RefreshDatabaseQueries(context, span, force: false, skipBusy: true) | Root.RefreshForms(span))
                PushSnapshot(span);
            UiBackendEvent? item = null;
            var remaining = timeout - watch.Elapsed;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            bool pumping = whileWaiting is not null || Root.HasPollingDatabaseQuery();
            var slice = pumping && remaining > TimeSpan.FromMilliseconds(25)
                ? TimeSpan.FromMilliseconds(25) : remaining;
            InvokeBackend(() => item = current.NextEvent(slice, cancellation), span);
            if (item is null)
            {
                if (!pumping || watch.Elapsed >= timeout) return null;
                continue;
            }
            if (item.Kind.Equals("Close", StringComparison.OrdinalIgnoreCase))
            {
                Close(span);
                return new BasicUiEvent("Close", null, string.Empty, false);
            }
            if (item.Kind.Equals("Resize", StringComparison.OrdinalIgnoreCase))
            {
                if ((bool)ReadMember("TrackResize", span) && item.ElementId is null &&
                    item.ClientWidth is > 0 && item.ClientHeight is > 0)
                    return new BasicUiEvent("Resize", null, string.Empty, false,
                        clientWidth: item.ClientWidth, clientHeight: item.ClientHeight);
                if (watch.Elapsed >= timeout) return null;
                continue;
            }
            var target = item.ElementId is long id ? Root.Find(id) : null;
            if (target is not null)
            {
                bool canvas = target.Kind == "Canvas";
                bool trackedInput = item.Kind is "PointerMove" or "RightClick" or "MiddleClick" or "DoubleClick" or "KeyDown" or
                    "DragStart" or "DragMove" or "Drop" or "DragCancel" or "Scroll" or "Hover";
                // A capture cancellation completes an in-progress drag even if tracking was just disabled.
                if (trackedInput && (!canvas || (item.Kind != "DragCancel" && !(bool)target.ReadMember("TrackInput", span)!)))
                {
                    // Tracking may have been disabled after the backend queued this input.
                    if (watch.Elapsed >= timeout) return null;
                    continue;
                }
                bool hover = item.Kind == "Hover";
                if (hover && (item.HoverId <= 0 || !item.X.HasValue || !item.Y.HasValue))
                {
                    if (watch.Elapsed >= timeout) return null;
                    continue;
                }
                if (item.Kind.Equals("CellEdit", StringComparison.OrdinalIgnoreCase))
                {
                    if (item.RowIndex is not int editRow || item.ColumnIndex is not int editColumn ||
                        item.GridRevision is not long revision || item.Text is null)
                        throw new BasicException(span, "The UI backend returned an incomplete DataGrid cell edit.");
                    var proposed = target.ProposeEdit(editRow, editColumn, item.Text, span, revision);
                    Refresh(context, span, skipBusyQueries: true);
                    return proposed;
                }
                if (item.Kind.Equals("RowInsert", StringComparison.OrdinalIgnoreCase) ||
                    item.Kind.Equals("RowDelete", StringComparison.OrdinalIgnoreCase))
                {
                    if (item.GridRevision is not long revision)
                        throw new BasicException(span, "The UI backend returned an incomplete DataGrid record proposal.");
                    BasicUiEvent proposed;
                    if (item.Kind.Equals("RowInsert", StringComparison.OrdinalIgnoreCase))
                        proposed = target.ProposeInsert(span, revision);
                    else
                    {
                        if (item.RowIndex is not int deleteRow)
                            throw new BasicException(span, "The UI backend returned an incomplete DataGrid delete proposal.");
                        proposed = target.ProposeDelete(deleteRow, span, revision);
                    }
                    Refresh(context, span, skipBusyQueries: true);
                    return proposed;
                }
                bool staleField = item.Text is not null && target.Kind == "TextBox"
                    ? !target.ApplyInput("Text", item.Text, context, span, validateFieldRevision: true, item.GridRevision)
                    : item.Checked.HasValue && target.Kind == "CheckBox" &&
                        !target.ApplyInput("Checked", item.Checked.Value, context, span, validateFieldRevision: true, item.GridRevision);
                if (staleField)
                {
                    // A queued native change can refer to a previous record
                    // after a form refresh. It cannot edit the newer draft.
                    if (watch.Elapsed >= timeout) return null;
                    continue;
                }
                if (item.SelectedIndex.HasValue && target.IsSelectionControl)
                {
                    if (item.SelectionRevision.HasValue) target.AcknowledgeSelection(item.SelectionRevision.Value);
                    target.ApplyInput("SelectedIndex", (long)item.SelectedIndex.Value, context, span);
                }
                var kind = item.Kind.Equals("Click", StringComparison.OrdinalIgnoreCase) ? "Click" :
                    item.Kind.Equals("Change", StringComparison.OrdinalIgnoreCase) ? "Change" : item.Kind;
                int selection = target.IsSelectionControl ? (int)(long)target.ReadMember("SelectedIndex", span)! : -1;
                bool rasterPosition = canvas && kind != "KeyDown" && item.X.HasValue && item.Y.HasValue;
                bool buttonEvent = rasterPosition || canvas && kind == "DragCancel";
                string button = buttonEvent ? item.Button ?? (kind == "Click" ? "Left" : string.Empty) : string.Empty;
                bool scroll = canvas && kind == "Scroll";
                var result = new BasicUiEvent(kind, target,
                    item.Text ?? (string)target.ReadMember(target.IsSelectionControl ? "SelectedText" : "Text", span)!,
                    item.Checked ?? (bool)target.ReadMember("Checked", span)!, selection,
                    x: rasterPosition ? item.X : null, y: rasterPosition ? item.Y : null,
                    canvasRevision: rasterPosition ? item.CanvasRevision : null, button: button,
                    key: canvas && kind == "KeyDown" ? item.Key ?? string.Empty : string.Empty,
                    shift: canvas && item.Shift, control: canvas && item.Control, alt: canvas && item.Alt,
                    deltaX: scroll ? item.DeltaX : 0, deltaY: scroll ? item.DeltaY : 0,
                    hoverId: hover ? item.HoverId : 0, hoverBackend: hover ? current : null);
                // Motion and hover report the displayed frame without modifying bindings.
                if (kind is not ("PointerMove" or "DragMove" or "Hover")) Refresh(context, span, skipBusyQueries: true);
                return result;
            }
            // An element may have been removed after the toolkit queued its event.
            if (watch.Elapsed >= timeout) return null;
        }
    }

#endif
    internal void Close(SourceSpan span)
    {
        IUiBackend? current;
        lock (backendGate)
        {
            current = backend;
            backend = null;
        }
        if (current is not null) InvokeBackend(() => current.Dispose(), span);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) Close(default);
    }

    private UiWindowSnapshot Snapshot()
    {
        lock (BasicUiElement.TreeGate)
            return new UiWindowSnapshot(title, width, height, UiResponsiveLayout.Resolve(root.Snapshot())) { TrackResize = trackResize };
    }

    internal void PushSnapshot(SourceSpan span)
    {
        lock (backendGate)
            if (backend is not null) InvokeBackend(() => backend.Update(Snapshot()), span);
    }

    private static void InvokeBackend(Action action, SourceSpan span)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or
            System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            throw new BasicException(span, $"UI backend error: {error.Message}");
        }
    }
}

internal static class UiMarkup
{
    internal const int MaxDocumentLength = 1_000_000;
    internal sealed record Description(BasicUiElement Root, string? Title, int? Width, int? Height, bool? TrackResize);

    internal static Description Parse(string markup, SourceSpan span)
    {
        if (markup.Length > MaxDocumentLength) throw new BasicException(span, "UI markup exceeds its size limit.");
        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxDocumentLength, IgnoreComments = true };
            using var reader = XmlReader.Create(new StringReader(markup), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException error)
        {
            throw new BasicException(span, $"Invalid UI markup: {error.Message}");
        }
        var node = document.Root ?? throw new BasicException(span, "UI markup has no root element.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        if (!node.Name.LocalName.Equals("Window", StringComparison.OrdinalIgnoreCase))
        {
            var container = new BasicUiElement("StackPanel", string.Empty, span);
            container.Add(ParseElement(node, names, ref count, 1, span), span);
            return new Description(container, null, null, null, null);
        }

        CheckNamespace(node.Name, span);
        var root = new BasicUiElement("StackPanel", string.Empty, span);
        string? title = null;
        int? width = null, height = null;
        bool? trackResize = null;
        var attributes = Attributes(node, span);
        foreach (var (name, value) in attributes)
        {
            switch (name.ToUpperInvariant())
            {
                case "TITLE": title = value; break;
                case "WIDTH": width = BasicUiElement.Dimension(ParseInteger(value, span), span, 1); break;
                case "HEIGHT": height = BasicUiElement.Dimension(ParseInteger(value, span), span, 1); break;
                case "RESPONSIVE": root.SetMember("Responsive", ParseBoolean(name, value, span), span, refresh: false); break;
                case "TRACKRESIZE": trackResize = ParseBoolean(name, value, span); break;
                default: throw new BasicException(span, $"Invalid Window attribute '{name}'.");
            }
        }
        RequireNoContent(node, span);
        foreach (var child in node.Elements()) root.Add(ParseElement(child, names, ref count, 1, span), span);
        return new Description(root, title, width, height, trackResize);
    }

    private static BasicUiElement ParseElement(XElement node, HashSet<string> names, ref int count, int depth, SourceSpan span)
    {
        if (++count > 999 || depth > 63) throw new BasicException(span, "UI markup exceeds the UI tree size or depth limit.");
        CheckNamespace(node.Name, span);
        var attributes = Attributes(node, span);
        attributes.Remove("Name", out string? name);
        if (!string.IsNullOrEmpty(name) && !names.Add(name)) throw new BasicException(span, $"Duplicate UI element name '{name}'.");
        var element = new BasicUiElement(node.Name.LocalName, name ?? string.Empty, span);
        foreach (var (property, value) in attributes.OrderBy(pair =>
            pair.Key.Equals("SelectedIndex", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            var type = BasicUiElement.PropertyType(property);
            object parsed = type switch
            {
                "String" => value,
                "Boolean" => ParseBoolean(property, value, span),
                "Integer" => ParseInteger(value, span),
                "String[]" => BasicArray.FromValues("String", value.Length == 0 ? [] : value.Split('|'), span),
                _ => throw new BasicException(span, $"Invalid UI attribute '{property}'.")
            };
            element.SetMember(property, parsed, span, refresh: false);
        }
        var content = string.Concat(node.Nodes().OfType<XText>().Select(text => text.Value)).Trim();
        if (content != string.Empty)
        {
            if (attributes.ContainsKey("Text")) throw new BasicException(span, "Supply UI text as an attribute or content, not both.");
            element.SetMember("Text", content, span, refresh: false);
        }
        foreach (var child in node.Elements()) element.Add(ParseElement(child, names, ref count, depth + 1, span), span);
        return element;
    }

    private static Dictionary<string, string> Attributes(XElement node, SourceSpan span)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attribute in node.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
        {
            CheckNamespace(attribute.Name, span);
            if (!attributes.TryAdd(attribute.Name.LocalName, attribute.Value))
                throw new BasicException(span, $"Duplicate UI attribute '{attribute.Name.LocalName}'.");
        }
        return attributes;
    }

    private static void CheckNamespace(XName name, SourceSpan span)
    {
        if (name.NamespaceName is not ("" or "urn:geobasic:ui"))
            throw new BasicException(span, $"Unsupported UI markup namespace '{name.NamespaceName}'.");
    }

    private static void RequireNoContent(XElement node, SourceSpan span)
    {
        if (node.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            throw new BasicException(span, "Window elements cannot contain direct text.");
    }

    private static bool ParseBoolean(string name, string value, SourceSpan span) =>
        bool.TryParse(value, out bool boolean)
            ? boolean : throw new BasicException(span, $"UI markup attribute '{name}' requires True or False.");

    private static long ParseInteger(string value, SourceSpan span) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
            ? number : throw new BasicException(span, $"Invalid UI dimension '{value}'.");
}
