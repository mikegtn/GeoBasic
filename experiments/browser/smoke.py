"""Smoke-test the fixed, local .NET worker in an isolated browser context."""
from contextlib import ExitStack
import argparse
import functools
import json
import http.server
from pathlib import Path
import threading
from playwright.sync_api import sync_playwright

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("root", type=Path)
parser.add_argument("browsers", nargs="+")
parser.add_argument("--gzip", action="store_true")
parser.add_argument("--review", action="store_true", help="compare an interactive form with the desktop event loop")
parser.add_argument("--capture", type=Path, help="save the adjusted review in Chrome")
args = parser.parse_args()
if args.capture and not args.review:
    parser.error("--capture requires --review")
if args.review:
    import review_check
    frames = review_check.desktop()
compressed = args.gzip
root = args.root.resolve()
assert (root / "index.html").is_file()
downloaded = []


class Handler(http.server.SimpleHTTPRequestHandler):
    def send_head(self):
        # Preserve the original MIME type for streamed WebAssembly compilation.
        path = Path(self.translate_path(self.path))
        encoded = Path(str(path) + ".gz")
        if (compressed and "gzip" in self.headers.get("Accept-Encoding", "")
                and path.is_file() and encoded.is_file()):
            body = encoded.open("rb")
            self.send_response(200)
            self.send_header("Content-Type", self.guess_type(str(path)))
            self.send_header("Content-Encoding", "gzip")
            self.send_header("Content-Length", str(encoded.stat().st_size))
            self.send_header("Vary", "Accept-Encoding")
            self.end_headers()
            return body
        return super().send_head()

    def copyfile(self, source, outputfile):
        super().copyfile(source, outputfile)
        downloaded.append((Path(source.name).relative_to(root).as_posix(), source.tell()))
    def log_message(self, *args):
        pass
    def end_headers(self):
        self.send_header('Cache-Control', 'no-store')
        super().end_headers()
    def do_GET(self):
        if self.path == '/favicon.ico':
            self.send_response(204)
            self.end_headers()
        else:
            super().do_GET()

handler = functools.partial(Handler, directory=str(root))
with http.server.ThreadingHTTPServer(("127.0.0.1", 0), handler) as server, sync_playwright() as p, ExitStack() as cleanup:
    threading.Thread(target=server.serve_forever, daemon=True).start()
    cleanup.callback(server.shutdown)
    url = f"http://127.0.0.1:{server.server_port}/"
    for name in args.browsers:
        browser = p.firefox.launch() if name == "firefox" else p.chromium.launch(channel=name)
        print(name, browser.version, "gzip" if compressed else "identity", flush=True)
        ctx = browser.new_context()
        page = ctx.new_page()
        page.on("console", lambda m: print(m.type, m.text[:380]) if m.type == "error" else None)
        page.on("pageerror", lambda exc: print("Page error", str(exc)[:300]))
        requests = []
        page.on("request", lambda r: requests.append(r.url))
        downloaded.clear()
        page.goto(url)
        def run():
            page.locator("#run").click()
            page.wait_for_function("!document.querySelector('#run').disabled", timeout=65000)
            status = page.locator("#status").inner_text()
            print(status, page.locator("#output").inner_text().strip(), flush=True)
            assert status.startswith("PASS"), status
        for _ in range(5):
            run()
            if _ == 0:
                totals = {}
                for path, length in downloaded:
                    totals[path] = totals.get(path, 0) + length
                print("First load response body bytes", sum(totals.values()), flush=True)
                print("First response bytes by file", json.dumps(totals, sort_keys=True), flush=True)
            if _ < 4:
                page.reload()
        n = len(requests)
        assert all(u.startswith(url) for u in requests)
        files = len(downloaded)
        ctx.set_offline(True)
        for _ in range(10):
            run()
        for fixture in ("closure", "amounts", "review", "areas", "fault", "corrupt", "hosts", "probe"):
            page.locator("#fixture").select_option(fixture)
            run()
            run()
        assert len(requests) == n, requests[n:]
        assert len(downloaded) == files
        print("offline repeats made no requests")
        ctx.set_offline(False)
        page.reload()
        # The controls arrive asynchronously. Start and cancel in the same task
        # once Run is enabled, before a fresh worker can signal readiness.
        page.wait_for_function("!document.querySelector('#run').disabled")
        page.evaluate("() => {document.querySelector('#run').click(); document.querySelector('#stop').click()}")
        assert "terminated" in page.locator("#status").inner_text()
        run()
        # Wait for a message from Print inside the BASIC loop before testing Stop.
        for manual in (True, False):
            page.locator("#fixture").select_option("loop")
            page.locator("#run").click()
            page.wait_for_function("document.querySelector('#status').textContent === 'Loop active'", timeout=6000)
            if manual:
                page.locator("#stop").click()
                assert "terminated" in page.locator("#status").inner_text()
            else:
                page.wait_for_function("!document.querySelector('#run').disabled", timeout=8000)
                assert "Execution exceeded" in page.locator("#status").inner_text()
            print(page.locator("#status").inner_text(), flush=True)
            page.locator("#fixture").select_option("probe")
            run()
        ctx.close()
        if args.review:
            review_check.check_form(browser, name, url, frames, downloaded, args.capture)
        browser.close()
        print("PASS browser smoke", name, flush=True)
