"""Run a real, script-free browser against the source and linked departure board."""
import argparse
from pathlib import Path
import re
from tempfile import TemporaryDirectory
from urllib.parse import quote

from playwright.sync_api import sync_playwright

from pages import board_app
from smoke import run_host


def exercise(browser, origin, screenshots, label):
    context = browser.new_context(java_script_enabled=False, viewport={"width": 1280, "height": 860})
    try:
        page = context.new_page()
        page.set_default_timeout(15000)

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
        assert page.locator("script").count() == 0
        capture("initial")
        page.get_by_role("button", name="Show departure").click()
        assert page.url == origin + "/board"  # Native 'required' validation.
        for code, destination, platform in [("1A23", "Bath via Bristol at 10:20", 4), ("1B07", "Taunton at 10:25", 1)]:
            radio = page.get_by_role("radio", name=re.compile(code))
            radio.check()
            with page.expect_navigation() as navigation:
                page.get_by_role("button", name="Show departure").click()
            result = navigation.value
            assert result.status == 200 and result.request.method == "GET"
            assert page.url == origin + "/board?service=" + code
            assert radio.is_checked()
            output = page.get_by_role("status")
            assert output.is_visible() and destination in output.inner_text()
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
        with page.expect_navigation():
            page.keyboard.press("Enter")
        assert "Platform 4" in page.get_by_role("status").inner_text()
        capture("mobile")
        bad = '<img src=x onerror="bad()"> & Côte'
        assert page.goto(origin + "/board?service=" + quote(bad, safe="")).status == 404
        assert bad in page.get_by_role("status").inner_text() and page.locator("img").count() == 0
        assert page.goto(origin + "/board?service=%00").status == 400
        assert "Choose one service" in page.get_by_role("status").inner_text()
        assert page.goto(origin + "/board?service=1A23&service=1B07").status == 400
        assert page.get_by_role("status").is_visible()
        assert not page.locator(":checked").count()
        assert page.goto(origin + "/board").status == 200
        assert not page.get_by_role("status").is_visible()
        print("PASS", label, "GET selections, bookmark, mobile keyboard, error pages and escaping", flush=True)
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
        print("Chromium", browser.version, "JavaScript disabled", flush=True)
        blobs = []
        for runtime in args.commands:
            runtime = runtime.resolve(strict=True)
            for compiled in (False, True):
                program = board_app(Path(tmp), runtime, compiled)
                if compiled:
                    blobs.append(program.read_bytes())
                with run_host(runtime, program) as origin:
                    exercise(browser, origin, args.screenshots, runtime.stem + "-" + program.suffix[1:])
        browser.close()
        if len(blobs) > 1:
            assert all(blob == blobs[0] for blob in blobs)
            print("PASS identical compiled departure board bytecode")


if __name__ == "__main__":
    main()
