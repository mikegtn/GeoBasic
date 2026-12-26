"""Protocol smoke tests for the real GeoBasic debug adapter.

Run against the Debug or Release CLI DLL after building the solution.
Requires Python 3; the tests use only the standard library.
"""
import argparse
import json
from pathlib import Path
import queue
import subprocess
import tempfile
import threading
import time


class Client:
    def __init__(self, runtime, directory):
        self.process = subprocess.Popen(
            [*runtime, "debug-adapter"],
            cwd=directory,
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        )
        self.items = queue.Queue()
        self.pending = []
        self.sequence = 0
        self.reader = threading.Thread(target=self.read_packets, daemon=True)
        self.reader.start()

    def read_packets(self):
        stream = self.process.stdout
        try:
            while True:
                line = stream.readline()
                if not line:
                    self.items.put(None)
                    return
                headers = {}
                while line not in (b"\r\n", b"\n", b""):
                    name, value = line.decode("ascii").split(":", 1)
                    headers[name.lower()] = value.strip()
                    line = stream.readline()
                length = int(headers["content-length"])
                body = stream.read(length)
                if len(body) != length:
                    raise EOFError("Incomplete DAP response")
                self.items.put(json.loads(body.decode("utf-8")))
        except Exception as error:
            self.items.put(error)

    def wait(self, predicate, timeout=10):
        deadline = time.monotonic() + timeout
        while True:
            for index, message in enumerate(self.pending):
                if predicate(message):
                    return self.pending.pop(index)
            try:
                message = self.items.get(timeout=max(0, deadline - time.monotonic()))
            except queue.Empty:
                raise AssertionError(f"DAP timed out; pending messages: {self.pending}") from None
            if message is None or isinstance(message, Exception):
                raise AssertionError(f"Debug adapter exited or sent invalid data: {message}")
            self.pending.append(message)

    def request(self, command, args=None, success=True):
        self.sequence += 1
        sequence = self.sequence
        message = {"seq": sequence, "type": "request", "command": command}
        if args is not None:
            message["arguments"] = args
        body = json.dumps(message).encode("utf-8")
        self.process.stdin.write(f"Content-Length: {len(body)}\r\n\r\n".encode("ascii") + body)
        self.process.stdin.flush()
        response = self.wait(
            lambda value: value.get("type") == "response" and value.get("request_seq") == sequence
        )
        assert response.get("success") == success, (command, response)
        return response.get("body", {})

    def event(self, name):
        return self.wait(lambda value: value.get("type") == "event" and value.get("event") == name).get("body", {})

    def launch(self, program, *, stop_on_entry=False, input_lines=None, arguments=None):
        self.request("initialize", {
            "adapterID": "geobasic", "clientID": "protocol-test",
            "linesStartAt1": True, "columnsStartAt1": True,
            "pathFormat": "path", "supportsVariableType": True, "supportsVariablePaging": True,
        })
        args = {
            "program": str(program), "cwd": str(program.parent),
            "stopOnEntry": stop_on_entry,
        }
        if input_lines is not None:
            args["input"] = input_lines
        if arguments is not None:
            args["args"] = arguments
        self.request("launch", args)
        self.event("initialized")

    def breakpoints(self, path, lines):
        return self.request("setBreakpoints", {
            "source": {"path": str(path)},
            "breakpoints": [{"line": line} for line in lines],
        })["breakpoints"]

    def stack(self, thread_id=1):
        return self.request("stackTrace", {"threadId": thread_id, "startFrame": 0, "levels": 20})["stackFrames"]

    def variables(self, frame):
        scopes = self.request("scopes", {"frameId": frame["id"]})["scopes"]
        values = []
        for scope in scopes:
            values.extend(self.request("variables", {"variablesReference": scope["variablesReference"]})["variables"])
        return {variable["name"].lower(): variable for variable in values}

    def resume(self, command="continue", thread_id=1, single_thread=False):
        self.request(command, {"threadId": thread_id, "singleThread": single_thread})

    def completed(self, expected_code=0):
        assert self.event("exited")["exitCode"] == expected_code
        self.event("terminated")
        return "".join(
            item.get("body", {}).get("output", "")
            for item in self.pending
            if item.get("type") == "event" and item.get("event") == "output"
        ).replace("\r\n", "\n")

    def close(self):
        if self.process.poll() is None:
            try:
                self.request("disconnect", {"terminateDebuggee": True})
                self.process.wait(timeout=5)
            except (AssertionError, BrokenPipeError, subprocess.TimeoutExpired):
                self.process.kill()
                self.process.wait(timeout=5)
        self.process.stdin.close()
        self.process.stdout.close()
        self.process.stderr.close()


def write(directory, name, source):
    path = directory / name
    path.write_text(source, encoding="utf-8")
    return path


def compile_file(runtime, source, target):
    subprocess.run(
        [*runtime, "compile", str(source), str(target)],
        check=True, capture_output=True, timeout=20,
    )


def source_stepping(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        breakpoint = adapter.breakpoints(source, [7])[0]
        assert breakpoint["verified"], breakpoint
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["reason"] == "breakpoint", stop
        frames = adapter.stack()
        assert frames[0]["line"] == 7, frames
        variables = adapter.variables(frames[0])
        assert "values" in variables and "total" not in variables, variables
        contents = adapter.request("variables", {"variablesReference": variables["values"]["variablesReference"],
                                                   "start": 0, "count": 2})["variables"]
        assert len(contents) == 2 and contents[0]["value"] == "3", contents

        adapter.resume("stepIn")
        adapter.event("stopped")
        frames = adapter.stack()
        assert len(frames) >= 2 and "multiply" in frames[0]["name"].lower(), frames
        assert frames[0]["line"] == 2
        assert adapter.variables(frames[0])["n"]["value"] == "3"
        adapter.resume("next")
        adapter.event("stopped")
        frames = adapter.stack()
        assert frames[0]["line"] == 3, frames
        assert adapter.variables(frames[0])["result"]["value"] == "6"
        adapter.resume("stepOut")
        adapter.event("stopped")
        frames = adapter.stack()
        assert frames[0]["line"] == 8, frames
        result = adapter.request("evaluate", {"expression": "total", "frameId": frames[0]["id"], "context": "watch"})
        assert result["result"] == "6", result
        adapter.resume()
        assert "6\n" in adapter.completed()
    finally:
        adapter.close()


def compiled_module(runtime, directory):
    source = write(directory, "Helpers.bas", """Module Helpers
    Function Twice(n As Integer) As Integer
        Return n * 2
    End Function
End Module
""")
    compile_file(runtime, source, directory / "Helpers.blc")
    main = write(directory, "main.bas", "Import Helpers\nPrint Helpers.Twice(4)\n")
    adapter = Client(runtime, directory)
    try:
        adapter.launch(main)
        assert adapter.breakpoints(source, [3])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert Path(frame["source"]["path"]).resolve() == source.resolve(), frame
        assert frame["line"] == 3, frame
        assert adapter.variables(frame)["n"]["value"] == "4"
        adapter.resume()
        assert "8\n" in adapter.completed()
    finally:
        adapter.close()


def object_inspection(runtime, directory):
    source = write(directory, "objects.bas", """Class Counter
    Private count As Integer
    Public Sub Increment(amount As Integer)
        Me.count = Me.count + amount
    End Sub
End Class
Dim visits = New Counter()
visits.Increment(5)
Print "done"
""")
    adapter = Client(runtime, directory)
    try:
        adapter.launch(source)
        assert adapter.breakpoints(source, [4])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert "increment" in frame["name"].lower(), frame
        variables = adapter.variables(frame)
        assert variables["amount"]["value"] == "5", variables
        assert "me" in variables, variables
        fields = adapter.request("variables", {
            "variablesReference": variables["me"]["variablesReference"]
        })["variables"]
        assert any(field["name"].lower() == "count" and field["value"] == "0" for field in fields), fields
        value = adapter.request("evaluate", {"expression": "Me.count", "frameId": frame["id"], "context": "watch"})
        assert value["result"] == "0", value
        adapter.resume()
        assert "done\n" in adapter.completed()
    finally:
        adapter.close()


def input_program(runtime, directory):
    source = write(directory, "input.bas", "Dim name = ReadLine()\nPrint name.UCase()\n")
    adapter = Client(runtime, directory)
    try:
        adapter.launch(source, input_lines=["Glastonbury"])
        adapter.request("configurationDone")
        assert "GLASTONBURY\n" in adapter.completed()
    finally:
        adapter.close()


def command_program(runtime, directory):
    source = write(directory, "command.bas", """For Each value In Arguments()
    Print "[" & value & "]"
Next value
SetExitCode(Arguments().Length)
""")
    for given in (["Bath Spa", "", "--help"], None):
        adapter = Client(runtime, directory)
        try:
            adapter.launch(source, arguments=given)
            adapter.request("configurationDone")
            output = adapter.completed(expected_code=len(given or []))
            assert output == "".join(f"[{value}]\n" for value in given or []), output
        finally:
            adapter.close()


def pause_and_terminate(runtime, directory):
    source = write(directory, "loop.bas", "Dim n = 0\nWhile True\n    n = n + 1\nEnd While\n")
    adapter = Client(runtime, directory)
    try:
        adapter.launch(source, stop_on_entry=True)
        adapter.request("configurationDone")
        adapter.event("stopped")
        adapter.resume()
        adapter.request("pause", {"threadId": 1})
        assert adapter.event("stopped")["reason"] == "pause"
        adapter.request("terminate")
        adapter.event("terminated")
    finally:
        adapter.close()


def caught_exception(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        adapter.request("setExceptionBreakpoints", {"filters": ["all"]})
        verified = adapter.breakpoints(source, [6, 8])
        assert all(item["verified"] for item in verified), verified
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["reason"] == "exception", stop
        stack = adapter.stack()
        assert stack[0]["line"] == 2 and len(stack) == 2, stack
        info = adapter.request("exceptionInfo", {"threadId": 1})
        assert info["description"] == "broken" and info["breakMode"] == "always", info
        adapter.resume()
        stop = adapter.event("stopped")
        assert stop["reason"] == "breakpoint", stop
        frame = adapter.stack()[0]
        assert frame["line"] == 6, frame
        variables = adapter.variables(frame)
        assert variables["err"]["type"] == "Exception", variables
        value = adapter.request("evaluate", {"expression": "err.Message", "frameId": frame["id"], "context": "watch"})
        assert value["result"] == "broken", value
        adapter.resume()
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 8, frame
        assert "err" not in adapter.variables(frame)
        adapter.resume()
        assert "broken\ncleanup\nfinished\n" in adapter.completed()
    finally:
        adapter.close()


def uncaught_exception(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        adapter.request("setExceptionBreakpoints", {"filters": ["uncaught"]})
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["reason"] == "exception", stop
        assert adapter.stack()[0]["line"] == 5, "Uncaught filter should stop on rethrow"
        info = adapter.request("exceptionInfo", {"threadId": 1})
        assert info["description"] == "initial" and info["breakMode"] == "unhandled", info
        adapter.resume()
        output = adapter.completed(expected_code=1)
        assert "cleaned\n" in output and ":3:" in output and "initial" in output, output
    finally:
        adapter.close()


def runtime_exception(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        adapter.request("setExceptionBreakpoints", {"filters": ["all"]})
        adapter.request("configurationDone")
        event = adapter.event("stopped")
        assert event["reason"] == "exception", event
        stack = adapter.stack()
        assert stack[0]["line"] == 3 and len(stack) == 2, stack
        info = adapter.request("exceptionInfo", {"threadId": 1})
        assert "out of bounds" in info["description"], info
        assert info["breakMode"] == "always", info
        adapter.resume()
        assert "recovered\n" in adapter.completed()
    finally:
        adapter.close()


def collection_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [7])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        variables = adapter.variables(frame)
        assert variables["items"]["type"] == "List(Of Integer)", variables
        assert variables["lookup"]["type"] == "Dictionary(Of String,Integer)", variables
        assert variables["count"]["type"] == "Integer?" and variables["count"]["value"] == "Nothing", variables
        members = adapter.request("variables", {"variablesReference": variables["items"]["variablesReference"]})["variables"]
        assert members[0]["value"] == "42", members
        entries = adapter.request("variables", {"variablesReference": variables["lookup"]["variablesReference"]})["variables"]
        fields = adapter.request("variables", {"variablesReference": entries[0]["variablesReference"]})["variables"]
        assert {field["name"]: field["value"] for field in fields} == {"Key": "Bath", "Value": "42"}, fields
        adapter.resume()
        assert "42\n" in adapter.completed()
    finally:
        adapter.close()


def transaction_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [7, 10, 14]))
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 7, frame
        variables = adapter.variables(frame)
        assert variables["amount"]["value"] == "2" and variables["provisional"]["value"] == "2", variables
        assert not any(item.get("event") == "output" and "discard" in item.get("body", {}).get("output", "")
                       for item in adapter.pending)
        adapter.resume()
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 10, frame
        variables = adapter.variables(frame)
        assert variables["amount"]["value"] == "1" and "provisional" not in variables, variables
        adapter.resume()
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 14, frame
        assert not any(item.get("event") == "output" and "committed" in item.get("body", {}).get("output", "")
                       for item in adapter.pending)
        adapter.resume()
        output = adapter.completed()
        assert "1\ncommitted\n3\n" in output and "discard" not in output, output
    finally:
        adapter.close()


def transaction_termination(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [3])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        assert adapter.stack()[0]["line"] == 3
        adapter.request("terminate")
        adapter.event("terminated")
        output = "".join(item.get("body", {}).get("output", "")
                         for item in adapter.pending if item.get("event") == "output")
        assert "uncommitted" not in output, output
    finally:
        adapter.close()


def database_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [18, 27, 32, 35]))
        adapter.request("configurationDone")
        assert adapter.event("stopped")["reason"] == "breakpoint"
        frame = adapter.stack()[0]
        assert frame["line"] == 18 and "provisional" not in adapter.variables(frame), frame

        adapter.resume("next")
        assert adapter.event("stopped")["reason"] == "step"
        frame = adapter.stack()[0]
        assert frame["line"] == 19, frame
        variables = adapter.variables(frame)
        assert variables["provisional"]["type"] == "Station[]", variables
        rows = adapter.request("variables", {
            "variablesReference": variables["provisional"]["variablesReference"]
        })["variables"]
        assert len(rows) == 1 and rows[0]["type"] == "Station", rows
        fields = {field["name"].lower(): field for field in adapter.request("variables", {
            "variablesReference": rows[0]["variablesReference"]
        })["variables"]}
        assert fields["code"]["value"] == "BRI", fields
        assert fields["label"]["type"] == "String?" and fields["label"]["value"] == "Nothing", fields
        watch = adapter.request("evaluate", {"expression": "provisional[0].Label", "frameId": frame["id"]})
        assert watch["type"] == "String?" and watch["result"] == "Nothing", watch

        adapter.resume("next")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 20, frame
        label = adapter.variables(frame)["label"]
        assert label["type"] == "String?" and label["value"] == "Nothing", label

        adapter.resume()
        assert adapter.event("stopped")["reason"] == "breakpoint"
        frame = adapter.stack()[0]
        assert frame["line"] == 27, frame
        variables = adapter.variables(frame)
        assert "provisional" not in variables and "label" not in variables, variables
        assert variables["afterrollback"]["type"] == "Station[]", variables
        assert variables["afterrollback"]["value"] == "Station[0]", variables

        adapter.resume()
        assert adapter.event("stopped")["reason"] == "breakpoint"
        frame = adapter.stack()[0]
        assert frame["line"] == 32, frame
        assert not any(item.get("event") == "output" and "committed" in item.get("body", {}).get("output", "")
                       for item in adapter.pending)

        adapter.resume()
        assert adapter.event("stopped")["reason"] == "breakpoint"
        frame = adapter.stack()[0]
        assert frame["line"] == 35, frame
        variables = adapter.variables(frame)
        assert variables["committed"]["type"] == "Station[]" and variables["committed"]["value"] == "Station[1]", variables
        watch = adapter.request("evaluate", {"expression": "committed[0].Code", "frameId": frame["id"]})
        assert watch["result"] == "BTH", watch
        watch = adapter.request("evaluate", {"expression": "committed[0].Label", "frameId": frame["id"]})
        assert watch["type"] == "String?" and watch["result"] == "Bath", watch
        adapter.resume()
        output = adapter.completed()
        assert "aborted\n0\ncommitted\nBTH\nBath\n" in output and "discarded" not in output, output
    finally:
        adapter.close()


def ui_collection_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [7])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        variables = adapter.variables(frame)
        properties = adapter.request("variables", {
            "variablesReference": variables["table"]["variablesReference"],
        })["variables"]
        fields = {field["name"]: field for field in properties}
        assert fields["SelectedIndex"]["value"] == "0", fields
        assert fields["SelectedText"]["value"] == "Bath", fields
        assert fields["Columns"]["type"] == "String[]" and fields["Data"]["type"] == "CsvTable", fields
        rows = adapter.request("variables", {
            "variablesReference": fields["Data"]["variablesReference"],
        })["variables"]
        cells = adapter.request("variables", {"variablesReference": rows[0]["variablesReference"]})["variables"]
        assert [cell["value"] for cell in cells] == ["Bath", "42"], cells
        assert adapter.request("evaluate", {"expression": "table.SelectedIndex", "frameId": frame["id"]})["result"] == "0"
        adapter.resume()
        assert "Bath\nCancel\n" in adapter.completed()
    finally:
        adapter.close()


def web_binary_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [4])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        variables = adapter.variables(frame)
        def fields(name):
            children = adapter.request("variables", {
                "variablesReference": variables[name]["variablesReference"],
            })["variables"]
            return {child["name"]: child for child in children}
        binary = fields("image")
        assert binary["Length"]["value"] == "3", binary
        assert binary["MimeType"]["value"] == "application/octet-stream", binary
        canvas = fields("canvas")
        assert canvas["WebUrl"]["value"] == "https://example.invalid/", canvas
        assert canvas["IsWebPage"]["value"] == "True", canvas
        adapter.resume()
        assert "3\n" in adapter.completed()
    finally:
        adapter.close()


def editable_ui_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [19, 26]))
        adapter.request("configurationDone")
        assert adapter.event("stopped")["reason"] == "breakpoint"
        frame = adapter.stack()[0]
        assert frame["line"] == 19, frame
        variables = adapter.variables(frame)
        assert variables["provisional"]["value"] == "5", variables
        fields = {field["name"]: field for field in adapter.request("variables", {
            "variablesReference": variables["edit"]["variablesReference"],
        })["variables"]}
        assert fields["Kind"]["value"] == "CellEdit" and fields["Text"]["value"] == "5", fields
        assert fields["RowIndex"]["value"] == "0" and fields["ColumnIndex"]["value"] == "1", fields
        assert fields["ColumnName"]["value"] == "Platforms" and fields["OldText"]["value"] == "3", fields
        assert fields["OldValue"]["type"] == "DBValue" and fields["OldValue"]["value"] == "3", fields
        grid = {field["name"]: field for field in adapter.request("variables", {
            "variablesReference": variables["grid"]["variablesReference"],
        })["variables"]}
        assert grid["Editable"]["value"] == "True" and grid["EditableColumns"]["type"] == "String[]", grid
        rows = adapter.request("variables", {"variablesReference": grid["Data"]["variablesReference"]})["variables"]
        cells = adapter.request("variables", {"variablesReference": rows[0]["variablesReference"]})["variables"]
        assert [cell["value"] for cell in cells] == ["1", "3"], cells
        adapter.resume()
        assert adapter.event("stopped")["reason"] == "breakpoint"
        assert adapter.stack()[0]["line"] == 26
        adapter.resume()
        output = adapter.completed()
        assert "rollback\n3\n" in output and "discard" not in output, output
    finally:
        adapter.close()


def foreach_inspection(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [5])[0]["verified"]
        adapter.request("configurationDone")
        for key, value in [("Bath", "2"), ("Bristol", "15")]:
            event = adapter.event("stopped")
            assert event["reason"] == "breakpoint", event
            frame = adapter.stack()[0]
            variables = adapter.variables(frame)
            assert variables["entry"]["type"] == "KeyValuePair(Of String,Integer)", variables
            children = adapter.request("variables", {"variablesReference": variables["entry"]["variablesReference"]})["variables"]
            assert {item["name"]: item["value"] for item in children} == {"Key": key, "Value": value}, children
            assert adapter.request("evaluate", {"expression": "entry.Value", "frameId": frame["id"]})["result"] == value
            adapter.resume()
        assert "2\n15\n" in adapter.completed()
    finally:
        adapter.close()


def generic_method_stepping(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [7])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        adapter.resume("stepIn")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 3 and "echo" in frame["name"].lower(), frame
        values = adapter.variables(frame)
        assert values["value"]["type"] == "Integer" and values["value"]["value"] == "42", values
        adapter.resume("stepOut")
        adapter.event("stopped")
        caller = adapter.stack()[0]
        assert caller["line"] == 8, caller
        assert adapter.variables(caller)["result"]["value"] == "42"
        adapter.resume()
        assert "42\n" in adapter.completed()
    finally:
        adapter.close()


def polymorphic_method_stepping(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [10])[0]["verified"]
        adapter.request("configurationDone")
        adapter.event("stopped")
        adapter.resume("stepIn")
        adapter.event("stopped")
        frame = adapter.stack()[0]
        assert frame["line"] == 6 and "train.echo" in frame["name"].lower(), frame
        values = adapter.variables(frame)
        assert values["value"]["type"] == "Integer" and values["value"]["value"] == "42", values
        adapter.resume("stepOut")
        adapter.event("stopped")
        caller = adapter.stack()[0]
        assert caller["line"] == 11, caller
        assert adapter.variables(caller)["answer"]["value"] == "42"
        adapter.resume()
        assert "42\n" in adapter.completed()
    finally:
        adapter.close()


def async_handler_debugging(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [5])[0]["verified"]
        adapter.request("configurationDone")
        event = adapter.event("stopped")
        assert event["reason"] == "breakpoint", event
        frame = adapter.stack()[0]
        assert "handler" in frame["name"].lower(), frame
        variables = adapter.variables(frame)
        assert variables["value"]["type"] == "Integer?" and variables["value"]["value"] == "42", variables
        adapter.resume()
        output = adapter.completed()
        assert "caller\n" in output and "42\n" in output, output
    finally:
        adapter.close()


def async_terminate(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        adapter.request("configurationDone")
        adapter.wait(lambda item: item.get("type") == "event" and item.get("event") == "output"
                     and "scheduled" in item.get("body", {}).get("output", ""))
        adapter.request("terminate")
        adapter.event("terminated")
    finally:
        adapter.close()


def async_worker_stepping(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [11, 9])[0]["verified"]
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and stop["reason"] == "breakpoint", stop
        assert adapter.stack()[0]["line"] == 11
        adapter.resume("stepIn")
        stop = adapter.event("stopped")
        thread = stop["threadId"]
        assert thread != 1 and stop["reason"] == "step", stop
        threads = adapter.request("threads")["threads"]
        assert set(item["id"] for item in threads) == {1, thread}, threads
        frame = adapter.stack(thread)[0]
        assert frame["line"] == 5 and "sender" in frame["name"].lower(), frame
        adapter.resume("stepIn", thread, single_thread=True)
        stop = adapter.event("stopped")
        assert stop["threadId"] == thread, stop
        frames = adapter.stack(thread)
        assert frames[0]["line"] == 2 and "calculate" in frames[0]["name"].lower(), frames
        assert frames[1]["name"].lower().endswith("sender"), frames
        assert adapter.variables(frames[0])["n"]["value"] == "21"
        adapter.resume("stepOut", thread, single_thread=True)
        stop = adapter.event("stopped")
        assert stop["threadId"] == thread, stop
        frame = adapter.stack(thread)[0]
        assert frame["line"] == 6 and adapter.variables(frame)["result"]["value"] == "42", frame
        adapter.resume("continue", thread)
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and stop["reason"] == "breakpoint", stop
        assert adapter.stack()[0]["line"] == 9
        assert adapter.request("threads")["threads"] == [{"id": 1, "name": "BASIC program"}]
        adapter.resume()
        assert "42\n" in adapter.completed()
    finally:
        adapter.close()


def async_method_breakpoints(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [4, 14]))
        adapter.request("configurationDone")
        events = [adapter.event("stopped"), adapter.event("stopped")]
        assert all(event["reason"] == "breakpoint" for event in events), events
        assert not events[0]["allThreadsStopped"] and events[1]["allThreadsStopped"], events
        thread = next(event["threadId"] for event in events if event["threadId"] != 1)
        main = adapter.stack()[0]
        sender = adapter.stack(thread)[0]
        assert main["line"] == 14 and sender["line"] == 4, (main, sender)
        assert main["id"] != sender["id"]
        assert adapter.variables(main)["marker"]["value"] == "21"
        sender_values = adapter.variables(sender)
        assert sender_values["value"]["value"] == "21" and "me" in sender_values, sender_values
        assert adapter.request("evaluate", {"expression": "Me.Total", "frameId": sender["id"]})["result"] == "0"
        main_scope = adapter.request("scopes", {"frameId": main["id"]})["scopes"][0]["variablesReference"]
        sender_scope = adapter.request("scopes", {"frameId": sender["id"]})["scopes"][0]["variablesReference"]
        assert main_scope != sender_scope
        adapter.resume("next", thread, single_thread=True)
        stop = adapter.event("stopped")
        assert stop["threadId"] == thread and stop["reason"] == "step", stop
        assert adapter.request("variables", {"variablesReference": main_scope})["variables"]
        adapter.request("variables", {"variablesReference": sender_scope}, success=False)
        assert adapter.stack()[0]["id"] == main["id"]
        sender = adapter.stack(thread)[0]
        assert sender["line"] == 5
        assert adapter.request("evaluate", {"expression": "Me.Total", "frameId": sender["id"]})["result"] == "42"
        adapter.resume("continue", thread, single_thread=True)
        adapter.wait(lambda item: item.get("event") == "thread" and
                     item.get("body", {}).get("reason") == "exited" and
                     item.get("body", {}).get("threadId") == thread)
        assert adapter.stack()[0]["id"] == main["id"]
        adapter.resume()
        output = adapter.completed()
        assert "42\n" in output and "21\n" in output, output
    finally:
        adapter.close()


def async_paused_termination(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [2])[0]["verified"]
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        thread = stop["threadId"]
        assert thread != 1 and stop["reason"] == "breakpoint"
        adapter.request("pause", {"threadId": 1})
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and stop["reason"] == "pause", stop
        # The main execution is now waiting on the suspended worker.
        adapter.request("terminate")
        adapter.event("terminated")
    finally:
        adapter.close()


def async_fault_cancels_worker(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [2, 9]))
        adapter.request("configurationDone")
        events = [adapter.event("stopped"), adapter.event("stopped")]
        assert all(event["reason"] == "breakpoint" for event in events), events
        sender = next(event["threadId"] for event in events if event["threadId"] != 1)
        start = time.monotonic()
        adapter.resume("continue", 1, single_thread=True)
        assert "main failed" in adapter.completed(expected_code=1)
        assert time.monotonic() - start < 5, "Cancellation left a suspended sender alive"
        assert any(item.get("event") == "thread" and
                   item.get("body", {}).get("reason") == "exited" and
                   item.get("body", {}).get("threadId") == sender for item in adapter.pending)
    finally:
        adapter.close()


def async_multiple_workers(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [2])[0]["verified"]
        adapter.request("configurationDone")
        events = [adapter.event("stopped"), adapter.event("stopped")]
        assert all(event["reason"] == "breakpoint" for event in events), events
        workers = {event["threadId"] for event in events}
        assert len(workers) == 2 and 1 not in workers, workers
        assert set(item["id"] for item in adapter.request("threads")["threads"]) == {1, *workers}
        frames = [adapter.stack(thread)[0] for thread in workers]
        assert all(frame["line"] == 2 for frame in frames), frames
        assert frames[0]["id"] != frames[1]["id"]
        adapter.request("terminate")
        adapter.event("terminated")
    finally:
        adapter.close()


def wait_worker_stepping(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert all(item["verified"] for item in adapter.breakpoints(source, [9, 6]))
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and adapter.stack()[0]["line"] == 9, stop
        adapter.resume("stepIn")
        stop = adapter.event("stopped")
        sender = stop["threadId"]
        assert sender != 1 and stop["reason"] == "step", stop
        frame = adapter.stack(sender)[0]
        assert frame["line"] == 2 and adapter.variables(frame)["value"]["value"] == "21"
        adapter.resume("next", sender, single_thread=True)
        stop = adapter.event("stopped")
        assert stop["threadId"] == sender, stop
        frame = adapter.stack(sender)[0]
        assert frame["line"] == 3 and adapter.variables(frame)["result"]["value"] == "42"
        adapter.resume("continue", sender)
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and stop["reason"] == "breakpoint", stop
        frame = adapter.stack()[0]
        assert frame["line"] == 6 and adapter.variables(frame)["value"]["value"] == "42"
        adapter.resume("next")
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and adapter.stack()[0]["line"] == 7, stop
        adapter.resume("stepOut")
        stop = adapter.event("stopped")
        assert stop["threadId"] == 1 and adapter.stack()[0]["line"] == 10, stop
        adapter.resume()
        assert "42\ncaller\n" in adapter.completed()
    finally:
        adapter.close()


def wait_timeout_during_breakpoint(runtime, directory, source, program):
    adapter = Client(runtime, directory)
    try:
        adapter.launch(program)
        assert adapter.breakpoints(source, [2])[0]["verified"]
        adapter.request("configurationDone")
        stop = adapter.event("stopped")
        assert stop["threadId"] != 1 and stop["reason"] == "breakpoint", stop
        output = adapter.completed()
        assert "Wait timed out.\nresumed\n" in output and "unexpected handler" not in output, output
    finally:
        adapter.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--runtime", required=True, help="Path to geobasic.exe or geobasic.dll")
    args = parser.parse_args()
    path = Path(args.runtime).resolve()
    runtime = ["dotnet", str(path)] if path.suffix.lower() == ".dll" else [str(path)]
    with tempfile.TemporaryDirectory(prefix="geobasic-dap-") as temporary:
        directory = Path(temporary)
        source = write(directory, "stepping.bas", """Function Multiply(n As Integer) As Integer
    Dim result As Integer = n * 2
    Return result
End Function
Dim values = New Integer[2]
values[0] = 3
Dim total = values[0].Multiply()
Print total
""")
        compiled = directory / "stepping.blc"
        compile_file(runtime, source, compiled)
        source_stepping(runtime, directory, source, source)
        print("PASS source breakpoints, stepping, stack, locals, array children and watch")
        source_stepping(runtime, directory, source, compiled)
        print("PASS compiled program source-level stepping")
        compiled_module(runtime, directory)
        print("PASS breakpoints in an imported compiled module")
        object_inspection(runtime, directory)
        print("PASS method frames and object field inspection")
        input_program(runtime, directory)
        print("PASS configured program input")
        command_program(runtime, directory)
        print("PASS configured program arguments and the program's exit code")
        pause_and_terminate(runtime, directory)
        print("PASS pause and terminate")
        caught = write(directory, "caught.bas", """Sub Fail()
    Throw "broken"
End Sub
Try
    Fail()
Catch err As Exception
    Print err.Message
Finally
    Print "cleanup"
End Try
Print "finished"
""")
        uncaught = write(directory, "uncaught.bas", """Try
    Try
        Throw "initial"
    Catch err
        Throw
    End Try
Finally
    Print "cleaned"
End Try
""")
        fault = write(directory, "fault.bas", """Sub Fail()
    Dim values = New Integer[1]
    Print values[4]
End Sub
Try
    Fail()
Catch err
    Print "recovered"
End Try
""")
        for source, exercise in [(caught, caught_exception), (uncaught, uncaught_exception),
                                 (fault, runtime_exception)]:
            compiled = source.with_suffix(".blc")
            compile_file(runtime, source, compiled)
            exercise(runtime, directory, source, source)
            exercise(runtime, directory, source, compiled)
            print(f"PASS {source.stem} exception debugging in source and bytecode")
        collection = write(directory, "collections.bas", """Dim items = New List(Of Integer)()
items.Add(42)
Dim lookup = New Dictionary(Of String,Integer)()
lookup.Add("Bath", 42)
Dim missing As Integer[]
Dim count = missing.Len
Print items[0]
""")
        compiled = collection.with_suffix(".blc")
        compile_file(runtime, collection, compiled)
        collection_inspection(runtime, directory, collection, collection)
        collection_inspection(runtime, directory, collection, compiled)
        print("PASS typed collections and nullable length inspection in source and bytecode")
        transaction = write(directory, "transaction.bas", """Dim amount = 1
Try
    Transaction
        amount = 2
        Print "discard"
        Dim provisional = amount
        Throw "aborted"
    End Transaction
Catch err
    Print amount
End Try
Transaction
    Print "committed"
    amount = 3
End Transaction
Print amount
""")
        compiled = transaction.with_suffix(".blc")
        compile_file(runtime, transaction, compiled)
        transaction_inspection(runtime, directory, transaction, transaction)
        transaction_inspection(runtime, directory, transaction, compiled)
        print("PASS transaction provisional values, rollback and buffered output in source and bytecode")
        transaction_loop = write(directory, "transaction-loop.bas", """Transaction
    Print "uncommitted"
    While True
    End While
End Transaction
""")
        compiled = transaction_loop.with_suffix(".blc")
        compile_file(runtime, transaction_loop, compiled)
        transaction_termination(runtime, directory, transaction_loop, transaction_loop)
        transaction_termination(runtime, directory, transaction_loop, compiled)
        print("PASS paused transaction termination discards buffered output in source and bytecode")
        database = write(directory, "database.bas", """Class Station
    Public Code As String
    Public Label As String?
End Class
Dim db = New Database("SQLite", ":memory:")
db.Open()
db.ExecuteSql("CREATE TABLE stations (code TEXT, label TEXT)")
Dim row = New Station()
row.Code = "BRI"
row.Label = Nothing
Dim columns = New String[2]
columns[0] = "code"
columns[1] = "label"
Dim query = New DBQuery("stations").Project(columns)
Try
    Transaction
        db.Insert("stations", row)
        Dim provisional = db.Select(Of Station[])(query)
        Dim label As String? = provisional[0].Label
        Print "discarded"
        Throw "aborted"
    End Transaction
Catch err
    Print err.Message
End Try
Dim afterRollback = db.Select(Of Station[])(query)
Print afterRollback.Len()
Transaction
    row.Code = "BTH"
    row.Label = "Bath"
    db.Insert("stations", row)
    Print "committed"
End Transaction
Dim committed = db.Select(Of Station[])(query)
Print committed[0].Code
Print committed[0].Label
db.Close()
""")
        compiled = database.with_suffix(".blc")
        compile_file(runtime, database, compiled)
        database_inspection(runtime, directory, database, database)
        database_inspection(runtime, directory, database, compiled)
        print("PASS SQLite typed rows, nullable fields, stepping and transaction outcomes in source and bytecode")
        ui_program = write(directory, "ui-collections.bas", """Dim window = New UIWindow("Test", "Headless")
window.LoadXml("<DataGrid Name=""table"" Columns=""Name|Miles""/>")
Dim table = window.Find("table")
table.Data = ParseCsv("Bath,42")
table.SelectedIndex = 0
window.Show()
Print table.SelectedText
Print window.ShowDialog("Confirm", "Exit", "Close?")
window.Close()
""")
        compiled = ui_program.with_suffix(".blc")
        compile_file(runtime, ui_program, compiled)
        ui_collection_inspection(runtime, directory, ui_program, ui_program)
        ui_collection_inspection(runtime, directory, ui_program, compiled)
        print("PASS UI collection data and selection inspection in source and bytecode")
        web_media = write(directory, "web-media.bas", """Dim image = New BinaryData("AQID", "application/octet-stream")
Dim canvas = New UICanvas(20, 20)
canvas.LoadWebPage("https://example.invalid/")
Print image.Length
""")
        compiled = web_media.with_suffix(".blc")
        compile_file(runtime, web_media, compiled)
        web_binary_inspection(runtime, directory, web_media, web_media)
        web_binary_inspection(runtime, directory, web_media, compiled)
        print("PASS binary media and web canvas inspection in source and bytecode")
        editable = write(directory, "ui-editable.bas", """Dim db = New Database("SQLite", ":memory:")
db.Open()
Dim schema = New DBTable("stations").Column("id", "Integer").Column("platforms", "Integer").PrimaryKey("id")
db.CreateTable(schema)
Dim row = New Dictionary(Of String,DBValue)()
row.Add("id", New DBValue(1))
row.Add("platforms", New DBValue(3))
db.Insert("stations", row)
Dim window = New UIWindow("Editable", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
Dim grid = window.Find("grid")
grid.BindEditableQuery(db, New DBQuery("stations").ProjectAs("id", "Id").ProjectAs("platforms", "Platforms"), schema, Split("Platforms", ","))
window.Show()
Dim edit = grid.ProposeEdit(0, 1, "5")
Try
    Transaction
        grid.CommitEdit(edit)
        Dim provisional = db.SelectOne(Of Integer)(New DBQuery("stations").Project(Split("platforms", ",")))
        Print "discard"
        Throw "rollback"
    End Transaction
Catch err
    Print err.Message
End Try
window.Refresh()
Print CsvCell(grid.Data, 0, 1)
window.Close()
db.Close()
""")
        compiled = editable.with_suffix(".blc")
        compile_file(runtime, editable, compiled)
        editable_ui_inspection(runtime, directory, editable, editable)
        editable_ui_inspection(runtime, directory, editable, compiled)
        print("PASS editable database UI proposal, committed model and rollback inspection in source and bytecode")
        iteration = write(directory, "iteration.bas", """Dim lookup = New Dictionary(Of String,Integer)()
lookup.Add("Bath", 2)
lookup.Add("Bristol", 15)
For Each entry In lookup
    Print entry.Value
Next entry
""")
        compiled = iteration.with_suffix(".blc")
        compile_file(runtime, iteration, compiled)
        foreach_inspection(runtime, directory, iteration, iteration)
        foreach_inspection(runtime, directory, iteration, compiled)
        print("PASS For Each dictionary entry inspection in source and bytecode")
        method = write(directory, "generic-method.bas", """Class Worker
    Public Function Echo(Of T)(value As T) As T
        Return value
    End Function
End Class
Dim worker = New Worker()
Dim result = worker.Echo(42)
Print result
""")
        compiled = method.with_suffix(".blc")
        compile_file(runtime, method, compiled)
        generic_method_stepping(runtime, directory, method, method)
        generic_method_stepping(runtime, directory, method, compiled)
        print("PASS inferred generic method stepping in source and bytecode")
        polymorphic = write(directory, "polymorphic-method.bas", """Interface IProvider(Of T)
    Function Echo(Of U As Structure)(value As U) As U
End Interface
Class Train Implements IProvider(Of String)
    Public Function Echo(Of V As Structure)(value As V) As V
        Return value
    End Function
End Class
Dim provider As IProvider(Of String) = New Train()
Dim answer = provider.Echo(42)
Print answer
""")
        compiled = polymorphic.with_suffix(".blc")
        compile_file(runtime, polymorphic, compiled)
        polymorphic_method_stepping(runtime, directory, polymorphic, polymorphic)
        polymorphic_method_stepping(runtime, directory, polymorphic, compiled)
        print("PASS constrained generic interface dispatch and stepping in source and bytecode")
        async_program = write(directory, "async.bas", """Function Sender() As Integer
    Return 42
End Function
Sub Handler(value As Integer?)
    Print value
End Sub
Async(Sender As Integer?, Handler)
Print "caller"
""")
        async_loop = write(directory, "async-loop.bas", """Sub Sender()
    While True
    End While
End Sub
Sub Handler(value As Integer?)
    Print value
End Sub
Async(Sender As Integer?, Handler)
Print "scheduled"
""")
        async_sender = write(directory, "async-sender.bas", """Function Calculate(n As Integer) As Integer
    Return n * 2
End Function
Function Sender() As Integer
    Dim result = Calculate(21)
    Return result
End Function
Sub Handler(value As Integer?)
    Print value
End Sub
Async(Sender As Integer?, Handler)
""")
        async_method = write(directory, "async-method.bas", """Class Worker
    Public Property Total As Integer
    Public Function Send(value As Integer) As Integer
        Me.Total = value * 2
        Return Me.Total
    End Function
End Class
Sub Handler(value As Integer)
    Print value
End Sub
Dim worker = New Worker()
Dim marker = 21
Async(worker.Send(marker) As Integer, Handler)
Print marker
""")
        async_fault = write(directory, "async-fault.bas", """Sub Sender()
    While True
    End While
End Sub
Sub Handler(value As Integer?)
    Print value
End Sub
Async(Sender As Integer?, Handler)
Throw "main failed"
""")
        async_multiple = write(directory, "async-multiple.bas", """Sub Sender()
    While True
    End While
End Sub
Sub Handler(value As Integer?)
    Print value
End Sub
Async(Sender As Integer?, Handler)
Async(Sender As Integer?, Handler)
""")
        for source, exercise in [(async_program, async_handler_debugging), (async_loop, async_terminate),
                                 (async_sender, async_worker_stepping), (async_method, async_method_breakpoints),
                                 (async_loop, async_paused_termination), (async_fault, async_fault_cancels_worker),
                                 (async_multiple, async_multiple_workers)]:
            compiled = source.with_suffix(".blc")
            compile_file(runtime, source, compiled)
            exercise(runtime, directory, source, source)
            exercise(runtime, directory, source, compiled)
            print(f"PASS {source.stem} completion and debugging in source and bytecode")
        wait_sender = write(directory, "wait-sender.bas", """Function Sender(value As Integer) As Integer
    Dim result = value * 2
    Return result
End Function
Sub Handler(value As Integer)
    Dim final = value
    Print final
End Sub
Wait(Sender(21) As Integer, Handler)
Print "caller"
""")
        wait_loop = write(directory, "wait-loop.bas", """Sub Sender()
    While True
    End While
End Sub
Sub Handler(value As Integer?)
    Print value
End Sub
Wait(Sender As Integer?, Handler)
""")
        wait_timeout = write(directory, "wait-timeout.bas", """Sub Sender()
    While True
    End While
End Sub
Sub Handler(value As Integer?)
    Print "unexpected handler"
End Sub
Try
    Wait(Sender As Integer?, Handler, Seconds(2))
Catch err
    Print err.Message
End Try
Print "resumed"
""")
        for source, exercise in [(wait_sender, wait_worker_stepping), (wait_loop, async_paused_termination),
                                 (wait_timeout, wait_timeout_during_breakpoint)]:
            compiled = source.with_suffix(".blc")
            compile_file(runtime, source, compiled)
            exercise(runtime, directory, source, source)
            exercise(runtime, directory, source, compiled)
            print(f"PASS {source.stem} waiting and debugging in source and bytecode")
        print("52/52 DAP protocol smoke tests passed")


if __name__ == "__main__":
    main()
