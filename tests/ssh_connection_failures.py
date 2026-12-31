"""SSH failure classification using synthetic loopback endpoints only."""
import base64
import concurrent.futures
import hashlib
import json
import logging
from pathlib import Path
import socket
import subprocess
import sys
import tempfile

import paramiko

ROOT = Path(__file__).resolve().parents[1]
logging.getLogger("paramiko").addHandler(logging.NullHandler())


class RejectKey(paramiko.ServerInterface):
    def __init__(self, binding):
        self.binding = binding
        self.offered = False

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        assert username == self.binding["user"]
        assert "ssh-rsa " + key.get_base64() == self.binding["PublicKey"]
        self.offered = True
        return paramiko.AUTH_FAILED


def check(kind, scenario):
    key = paramiko.RSAKey.generate(2048)
    pin_key = paramiko.RSAKey.generate(2048) if scenario == "pin" else key
    pin = "SHA256:" + base64.b64encode(hashlib.sha256(pin_key.asbytes()).digest()).decode().rstrip("=")
    with socket.socket() as listener, tempfile.TemporaryDirectory(dir=ROOT / "tests/obj") as root:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
        if scenario != "refused":
            listener.listen()
            listener.settimeout(10)
        client = subprocess.Popen(["dotnet", "tests/bin/Release/net9.0-windows/Loopback.dll", "ssh-failure"],
                                  cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
        try:
            client.stdin.write(f"{root}\n{port}\n{pin}\n{kind}\n{scenario}\n")
            client.stdin.close()
            fixture = RejectKey(json.loads(client.stdout.readline()))
            if scenario != "refused":
                sock, _ = listener.accept()
                with sock:
                    if scenario in ("timeout", "cancel"):
                        # Accept TCP but never send an SSH banner, as in the observed failure.
                        result = client.wait(timeout=32)
                    else:
                        with paramiko.Transport(sock) as transport:
                            transport.add_server_key(key)
                            try:
                                transport.start_server(server=fixture)
                            except (EOFError, OSError, paramiko.SSHException):
                                assert scenario == "pin"
                            result = client.wait(timeout=10)
                assert fixture.offered == (scenario == "auth")
            else:
                result = client.wait(timeout=10)
            if result != 0:
                raise AssertionError(f"{kind}/{scenario}: {client.stderr.read()}")
            assert client.stdout.readline().strip() == "passed"
        finally:
            if client.poll() is None:
                client.kill()
                client.wait()
    return f"{kind}/{scenario} passed"


if __name__ == "__main__":
    scenarios = sys.argv[1:] or ["timeout", "refused", "pin", "auth", "cancel"]
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as workers:
        jobs = [workers.submit(check, kind, scenario) for kind in ("tool", "terminal") for scenario in scenarios]
        failures = []
        for job in concurrent.futures.as_completed(jobs):
            try:
                print(job.result(), flush=True)
            except Exception as error:
                failures.append(error)
                print(str(error), flush=True)
        if failures:
            raise SystemExit(1)
