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
}

internal sealed class BasicUiElement
{
    internal static readonly object TreeGate = new();
    private static long nextId;
    private readonly List<BasicUiElement> children = [];
    private readonly Dictionary<string, UiBinding> bindings = new(StringComparer.OrdinalIgnoreCase);
    private string text = string.Empty;
    private bool enabled = true, visible = true, isChecked;
    private string orientation = "Vertical";
    private int width, height;

    public long Id { get; } = Interlocked.Increment(ref nextId);
    public string Kind { get; }
    public string Name { get; }
    internal BasicUiElement? Parent { get; private set; }
    internal BasicUiWindow? Owner { get; private set; }

    internal sealed record UiBinding(BasicUiElement Element, string Property, object Target, string Member, bool TwoWay);

    public BasicUiElement(string kind, string name, SourceSpan span)
    {
        Kind = kind.ToUpperInvariant() switch
        {
            "PANEL" => "Panel",
            "STACKPANEL" => "StackPanel",
            "LABEL" => "Label",
            "TEXTBOX" => "TextBox",
            "BUTTON" => "Button",
            "CHECKBOX" => "CheckBox",
            _ => throw new BasicException(span, $"Unknown UI element kind '{kind}'.")
        };
        if (name.Length > 128 || name.Any(char.IsControl))
            throw new BasicException(span, "UI element names may contain at most 128 printable characters.");
        Name = name;
    }

    private bool IsContainer => Kind is "Panel" or "StackPanel";

    internal object ReadMember(string name, SourceSpan span)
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
                "CHILDREN" => BasicArray.FromValues("UIElement", children.Cast<object?>().ToArray(), span),
                _ => throw new BasicException(span, $"UIElement has no property '{name}'.")
            };
    }

    internal static string? PropertyType(string name) => name.ToUpperInvariant() switch
    {
        "TEXT" or "ORIENTATION" => "String",
        "CHECKED" or "ENABLED" or "VISIBLE" => "Boolean",
        "WIDTH" or "HEIGHT" => "Integer",
        _ => null
    };

    internal void SetMember(string name, object? value, SourceSpan span, bool refresh = true)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            switch (name.ToUpperInvariant())
            {
                case "TEXT" when value is string newText:
                    if (newText.Contains('\0')) throw new BasicException(span, "UI text cannot contain NUL characters.");
                    if (IsContainer) throw new BasicException(span, "A UI container has no text.");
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
                    if (!IsContainer) throw new BasicException(span, "Orientation is only valid on a UI container.");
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
                default:
                    throw new BasicException(span, $"Cannot set UIElement property '{name}' to that value.");
            }
            owner = Owner;
        }
        if (refresh) owner?.PushSnapshot(span);
    }

    internal static int Dimension(long value, SourceSpan span, int min = 0)
    {
        if (value < min || value > 10_000)
            throw new BasicException(span, $"UI dimensions must be between {min} and 10000 pixels.");
        return (int)value;
    }

    internal void Add(BasicUiElement? child, SourceSpan span)
    {
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            if (!IsContainer) throw new BasicException(span, "Only UI containers can contain children.");
            if (child is null) throw new BasicException(span, "Cannot add Nothing to a UI container.");
            if (child.Parent is not null || child.Owner is not null)
                throw new BasicException(span, "The UI element already belongs to a parent or window.");
            BasicUiElement root = this;
            while (root.Parent is not null) root = root.Parent;
            if (ReferenceEquals(root, child))
                throw new BasicException(span, "A UI tree cannot contain a cycle.");
            var names = new HashSet<string>(root.Descendants().Where(item => item.Name != string.Empty)
                .Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
            var incoming = child.Descendants().ToArray();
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
            !(Kind == "CheckBox" && property.Equals("Checked", StringComparison.OrdinalIgnoreCase)))
            throw new BasicException(span, "Two-way binding is supported for TextBox.Text and CheckBox.Checked.");
        var initial = context.ReadBinding(target, member, span);
        SetMember(property, initial, span, refresh: false);
        BasicUiWindow? owner;
        lock (TreeGate)
        {
            bindings[property] = new UiBinding(this, property, target, member, twoWay);
            owner = Owner;
        }
        owner?.PushSnapshot(span);
    }

    internal bool Unbind(string property)
    {
        lock (TreeGate) return bindings.Remove(property);
    }

    internal UiBinding[] AllBindings()
    {
        lock (TreeGate) return Descendants().SelectMany(element => element.bindings.Values).ToArray();
    }

    internal void ApplyInput(string property, object value, IUiBindingContext context, SourceSpan span)
    {
        SetMember(property, value, span, refresh: false);
        UiBinding? binding;
        lock (TreeGate) bindings.TryGetValue(property, out binding);
        if (binding is { TwoWay: true }) context.WriteBinding(binding.Target, binding.Member, value, span);
    }

    internal UiControlSnapshot Snapshot()
    {
        lock (TreeGate) return new UiControlSnapshot(Id, Kind, Name, text, enabled, visible, isChecked,
            orientation, width, height, children.Select(child => child.Snapshot()).ToArray());
    }
}

internal sealed class BasicUiEvent(string kind, BasicUiElement? target, string text, bool isChecked)
{
    internal object? ReadMember(string name, SourceSpan span) => name.ToUpperInvariant() switch
    {
        "KIND" => kind,
        "TARGET" => target,
        "NAME" => target?.Name ?? string.Empty,
        "TEXT" => text,
        "CHECKED" => isChecked,
        _ => throw new BasicException(span, $"UIEvent has no property '{name}'.")
    };
}

internal sealed class BasicUiWindow : IDisposable
{
    private readonly object backendGate = new();
    private readonly string requestedBackend;
    private IUiBackend? backend;
    private int disposed;
    private string title;
    private int width = 520, height = 320;
    private BasicUiElement root;

    public BasicUiWindow(string title, string backend, SourceSpan span)
    {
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
            root = description.Root;
            root.Attach(this);
            title = description.Title ?? title;
            width = description.Width ?? width;
            height = description.Height ?? height;
        }
        PushSnapshot(span);
    }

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

    internal void Refresh(IUiBindingContext context, SourceSpan span)
    {
        RefreshBindings(context, span);
        PushSnapshot(span);
    }

    private void RefreshBindings(IUiBindingContext context, SourceSpan span)
    {
        foreach (var binding in Root.AllBindings())
            binding.Element.SetMember(binding.Property, context.ReadBinding(binding.Target, binding.Member, span), span, refresh: false);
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
        Refresh(context, span);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            whileWaiting?.Invoke();
            IUiBackend? current;
            lock (backendGate) current = backend;
            if (current is null) return null;
            UiBackendEvent? item = null;
            var remaining = timeout - watch.Elapsed;
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            var slice = whileWaiting is not null && remaining > TimeSpan.FromMilliseconds(25)
                ? TimeSpan.FromMilliseconds(25) : remaining;
            InvokeBackend(() => item = current.NextEvent(slice, cancellation), span);
            if (item is null)
            {
                if (whileWaiting is null || watch.Elapsed >= timeout) return null;
                continue;
            }
            if (item.Kind.Equals("Close", StringComparison.OrdinalIgnoreCase))
            {
                Close(span);
                return new BasicUiEvent("Close", null, string.Empty, false);
            }
            var target = item.ElementId is long id ? Root.Find(id) : null;
            if (target is not null)
            {
                if (item.Text is not null && target.Kind == "TextBox") target.ApplyInput("Text", item.Text, context, span);
                if (item.Checked.HasValue && target.Kind == "CheckBox") target.ApplyInput("Checked", item.Checked.Value, context, span);
                var kind = item.Kind.Equals("Click", StringComparison.OrdinalIgnoreCase) ? "Click" :
                    item.Kind.Equals("Change", StringComparison.OrdinalIgnoreCase) ? "Change" : item.Kind;
                var result = new BasicUiEvent(kind, target, item.Text ?? (string)target.ReadMember("Text", span),
                    item.Checked ?? (bool)target.ReadMember("Checked", span));
                Refresh(context, span);
                return result;
            }
            // An element may have been removed after the toolkit queued its event.
            if (watch.Elapsed >= timeout) return null;
        }
    }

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
        lock (BasicUiElement.TreeGate) return new UiWindowSnapshot(title, width, height, root.Snapshot());
    }

    internal void PushSnapshot(SourceSpan span)
    {
        lock (backendGate)
            if (backend is not null) InvokeBackend(() => backend.Update(Snapshot()), span);
    }

    private static void InvokeBackend(Action action, SourceSpan span)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or PlatformNotSupportedException or
            System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            throw new BasicException(span, $"UI backend error: {error.Message}");
        }
    }
}

internal static class UiMarkup
{
    internal const int MaxDocumentLength = 1_000_000;
    internal sealed record Description(BasicUiElement Root, string? Title, int? Width, int? Height);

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
            return new Description(container, null, null, null);
        }

        CheckNamespace(node.Name, span);
        var root = new BasicUiElement("StackPanel", string.Empty, span);
        string? title = null;
        int? width = null, height = null;
        var attributes = Attributes(node, span);
        foreach (var (name, value) in attributes)
        {
            switch (name.ToUpperInvariant())
            {
                case "TITLE": title = value; break;
                case "WIDTH": width = BasicUiElement.Dimension(ParseInteger(value, span), span, 1); break;
                case "HEIGHT": height = BasicUiElement.Dimension(ParseInteger(value, span), span, 1); break;
                default: throw new BasicException(span, $"Invalid Window attribute '{name}'.");
            }
        }
        RequireNoContent(node, span);
        foreach (var child in node.Elements()) root.Add(ParseElement(child, names, ref count, 1, span), span);
        return new Description(root, title, width, height);
    }

    private static BasicUiElement ParseElement(XElement node, HashSet<string> names, ref int count, int depth, SourceSpan span)
    {
        if (++count > 999 || depth > 63) throw new BasicException(span, "UI markup exceeds the UI tree size or depth limit.");
        CheckNamespace(node.Name, span);
        var attributes = Attributes(node, span);
        attributes.Remove("Name", out string? name);
        if (!string.IsNullOrEmpty(name) && !names.Add(name)) throw new BasicException(span, $"Duplicate UI element name '{name}'.");
        var element = new BasicUiElement(node.Name.LocalName, name ?? string.Empty, span);
        foreach (var (property, value) in attributes)
        {
            var type = BasicUiElement.PropertyType(property);
            object parsed = type switch
            {
                "String" => value,
                "Boolean" when bool.TryParse(value, out bool boolean) => boolean,
                "Boolean" => throw new BasicException(span, $"UI markup attribute '{property}' requires True or False."),
                "Integer" => ParseInteger(value, span),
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

    private static long ParseInteger(string value, SourceSpan span) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number)
            ? number : throw new BasicException(span, $"Invalid UI dimension '{value}'.");
}
