"""Test the Credentials module and save-credential against the operating system's own store.

On Linux each case runs in a private D-Bus session with its own home folder, so the user's
keyring is never touched. It needs dbus-run-session, gnome-keyring-daemon and secret-tool.
On Windows it uses Windows Credential Manager with a random name and removes the entry.
On macOS this script checks the terminal prompt without saving anything. Run GeoBasic.Tests
with --credential-store for the native lifecycle in a disposable private keychain.
"""

import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import uuid

SECRET = "dummy sécret 🚆"
PROGRAM = """Import Credentials
Dim name = ReadLine()
Try
    If Credentials.Read(name) = Nothing Then
        Print "nothing saved"
    Else
        Print "read " & ToStr(Credentials.Read(name))
    End If
Catch error
    Print "error: " & error.Message
End Try
"""
REMOVE = """Import Credentials
Dim name = ReadLine()
Print Credentials.Remove(name)
Print Credentials.Remove(name)
Print Credentials.Read(name) = Nothing
"""


def run(command, stdin="", env=None, code=0):
    result = subprocess.run(command, input=stdin, capture_output=True, text=True, encoding="utf-8", timeout=60, env=env)
    assert result.returncode == code, (command, result.returncode, result.stdout, result.stderr)
    return result


def typed(command, keys, env):
    """Run a command on a terminal of its own, type the keys once it asks, and return everything it displayed."""
    import pty
    import select
    import signal
    import termios
    process, terminal = pty.fork()
    if process == 0:
        os.execvpe(command[0], command, {**env, "TERM": "xterm"})
    screen = b""
    sent = False
    try:
        while True:
            if not select.select([terminal], [], [], 30)[0]:
                raise TimeoutError("save-credential did not complete its prompt")
            try:
                block = os.read(terminal, 4096)
            except OSError:
                break
            if not block:
                break
            screen += block
            if not sent and b"not shown" in screen:
                if termios.tcgetattr(terminal)[3] & termios.ECHO:
                    raise AssertionError("save-credential left terminal echo enabled")
                os.write(terminal, keys.encode())
                sent = True
    except BaseException:
        os.kill(process, signal.SIGKILL)
        raise
    finally:
        os.close(terminal)
        os.waitpid(process, 0)
    return screen.decode("utf-8", "replace")


def windows(runtime, programs):
    name = f"GeoBasic test {uuid.uuid4().hex}"
    read = [*runtime, "run", str(programs / "read.bas")]
    remove = [*runtime, "run", str(programs / "remove.bas")]
    try:
        assert run(read, name + "\n").stdout.split("\n")[0] == "nothing saved"
        saved = run([*runtime, "save-credential", name], SECRET + "\n")
        assert saved.stdout.strip() == f"Saved {name} in Windows Credential Manager.", saved.stdout
        assert run(read, name.upper() + "\n").stdout.strip() == f"read {SECRET}"
        # cmdkey accepts quotation marks only after the colon, so give it the whole command line.
        listed = run(f'cmdkey /list:"GeoBasic:{name}"').stdout
        assert name in listed and SECRET not in listed, listed
        run([*runtime, "save-credential", name], "replaced\n")
        assert run(read, name + "\n").stdout.strip() == "read replaced"
    finally:
        removed = run(remove, name + "\n").stdout.split()
    assert removed == ["True", "False", "True"], removed
    print("PASS Windows Credential Manager: save, read, replace, remove")


def linux(runtime, programs, directory):
    for tool in ("dbus-run-session", "gnome-keyring-daemon", "secret-tool"):
        if not shutil.which(tool):
            sys.exit(f"{tool} is required. On Debian or Ubuntu: apt install dbus gnome-keyring libsecret-tools")
    environment = {key: value for key, value in os.environ.items()
                   if key not in ("DBUS_SESSION_BUS_ADDRESS", "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR",
                                  "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME")}
    environment["DOTNET_CLI_HOME"] = os.environ.get("HOME", "/tmp")

    def home(name):
        (directory / name).mkdir(exist_ok=True)
        (directory / name / "run").mkdir(mode=0o700, exist_ok=True)
        return {**environment, "HOME": str(directory / name), "XDG_RUNTIME_DIR": str(directory / name / "run")}

    def session(name, script, code=0):
        return run(["dbus-run-session", "--", "bash", "-c", script], env=home(name), code=code)

    command = " ".join(f"'{part}'" for part in runtime)
    read = f"echo Dropbox | {command} run '{programs / 'read.bas'}'"
    remove = f"echo DROPBOX | {command} run '{programs / 'remove.bas'}'"
    save = f"echo '{SECRET}' | {command} save-credential Dropbox"
    unlock = "printf password | gnome-keyring-daemon --unlock --components=secrets >/dev/null 2>&1\n"

    # No session bus, as on a server.
    result = run([*runtime, "run", str(programs / "read.bas")], "Dropbox\n", env=home("server"))
    assert "error: The Linux Secret Service isn't available" in result.stdout, result
    result = run([*runtime, "save-credential", "Dropbox"], SECRET + "\n", env=home("server"), code=1)
    assert "environment variable" in result.stderr and SECRET not in result.stderr + result.stdout, result
    print("PASS no session bus: a clear error and nothing saved")

    # Typed at a terminal, the secret must not appear on it. Without a store, the command still asks and then fails.
    screen = typed([*runtime, "save-credential", "Dropbox"], "visiblf\x7fe-secret\r", home("server"))
    assert "Secret for Dropbox (not shown):" in screen and "isn't available" in screen, screen
    assert "visibl" not in screen and "secret\r" not in screen, screen
    print("PASS a typed secret is not shown")

    # A bus, but a keyring that nobody has created or unlocked.
    result = session("new", save, code=1)
    assert "environment variable" in result.stderr and SECRET not in result.stderr + result.stdout, result
    assert not any(SECRET.encode() in path.read_bytes() for path in (directory / "new").rglob("*") if path.is_file())
    print("PASS no unlocked keyring: a clear error and nothing saved")

    result = session("desktop", unlock + f"{read}\n{save}\n{read}\necho 'other program:' $(secret-tool lookup geobasic-credential dropbox)")
    assert result.stdout.splitlines() == ["nothing saved", "Saved Dropbox in the Linux Secret Service.",
                                          f"read {SECRET}", f"other program: {SECRET}"], result
    files = [path for path in (directory / "desktop").rglob("*.keyring")]
    assert files and not any(SECRET.encode() in path.read_bytes() for path in files), files
    print("PASS unlocked keyring: save and read, encrypted on disk")

    # The next session, with the same keyring still locked. An unsaved name is still reported as such.
    result = session("desktop", f"{read}\necho Other | {command} run '{programs / 'read.bas'}'")
    lines = [line for line in result.stdout.splitlines() if not line.startswith("GNOME_KEYRING")]
    assert lines[0].startswith("error: The Linux Secret Service is locked") and lines[1] == "nothing saved", result
    result = session("desktop", save.replace(SECRET, "replacement"), code=1)
    assert "error:" in result.stderr and "replacement" not in result.stderr, result
    print("PASS locked keyring: reported as locked, not as missing")

    result = session("desktop", unlock + f"{read}\n{remove}")
    assert result.stdout.split("\n")[:4] == [f"read {SECRET}", "True", "False", "True"], result
    print("PASS unlocked again: the secret survived, and remove deletes it")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--runtime", required=True, type=Path)
    executable = parser.parse_args().runtime.resolve()
    runtime = ["dotnet", str(executable)] if executable.suffix == ".dll" else [str(executable)]
    with tempfile.TemporaryDirectory(prefix="geobasic-credentials-") as temporary:
        directory = Path(temporary)
        (directory / "read.bas").write_text(PROGRAM, encoding="utf-8")
        (directory / "remove.bas").write_text(REMOVE, encoding="utf-8")
        for arguments, text in ((["save-credential"], "Usage"), (["save-credential", "Dropbox", "secret"], "history")):
            assert text in run([*runtime, *arguments], code=2).stderr
        for arguments, text in ((["save-credential", " bad"], "credential name"), (["save-credential", "Dropbox"], "nothing was saved")):
            assert text in run([*runtime, *arguments], code=1).stderr
        print("PASS save-credential refuses a missing or bad name, a secret argument and an empty secret")
        if os.name == "nt":
            windows(runtime, directory)
        elif sys.platform == "darwin":
            # Both responses must fail validation before opening any keychain.
            name = f"GeoBasic prompt test {uuid.uuid4().hex}"
            for response in ("\r", "sentinel\0suffix\r"):
                screen = typed([*runtime, "save-credential", name], response, os.environ)
                assert f"Secret for {name} (not shown):" in screen and "nothing was saved" in screen
                assert "sentinel" not in screen and "suffix" not in screen
            print("PASS macOS terminal echo, blank input and embedded NUL rejection")
        else:
            linux(runtime, directory, directory)


if __name__ == "__main__":
    main()
