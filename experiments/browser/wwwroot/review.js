// GeoBasic owns the table, geography, legend, export and selection.
const byId = id => document.getElementById(id);
const form = byId("review");
const table = byId("areas");
const body = table.tBodies[0];
const status = byId("status");
const retry = byId("retry");
const tools = ["accepted", "adjusted", "sort", "filter", "refresh", "control"];
const labels = ["period", "vintage", "total", "unmatched", "inputTotal", "count", "identity", "amount", "coverage", "note"];
let worker, timer, revision, pending;

function fail(message) {
    clearTimeout(timer);
    worker?.terminate();
    worker = undefined;
    pending = null;
    form.hidden = true;
    form.setAttribute("aria-busy", "false");
    byId("dates").hidden = true;
    status.textContent = message;
    retry.hidden = false;
}

function send(control, index = -1, x = -1, y = -1) {
    if (!worker || pending) return;
    pending = { control, index };
    byId("export").removeAttribute("href");
    form.setAttribute("aria-busy", "true");
    for (const button of form.querySelectorAll("button")) button.disabled = true;
    clearTimeout(timer);
    timer = setTimeout(() => fail("The review took too long to respond."), 10000);
    worker.postMessage({ kind: "review", revision, control, index, x, y });
}

// EPSG:4326, with the same 10% margins as MapView.FitBounds(0, 0, 8, 6).
// The worker receives logical click coordinates only. It decides what was hit.
const drawing = byId("drawing");
const project = ([x, y]) => [40 + 40 * x, 270 - 40 * y];
let downloadUrl;

function svgElement(tag, attributes) {
    const node = document.createElementNS("http://www.w3.org/2000/svg", tag);
    for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, value);
    return node;
}

function renderMap(layer) {
    const shapes = byId("shapes");
    shapes.replaceChildren();
    // Paint the selection last so neighbouring fills cannot obscure its stroke.
    for (const area of [...layer.features].sort((a, b) => Number(a.selected) - Number(b.selected))) {
        const geometry = area.geometry;
        const polygons = geometry.type === "Polygon" ? [geometry.coordinates] : geometry.coordinates;
        const rings = polygons.flat().map(ring => ring.map(project));
        const d = rings.map(points => "M" + points.join("L") + "Z").join("");
        const path = svgElement("path", {
            d, fill: area.fill, stroke: "#12343D", "stroke-width": area.selected ? 5 : 1,
            "data-code": area.code, "data-selected": area.selected, "data-visible": area.visible
        });
        const title = svgElement("title", {});
        title.textContent = area.code + " · " + (area.visible ? area.band : "Filtered out");
        path.append(title);
        shapes.append(path);

        if (area.label) {
            const [x, y] = project(area.label);
            const label = svgElement("text", {
                x, y, fill: area.ink, "text-anchor": "middle", "dominant-baseline": "middle"
            });
            label.textContent = area.code;
            shapes.append(label);
        }
    }
    const legend = byId("legend");
    legend.replaceChildren();
    for (const entry of layer.legend) {
        const li = document.createElement("li");
        const swatch = document.createElement("span");
        swatch.style.backgroundColor = entry.fill;
        li.append(swatch, entry.label + " (" + entry.count + ")");
        legend.append(li);
    }
    const link = byId("export");
    if (downloadUrl) URL.revokeObjectURL(downloadUrl);
    downloadUrl = URL.createObjectURL(new Blob([layer.csv], { type: "text/csv;charset=utf-8" }));
    link.download = "spending-" + layer.basis + ".csv";
    link.href = downloadUrl;
}

drawing.addEventListener("click", event => {
    const matrix = drawing.getScreenCTM();
    if (!matrix) return;
    const point = new DOMPoint(event.clientX, event.clientY).matrixTransform(matrix.inverse());
    const x = Math.round(point.x), y = Math.round(point.y);
    if (x >= 0 && x < 400 && y >= 0 && y < 300) send("drawing", -1, x, y);
});

function renderGrid(grid) {
    const header = document.createElement("tr");
    for (const name of grid.columns) {
        const cell = document.createElement("th");
        cell.scope = "col";
        cell.textContent = name;
        header.append(cell);
    }
    table.tHead.replaceChildren(header);
    body.replaceChildren();
    for (const [index, cells] of grid.rows.entries()) {
        const row = body.insertRow();
        const selected = index === grid.selectedIndex;
        if (selected) row.dataset.selected = "true";
        const title = document.createElement("th");
        title.scope = "row";
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = cells[0];
        button.disabled = !grid.enabled;
        button.setAttribute("aria-pressed", String(selected));
        button.setAttribute("aria-controls", "detail");
        title.append(button);
        row.append(title);
        for (const value of cells.slice(1)) row.insertCell().textContent = value;
        if (grid.enabled) row.onclick = () => send("areas", index);
    }
}

body.addEventListener("keydown", event => {
    if (event.target.tagName !== "BUTTON" || event.altKey || event.ctrlKey || event.metaKey) return;
    const current = event.target.closest("tr").sectionRowIndex;
    const last = body.rows.length - 1;
    const next = { ArrowUp: current - 1, ArrowDown: current + 1, Home: 0, End: last }[event.key];
    if (!Number.isInteger(next)) return;
    event.preventDefault();
    if (next >= 0 && next <= last && next !== current) send("areas", next);
});

function render(view) {
    const { controls } = view;
    document.title = view.title + " · GeoBasic";
    byId("title").textContent = view.title;
    for (const id of labels) byId(id).textContent = controls[id].text;
    for (const id of tools) {
        const button = byId(id);
        (button.querySelector("span") ?? button).textContent = controls[id].text;
        button.disabled = !controls[id].enabled;
        if (id === "accepted" || id === "adjusted")
            button.setAttribute("aria-pressed", String(!controls[id].enabled));
    }
    renderGrid(controls.areas);
    renderMap(view.layer);
    revision = view.revision;
    form.dataset.revision = String(revision);
    byId("dates").hidden = form.hidden = false;
    form.setAttribute("aria-busy", "false");

    // Restore keyboard focus after replacing the rendered rows. The worker
    // has already resolved the selection against the newly bound typed view.
    const { control } = pending;
    pending = null;
    const fromMap = control === "drawing";
    const active = control === "areas" || fromMap ? body.querySelector('[aria-pressed="true"]') : byId(control);
    if (active && !active.disabled) active.focus({ preventScroll: !fromMap });
    else if (control && !fromMap) form.querySelector(".switch button:enabled")?.focus({ preventScroll: true });

    status.textContent = control === "refresh" ? "Review refreshed." : "";
}

function start() {
    revision = 0;
    retry.hidden = true;
    form.setAttribute("aria-busy", "true");
    status.textContent = "Loading GeoBasic…";
    timer = setTimeout(() => fail("GeoBasic took too long to load."), 60000);
    try {
        worker = new Worker("./worker.js", { type: "module" });
    } catch {
        fail("Unable to start GeoBasic. Check your browser settings and reload.");
        return;
    }
    worker.onerror = event => {
        if (worker === event.currentTarget) fail("The GeoBasic worker stopped unexpectedly.");
    };
    worker.onmessage = event => {
        if (worker !== event.currentTarget) return;
        const view = event.data;
        if (view.kind === "ready") return send("");
        if (view.kind === "error") return fail(view.text || "GeoBasic could not open this review.");
        if (view.kind !== "review" || !pending || view.revision <= revision) return;
        clearTimeout(timer);
        try {
            render(view);
        } catch {
            fail("Unable to display the GeoBasic form.");
        }
    };
}

for (const id of tools) byId(id).onclick = () => send(id);
retry.onclick = start;
start();
