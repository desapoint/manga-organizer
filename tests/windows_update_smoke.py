"""Exercise the packaged Windows update helper and its restart on the configured LAN port."""

import argparse
import json
import os
import shutil
import socket
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.request import HTTPCookieProcessor, ProxyHandler, build_opener
from uuid import uuid4

from foundation_smoke import BOOTSTRAP_VARIABLE, Browser, wait_for_server


def listener_pid(port):
    script = f"(Get-NetTCPConnection -LocalPort {port} -State Listen -ErrorAction SilentlyContinue).OwningProcess"
    output = subprocess.run(["powershell", "-NoProfile", "-NonInteractive", "-Command", script],
                            capture_output=True, text=True).stdout
    return int(output.splitlines()[0]) if output.strip() else None


def stop_listener(executable, port):
    # Keep the test scoped to its own installed executable.
    pid = listener_pid(port)
    if pid is not None:
        script = f"(Get-Process -Id {pid} -ErrorAction SilentlyContinue).Path"
        path = subprocess.check_output(["powershell", "-NoProfile", "-NonInteractive", "-Command", script], text=True).strip()
        assert path and Path(path).samefile(executable), (path, executable)
        subprocess.run(["taskkill", "/PID", str(pid), "/F"], check=True, capture_output=True)


def verify(installation, setup, port):
    executable = installation / "MangaOrganizer.Server.exe"
    addresses = socket.getaddrinfo(socket.gethostname(), port, socket.AF_INET, socket.SOCK_STREAM)
    address = next(info[4][0] for info in addresses if not info[4][0].startswith("127."))
    url = f"http://{address}:{port}"
    password = uuid4().hex
    tag = "v99.0.0"
    with TemporaryDirectory(prefix="manga-windows-update-") as fixture:
        root = Path(fixture)
        data = root / "data"
        args = ["--MANGA_ORGANIZER_DATA_DIR", str(data)]
        env = {**os.environ, BOOTSTRAP_VARIABLE: password, "NO_PROXY": address}
        with subprocess.Popen([str(executable), *args], cwd=installation, env=env) as server:
            try:
                # Use the explicit LAN address so this exercises remote WebUI eligibility.
                os.environ["NO_PROXY"] = address
                wait_for_server(url)
                browser = Browser(url)
                browser.opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(browser.cookies))
                browser.sign_in(password)
                server_id = browser.server_id()
                current = json.loads(browser.request("/api/updates", 200))
                assert current["method"] == "installer" and current["canInstall"], current
                browser.request("/api/updates/install", 400, method="POST", body={"tag": tag})

                for failing in (True, False):
                    staging = root / ("failed setup" if failing else "verified setup")
                    backup = staging / "previous"
                    shutil.copytree(installation, backup, ignore=shutil.ignore_patterns("unins*"))
                    staged_setup = staging / setup.name
                    if failing:
                        staged_setup.write_bytes(b"not a Windows executable")
                    else:
                        shutil.copy2(setup, staged_setup)
                        (data / "failed-windows-update.txt").unlink()
                    old_pid = listener_pid(port)
                    assert old_pid is not None
                    command = [str(backup / executable.name), "--apply-windows-update", str(installation), str(old_pid), str(data), tag, *args]
                    with subprocess.Popen(command, cwd=installation, env=env) as helper:
                        try:
                            helper.wait(timeout=1)
                        except subprocess.TimeoutExpired:
                            pass
                        else:
                            raise AssertionError("The update helper did not wait for the server to exit.")
                        stop_listener(executable, port)
                        assert helper.wait(timeout=90) == int(failing)
                    wait_for_server(url)
                    assert browser.server_id() == server_id
                    status = json.loads(browser.request("/api/updates", 200))
                    assert status["lastFailedTag"] == (tag if failing else None), status
                    assert status["version"] == current["version"], status
                    assert listener_pid(port) != old_pid
            finally:
                stop_listener(executable, port)
                server.wait(timeout=15)
    print("Passed Windows LAN update eligibility, failed-setup recovery, silent setup and restart with the original session.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--installation", type=Path, required=True)
    parser.add_argument("--setup", type=Path, required=True)
    parser.add_argument("--port", type=int, required=True)
    arguments = parser.parse_args()
    verify(arguments.installation, arguments.setup, arguments.port)
