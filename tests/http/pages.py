"""Check HTML routing and the departure board against the specified GeoBasic command."""
import argparse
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


def html(origin, path, status=200, token=None):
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
        assert "form-action 'self'" in response.headers["Content-Security-Policy"]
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
        for invalid in ("/wrong", "/page?service=bad"):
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
        assert tag != "script"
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
        empty = Board(html(origin, "/board"))
        assert empty.codes == ["1A23", "1B07"] and not empty.checked
        assert empty.form["method"].lower() == "get" and empty.form["action"] == "/board"
        for code, platform in [("1A23", "4"), ("1B07", "1")]:
            board = Board(html(origin, "/board?service=" + code))
            assert board.checked == [code]
            assert "Platform " + platform in " ".join(board.text)
        expect(origin, "/board", 405, method="POST")
        html(origin, "/board?service=", 400)
        html(origin, "/board?service=1A23&service=1B07", 400)
        for invalid in ("%00", "%1F", "%EF%BF%BE", "%EF%BF%BF"):
            html(origin, "/board?service=" + invalid, 400)
        Board(html(origin, "/board?service=%3Cscript%3E", 404))
        assert not Board(html(origin, "/board")).checked
        # Data lives beside the application and is read afresh for every request.
        change = program.parent / "change.xml"
        change.write_text(change.read_text(encoding="utf-8").replace(">4<", ">7<"), encoding="utf-8")
        assert "Platform 7" in " ".join(Board(html(origin, "/board?service=1A23")).text)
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
