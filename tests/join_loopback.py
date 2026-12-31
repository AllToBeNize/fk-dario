"""The client's side of leaving and joining, against a scripted SSH server. Synthetic data on the loopback only."""
import base64
import hashlib
import json
from pathlib import Path
import queue
import socket
import subprocess
import tempfile

import paramiko

ROOT = Path(__file__).resolve().parents[1]
OLD, NEW = b"justcode-terminal-v1", b"justcode-terminal-v2"
NEWEST = b"justcode-terminal-v4"


class Server(paramiko.ServerInterface):
    def __init__(self, key):
        self.key = key
        self.commands = queue.Queue()

    def get_allowed_auths(self, username):
        return "publickey"

    def check_auth_publickey(self, username, key):
        return paramiko.AUTH_SUCCESSFUL if "ssh-rsa " + key.get_base64() == self.key else paramiko.AUTH_FAILED

    def check_channel_request(self, kind, number):
        return paramiko.OPEN_SUCCEEDED

    def check_channel_exec_request(self, channel, command):
        self.commands.put((channel, command))
        return True


def main():
    key = paramiko.RSAKey.generate(2048)
    pin = "SHA256:" + base64.b64encode(hashlib.sha256(key.asbytes()).digest()).decode().rstrip("=")
    (ROOT / "tests/obj").mkdir(exist_ok=True)
    with socket.socket() as listener, tempfile.TemporaryDirectory(dir=ROOT / "tests/obj") as root:
        listener.bind(("127.0.0.1", 0))
        listener.listen()
        listener.settimeout(20)
        client = subprocess.Popen(["dotnet", "tests/bin/Release/net9.0-windows/Loopback.dll", "join"], cwd=ROOT, stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8")
        client.stdin.write(f"{root}\n{listener.getsockname()[1]}\n{pin}\n")
        client.stdin.close()
        binding = json.loads(client.stdout.readline())
        kept = []

        def accept():
            transport = paramiko.Transport(listener.accept()[0])
            transport.add_server_key(key)
            server = Server(binding["PublicKey"])
            transport.start_server(server=server)
            kept.append((transport, server))
            return transport, server

        def command(server, expected):
            channel, name = server.commands.get(timeout=20)
            assert name == expected, name
            channel.settimeout(15)
            return channel, channel.makefile("rb")

        def begin(state):
            transport, server = accept()
            channel, reader = command(server, NEW)
            channel.sendall(NEW + b"\n")
            request = json.loads(reader.readline())
            assert request["project"] == binding["Project"]
            channel.sendall(json.dumps({"state": state}).encode() + b"\n")
            return transport, channel, reader, request

        def end(channel, status):
            channel.send_exit_status(status)
            try:
                channel.close()
            except (EOFError, OSError):
                pass  # The client may leave as soon as it has the exit status. It checks its own results.

        try:
            # An older entry rejects the new command without a word, and the client falls back once.
            _, server = accept()
            channel, reader = command(server, NEW)
            end(channel, 1)
            channel, reader = command(server, OLD)
            assert json.loads(reader.readline())["project"] == binding["Project"]
            channel.sendall(OLD + b"\nolder")
            end(channel, 0)
            _, channel, reader, _ = begin("started")
            channel.sendall(b"hello")
            assert json.loads(reader.readline()) == {"stop": True}
            end(channel, 0)
            _, channel, reader, _ = begin("attached")
            channel.sendall(b"screen")
            assert reader.readline() == b"", "leaving sends nothing but the end of input"
            _, channel, _, _ = begin("attached")
            channel.sendall(b"x")
            end(channel, 3)
            for state in ("none", "full"):
                _, channel, _, _ = begin(state)
                end(channel, 0)
            transport, channel, _, _ = begin("attached")
            channel.sendall(b"x")
            transport.close()
            for old, shown in ((False, b"ruled"), (True, b"plain")):
                _, server = accept()
                channel, reader = command(server, NEWEST)
                if old:
                    end(channel, 1)
                    channel, reader = command(server, NEW)
                channel.sendall((NEW if old else NEWEST) + b"\n")
                assert json.loads(reader.readline()).get("rule") == (None if old else "c" * 32)
                channel.sendall(b'{"state": "started"}\n' + shown)
                end(channel, 0)
            _, channel, _, request = begin("stopped")
            assert set(request) == {"project", "stop"}
            end(channel, 0)
            for state in ("deleted", "failed"):
                _, channel, _, request = begin(state)
                assert set(request) == {"project", "delete"}
                end(channel, 0)
            # An entry that knows the command but not this request, and one that knows neither.
            for greeting in (NEW + b"\n", b""):
                _, server = accept()
                channel, _ = command(server, NEW)
                channel.sendall(greeting)
                end(channel, 1)
            assert client.stdout.readline().strip() == "done", client.stderr.read()[-1500:]
            assert client.wait(15) == 0
        except Exception:
            client.kill()
            print(client.stderr.read()[-2500:])
            raise
        finally:
            client.kill()
            client.wait()
            for transport, _ in kept:
                transport.close()
    print("leaving and joining passed")


if __name__ == "__main__":
    main()
