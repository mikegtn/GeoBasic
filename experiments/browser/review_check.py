"""Compare each rendered screen against a live GeoBasic desktop event loop."""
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
]


def desktop():
    actions = [{"Control": step[0], "Index": step[1]} for step in STEPS[1:]]
    with tempfile.TemporaryDirectory(prefix="GeoBasic review ") as work:
        run = Path(work) / "bin" / "GeoBasic.DesktopChecks" / "release"
        subprocess.run(["dotnet", "build", HERE / "DesktopChecks", "-c", "Release",
                        "--artifacts-path", work, "--nologo", "--tl:off"],
                       cwd=HERE.parents[1], check=True, timeout=240)
        result = subprocess.run(["dotnet", run / "GeoBasic.DesktopChecks.dll", HERE / "spending.blc"],
                                input=json.dumps(actions) + "\n", encoding="utf-8", cwd=HERE.parents[1],
                                stdout=subprocess.PIPE, timeout=90, check=True)
    frames = [json.loads(line) for line in result.stdout.splitlines()]
    assert len(frames) == len(STEPS)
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
        assert controls["total"]["text"] == ("£2,250.00" if 1 <= i < 10 else "£2,850.00")
        assert controls["unmatched"]["text"] == "£0.00"
        assert len(grid["rows"]) == (1 if i in (4, 12, 15, 16) else 3)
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
        if i == 8:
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
                    'period','vintage','note'].map(id => [id,text(id)])),
                buttons: Object.fromEntries(['accepted','adjusted','sort','filter','refresh']
                    .map(id => [id,[text(id),!el(id).disabled]])),
                columns: Array.from(table.tHead.rows[0].cells, c => c.textContent),
                rows: Array.from(table.tBodies[0].rows, r => Array.from(r.cells, c => c.textContent)),
                selected: Array.from(table.querySelectorAll('tbody button[aria-pressed=true]'),
                    b => b.closest('tr').sectionRowIndex),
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
        async function send(revision, control, index = -1) {
            const reply = receive();
            w.postMessage({kind: 'review', revision, control, index});
            return await reply;
        }
        try {
            if ((await receive()).kind !== 'ready') throw new Error('Worker startup failed');
            const initial = await send(0,'');
            const changed = await send(initial.revision,'adjusted');
            const refused = [];
            for (const args of [[1,'areas',0],[2,'adjusted'],[2,'areas',88],
                                [2,'areas',0.5],[2,'missing'],[2,'refresh',0],[2,'']])
                refused.push((await send(...args)).kind);
            const after = await send(2,'refresh');
            return [refused,after.revision,after.controls.identity.text,after.controls.amount.text];
        } finally { w.terminate(); }
    }""")
    assert results == [["error"] * 7, 3, "TEST-B", "£850.00"], results
    print("PASS", name, "7 rejected events and recovery", flush=True)
    ctx.close()
