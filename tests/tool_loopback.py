"""Loopback only. No external SSH destinations, user profiles or provider credentials."""
import base64
import hashlib
import json
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import time
import paramiko

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from gateway.link import hello, verify


class Fixture(paramiko.ServerInterface):
    def __init__(self, binding, case):
        self.binding = binding
        self.case = case
        self.ready = threading.Event()
        self.listen = None
        self.auth = False

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        assert username == self.binding["Device"]
        assert "ssh-rsa " + key.get_base64() == self.binding["PublicKey"]
        self.auth = True
        return paramiko.AUTH_SUCCESSFUL

    def check_channel_request(self, kind, number):
        assert kind == "session"
        return paramiko.OPEN_SUCCEEDED

    def check_port_forward_request(self, address, port):
        assert address == "127.0.0.1" and port == self.binding["ReversePort"]
        self.listen = (address, port)
        return False if self.case == "denied" else port

    def check_channel_exec_request(self, channel, command):
        assert command == b"justcode-tools-v1"
        self.ready.set()
        return True

    def run(self, transport, client):
        channel = transport.accept(8)
        if self.case == "denied":
            assert self.auth and self.listen and not self.ready.is_set()
            return
        assert channel and self.ready.wait(6) and self.listen
        channel.settimeout(6)
        msg = hello(channel.makefile("rb"), self.binding["Device"], self.binding["Project"])
        with transport.open_forwarded_tcpip_channel(("127.0.0.1", 43210), self.listen) as peer:
            peer.settimeout(6)
            if self.case == "wrong-project":
                msg["project"] = "0" * 32
                peer.sendall(json.dumps(msg).encode() + b"\n")
                assert not peer.recv(1)
                return
            verify(peer, msg)
            channel.sendall(("ready " + msg["connection"] + "\n").encode())
            reader = peer.makefile("rb")

            if self.case == "heartbeat":
                for _ in range(4):
                    channel.sendall(b"alive\n")
                    time.sleep(.15)

            if self.case == "pipeline":
                peer.sendall(json.dumps({"jsonrpc": "2.0", "id": 1, "method": "initialize",
                    "params": {"protocolVersion": "2025-11-25"}}).encode() + b"\n")
                assert json.loads(reader.readline(262144))["id"] == 1
                peer.sendall(json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}).encode() + b"\n")
                for number in (20, 21):
                    peer.sendall(json.dumps({"jsonrpc": "2.0", "id": number, "method": "tools/call",
                        "params": {"name": "read_text", "arguments": {"path": "docs/sample.md",
                            "first": 1, "count": 1}}}).encode() + b"\n")
                replies = [json.loads(reader.readline(262144)) for _ in range(2)]
                assert {reply["id"] for reply in replies} == {20, 21}
                assert all(reply["result"]["content"][0]["text"] == "fixture sample" and
                    not reply["result"]["isError"] for reply in replies)
                channel.send_exit_status(0)
                channel.close()
                return

            def rpc(method, number=None, **params):
                event = dict(jsonrpc="2.0", method=method, params=params)
                if number is not None:
                    event["id"] = number
                peer.sendall(json.dumps(event).encode() + b"\n")
                if number is not None and number != 6:
                    reply = json.loads(reader.readline(2 * 1024 * 1024))
                    assert reply["id"] == number
                    return reply

            rpc("initialize", 1, protocolVersion="2025-11-25")
            rpc("notifications/initialized")
            tools = rpc("tools/list", 2)["result"]["tools"]
            assert [item["name"] for item in tools] == ["request_text", "read_text", "edit_text", "create_text", "run_command", "glob", "grep", "view_image", "read_rule", "edit_rule"]
            assert "error" in rpc("tools/call", 3, name="write_server", arguments={})
            # Only a project may be named, and reading takes no text.
            for number, (tool, wrong) in enumerate((("read_rule", {"new_text": "x"}), ("edit_rule", {}), ("edit_rule", {"new_text": "x", "path": "/etc/passwd"}),
                                                    ("edit_rule", {"new_text": 5}), ("read_rule", {"project": ""}),
                                                    ("edit_rule", {"new_text": "x", "layer": "server"}), ("edit_rule", {"new_text": "x", "layer": "account", "project": "a"})), 20):
                assert "error" in rpc("tools/call", number, name=tool, arguments=wrong)
            # This test client offers no rules, so nothing is claimed to be saved.
            assert rpc("tools/call", 30, name="edit_rule", arguments={"new_text": "x"})["result"]["isError"]
            ok = rpc("tools/call", 4, name="read_text", arguments={"path":"docs/sample.md","first":1,"count":2})
            assert ok["result"]["content"][0]["text"] == "fixture sample"
            assert rpc("tools/call", 5, name="request_text", arguments={})["result"]["isError"]
            edited = rpc("tools/call", 7, name="edit_text", arguments={"path":"docs/sample.md","old_text":"fixture","new_text":"changed"})
            assert edited["result"]["content"][0]["text"] == "Applied" and not edited["result"]["isError"]
            created = rpc("tools/call", 8, name="create_text", arguments={"path":"docs/new.md","text":"new"})
            assert created["result"]["content"][0]["text"] == "Created" and not created["result"]["isError"]
            ran = rpc("tools/call", 9, name="run_command", arguments={"command":"Write-Output ok"})
            assert ran["result"]["content"][0]["text"] == "ok" and not ran["result"]["isError"]
            globbed = rpc("tools/call", 10, name="glob", arguments={"pattern":"**/*.cs"})
            assert globbed["result"]["content"][0]["text"] == "fixture.cs" and not globbed["result"]["isError"]
            grepped = rpc("tools/call", 11, name="grep", arguments={"pattern":"needle","include":"*.cs"})
            assert grepped["result"]["content"][0]["text"] == "fixture.cs:1: needle" and not grepped["result"]["isError"]
            viewed = rpc("tools/call", 12, name="view_image", arguments={"id":"img-0123456789abcdef"})["result"]
            assert viewed["content"][0]["type"] == "image" and not viewed["isError"]
            assert base64.b64decode(viewed["content"][0]["data"]) == bytes(700000)
            rpc("tools/call", 6, name="request_text", arguments={})
            # Drop the link with an approval outstanding. No reply may cross into a later session.
            assert client.stdout.readline().strip() == "approval pending"
            if self.case in ("normal", "heartbeat"):
                channel.send_exit_status(0)
                channel.close()
            assert not peer.recv(1)


class TerminalFixture(Fixture):
    def check_channel_exec_request(self, channel, command):
        if command == b"justcode-terminal-v1":
            self.ready.set()
        else:
            assert command == b"justcode-terminal-v2"
        return True

    def run(self, transport, client):
        # An older entry ends without a word when it does not know the command.
        unknown = transport.accept(8)
        assert unknown
        unknown.send_exit_status(1)
        unknown.close()
        channel = transport.accept(8)
        assert channel and self.ready.wait(6) and self.auth
        channel.settimeout(6)
        reader = channel.makefile("rb")
        assert json.loads(reader.readline()) == {}
        channel.sendall(b"justcode-terminal-v1\n")
        assert json.loads(reader.readline()) == [96, 32]
        text = base64.b64decode(json.loads(reader.readline()))
        assert text.decode() == "中文\r"
        channel.sendall(text)
        if self.case == "terminal-cancel":
            assert not reader.readline()
            return
        channel.send_exit_status(0)
        channel.close()


def check(case):
    key = paramiko.RSAKey.generate(2048)
    pin = "SHA256:" + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    with socket.socket() as listener, tempfile.TemporaryDirectory(dir=ROOT / "tests/obj") as temp:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(10)
        terminal = case in ("terminal", "terminal-cancel")
        client = subprocess.Popen(["dotnet", "tests/bin/Release/net9.0-windows/Loopback.dll", "terminal" if terminal else "bridge"],
                                  cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        try:
            client.stdin.write(f"{temp}\n{listener.getsockname()[1]}\n{pin}\n{case}\n")
            client.stdin.close()
            if terminal:
                fixture = TerminalFixture(dict(Device="fixture", PublicKey=client.stdout.readline().strip()), case)
            else:
                fixture = Fixture(json.loads(client.stdout.readline()), case)
            sock, _ = listener.accept()
            with paramiko.Transport(sock) as transport:
                transport.add_server_key(key)
                transport.start_server(server=fixture)
                fixture.run(transport, client)
                assert client.wait(timeout=10) == 0
                expected = "3" if case in ("normal", "cancel", "heartbeat") else "2" if case == "pipeline" else "0"
                assert terminal or client.stdout.readline().strip() == expected
        finally:
            if client.poll() is None:
                client.kill()
                client.wait()
        print(case, "passed")


if __name__ == "__main__":
    for name in ("terminal", "terminal-cancel", "pipeline", "heartbeat", "normal", "wrong-project", "denied", "cancel"):
        check(name)
