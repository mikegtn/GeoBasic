"""Check HTML routing and the departure board against the specified GeoBasic command."""
import argparse
import base64
import hashlib
from html.parser import HTMLParser
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory
from urllib.error import HTTPError
from urllib.request import Request, urlopen

from smoke import TestIssuer, cli, expect, host_environment, run_host

HERE = Path(__file__).resolve().parent
EXAMPLES = HERE.parents[1] / "examples"
SCRIPT = "/_geobasic/updates.js"


def html(origin, path, status=200, token=None, integrity=None):
    headers = {"Authorization": "Bearer " + token} if token else {}
    try:
        response = urlopen(Request(origin + path, headers=headers), timeout=15)
    except HTTPError as error:
        response = error
    with response:
        page = response.read().decode("utf-8")
        assert response.status == status, (path, status, response.status, page[:300])
        assert response.headers["Content-Type"].lower() == "text/html; charset=utf-8"
        assert response.headers["X-Content-Type-Options"] == "nosniff"
        policy = response.headers["Content-Security-Policy"]
        assert "form-action 'self'" in policy
        if integrity:
            assert f"script-src '{integrity}'" in policy and "connect-src 'self'" in policy
            assert page.count("<script ") == 1 and f'integrity="{integrity}"' in page
        else:
            assert "<script " not in page and "script-src" not in policy and "connect-src" not in policy
        assert page.startswith("<!doctype html>") and page.endswith("</html>")
        return page


def check_routes(runtime, program):
    with TestIssuer().serve() as issuer, run_host(runtime, program, issuer) as origin:
        page = html(origin, "/page?%73ervice=Bristol+Temple&service=&service=Cwmbr%C3%A2n%2B%26&Service=other")
        assert "|Bristol Temple||Cwmbrân+&amp;</p>" in page, page
        expect(origin, "/page", 400, body={"error": "Missing service."})
        expect(origin, "/page", 405, method="POST")
        expect(origin, "/json?service=A", 200, body="<p>JSON</p>")
        expect(origin, "/private?service=A", 401)
        expect(origin, "/private?service=A", 403, token=issuer.token(scope="other"))
        assert "user-123|A</p>" in html(origin, "/private?service=A", token=issuer.token())
        for invalid in ("/wrong", "/wrong-updates", "/page?service=bad", "/page?service=incomplete"):
            expect(origin, invalid, 502, body={"error": "The GeoBasic handler did not produce a valid response."})
        assert "|new</p>" in html(origin, "/page?service=new")
    print("PASS HTML opt-in, decoded queries, JSON errors, authentication and invalid response recovery")


def stage(work, source, runtime, compiled):
    target = work / source.name
    shutil.copyfile(source, target)
    if not compiled:
        return target
    output = target.with_suffix(".blc")
    subprocess.run([*cli(runtime), "compile", target, output], check=True, env=host_environment(target), timeout=90)
    target.unlink()
    return output


def board_app(work, runtime, compiled):
    for name in ("departure-board.xml", "board.xml", "change.xml"):
        shutil.copyfile(EXAMPLES / name, work / name)
    return stage(work, EXAMPLES / "departure-board.bas", runtime, compiled)


class Board(HTMLParser):
    def __init__(self, markup):
        super().__init__()
        self.codes = []
        self.checked = []
        self.text = []
        self.form = None
        self.feed(markup)
        self.close()

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "script":
            assert attrs["src"] == SCRIPT and "defer" in attrs
        if tag == "form":
            self.form = attrs
        if tag == "input" and attrs.get("name") == "service":
            self.codes.append(attrs["value"])
            if "checked" in attrs:
                self.checked.append(attrs["value"])

    def handle_data(self, data):
        self.text.extend(data.split())


def check_board(runtime, program):
    with run_host(runtime, program) as origin:
        expect(origin, "/departure?service=1A23", 200,
               body={"text": "Bath via Bristol at 10:20", "platform": "Platform 4"})
        with urlopen(origin + SCRIPT, timeout=10) as response:
            assert response.headers.get_content_type() == "text/javascript"
            assert response.headers["X-Content-Type-Options"] == "nosniff"
            script = response.read()
            assert script == (HERE.parents[1] / "src/GeoBasic.Cli/Http/updates.js").read_bytes()
            digest = "sha256-" + base64.b64encode(hashlib.sha256(script).digest()).decode()
        expect(origin, SCRIPT, 405, method="POST")
        expect(origin, "/_geobasic/board.xml", 404)
        expect(origin, "/departure", 400, body={"error": "Choose one service to see its departure."})
        expect(origin, "/departure?service=1A23&service=1B07", 400)
        expect(origin, "/departure?service=missing", 404,
               body={"error": "No departure found for “missing”. Choose a service below."})
        expect(origin, "/departure?%73ervice=1%4207", 200,
               body={"text": "Taunton at 10:25", "platform": "Platform 1"})
        expect(origin, "/departure", 405, method="POST")

        def board_page(path, status=200):
            return html(origin, path, status, integrity=digest)

        empty = Board(board_page("/board"))
        assert empty.codes == ["1A23", "1B07"] and not empty.checked
        assert empty.form["method"].lower() == "get" and empty.form["action"] == "/board"
        assert empty.form["data-gb-get"] == "/departure" and empty.form["data-gb-target"] == "departure"
        for code, platform in [("1A23", "4"), ("1B07", "1")]:
            board = Board(board_page("/board?service=" + code))
            assert board.checked == [code]
            assert "Platform " + platform in " ".join(board.text)
        expect(origin, "/board", 405, method="POST")
        board_page("/board?service=", 400)
        board_page("/board?service=1A23&service=1B07", 400)
        for invalid in ("%00", "%1F", "%EF%BF%BE", "%EF%BF%BF"):
            board_page("/board?service=" + invalid, 400)
        Board(board_page("/board?service=%3Cscript%3E", 404))
        assert not Board(board_page("/board")).checked
        # Data lives beside the application and is read afresh for every request.
        change = program.parent / "change.xml"
        change.write_text(change.read_text(encoding="utf-8").replace(">4<", ">7<"), encoding="utf-8")
        assert "Platform 7" in " ".join(Board(board_page("/board?service=1A23")).text)
        expect(origin, "/departure?service=1A23", 200,
               body={"text": "Bath via Bristol at 10:20", "platform": "Platform 7"})
    print("PASS departure board GET, choices, errors, isolation and XML refresh")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", type=Path, required=True)
    parser.add_argument("--compiled", action="store_true")
    options = parser.parse_args()
    command = options.runtime.resolve(strict=True)
    with TemporaryDirectory(prefix="GeoBasic pages ") as directory:
        folder = Path(directory)
        check_routes(command, stage(folder, HERE / "pages.bas", command, options.compiled))
        check_board(command, board_app(folder, command, options.compiled))
