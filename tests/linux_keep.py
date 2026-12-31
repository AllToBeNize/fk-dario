"""Linux only: conversations that outlive their connection. Real processes and sockets, a synthetic CLI, no network."""
import base64
import json
import os
from pathlib import Path
import re
import select
import signal
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
ENTRY = str(ROOT / "gateway" / "terminal.py")
sys.path.insert(0, str(ROOT))
from gateway import ask, terminal  # noqa: E402

PROJECT, DEVICE = "a" * 32, "jct_" + "b" * 24
FAKE = r'''#!%s -IB
import os, select, signal, sys, tty
tty.setraw(0)
def size(*_):
    s = os.get_terminal_size()
    os.write(1, b"\r\nsize %%d %%d\r\n" %% (s.columns, s.lines))
signal.signal(signal.SIGWINCH, size)
os.write(1, b"\x1b[?2004h\x1b[c\x1b[6n\x1b]11;?\x07pid %%d\r\n" %% os.getpid())
while True:
    data = os.read(0, 4096)
    if data == b"q": break
    if data == b"late":
        import time; time.sleep(1); data = b"while away"
    if data == b"flood":
        for i in range(60000): os.write(1, b"line %%06d filler filler filler\r\n" %% i)
    os.write(1, b"<" + data + b">\r\n")
''' % sys.executable


class Window:
    def __init__(self, request, command="justcode-terminal-v2"):
        self.process = subprocess.Popen([sys.executable, "-IB", ENTRY, PROJECT, DEVICE, FAKE_PATH], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                        bufsize=0, env={"HOME": HOME, "SSH_ORIGINAL_COMMAND": command})
        self.data = b""
        self.write(json.dumps(request).encode())
        self.head = self.until(b"\n")

    def write(self, raw):
        self.process.stdin.write(raw + b"\n")

    def type(self, text):
        self.write(json.dumps(base64.b64encode(text.encode()).decode()).encode())

    def until(self, wanted, seconds=8):
        limit = time.monotonic() + seconds
        while wanted not in self.data:
            assert select.select([self.process.stdout], [], [], max(0, limit - time.monotonic()))[0], (wanted, self.data[-300:])
            part = os.read(self.process.stdout.fileno(), 65536)
            assert part, ("closed", wanted, self.data[-300:])
            self.data += part
        at = self.data.index(wanted) + len(wanted)
        found, self.data = self.data[:at], self.data[at:]
        return found

    def state(self):
        assert self.head == b"justcode-terminal-v2\n"
        return json.loads(self.until(b"\n"))["state"]

    def leave(self):
        """Closing the pipe must be enough: nothing may keep the connection's streams open."""
        self.process.stdin.close()
        while select.select([self.process.stdout], [], [], 5)[0]:
            if not os.read(self.process.stdout.fileno(), 65536):
                return self.process.wait(5)
        raise AssertionError("stream still open")


def request(number, resume=False):
    return dict(id=str(uuid.UUID(int=number)), project=PROJECT, resume=resume, mode="default", model=None, effort=None, link=None)


def alive(pid):
    try:
        return Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[0] != "Z"
    except OSError:
        return False


def gone(pid):
    for _ in range(60):
        if not alive(pid):
            return True
        time.sleep(.1)
    return False


def pid_of(raw):
    return int(re.search(rb"pid (\d+)", raw)[1])


def stop(number):
    window = Window({"project": PROJECT, "stop": str(uuid.UUID(int=number))})
    state = window.state()
    assert window.process.wait(5) == 0
    return state


def basics():
    first = Window(request(1))
    assert first.state() == "started"
    pid = pid_of(first.until(b"pid ") + first.until(b"\r\n"))
    first.write(b"[90,30]")
    first.until(b"size 90 30")
    first.type("中文")
    first.until("<中文>".encode())
    # Leaving does not end it, and what happens meanwhile is not lost.
    first.type("late")
    time.sleep(.2)
    assert first.leave() == 0 and alive(pid)
    assert terminal.running(PROJECT) == {request(1)["id"]} and terminal.running("c" * 32) == set()
    time.sleep(1.2)
    old = subprocess.run(
        [sys.executable, "-IB", ENTRY, PROJECT, DEVICE, FAKE_PATH], input=json.dumps(request(1)).encode() + b"\n", capture_output=True,
        env={"HOME": HOME, "SSH_ORIGINAL_COMMAND": "justcode-terminal-v1"}, timeout=10)
    assert old.returncode == 1 and not old.stdout and alive(pid)
    second = Window(request(1, True))
    assert second.state() == "attached"
    shown = second.until(b"<while away>")
    assert pid_of(shown) == pid and "<中文>".encode() in shown and b"\x1b[?2004h" in shown
    assert not re.search(rb"\x1b\[c|\x1b\[6n|\x1b\]11", shown), "terminal queries must not be repeated"
    # Same size as before still redraws.
    second.write(b"[90,30]")
    second.until(b"size 89 29")
    second.until(b"size 90 30")
    # A connection that vanished without a word.
    second.process.send_signal(signal.SIGKILL)
    second.process.wait()
    assert alive(pid)
    third = Window(request(1, True))
    assert third.state() == "attached"
    third.until(b"<while away>")
    fourth = Window(request(1, True))
    assert fourth.state() == "attached" and third.process.wait(5) == 3, "the newest window takes over"
    fourth.until(b"<while away>")
    # Broken input costs the window, not the conversation.
    fourth.write(b'{"other":1}')
    assert fourth.process.wait(5) == 1 and alive(pid)
    fifth = Window(dict(request(1, True), join=True))
    assert fifth.state() == "attached"
    fifth.leave()
    assert stop(1) == "stopped" and gone(pid) and stop(1) == "none"
    late = Window(dict(request(1, True), join=True))
    assert late.state() == "none" and late.process.wait(5) == 0
    assert terminal.running(PROJECT) == set()


def ending():
    window = Window(request(2))
    window.state()
    pid = pid_of(window.until(b"pid ") + window.until(b"\r\n"))
    window.write(b'{"stop":true}')
    assert window.process.wait(8) == 0 and gone(pid)
    window = Window(request(2))
    assert window.state() == "started"
    window.until(b"pid ")
    window.type("q")
    assert window.process.wait(5) == 0
    # Opened again in the very moment it ends, from either side of the end.
    for pause in (0, 0, .01, .05, .1, .2):
        window = Window(request(2))
        assert window.state() == "started"
        window.until(b"pid ")
        window.type("q")
        time.sleep(pause)
        again = Window(request(2))
        assert again.state() in ("started", "attached")
        again.until(b"pid ")
        window.process.kill()
        window.process.wait()
        assert stop(2) in ("stopped", "none")
        again.process.kill()
        again.process.wait()
    window = Window(request(2))
    assert window.state() == "started"
    window.until(b"pid ")
    window.write(b"[80,24]")
    window.until(b"size 80 24")
    window.type("flood")
    window.until(b"<flood>", 30)
    window.leave()
    window = Window(request(2, True))
    window.state()
    shown = window.until(b"<flood>")
    assert len(shown) < 1200000 and b"\x1b[?2004h" in shown and b"line 059999" in shown and b"line 000001 " not in shown
    # A window that reads nothing does not hold up the conversation.
    window.type("flood")
    time.sleep(2)
    other = Window(request(2, True))
    other.state()
    other.until(b"<flood>")
    assert stop(2) == "stopped"


def transcript(number, *entries):
    folder = Path(HOME, ".claude", "projects", "p")
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / (str(uuid.UUID(int=number)) + ".jsonl")
    path.write_text("".join(json.dumps(x) + "\n" for x in entries))
    os.utime(path, (1000 + number, 1000 + number))


def limits():
    busy = {"type": "assistant", "message": {"stop_reason": "tool_use", "content": []}}
    done = {"type": "assistant", "message": {"stop_reason": "end_turn", "content": []}}
    assert terminal.LIMIT == 8
    for number in range(10, 18):
        transcript(number, {"type": "user", "message": {"content": "x"}}, busy)
        window = Window(request(number))
        assert window.state() == "started"
        window.until(b"pid ")
        window.leave()
    assert len(terminal.running(PROJECT)) == 8
    window = Window(request(20))
    assert window.state() == "full" and window.process.wait(5) == 0, "a busy conversation is never ended to make room"
    transcript(13, done)
    transcript(12, done, {"type": "user", "message": {"content": "[Request interrupted by user]"}})
    watching = Window(request(12, True))
    watching.state()
    watching.until(b"pid ")
    window = Window(request(20))
    assert window.state() == "started"
    left = terminal.running(PROJECT)
    assert str(uuid.UUID(int=13)) not in left and str(uuid.UUID(int=12)) in left and len(left) == 8
    window.leave()
    load = subprocess.Popen([sys.executable, "-IB", str(ROOT / "gateway" / "chat.py"), PROJECT], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            env={"HOME": HOME, "SSH_ORIGINAL_COMMAND": "justcode-chat-v1"})
    load.stdin.write(json.dumps({"project": PROJECT, "load": True}).encode() + b"\n")
    load.stdin.flush()
    sample = json.loads(load.stdout.readline())
    load.kill()
    assert sample["running"] == sorted(left) and sample["size"]["memory"][1] > 0
    # A question waits while no window is open.
    name = terminal.name_of(PROJECT, str(uuid.UUID(int=20)))
    os.environ["JUSTCODE_KEEPER"] = name
    assert ask.watched() is False
    window = Window(request(20, True))
    window.state()
    window.until(b"pid ")
    assert ask.watched() is True
    del os.environ["JUSTCODE_KEEPER"]
    for conversation in left:
        assert stop(uuid.UUID(conversation).int) == "stopped"


if __name__ == "__main__":
    assert os.getuid() != 0, "run as a regular user"
    with tempfile.TemporaryDirectory() as HOME:
        FAKE_PATH = str(Path(HOME, "claude"))
        Path(FAKE_PATH).write_text(FAKE)
        os.chmod(FAKE_PATH, 0o755)
        basics()
        ending()
        limits()
    print("detached conversations passed")
