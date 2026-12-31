"""Pre-provisioned Linux entry and stdio adapter. No shell, filesystem writes or Claude credentials."""
import json
import os
import re
import select
import socket
import struct
import sys
import time


def require(condition):
    if not condition:
        raise ValueError("link unavailable")


def send(stream, data):
    stream.write(data)
    stream.flush()


def hello(source, device, project):
    raw = source.readline(769)
    require(len(raw) <= 768 and raw.endswith(b"\n"))
    msg = json.loads(raw)
    require(set(msg) == {"device", "project", "session", "connection", "token"})
    require(msg["device"] == device and msg["project"] == project)
    for name, length in (("session", 20), ("connection", 32), ("token", 64)):
        require(re.fullmatch("[0-9a-f]{%d}" % length, msg[name]))
    return msg


def address(session):
    require(re.fullmatch("[0-9a-f]{20}", session))
    return "\0justcode.tools." + session


def peer_uid(sock):
    return struct.unpack("3i", sock.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[1]


def verify(link, msg):
    link.sendall(json.dumps(msg, separators=(",", ":")).encode("ascii") + b"\n")
    with link.makefile("rb") as r:
        require(r.readline(16) == b"verified\n")


def serve(device, project, user):
    # All three arguments come from the administrator-owned forced entry, never SSH_ORIGINAL_COMMAND.
    import pwd
    require(os.environ.get("SSH_ORIGINAL_COMMAND") == "justcode-tools-v1")
    require(re.fullmatch(r"jct_[a-f0-9]{24}", device) and re.fullmatch(r"[a-f0-9]{32}", project))
    require(os.getuid() != 0 and pwd.getpwuid(os.getuid()).pw_name == device)
    owner = pwd.getpwnam(user).pw_uid
    require(owner not in (0, os.getuid()))
    msg = hello(sys.stdin.buffer, device, project)
    port = 40000 + int(project[:4], 16) % 20000
    with socket.create_connection(("127.0.0.1", port), timeout=10) as link, socket.socket(socket.AF_UNIX) as endpoint:
        verify(link, msg)
        # The previous connection of this conversation may need a moment to let go of the name.
        for tries in range(40):
            try:
                endpoint.bind(address(msg["session"]))
                break
            except OSError:
                require(tries < 39)
                time.sleep(.2)
        endpoint.listen(1)
        send(sys.stdout.buffer, ("ready " + msg["connection"] + "\n").encode())
        del msg
        # Keep the tool lease aligned with the client's eight-hour session lease.
        deadline = time.monotonic() + 8 * 3600
        heartbeat = time.monotonic() + 10
        peer = None
        try:
            while time.monotonic() < deadline:
                if time.monotonic() >= heartbeat:
                    send(sys.stdout.buffer, b"alive\n")
                    heartbeat = time.monotonic() + 10
                ready, _, _ = select.select([sys.stdin.buffer, link, peer or endpoint], [], [], 1)
                if sys.stdin.buffer in ready:
                    return
                if endpoint in ready:
                    peer, _ = endpoint.accept()
                    require(peer_uid(peer) == owner)
                    peer.settimeout(10)
                    endpoint.close()
                for src, dst in ((peer, link), (link, peer)):
                    if src is not None and src in ready:
                        data = src.recv(8192)
                        if not data or dst is None:
                            return
                        dst.sendall(data)
        finally:
            if peer is not None:
                peer.close()


class Adapter:
    """Keeps the official program's tool connection open while the workstation comes and goes.

    Requests made meanwhile wait. One that was already sent is never repeated: its result is reported as unknown."""

    REJOIN = "justcode-rejoin"
    LOST = "The workstation disconnected before answering. The result is unknown and was not retried; check the current state first."

    def __init__(self, reply):
        self.reply = reply
        self.hello = self.ready = self.greeting = None
        self.sent, self.queue = {}, []
        self.joined = False

    def write(self, message):
        self.reply(json.dumps(message, separators=(",", ":")).encode() + b"\n")

    def joining(self):
        """Lines to send first on a new connection."""
        self.joined = True
        if self.hello is None:
            return []
        self.joined = False
        # A greeting that was never answered is sent as it was; otherwise the new peer gets one of our own.
        if self.greeting is not None:
            return [self.hello]
        return [json.dumps(dict(json.loads(self.hello), id=self.REJOIN), separators=(",", ":")).encode() + b"\n"]

    def lost(self):
        self.joined = False
        for key, number in self.sent.items():
            self.write({"jsonrpc": "2.0", "id": number, "error": {"code": -32000, "message": self.LOST}})
        self.sent = {}

    def upward(self, raw):
        """One line from the official program. Returns the lines to send now."""
        message = json.loads(raw)
        method, number = message.get("method"), message.get("id")
        if method == "initialize":
            self.hello, self.greeting = raw, json.dumps(number)
            return [raw] if self.joined else []
        if method == "notifications/initialized":
            self.ready = raw
            return [raw] if self.joined else []
        if method == "notifications/cancelled":
            key = json.dumps((message.get("params") or {}).get("requestId"))
            if any(waiting == key for waiting, _, _ in self.queue):
                self.queue = [x for x in self.queue if x[0] != key]
                return []
            self.sent.pop(key, None)
            return [raw] if self.joined else []
        if number is None:
            return [raw] if self.joined else []
        if not self.joined:
            if method == "ping":
                self.write({"jsonrpc": "2.0", "id": number, "result": {}})
            else:
                self.queue.append((json.dumps(number), number, raw))
            return []
        self.sent[json.dumps(number)] = number
        return [raw]

    def downward(self, raw):
        """One line from the workstation. Returns the lines to send back now."""
        number = json.loads(raw).get("id")
        key = json.dumps(number)
        if number == self.REJOIN or self.greeting is not None and key == self.greeting:
            if number != self.REJOIN:
                self.greeting = None
                self.reply(raw)
            again = [self.ready] if self.ready else []
            self.joined = True
            for waiting, value, line in self.queue:
                self.sent[waiting] = value
                again.append(line)
            self.queue = []
            return again
        self.sent.pop(key, None)
        self.reply(raw)
        return []


def attach(owner):
    sock = socket.socket(socket.AF_UNIX)
    try:
        sock.settimeout(10)
        sock.connect(address(os.environ.get("JUSTCODE_SESSION", "")))
        require(peer_uid(sock) == owner)
        return sock
    except (OSError, ValueError):
        sock.close()
        return None


def split(data):
    *lines, rest = data.split(b"\n")
    require(len(rest) <= 16 * 1024 * 1024)
    return [line + b"\n" for line in lines if line.strip()], rest


def mcp(device):
    import pwd
    require(os.getuid() != 0 and re.fullmatch(r"jct_[a-f0-9]{24}", device))
    owner = pwd.getpwnam(device).pw_uid
    adapter = Adapter(lambda raw: send(sys.stdout.buffer, raw))
    sock = attach(owner)
    require(sock)
    adapter.joining()
    above = below = b""
    checked = time.monotonic()
    while True:
        ready, _, _ = select.select([0] + ([sock] if sock else []), [], [], 1)
        if time.monotonic() - checked >= 1:
            checked = time.monotonic()
            # A new connection from the same client replaces the old one, which may be dead without having closed.
            newer = attach(owner)
            if newer:
                if sock:
                    sock.close()
                    adapter.lost()
                sock, below, ready = newer, b"", [x for x in ready if x == 0]
                try:
                    for line in adapter.joining():
                        sock.sendall(line)
                except OSError:
                    pass  # Noticed as a closed connection below.
        try:
            if sock and sock in ready:
                data = sock.recv(65536)
                require(data)
                lines, below = split(below + data)
                for line in lines:
                    for answer in adapter.downward(line):
                        sock.sendall(answer)
        except (OSError, ValueError):
            sock.close()
            sock, below = None, b""
            adapter.lost()
        if 0 in ready:
            data = os.read(0, 65536)
            if not data:
                return
            lines, above = split(above + data)
            for line in lines:
                now = adapter.upward(line)
                try:
                    for item in now if sock else []:
                        sock.sendall(item)
                except OSError:
                    sock.close()
                    sock, below = None, b""
                    adapter.lost()


if __name__ == "__main__":
    try:
        if len(sys.argv) == 5 and sys.argv[1] == "serve":
            serve(*sys.argv[2:])
        elif len(sys.argv) == 3 and sys.argv[1] == "mcp":
            mcp(sys.argv[2])
        else:
            sys.exit(64)
    except Exception:
        # Do not include request data, account details or credentials in diagnostics.
        sys.exit(65)
