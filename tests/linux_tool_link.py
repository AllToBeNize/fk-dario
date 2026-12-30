"""Run only in the workstation's Linux subsystem with synthetic account mappings."""
import io
import json
import os
from pathlib import Path
import pwd
import secrets
import select
import socket
import subprocess
import sys
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from gateway import link

device = "jct_" + "a" * 24


def run_child():
    mode, project = sys.argv[1:3]
    uid = os.getuid()
    # Both children run as the existing WSL user. Only account metadata is mocked.
    other = uid + 10001
    with patch.object(os, "getuid", return_value=other), \
            patch.object(pwd, "getpwuid", return_value=SimpleNamespace(pw_name=device)), \
            patch.object(pwd, "getpwnam", return_value=SimpleNamespace(pw_uid=uid)), \
            patch.dict(os.environ, {"SSH_ORIGINAL_COMMAND": "justcode-tools-v1"}):
        if mode == "serve":
            link.serve(device, project, "fixture")
        else:
            os.environ["JUSTCODE_SESSION"] = project
            link.mcp(device)


def start(mode, value):
    return subprocess.Popen([sys.executable, "-I", "-B", __file__, mode, value],
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE)


def line(stream):
    assert select.select([stream], [], [], 4)[0], "timeout"
    return stream.readline(1024)


def run():
    assert link.address("0" * 20) != link.address("1" * 20)
    for malformed in ({}, {"device": device}, {"project": "../fixture"}):
        try:
            link.hello(io.BytesIO(json.dumps(malformed).encode() + b"\n"),device,"fixture")
            raise AssertionError("invalid handshake")
        except ValueError:
            pass
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
        if not 40000 <= port < 60000:
            return False
        if os.getuid() == 0:
            raise RuntimeError("run as a regular WSL user")
        listener.settimeout(5)
        listener.listen(1)
        project = f"{port - 40000:04x}" + secrets.token_hex(14)
        offer = dict(device=device, project=project, session=secrets.token_hex(10),
                     connection=secrets.token_hex(16), token=secrets.token_hex(32))
        body = json.dumps(offer).encode() + b"\n"
        children = []
        try:
            broker = start("serve",project)
            children.append(broker)
            broker.stdin.write(body)
            broker.stdin.flush()
            connection, _ = listener.accept()
            with connection as conn, conn.makefile("rb") as reader:
                assert json.loads(line(reader)) == offer
                conn.sendall(b"verified\n")
                assert line(broker.stdout) == b"ready " + offer["connection"].encode() + b"\n"
                adapter = start("mcp",offer["session"])
                children.append(adapter)
                ping = b'{"jsonrpc":"2.0","method":"ping","id":1}\n'
                adapter.stdin.write(ping)
                adapter.stdin.flush()
                assert line(reader) == ping
                pong = b'{"jsonrpc":"2.0","id":1,"result":{}}\n'
                conn.sendall(pong)
                assert line(adapter.stdout) == pong
                adapter.stdin.close()
                assert adapter.wait(4) == broker.wait(4) == 0
                assert not line(reader)
                with socket.socket(socket.AF_UNIX) as s:
                    assert s.connect_ex(link.address(offer["session"])) != 0
            return True
        finally:
            for child in children:
                if child.poll() is None:
                    child.kill()
                child.wait()


if __name__ == "__main__":
    if len(sys.argv) > 1:
        run_child()
    else:
        assert any(run() for _ in range(32))
        print("Linux loopback, peer credentials, stdio, teardown passed (mock accounts)")
