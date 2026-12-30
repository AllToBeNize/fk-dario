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
        endpoint.bind(address(msg["session"]))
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


def mcp(device):
    import pwd
    require(os.getuid() != 0 and re.fullmatch(r"jct_[a-f0-9]{24}", device))
    with socket.socket(socket.AF_UNIX) as sock:
        sock.connect(address(os.environ.get("JUSTCODE_SESSION", "")))
        require(peer_uid(sock) == pwd.getpwnam(device).pw_uid)
        while True:
            ready, _, _ = select.select([sock, sys.stdin.buffer], [], [])
            if sock in ready:
                data = sock.recv(8192)
                if not data:
                    return
                send(sys.stdout.buffer, data)
            if sys.stdin.buffer in ready:
                data = os.read(0, 8192)
                if not data:
                    return
                sock.sendall(data)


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
