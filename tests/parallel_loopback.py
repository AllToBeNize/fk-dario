"""Parallel conversations over one SSH connection. Synthetic loopback endpoints only."""
import base64
import hashlib
import json
from pathlib import Path
import queue
import socket
import subprocess
import sys
import tempfile

import paramiko

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from gateway.link import hello, verify


class Server(paramiko.ServerInterface):
    def __init__(self, binding):
        self.binding = binding
        self.forwards = []
        self.commands = queue.Queue()

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        assert username == self.binding["Device"]
        assert "ssh-rsa " + key.get_base64() == self.binding["PublicKey"]
        return paramiko.AUTH_SUCCESSFUL

    def check_channel_request(self, kind, number):
        return paramiko.OPEN_SUCCEEDED

    def check_port_forward_request(self, address, port):
        self.forwards.append((address, port))
        return port

    def check_channel_exec_request(self, channel, command):
        assert command == b"justcode-tools-v1"
        self.commands.put(channel)
        return True


class Conversation:
    def __init__(self, transport, server):
        self.channel = server.commands.get(timeout=10)
        self.channel.settimeout(8)
        msg = hello(self.channel.makefile("rb"), server.binding["Device"], server.binding["Project"])
        self.session = msg["session"]
        self.peer = transport.open_forwarded_tcpip_channel(("127.0.0.1", 43210), server.forwards[0])
        self.peer.settimeout(8)
        verify(self.peer, msg)
        self.channel.sendall(("ready " + msg["connection"] + "\n").encode())
        self.reader = self.peer.makefile("rb")
        self.number = 1
        self.call("initialize", protocolVersion="2025-11-25")
        self.peer.sendall(b'{"jsonrpc":"2.0","method":"notifications/initialized"}\n')

    def send(self, method, **params):
        self.number += 1
        self.peer.sendall(json.dumps(dict(jsonrpc="2.0", id=self.number, method=method, params=params)).encode() + b"\n")

    def receive(self):
        reply = json.loads(self.reader.readline(262144))
        assert reply["id"] == self.number
        return reply["result"]

    def call(self, method, **params):
        self.send(method, **params)
        return self.receive()

    def ask(self):
        self.send("tools/call", name="read_text", arguments={"path": "docs/sample.md", "first": 1, "count": 1})

    def answer(self):
        return self.receive()["content"][0]["text"]

    def close(self):
        self.channel.send_exit_status(0)
        self.channel.close()
        self.peer.close()


def main():
    key = paramiko.RSAKey.generate(2048)
    pin = "SHA256:" + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    (ROOT / "tests/obj").mkdir(exist_ok=True)
    with socket.socket() as listener, tempfile.TemporaryDirectory(dir=ROOT / "tests/obj") as root:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(10)
        client = subprocess.Popen(["dotnet", "tests/bin/Release/net9.0-windows/Loopback.dll", "parallel"], cwd=ROOT,
                                  stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
        try:
            client.stdin.write(f"{root}\n{listener.getsockname()[1]}\n{pin}\n")
            client.stdin.close()
            server = Server(json.loads(client.stdout.readline()))
            sock, _ = listener.accept()
            with paramiko.Transport(sock) as transport:
                transport.add_server_key(key)
                transport.start_server(server=server)
                first = Conversation(transport, server)
                refused = server.commands.get(timeout=10)
                refused.send_exit_status(65)
                refused.close()
                others = [Conversation(transport, server), Conversation(transport, server)]
                every = [first] + others
                assert len({item.session for item in every}) == 3
                assert len(server.forwards) == 1, "the reverse port must be requested once"
                assert client.stdout.readline().strip() == "open"
                # All requests are outstanding together, and each answer stays in its own conversation.
                for item in every:
                    item.ask()
                names = [item.answer() for item in every]
                assert names[0] == "first" and set(names) == {"first", "second", "third"}, names
                # Closing one leaves the rest working.
                while every:
                    every.pop(0).close()
                    names.pop(0)
                    for item in every:
                        item.ask()
                    assert [item.answer() for item in every] == names
                assert client.stdout.readline().strip() == "3"
                assert client.wait(timeout=10) == 0, client.stderr.read()
        except Exception:
            client.kill()
            print(client.stderr.read()[-2000:])
            raise
        finally:
            client.kill()
            client.wait()
    print("parallel conversations passed")


if __name__ == "__main__":
    main()
