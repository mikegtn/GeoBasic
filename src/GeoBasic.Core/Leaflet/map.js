(() => {
    "use strict";

    const data = JSON.parse(document.getElementById("geobasic-state").textContent);
    const map = L.map("map", { zoomSnap: 0, maxZoom: 22 }).setView([data.latitude, data.longitude], data.zoom);
    map.getContainer().style.backgroundColor = data.background;
    const layersPanel = document.getElementById("layers");
    const selectionName = document.getElementById("selection-name");
    const properties = document.getElementById("properties");
    const clearButton = document.getElementById("clear");
    const status = document.getElementById("basemap-status");
    const layers = [];
    let selection = null;

    // Leaflet attribution accepts HTML. Escape user-provided attribution as plain text.
    function escapeHtml(value) {
        const element = document.createElement("span");
        element.textContent = value;
        return element.innerHTML;
    }

    function showBasemapStatus(message) {
        status.textContent = message;
        status.hidden = false;
    }

    function checkbox(name, checked, changed, style = null) {
        const label = document.createElement("label");
        const input = document.createElement("input");
        input.type = "checkbox";
        input.checked = checked;
        input.addEventListener("change", () => changed(input.checked));
        label.append(input);
        if (style) {
            const swatch = document.createElement("span");
            swatch.className = "swatch";
            swatch.style.backgroundColor = style.fill;
            swatch.style.borderColor = style.stroke;
            swatch.setAttribute("aria-hidden", "true");
            label.append(swatch);
        }
        const title = document.createElement("span");
        title.textContent = name;
        label.append(title);
        layersPanel.append(label);
        return input;
    }

    if (data.basemap) {
        const source = data.basemap;
        const attribution = source.openStreetMap
            ? '&copy; <a href="https://www.openstreetmap.org/copyright" target="_blank" rel="noopener noreferrer">OpenStreetMap contributors</a>'
            : escapeHtml(source.attribution);
        if (source.openStreetMap && !["http:", "https:"].includes(location.protocol)) {
            map.attributionControl.addAttribution(attribution);
            showBasemapStatus("OpenStreetMap tiles require this page to be served over HTTP or HTTPS.");
        } else if (source.urlTemplate) {
            const tiles = L.tileLayer(source.urlTemplate, {
                maxNativeZoom: source.maxZoom, maxZoom: 22, attribution,
                updateWhenIdle: true, keepBuffer: 0
            }).addTo(map);
            tiles.on("tileerror", () => showBasemapStatus("Some basemap tiles could not be loaded."));
            checkbox("Basemap", true, visible => {
                if (visible) tiles.addTo(map);
                else tiles.remove();
            });
        } else {
            map.attributionControl.addAttribution(attribution);
            showBasemapStatus("Local image tiles are available on the native GeoBasic canvas.");
        }
    }

    // Keep positions continuous across the date line in the viewport's world copy.
    // The original WGS84 coordinates remain in the snapshot and the feature inspector.
    function unwrapPosition(position, reference) {
        const longitude = position[0] + 360 * Math.round((reference - position[0]) / 360);
        return [longitude, ...position.slice(1)];
    }

    function unwrapLine(line, reference) {
        let previous = null;
        return line.map(position => {
            const next = unwrapPosition(position, reference);
            // Preserve the span of an explicit -180 to +180 boundary segment.
            if (previous !== null && Math.abs(Math.abs(position[0] - previous) - 360) < 1e-9)
                next[0] = reference + position[0] - previous;
            previous = position[0];
            reference = next[0];
            return next;
        });
    }

    function unwrapPolygon(polygon, reference) {
        if (!polygon.length) return polygon;
        const outer = unwrapLine(polygon[0], reference);
        let left = Infinity, right = -Infinity;
        for (const point of outer) {
            left = Math.min(left, point[0]);
            right = Math.max(right, point[0]);
        }
        const ringReference = outer.length ? (left + right) / 2 : reference;
        return [outer, ...polygon.slice(1).map(ring => unwrapLine(ring, ringReference))];
    }

    function displayGeometry(geometry, reference) {
        if (!geometry) return null;
        const coordinates = geometry.coordinates;
        switch (geometry.type) {
            case "Point": return { ...geometry, coordinates: unwrapPosition(coordinates, reference) };
            case "MultiPoint": return { ...geometry, coordinates: coordinates.map(p => unwrapPosition(p, reference)) };
            case "LineString": return { ...geometry, coordinates: unwrapLine(coordinates, reference) };
            case "MultiLineString": return { ...geometry, coordinates: coordinates.map(line => unwrapLine(line, reference)) };
            case "Polygon": return { ...geometry, coordinates: unwrapPolygon(coordinates, reference) };
            case "MultiPolygon": return { ...geometry, coordinates: coordinates.map(polygon => unwrapPolygon(polygon, reference)) };
            case "GeometryCollection": return { ...geometry, geometries: geometry.geometries.map(g => displayGeometry(g, reference)) };
            default: return geometry;
        }
    }

    function visibleColour(colour) {
        return colour.length !== 9 || colour.slice(-2) !== "00";
    }

    function pathStyle(entry, selected) {
        return {
            color: selected ? "#ffad25" : entry.style.stroke,
            fillColor: entry.style.fill,
            stroke: selected || (entry.style.strokeWidth > 0 && visibleColour(entry.style.stroke)),
            ...(visibleColour(entry.style.fill) ? {} : { fill: false }),
            weight: selected ? Math.max(entry.style.strokeWidth + 2, 3) : entry.style.strokeWidth,
            opacity: selected ? 1 : entry.layer.source.opacity,
            fillOpacity: entry.layer.source.opacity,
            bubblingMouseEvents: false
        };
    }

    function select(entry) {
        if (selection) selection.group.setStyle(pathStyle(selection, false));
        selection = entry;
        clearButton.hidden = !entry;
        properties.hidden = !entry;
        if (!entry) {
            selectionName.textContent = "Select a feature on the map.";
            properties.textContent = "";
            return;
        }
        entry.group.setStyle(pathStyle(entry, true));
        selectionName.textContent = `${entry.layer.source.name} / Feature ${entry.index + 1}`;
        const feature = entry.original;
        const details = { type: feature.geometry?.type ?? null };
        if (Object.prototype.hasOwnProperty.call(feature, "id")) details.id = feature.id;
        details.properties = feature.properties;
        properties.textContent = JSON.stringify(details, null, 2);
    }

    data.layers.forEach((source, layerIndex) => {
        // A dedicated pane fixes drawing order even when overlays are toggled.
        const paneName = "geobasic-layer-" + layerIndex;
        map.createPane(paneName).style.zIndex = String(400 + layerIndex);
        const layer = { source, group: L.featureGroup(), features: [] };
        layers.push(layer);
        source.geoJson.features.forEach((original, index) => {
            if (!original.geometry) return;
            const entry = {
                index, original, layer,
                style: source.featureStyles?.[index] ?? source.style
            };
            const feature = { ...original, geometry: displayGeometry(original.geometry, data.longitude) };
            entry.group = L.geoJSON(feature, {
                pane: paneName,
                interactive: source.opacity > 0,
                style: () => pathStyle(entry, false),
                pointToLayer: (_, latlng) => L.circleMarker(latlng, {
                    ...pathStyle(entry, false), pane: paneName, radius: entry.style.pointRadius,
                    interactive: source.opacity > 0
                })
            });
            entry.group.on("click", event => {
                L.DomEvent.stopPropagation(event.originalEvent);
                select(entry);
            });
            layer.features.push(entry);
            layer.group.addLayer(entry.group);
        });
        if (source.visible) layer.group.addTo(map);
        checkbox(source.name, source.visible, visible => {
            if (visible) layer.group.addTo(map);
            else {
                layer.group.remove();
                if (selection?.layer === layer) select(null);
            }
        }, source.style);
    });

    // Select the same original feature ordinal as the native map, if it is visible.
    if (data.selectedLayer !== null && data.selectedFeatureIndex !== null) {
        const selected = layers.find(layer => layer.source.visible && layer.source.opacity > 0 && layer.source.name === data.selectedLayer)
            ?.features.find(entry => entry.index === data.selectedFeatureIndex);
        if (selected) select(selected);
    }

    map.on("click", () => select(null));
    clearButton.addEventListener("click", () => select(null));
    document.getElementById("fit").addEventListener("click", () => {
        const bounds = L.latLngBounds([]);
        for (const layer of layers) {
            if (map.hasLayer(layer.group) && layer.group.getBounds().isValid()) bounds.extend(layer.group.getBounds());
        }
        if (bounds.isValid()) map.fitBounds(bounds, { padding: [24, 24], maxZoom: 18 });
    });

    function updatePosition() {
        const { lat, lng } = map.getCenter().wrap();
        document.getElementById("position").textContent = `Centre ${lat.toFixed(5)}, ${lng.toFixed(5)} · Zoom ${map.getZoom().toFixed(2)}`;
    }
    map.on("moveend zoomend", updatePosition);
    updatePosition();
})();
