"""Compare each rendered screen against a live GeoBasic desktop event loop."""
import csv
import io
import json
from pathlib import Path
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent

# One set of actions drives a single desktop window and the browser worker.
# Expected identity, visible position and amount are independent controls.
STEPS = [
    ("", -1, "TEST-B", 0, "£1,450.00"),
    ("adjusted", -1, "TEST-B", 1, "£850.00"),
    ("sort", -1, "TEST-B", 0, "£850.00"),
    ("refresh", -1, "TEST-B", 0, "£850.00"),
    ("filter", -1, "No selection", -1, "—"),
    ("filter", -1, "No selection", -1, "—"),
    ("areas", 2, "TEST-C", 2, "—"),
    ("refresh", -1, "TEST-C", 2, "—"),
    ("areas", 1, "TEST-A", 1, "£1,400.00"),
    ("areas", 0, "TEST-B", 0, "£850.00"),
    ("accepted", -1, "TEST-B", 1, "£1,450.00"),
    ("sort", -1, "TEST-B", 0, "£1,450.00"),
    ("filter", -1, "No selection", -1, "—"),
    ("filter", -1, "No selection", -1, "—"),
    ("areas", 1, "TEST-A", 1, "£1,400.00"),
    ("filter", -1, "TEST-A", 0, "£1,400.00"),
    ("refresh", -1, "TEST-A", 0, "£1,400.00"),
    ("filter", -1, "TEST-A", 1, "£1,400.00"),
    ("drawing", (100, 60), "TEST-C", 2, "—"),
    ("drawing", (290, 170), "TEST-B", 0, "£1,450.00"),
    ("drawing", (300, 50), "TEST-B", 0, "£1,450.00"),  # island
    ("control", -1, "TEST-B", 0, "£1,450.00"),
    ("adjusted", -1, "TEST-B", 1, "£850.00"),
    ("refresh", -1, "TEST-B", 1, "£850.00"),
    ("drawing", (100, 210), "No selection", -1, "—"),  # hole
    ("drawing", (150, 150), "TEST-A", 0, "£1,400.00"),
    ("drawing", (200, 170), "No selection", -1, "—"),  # shared edge
    ("drawing", (300, 50), "TEST-B", 1, "£850.00"),
    ("filter", -1, "No selection", -1, "—"),
    ("drawing", (300, 50), "No selection", -1, "—"),  # filtered island
    ("drawing", (140, 150), "TEST-A", 0, "£1,400.00"),
    ("filter", -1, "TEST-A", 0, "£1,400.00"),
    ("accepted", -1, "TEST-A", 1, "£1,400.00"),
    ("control", -1, "TEST-A", 1, "£1,400.00"),
    ("control", -1, "TEST-A", 1, "£1,400.00"),
]


def check_layer(frame, identity, adjusted, extra, filtered):
    layer = frame["layer"]
    controls = frame["controls"]
    basis = "adjusted" if adjusted else "accepted"
    assert layer["basis"] == basis
    mapped = 225000 if adjusted else 285000
    unmatched = 1250 if extra else 0
    for name, pence in (("total", mapped), ("unmatched", unmatched), ("inputTotal", mapped + unmatched)):
        assert controls[name]["text"] == f"£{pence / 100:,.2f}", (name, controls[name])

    bands = {"TEST-A": ("£1,000 or more", "#146C66"), "TEST-B": ("Incomplete", "#F2AD45"),
             "TEST-C": ("No observation", "#CED5DB")}
    keys = ["TEST-A"] if filtered else list(bands)
    assert sorted(row[0] for row in controls["areas"]["rows"]) == keys
    assert [f["code"] for f in layer["features"]] == list(bands)
    for item in layer["features"]:
        key = item["code"]
        assert item["selected"] == (key == identity)
        assert item["visible"] == (key in keys)
        assert item["band"] == bands[key][0]
        assert item["fill"] == (bands[key][1] if key in keys else "#EDF0EC")
    assert sorted((e["label"], e["fill"], e["count"]) for e in layer["legend"]) == sorted(
        (*bands[key], 1) for key in keys)

    rows = list(csv.DictReader(io.StringIO(layer["csv"])))
    assert [r["authority_code"] for r in rows] == list(bands) + (["TEST-X"] if extra else [])
    assert all(r["basis"] == basis for r in rows)
    assert [r["amount_pence"] for r in rows[:3]] == ["140000", "85000" if adjusted else "145000", ""]
    assert [r["legend"] for r in rows[:3]] == ["at least 1000 GBP", "incomplete", "no observation"]
    assert [r["fill"] for r in rows[:3]] == [v[1] for v in bands.values()]
    assert [r["rejection_count"] for r in rows[:3]] == ["0", "1", ""]
    assert [r["coverage_status"] for r in rows[:3]] == ["complete", "incomplete", ""]
    assert all(r["location"] == "mapped" for r in rows[:3])
    if extra:
        assert rows[3]["location"] == "unmatched" and rows[3]["amount_pence"] == "1250"
        assert rows[3]["fill"] == rows[3]["legend"] == ""
    assert sum(int(r["amount_pence"] or 0) for r in rows) == mapped + unmatched


def desktop():
    actions = [{"Control": control, "Index": -1, "X": index[0], "Y": index[1]}
               if control == "drawing" else {"Control": control, "Index": index}
               for control, index, *_ in STEPS[1:]]
    actions.append({"Control": "export", "Index": -1})
    with tempfile.TemporaryDirectory(prefix="GeoBasic review ") as work:
        run = Path(work) / "bin" / "GeoBasic.DesktopChecks" / "release"
        subprocess.run(["dotnet", "build", HERE / "DesktopChecks", "-c", "Release",
                        "--artifacts-path", work, "--nologo", "--tl:off"],
                       cwd=HERE.parents[1], check=True, timeout=240)
        result = subprocess.run(["dotnet", run / "GeoBasic.DesktopChecks.dll", HERE / "spending.blc",
                                 Path(work) / "report.csv"],
                                input=json.dumps(actions) + "\n", encoding="utf-8", cwd=HERE.parents[1],
                                stdout=subprocess.PIPE, timeout=90, check=True)
    frames = [json.loads(line) for line in result.stdout.splitlines()]
    exported = frames.pop()
    assert exported["layer"] == frames[-1]["layer"]
    assert len(frames) == len(STEPS)
    adjusted = extra = filtered = False
    for i, (frame, (_, _, identity, position, amount)) in enumerate(zip(frames, STEPS)):
        controls = frame["controls"]
        grid = controls["areas"]
        assert frame["revision"] == i + 1
        assert grid["selectedIndex"] == position, (i, grid)
        assert controls["identity"]["text"] == identity, (i, controls["identity"])
        assert controls["amount"]["text"] == amount
        assert controls["coverage"]["text"] == {
            "No selection": "—", "TEST-A": "Complete", "TEST-B": "Incomplete", "TEST-C": "No observation"
        }[identity]
        action = STEPS[i][0]
        if action in ("accepted", "adjusted"):
            adjusted = action == "adjusted"
        if action == "control":
            extra = not extra
        if action == "filter":
            filtered = not filtered
        check_layer(frame, identity, adjusted, extra, filtered)
        if position >= 0:
            assert grid["rows"][position] == [identity, amount, controls["coverage"]["text"]]
    print("PASS desktop spending review", len(frames), "snapshots", flush=True)
    return frames


def check_form(browser, name, url, frames, downloaded, capture=None):
    ctx = browser.new_context(viewport={"width": 1280, "height": 760})
    page = ctx.new_page()
    requests, errors = [], []
    ctx.on("request", lambda item: requests.append(item.url))
    page.on("pageerror", lambda exc: errors.append(str(exc)))
    downloaded.clear()
    page.goto(url + "review.html")
    for i, (frame, (control, index, *_)) in enumerate(zip(frames, STEPS)):
        if i == 18:
            page.set_viewport_size({"width": 1280, "height": 880})
        if control == "drawing":
            svg = page.locator("#drawing")
            svg.scroll_into_view_if_needed()
            # A shared edge requires an exact logical coordinate. Remove subpixel
            # scaling for that one click. Other hits exercise the responsive map.
            if i == 26:
                svg.evaluate("s => {s.style.width='400px'; s.style.border='0'}")
            point = svg.evaluate("""(s,[x,y]) => {
                const p = new DOMPoint(x,y).matrixTransform(s.getScreenCTM());
                return [Math.round(p.x), Math.round(p.y)];
            }""", index)
            page.mouse.click(*point)
            if i == 26:
                svg.evaluate("s => s.removeAttribute('style')")
        elif i == 8:
            # From the third row, move to the second via the keyboard.
            page.locator("#areas tbody button").nth(2).press("ArrowUp")
        elif i == 9:
            page.locator("#areas tbody button").nth(1).press("Home")
        elif control == "areas":
            cell = page.locator("#areas tbody tr").nth(index)
            if i == 6:
                # No application should be able to recover the key or amount from this cell.
                cell.evaluate("""row => {
                    row.querySelector('button').textContent = 'WRONG';
                    row.querySelector('td').textContent = '£99.00';
                }""")
            cell.locator("td").first.click()
        elif control:
            page.locator("#" + control).click()
        page.wait_for_function("""r => document.querySelector('#review').dataset.revision === String(r)
                                || !document.querySelector('#retry').hidden""", arg=i+1, timeout=65000)
        assert not page.locator("#retry").is_visible(), page.locator("#status").inner_text()
        if i == 0:
            assert all(req.startswith(url) for req in requests)
            first = len(requests), len(downloaded)
            print("Form through first grid", name, sum(size for _, size in downloaded), "body bytes", flush=True)
            ctx.set_offline(True)
        actual = page.evaluate("""() => {
            const el = id => document.getElementById(id);
            const text = id => el(id).textContent.trim();
            const table = el('areas');
            return {
                title: text('title'),
                labels: Object.fromEntries(['count','total','unmatched','identity','coverage','amount',
                    'period','vintage','note','inputTotal'].map(id => [id,text(id)])),
                buttons: Object.fromEntries(['accepted','adjusted','sort','filter','refresh','control']
                    .map(id => [id,[text(id),!el(id).disabled]])),
                columns: Array.from(table.tHead.rows[0].cells, c => c.textContent),
                rows: Array.from(table.tBodies[0].rows, r => Array.from(r.cells, c => c.textContent)),
                selected: Array.from(table.querySelectorAll('tbody button[aria-pressed=true]'),
                    b => b.closest('tr').sectionRowIndex),
                shapes: Array.from(el("shapes").querySelectorAll("path"), path => [
                    path.dataset.code, path.getAttribute("fill"), path.dataset.visible === "true",
                    path.dataset.selected === "true", path.getAttribute("stroke-width")]),
                annotations: Array.from(el("shapes").querySelectorAll("text"), t => [
                    t.textContent, +t.getAttribute("x"), +t.getAttribute("y")]),
                legend: Array.from(el("legend").children, li => [
                    li.textContent, getComputedStyle(li.firstElementChild).backgroundColor]),
                focused: document.activeElement.closest("#areas tbody tr")?.sectionRowIndex ?? -1,
                editable: !!table.querySelector('input,textarea,[contenteditable=true]'),
                overflow: document.documentElement.scrollWidth > window.innerWidth
            };
        }""")
        controls = frame["controls"]
        grid = controls["areas"]
        assert actual["title"] == frame["title"]
        assert actual["labels"] == {k: controls[k]["text"] for k in actual["labels"]}, (i, actual)
        assert actual["buttons"] == {k: [controls[k]["text"], controls[k]["enabled"]]
                                     for k in actual["buttons"]}, (i, actual)
        assert actual["columns"] == grid["columns"] and actual["rows"] == grid["rows"], (i, actual)
        assert actual["selected"] == ([] if grid["selectedIndex"] == -1 else [grid["selectedIndex"]])
        assert not actual["editable"] and not actual["overflow"]
        layer = frame["layer"]
        assert sorted(actual["shapes"]) == sorted([
            f["code"], f["fill"], f["visible"], f["selected"], "5" if f["selected"] else "1"
        ] for f in layer["features"]), (i, actual["shapes"])
        assert sorted(actual["annotations"]) == [
            ["TEST-A", 120, 150], ["TEST-B", 280, 190], ["TEST-C", 120, 70]]
        if control == "drawing" and grid["selectedIndex"] >= 0:
            assert actual["focused"] == grid["selectedIndex"], (i, actual)
        def rgb(code):
            return "rgb(" + ", ".join(str(int(code[j:j+2], 16)) for j in (1, 3, 5)) + ")"
        assert actual["legend"] == [[e["label"] + " (" + str(e["count"]) + ")", rgb(e["fill"])]
                                    for e in layer["legend"]]
        if i in (0, 1, 21, 22, 28):
            with page.expect_download() as download:
                page.locator("#export").click()
            file = download.value
            assert file.suggested_filename == "spending-" + layer["basis"] + ".csv"
            assert file.path().read_bytes() == layer["csv"].encode("utf-8")
        if i == 1 and capture and name == "chrome":
            page.mouse.move(0, 0)
            page.screenshot(path=capture, full_page=True)
        if i == 7:
            page.set_viewport_size({"width": 360, "height": 800})
    assert first == (len(requests), len(downloaded)), requests[first[0]:]
    assert not errors, errors
    print("PASS", name, len(frames), "desktop and browser snapshots, offline interactions", flush=True)
    ctx.set_offline(False)
    # A stale index, disabled button or forged event must leave the state unchanged.
    results = page.evaluate("""async () => {
        const w = new Worker('./worker.js', {type: 'module'});
        const receive = () => new Promise((ok, fail) => {
            const timer = setTimeout(() => fail(new Error("Worker timeout")), 20000);
            w.onmessage = e => {clearTimeout(timer); ok(e.data)};
        });
        async function send(revision, control, index = -1, x = -1, y = -1) {
            const reply = receive();
            w.postMessage({kind: 'review', revision, control, index, x, y});
            return await reply;
        }
        try {
            if ((await receive()).kind !== 'ready') throw new Error('Worker startup failed');
            const initial = await send(0,'');
            const changed = await send(initial.revision,'adjusted');
            const refused = [];
            for (const args of [[1,'areas',0],[2,'adjusted'],[2,'areas',88],
                                [2,'areas',0.5],[2,'missing'],[2,'refresh',0],[2,''],
                                [1,'drawing',-1,125,150],[2,'drawing',-1,400,1],[2,'drawing',-1,10,300],
                                [2,'drawing',-1,0.5,10],[2,'drawing'],[2,'legend',-1,20,20],
                                [2,'refresh',-1,10,10],[2,'drawing',0,10,10],[2,'export']])
                refused.push((await send(...args)).kind);
            const after = await send(2,'refresh');
            return [refused,after.revision,after.controls.identity.text,after.controls.amount.text];
        } finally { w.terminate(); }
    }""")
    assert results == [["error"] * 16, 3, "TEST-B", "£850.00"], results
    print("PASS", name, "16 rejected events and recovery", flush=True)
    ctx.close()
