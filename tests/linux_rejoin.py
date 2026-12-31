"""Linux only: the tool adapter survives a workstation that leaves and returns. Real processes, mocked account names."""
import json
import os
from pathlib import Path
import secrets
import select
import socket
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
import linux_tool_link as base  # noqa: E402


class Workstation:
    """One SSH tool connection: the real broker process and the client's end of it."""

    def __init__(self, listener, project, session):
        self.broker = base.start("serve", project)
        offer = dict(device=base.device, project=project, session=session, connection=secrets.token_hex(16), token=secrets.token_hex(32))
        self.broker.stdin.write(json.dumps(offer).encode() + b"\n")
        self.broker.stdin.flush()
        self.link, _ = listener.accept()
        self.reader = self.link.makefile("rb")
        assert json.loads(base.line(self.reader)) == offer
        self.link.sendall(b"verified\n")
        assert base.line(self.broker.stdout).startswith(b"ready ")

    def get(self):
        return json.loads(self.reader.readline())

    def put(self, **message):
        self.link.sendall(json.dumps(dict(jsonrpc="2.0", **message)).encode() + b"\n")

    def leave(self):
        self.broker.stdin.close()
        assert self.broker.wait(5) == 0
        self.reader.close()
        self.link.close()


def main():
    assert os.getuid() != 0, "run as a regular user"
    while True:
        listener = socket.socket()
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
        if 40000 <= port < 60000:
            break
        listener.close()
    listener.settimeout(10)
    listener.listen(4)
    project, session = f"{port - 40000:04x}" + secrets.token_hex(14), secrets.token_hex(10)
    station = Workstation(listener, project, session)
    adapter = base.start("mcp", session)

    def say(**message):
        adapter.stdin.write(json.dumps(dict(jsonrpc="2.0", **message)).encode() + b"\n")
        adapter.stdin.flush()

    heard = bytearray()

    def quiet(seconds=.5):
        if b"\n" not in heard and select.select([adapter.stdout], [], [], seconds)[0]:
            heard.extend(os.read(adapter.stdout.fileno(), 65536))
        return not heard

    def hear():
        limit = time.monotonic() + 8
        while b"\n" not in heard:
            assert time.monotonic() < limit, "timeout"
            quiet()
        raw, _, rest = bytes(heard).partition(b"\n")
        heard[:] = rest
        return json.loads(raw)

    try:
        say(id=0, method="initialize", params={"protocolVersion": "2025-06-18"})
        assert station.get()["method"] == "initialize"
        station.put(id=0, result={"serverInfo": {"name": "justcode"}})
        assert hear()["id"] == 0
        say(method="notifications/initialized")
        assert station.get()["method"] == "notifications/initialized"
        say(id=1, method="tools/call", params={"name": "a"})
        assert station.get()["id"] == 1
        station.put(id=1, result={"text": "中" * 50000})
        assert len(hear()["result"]["text"]) == 50000
        # Sent but unanswered: reported as unknown, never repeated.
        say(id=2, method="tools/call", params={"name": "write"})
        assert station.get()["id"] == 2
        station.leave()
        lost = hear()
        assert lost["id"] == 2 and "unknown" in lost["error"]["message"]
        # Asked while nobody is there: waits. A cancelled one is forgotten, and a ping is answered here.
        say(id=3, method="tools/call", params={"name": "later"})
        say(id="four", method="tools/call", params={"name": "cancelled"})
        say(method="notifications/cancelled", params={"requestId": "four"})
        say(id=5, method="ping")
        assert hear() == {"jsonrpc": "2.0", "id": 5, "result": {}} and quiet() and adapter.poll() is None
        station = Workstation(listener, project, session)
        again = station.get()
        assert again["method"] == "initialize" and again["id"] == "justcode-rejoin" and again["params"] == {"protocolVersion": "2025-06-18"}
        say(id=6, method="tools/list")
        station.put(id="justcode-rejoin", result={})
        assert station.get()["method"] == "notifications/initialized"
        assert [station.get()["id"], station.get()["id"]] == [3, 6]
        station.put(id=6, result={})
        station.put(id=3, result={"text": "done"})
        assert hear()["id"] == 6 and hear()["result"]["text"] == "done" and quiet()
        # The old connection hangs without closing while a new one is already there.
        say(id=7, method="tools/call", params={"name": "hanging"})
        assert station.get()["id"] == 7
        old, station = station, Workstation(listener, project, session)
        assert station.get()["id"] == "justcode-rejoin" and hear()["id"] == 7
        station.put(id="justcode-rejoin", result={})
        assert station.get()["method"] == "notifications/initialized"
        say(id=8, method="tools/call", params={"name": "after"})
        assert station.get()["id"] == 8
        station.put(id=8, result={})
        assert hear()["id"] == 8
        old.broker.kill()
        adapter.stdin.close()
        assert adapter.wait(5) == 0, "the adapter ends with the official program"
        assert station.broker.wait(5) == 0
    finally:
        for process in (adapter, station.broker):
            if process.poll() is None:
                process.kill()
            process.wait()
    time.sleep(.1)
    print("tool reconnection passed")


if __name__ == "__main__":
    # The helper processes run through linux_tool_link, which mocks the two account names.
    main()
