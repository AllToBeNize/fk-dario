"""Real SSH on an ephemeral loopback port. Parse requests, never execute them."""
import base64
import hashlib
import json
from pathlib import Path
import secrets
import socket
import subprocess
import sys
import tempfile
import threading
import re
import zlib

import paramiko

HERE = Path(__file__).resolve().parent
CODE = (HERE.parent / "maintenance/provision.py").read_bytes()
FOUNDATION = (HERE.parent / "maintenance/foundation.py").read_bytes() + b"\n" + CODE
SCREEN = (HERE.parent / "maintenance/desktop.py").read_bytes() + b"\n" + FOUNDATION
NETWORK = (HERE.parent / "maintenance/network.py").read_bytes()
METRICS = (HERE.parent / "maintenance/metrics.py").read_bytes()
CLIENT = HERE / "bin/Release/net9.0-windows/Loopback.dll"


class Fixture(paramiko.ServerInterface):
    def __init__(self, password):
        self.password = password
        self.auths = 0
        self.auth_started = False
        self.commands = []
        self.ready = threading.Event()

    def get_allowed_auths(self, username):
        return "password"

    def check_auth_none(self, username):
        self.auth_started = True
        return paramiko.AUTH_FAILED

    def check_auth_password(self, username, password):
        self.auths += 1
        if username == "fixture" and secrets.compare_digest(password, self.password):
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def check_channel_request(self, kind, chanid):
        return paramiko.OPEN_SUCCEEDED if kind == "session" else paramiko.OPEN_FAILED_ADMINISTRATIVELY_PROHIBITED

    def check_channel_exec_request(self, channel, command):
        self.commands.append(command)
        self.ready.set()
        return True

    def serve(self, transport):
        for index in range(9):
            channel = transport.accept(10)
            assert channel and self.ready.wait(10)
            self.ready.clear()
            raw = self.commands[index]
            if index == 8:
                assert b"sudo" not in raw and self.password.encode() not in raw
                assert raw == (b"exec /usr/bin/python3 -I -B -u -c 'import base64;exec(base64.b64decode(\"" +
                               base64.b64encode(METRICS) + b"\"))'")
                channel.settimeout(9)
                channel.sendall(b"1000 500 4096 2048 8192 4096\n")
                for answer in (b"1100 575 4096 1024 8192 2048\n", b"1200 615 4096 3072 8192 6144\n"):
                    assert channel.recv(2) == b"?\n"
                    channel.sendall(answer)
                assert not channel.recv(1)
                if not channel.closed:
                    channel.send_exit_status(0)
                    channel.close()
                continue
            if index == 7:
                packed = re.search(rb'zlib.decompress\(base64.b64decode\("([^"]+)"\)\)', raw)
                assert packed and zlib.decompress(base64.b64decode(packed[1])) == SCREEN
                assert len(raw) < 60000 and b"sudo -n" in raw
            else:
                assert base64.b64encode(NETWORK if 1 <= index <= 3 else FOUNDATION if index == 6 else CODE) in raw
            opts = json.loads(base64.b64decode(raw.split()[-1]))
            assert self.password.encode() not in raw
            if index == 0:
                assert opts == {"mode": "probe", "geo": True, "user":"justcode"} and b"sudo" not in raw.split(b" -c ")[0]
                events = [dict(kind="progress", text="检测"), dict(kind="probe", zone="Asia/Tokyo")]
            elif index in (1, 2, 3):
                assert opts == [
                    dict(mode="check", source="192.0.2.1", user=""),
                    dict(mode="bind", source="192.0.2.1", user="justcode"),
                    dict(mode="restore", source="", user="")][index-1]
                assert (b"sudo -n" in raw.split(b" -c ")[0]) == (index != 1)
                events = [dict(kind="network", score=0, active=index == 2)]
            elif index == 7:
                assert opts == dict(mode="desktop", user="justcode") and b"sudo -n" in raw
                assert len(raw) < 131072
                channel.settimeout(8)
                channel.sendall(b'{"kind":"desktop","user":"justcode","width":1440,"height":900}\nRFB 003.008\n')
                assert channel.recv(12) == b"RFB 003.008\n"
                assert channel.recv(1) == b""
                events = []
            elif index == 6:
                assert b"sudo -n" in raw and len(raw) < 131072
                self.public = opts["publicKey"]
                assert len(self.public) == 544
                assert opts == dict(mode="foundation", action="install", user="justcode",
                                    publicKey=self.public, regionConfirmed=True)
                self.ident = "jcl_" + hashlib.sha256(("justcode:" + self.public).encode()).hexdigest()[:24]
                events = [dict(kind="done", item="install", device=self.ident, user="justcode",
                               package="2.1.0-1", cliVersion="2.1.0")]
            else:
                assert b"sudo -n" in raw and opts["mode"] == "apply"
                assert opts == dict(mode="apply", user="justcode", regionConfirmed=False,
                                    item="input" if index == 4 else "git", value="ja_JP" if index == 4 else "")
                events = ([dict(kind="progress", text="配置"), dict(kind="done", item="input", current="Asia/Tokyo",
                           lang="ja_JP.UTF-8", inputVerified="Mozc · JP 键盘")] if index == 4
                          else [dict(kind="error", text="测试中止")])
            for event in events:
                channel.sendall((json.dumps(event) + "\n").encode())
            channel.send_exit_status(2 if index == 5 else 0)
            channel.close()


class Daily(Fixture):
    def __init__(self, setup):
        super().__init__(None)
        self.setup = setup

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        self.auths += 1
        if username == self.setup.ident and key.get_base64() == self.setup.public and key.get_bits() == 3072:
            return paramiko.AUTH_SUCCESSFUL
        return paramiko.AUTH_FAILED

    def serve(self, transport):
        channel = transport.accept(10)
        assert channel and self.ready.wait(10)
        assert self.commands == [b"justcode-status-v1"]
        channel.sendall(json.dumps(dict(protocol=1, id=self.setup.ident, user="justcode", version="2.1.0-1")).encode())
        channel.send_exit_status(0)
        channel.close()


def main():
    key = paramiko.RSAKey.generate(2048)
    digest = base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    password = secrets.token_urlsafe()
    with socket.socket() as listener, tempfile.TemporaryDirectory() as directory:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(15)
        client = subprocess.Popen(["dotnet", str(CLIENT)], stdin=subprocess.PIPE, text=True)
        try:
            client.stdin.write(f"{listener.getsockname()[1]}\nSHA256:{digest}\n{directory}\n{password}\n")
            client.stdin.close()
            setup = Fixture(password)
            cases = [Fixture(password), setup, Daily(setup), Daily(setup), Fixture(password)]
            cases.extend(Fixture(password) for _ in range(4))
            for index, fixture in enumerate(cases):
                first = index in (1, 2)
                sock, _ = listener.accept()
                with paramiko.Transport(sock) as transport:
                    transport.add_server_key(paramiko.RSAKey.generate(2048) if index in (3, 4, 8) else key)
                    try:
                        transport.start_server(server=fixture)
                        if first:
                            fixture.serve(transport)
                        else:
                            transport.accept(5)
                    except (EOFError, ConnectionError, paramiko.SSHException):
                        if first:
                            raise
                    authenticates = first or index in (5, 6, 7)
                    assert bool(fixture.auths) == authenticates and fixture.auth_started == authenticates
            return client.wait(timeout=15)
        finally:
            if client.poll() is None:
                client.kill()
                client.wait()


if __name__ == "__main__":
    sys.exit(main())
