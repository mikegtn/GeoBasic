"""Check native and enhanced form submissions in a real browser against both application formats."""
import argparse
from pathlib import Path
import re
import shutil
from tempfile import TemporaryDirectory
from urllib.parse import quote

from playwright.sync_api import expect, sync_playwright

from pages import EXAMPLES, SCRIPT, board_app, stage
from smoke import run_host


def exercise(browser, origin, screenshots, label, enabled):
    label += "-live" if enabled else "-native"
    context = browser.new_context(java_script_enabled=enabled, viewport={"width": 1280, "height": 860})
    try:
        page = context.new_page()
        page.set_default_timeout(10000)
        documents = []
        page.on("request", lambda request: documents.append(request.url) if request.resource_type == "document" else None)
        errors = []
        page.on("pageerror", lambda error: errors.append(str(error)))
        button = page.get_by_role("button", name="Show departure")
        output = page.locator("#departure")

        def submit(code, key=False):
            before = len(documents)

            def activate():
                if key:
                    page.keyboard.press("Enter")
                else:
                    button.click()

            if enabled:
                with page.expect_response(origin + "/departure?service=" + code) as received:
                    activate()
                result = received.value
                assert result.request.resource_type == "fetch" and result.status == 200
                expect(output).not_to_have_attribute("aria-busy", "true")
                expect(button).to_be_focused()
                assert len(documents) == before and page.evaluate("window.originalForm === document.forms[0]")
            else:
                with page.expect_navigation() as navigation:
                    activate()
                result = navigation.value
                assert result.status == 200 and result.request.method == "GET" and len(documents) == before + 1
            assert page.url == origin + "/board?service=" + code

        def capture(name):
            assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), "Horizontal overflow"
            if screenshots:
                page.screenshot(path=screenshots / f"{label}-{name}.png", full_page=True)

        response = page.goto(origin + "/board")
        assert response.status == 200 and response.headers["content-type"] == "text/html; charset=utf-8"
        assert page.get_by_role("heading", name="Departures").is_visible()
        assert page.get_by_role("group", name="Select a service").is_visible()
        assert page.get_by_role("radio").count() == 2
        assert not page.locator("output").is_visible()
        assert page.locator("script").count() == 1
        assert page.locator("script").get_attribute("src") == SCRIPT
        assert output.get_attribute("aria-live") == "polite" and output.get_attribute("aria-atomic") == "true"
        if enabled:
            page.evaluate("window.originalForm = document.forms[0]")
        capture("initial")
        page.get_by_role("button", name="Show departure").click()
        assert page.url == origin + "/board"  # Native 'required' validation.
        for code, destination, platform in [("1A23", "Bath via Bristol at 10:20", 4), ("1B07", "Taunton at 10:25", 1)]:
            radio = page.get_by_role("radio", name=re.compile(code))
            radio.check()
            submit(code)
            assert radio.is_checked()
            assert page.get_by_role("status").is_visible() and destination in output.inner_text()
            assert f"Platform {platform}" in output.inner_text()
            capture(code)
            bookmark = context.new_page()
            assert bookmark.goto(page.url).status == 200
            assert bookmark.get_by_role("status").inner_text() == output.inner_text()
            assert bookmark.get_by_role("radio", name=re.compile(code)).is_checked()
            bookmark.close()

        page.set_viewport_size({"width": 375, "height": 812})
        page.get_by_role("radio", name=re.compile("1A23")).focus()
        page.keyboard.press("Space")
        page.keyboard.press("Tab")
        assert page.get_by_role("button", name="Show departure").evaluate("el => el === document.activeElement")
        submit("1A23", key=True)
        assert "Platform 4" in page.get_by_role("status").inner_text()
        capture("mobile")
        bad = '<img src=x onerror="bad()"> & Côte'
        if enabled:
            exercise_updates(page, origin, documents, bad)
        assert page.goto(origin + "/board?service=" + quote(bad, safe="")).status == 404
        assert bad in page.get_by_role("status").inner_text() and page.locator("img").count() == 0
        assert page.goto(origin + "/board?service=%00").status == 400
        assert "Choose one service" in page.get_by_role("status").inner_text()
        assert page.goto(origin + "/board?service=1A23&service=1B07").status == 400
        assert page.get_by_role("status").is_visible()
        assert not page.locator(":checked").count()
        assert page.goto(origin + "/board").status == 200
        assert not page.get_by_role("status").is_visible()
        assert not errors, errors
        print("PASS", label, "GET selections, bookmark, mobile keyboard, error pages and escaping", flush=True)
    finally:
        context.close()


def exercise_updates(page, origin, documents, bad):
    button = page.get_by_role("button", name="Show departure")
    first, second = page.get_by_role("radio").all()
    output = page.get_by_role("status")
    # Check the live region as exposed by Chromium to assistive technology.
    session = page.context.new_cdp_session(page)
    nodes = session.send("Accessibility.getFullAXTree")["nodes"]
    session.detach()
    status, = [node for node in nodes if node["role"]["value"] == "status"]
    props = {prop["name"]: prop["value"].get("value") for prop in status["properties"]}
    assert props["live"] == "polite" and props["atomic"] is True
    before = len(documents)
    # Hold one genuine response until the newer request has updated the output.
    pending = []
    url = origin + "/departure?service=1A23"
    page.route(url, lambda route: pending.append(route), times=1)
    first.check()
    with page.expect_request(url):
        button.click()
    expect(output).to_have_attribute("aria-busy", "true")
    second.check()
    button.click()
    expect(output).to_contain_text("Platform 1")
    route, = pending
    response = route.fetch()
    assert response.json()["platform"] == "Platform 4"
    with page.expect_response(url) as stale:
        route.fulfill(response=response)
    stale.value.finished()
    page.evaluate("new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))")
    assert "Platform 1" in output.inner_text() and page.url.endswith("service=1B07")
    expect(button).to_be_focused()

    # A stale choice can disappear from the timetable between the two requests.
    first.evaluate("(radio, code) => radio.value = code", bad)
    first.check()
    with page.expect_response("**/departure?*") as missing:
        button.click()
    assert missing.value.status == 404
    expect(output).to_contain_text(bad)
    assert not page.locator("img").count() and "Platform" not in output.inner_text()
    first.evaluate("radio => radio.value = '1A23'")
    button.click()
    expect(output).to_contain_text("Platform 4")
    assert output.get_attribute("data-gb-error") is None

    page.route("**/departure?*", lambda route: route.abort("failed"), times=1)
    second.check()
    button.click()
    expect(output).to_contain_text("full page")
    expect(button).to_be_focused()
    assert len(documents) == before and "Platform 4" not in output.inner_text()
    with page.expect_navigation():
        button.click()
    assert page.url.endswith("service=1B07") and "Platform 1" in output.inner_text()

    page.route(origin + SCRIPT, lambda route: route.abort("failed"), times=1)
    page.goto(origin + "/board")
    first.check()
    with page.expect_navigation():
        button.click()
    assert page.url.endswith("service=1A23") and "Platform 4" in output.inner_text()
    print("PASS latest reply wins, literal errors, retry and missing-script fallback", flush=True)


def packing_list(browser, origin, enabled):
    # A different GET form, repeated fields and a simple output use the same script.
    context = browser.new_context(java_script_enabled=enabled)
    try:
        page = context.new_page()
        page.set_default_timeout(10000)
        documents = []
        page.on("request", lambda request: documents.append(request.url) if request.resource_type == "document" else None)
        page.goto(origin + "/packing")
        output = page.get_by_role("status")
        expect(output).to_have_text("0 of 3 items packed")
        page.get_by_label("Water bottle").check()
        page.get_by_label("Raincoat").check()
        page.get_by_role("button", name="Check packing").click()
        expect(output).to_have_text("2 of 3 items packed")
        assert page.url == origin + "/packing?item=Water+bottle&item=Raincoat"
        assert len(documents) == (1 if enabled else 2)
        page.reload()
        expect(output).to_have_text("2 of 3 items packed")
        assert page.locator(":checked").count() == 2
    finally:
        context.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("commands", nargs="+", type=Path)
    parser.add_argument("--screenshots", type=Path)
    args = parser.parse_args()
    if args.screenshots:
        args.screenshots.mkdir(exist_ok=True, parents=True)
    with sync_playwright() as pw, TemporaryDirectory(prefix="GeoBasic board ") as tmp:
        browser = pw.chromium.launch()
        print("Chromium", browser.version, "JavaScript off and on", flush=True)
        blobs = {"board": [], "packing": []}
        shutil.copyfile(EXAMPLES / "packing-list.xml", Path(tmp) / "packing-list.xml")
        for runtime in args.commands:
            runtime = runtime.resolve(strict=True)
            for compiled in (False, True):
                program = board_app(Path(tmp), runtime, compiled)
                if compiled:
                    blobs["board"].append(program.read_bytes())
                with run_host(runtime, program) as origin:
                    for enabled in (False, True):
                        exercise(browser, origin, args.screenshots, runtime.stem + "-" + program.suffix[1:], enabled)
                other = stage(Path(tmp), EXAMPLES / "packing-list.bas", runtime, compiled)
                if compiled:
                    blobs["packing"].append(other.read_bytes())
                with run_host(runtime, other) as origin:
                    for enabled in (False, True):
                        packing_list(browser, origin, enabled)
                print("PASS packing list, scripting off and on", runtime.name, other.suffix, flush=True)
        browser.close()
        for name, programs in blobs.items():
            if len(programs) > 1:
                assert all(blob == programs[0] for blob in programs), name
                print("PASS identical bytecode", name)


if __name__ == "__main__":
    main()
