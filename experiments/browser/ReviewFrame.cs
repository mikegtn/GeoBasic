using System.Text.Json;
using System.Text.Json.Serialization;
using GeoBasic.Core;

// Only presentation data and the full report export leave the worker.
// Saved state and the typed join stay inside.
internal sealed record ReviewFrame(string Kind, int Revision, string Title,
    Dictionary<string, ReviewControl> Controls, JsonElement Layer)
{
    public static string Encode(UiWindowSnapshot window, int revision, string layer)
    {
        var controls = new Dictionary<string, ReviewControl>();
        void Visit(UiControlSnapshot item, bool enabled)
        {
            if (!item.Visible) return;
            enabled &= item.Enabled;
            if (item.Name.Length > 0 && item.Kind is "Label" or "Button" or "DataGrid")
                controls.Add(item.Name, new(item.Kind, item.Text, enabled, item.Columns,
                    item.Rows, item.SelectedIndex));
            foreach (var child in item.Children) Visit(child, enabled);
        }
        Visit(window.Root, true);
        using var presentation = JsonDocument.Parse(layer);
        var frame = new ReviewFrame("review", revision, window.Title, controls, presentation.RootElement);
        return JsonSerializer.Serialize(frame, FrameContext.Default.ReviewFrame);
    }
}

internal sealed record ReviewControl(string Kind, string Text, bool Enabled,
    IReadOnlyList<string>? Columns, IReadOnlyList<IReadOnlyList<string>>? Rows, int SelectedIndex);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Serialization)]
[JsonSerializable(typeof(ReviewFrame))]
internal sealed partial class FrameContext : JsonSerializerContext;
