"""Check exact Decimal values in the installed debugger, from source and linked bytecode."""
from pathlib import Path
import sys
import tempfile
from debug_adapter_protocol import Client, write, compile_file


def inspect(runtime, directory, source, program):
    client = Client(runtime, directory)
    try:
        client.launch(program)
        assert client.breakpoints(source, [4])[0]["verified"]
        client.request("configurationDone")
        assert client.event("stopped")["reason"] == "breakpoint"
        frame = client.stack()[0]
        values = client.variables(frame)
        for key, expected in [("large", "90071992547409.93"), ("total", "0.30")]:
            value = values[key]
            assert value["value"] == expected and value["type"] == "Decimal", value
            watch = client.request("evaluate", {"expression": key, "frameId": frame["id"], "context": "watch"})
            assert watch["result"] == expected, watch
        client.resume()
        assert client.completed().strip() == "0.30"
    finally:
        client.close()


def main(commands):
    with tempfile.TemporaryDirectory(prefix="Decimal debug ") as tmp:
        work = Path(tmp)
        source = write(work, "money.bas", """Dim large As Decimal = 90071992547409.93D
Dim first As Decimal = 0.10D
Dim total = first + 0.20D
Print total
""")
        for command in commands:
            runtime = [str(Path(command).resolve(strict=True))]
            image = source.with_suffix(".blc")
            compile_file(runtime, source, image)
            for program in (source, image):
                inspect(runtime, work, source, program)
            print("PASS", command, "Decimal debugger values and watches")


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Supply at least one installed command")
    main(sys.argv[1:])
