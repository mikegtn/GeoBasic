namespace GeoBasic.Core;

public static partial class Interpreter
{
    internal sealed partial class Execution
    {
        private static object? ReadMapMember(object receiver, string name, SourceSpan span) =>
            (receiver, name.ToUpperInvariant()) switch
            {
                (BasicMapView map, "CANVAS") => map.Canvas,
                (BasicMapView map, "LONGITUDE") => map.Longitude,
                (BasicMapView map, "LATITUDE") => map.Latitude,
                (BasicMapView map, "ZOOM") => map.Zoom,
                (BasicMapView map, "PROJECTION") => map.Projection,
                (BasicMapView map, "BACKGROUND") => map.Background,
                (BasicMapView map, "BASEMAP") => map.Basemap,
                (BasicMapView map, "ATTRIBUTION") => map.Attribution,
                (BasicMapView map, "LAYERCOUNT") => map.LayerCount,
                (BasicMapView map, "LAYERS") => BasicArray.FromValues(MapBindings.LayerType, map.Layers, span),
                (BasicMapView map, "SELECTION") => map.Selection,
                (BasicMapLayer layer, "NAME") => layer.Name,
                (BasicMapLayer layer, "VISIBLE") => layer.Visible,
                (BasicMapLayer layer, "OPACITY") => layer.Opacity,
                (BasicMapLayer layer, "FEATURECOUNT") => layer.FeatureCount,
                (BasicMapLayer layer, "GEOJSON") => layer.GeoJson,
                (BasicMapLayer layer, "FILL") => layer.Fill,
                (BasicMapLayer layer, "STROKE") => layer.Stroke,
                (BasicMapLayer layer, "STROKEWIDTH") => layer.StrokeWidth,
                (BasicMapLayer layer, "POINTRADIUS") => layer.PointRadius,
                _ => throw new BasicException(span, $"Unknown map property '{name}'.")
            };

        private void WriteMapMember(object receiver, string name, object? value, SourceSpan span)
        {
            if (InTransaction) RejectTransactionEffect("assigning map property " + name, span);
            switch (receiver, name.ToUpperInvariant())
            {
                case (BasicMapView map, "BACKGROUND"): map.SetBackground((string)value!, span); break;
                case (BasicMapLayer layer, "VISIBLE"): layer.Visible = (bool)value!; break;
                case (BasicMapLayer layer, "OPACITY"): layer.SetOpacity(MapBindings.Number(value), span); break;
                default: throw new BasicException(span, $"Map property '{name}' is read-only.");
            }
        }

        private object? CallMapMethod(object receiver, string name, object?[] args, SourceSpan span)
        {
            string operation = name.ToUpperInvariant();
            if (InTransaction && operation is not ("LAYER" or "COORDINATETOSCREEN" or "SCREENTOCOORDINATE" or "LEAFLETHTML"))
                RejectTransactionEffect(ValueTypeName(receiver) + "." + name, span);
            CheckAsyncCancellation();
            var result = receiver is BasicMapView map
                ? CallMapView(map, operation, args, span)
                : CallMapLayer((BasicMapLayer)receiver, operation, args, span);
            CheckAsyncCancellation();
            return result;
        }

        private object? CallMapView(BasicMapView map, string operation, object?[] args, SourceSpan span)
        {
            double Number(int index) => MapBindings.Number(args[index]);
            string Text(int index) => (string)args[index]!;
            string? OptionalText(int index) => args.Length > index ? Text(index) : null;
            switch (operation)
            {
                case "ADDGEOJSON":
                    return map.AddGeoJson(Text(0), args[1] as JsonValue ??
                        throw new BasicException(span, "AddGeoJson requires an existing JsonValue."), OptionalText(2), span);
                case "LOADGEOJSON": return map.LoadGeoJson(Text(0), Text(1), OptionalText(2), span);
                case "LAYER": return map.Layer(Text(0), span);
                case "REMOVELAYER": return map.RemoveLayer(Text(0));
                case "MOVELAYER": map.MoveLayer(Text(0), (long)args[1]!, span); break;
                case "SETPROJECTION": map.SetProjection(Text(0), span); break;
                case "SETBASEMAP": map.SetBasemap(Text(0), span); break;
                case "SETTILEBASEMAP": map.SetTileBasemap(Text(0), Text(1), OptionalText(2), span); break;
                case "SETBACKGROUND": map.SetBackground(Text(0), span); break;
                case "SETVIEW": map.SetView(Number(0), Number(1), Number(2), span); break;
                case "FITLAYERS": map.FitLayers(span); break;
                case "FITBOUNDS": map.FitBounds(Number(0), Number(1), Number(2), Number(3), span); break;
                case "PAN": map.Pan(Number(0), Number(1), span); break;
                case "ZOOMBY": map.ZoomBy(Number(0), args.Length == 3 ? Number(1) : null, args.Length == 3 ? Number(2) : null, span); break;
                case "COORDINATETOSCREEN": return MapBindings.Coordinates(map.CoordinateToScreen(Number(0), Number(1), span), span);
                case "SCREENTOCOORDINATE": return MapBindings.Coordinates(map.ScreenToCoordinate(Number(0), Number(1), span), span);
                case "RENDER": map.Render(span, ActiveCancellation); break;
                case "SELECT": return map.Select(Number(0), Number(1), args.Length == 3 ? Number(2) : 6, span);
                case "CLEARSELECTION": map.ClearSelection(); break;
                case "LEAFLETHTML": return MapLeaflet.Generate(map.GetLeafletSnapshot(span), span);
                case "SAVELEAFLET": MapLeaflet.Save(map.GetLeafletSnapshot(span), Text(0), span); break;
                default: throw new BasicException(span, $"Unknown MapView method '{operation}'.");
            }
            return null;
        }

        private static object? CallMapLayer(BasicMapLayer layer, string operation, object?[] args, SourceSpan span)
        {
            switch (operation)
            {
                case "SETSTYLE":
                    layer.SetStyle((string)args[0]!, (string)args[1]!, MapBindings.Number(args[2]), MapBindings.Number(args[3]), span);
                    break;
                case "SETFEATURESTYLE":
                    layer.SetFeatureStyle((long)args[0]!, (string)args[1]!, (string)args[2]!, MapBindings.Number(args[3]), MapBindings.Number(args[4]), span);
                    break;
                case "CLEARFEATURESTYLE": layer.ClearFeatureStyle((long)args[0]!, span); break;
                default: throw new BasicException(span, $"Unknown MapLayer method '{operation}'.");
            }
            return null;
        }
    }
}
