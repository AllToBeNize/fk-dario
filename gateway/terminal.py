"""Linux forced entry. Only a pre-authorized interactive Claude Code process."""
import base64
import fcntl
import glob
import json
import os
import pty
import re
import select
import shlex
import shutil
import signal
import socket
import struct
import sys
import termios
import time
import uuid


# Optional file installed next to this entry by the administrator. Never chosen by the client.
STATUS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "status.py")
CHAT = os.path.join(os.path.dirname(STATUS), "chat.py")


def check(value):
    if not value:
        raise ValueError("terminal unavailable")


def launch(request, project, device, executable):
    # The project's own CLAUDE.md on this server, by a fixed name. The account's own is read by the official client itself.
    rule = request.pop("rule", None)
    check(rule is None or isinstance(rule, str) and re.fullmatch("[0-9a-f]{32}", rule))
    check(set(request) == {"project", "id", "resume", "model", "effort", "mode", "link"})
    check(re.fullmatch("[0-9a-f]{32}", project) and request["project"] == project)
    check(re.fullmatch("jct_[0-9a-f]{24}", device))
    check(str(uuid.UUID(request["id"])) == request["id"] and type(request["resume"]) is bool)
    check(request["mode"] in ("plan", "default", "allpass"))
    allpass = request["mode"] == "allpass"
    argv = [executable, "--resume" if request["resume"] else "--session-id", request["id"],
            "--permission-mode", "bypassPermissions" if allpass else ("plan" if request["mode"] == "plan" else "default"),
            # Only the question dialog. It reaches no files, commands or network; the workstation tools come over MCP.
            "--tools", "AskUserQuestion", "--strict-mcp-config"]
    settings, ask = {}, os.path.join(os.path.dirname(STATUS), "ask.py")
    if os.path.isfile(STATUS):
        settings["statusLine"] = {"type": "command", "command": "/usr/bin/python3 -I -B " + shlex.quote(STATUS), "refreshInterval": 5}
    if os.path.isfile(ask):
        # The user answers in the JustCode window. The hook returns those answers and nothing else.
        settings["hooks"] = {"PreToolUse": [{"matcher": "AskUserQuestion", "hooks": [
            {"type": "command", "command": "/usr/bin/python3 -I -B " + shlex.quote(ask), "timeout": 86400}]}]}
        # Rules changed while the conversation is open go along with the next message, and again after compaction.
        changed = {"type": "command", "command": "/usr/bin/python3 -I -B " + " ".join(map(shlex.quote, (ask, "rules", project, rule or "-"))), "timeout": 10}
        settings["hooks"]["UserPromptSubmit"] = [{"hooks": [changed]}]
        settings["hooks"]["SessionStart"] = [{"matcher": "compact", "hooks": [changed]}]
    if settings:
        argv.extend(["--settings", json.dumps(settings)])
    for key, allowed in (("model", ("sonnet", "opus", "haiku")),
                         ("effort", ("low", "medium", "high", "xhigh", "max"))):
        if request[key] is not None:
            check(request[key] in allowed)
            argv.extend(["--" + key, request[key]])
    env = {"HOME": os.environ["HOME"], "PATH": "/usr/local/bin:/usr/bin:/bin",
           "TERM": "xterm-256color", "LANG": "C.UTF-8",
           # The official gray next-prompt suggestion, which the client shows in its own input box.
           "CLAUDE_CODE_ENABLE_PROMPT_SUGGESTION": "true"}
    if request["link"] is not None:
        check(re.fullmatch("[0-9a-f]{20}", request["link"]))
        env["JUSTCODE_SESSION"] = request["link"]
        argv.extend(["--mcp-config", "/etc/justcode/" + device + ".json"])
    return argv, env


def plain(path):
    """A short text file in its own place, or nothing. A bad rule file never stops a conversation."""
    try:
        if os.path.realpath(path) == path and os.path.isfile(path) and os.path.getsize(path) <= 40000:
            with open(path, encoding="utf-8") as source:
                return source.read().strip()
    except (OSError, ValueError):
        pass
    return ""


def begin_rules(home, project, rule, conversation, resume):
    """Flags that hand the CLAUDE.md for all projects, and the one of this project, to a conversation that is about to start.

    Remembers what it started with, so the hook in ask.py can tell what has changed since."""
    root = os.path.join(os.path.realpath(home), ".claude", "justcode")
    folder = os.path.join(root, "conversations")
    path = os.path.join(folder, conversation)
    base = {"all": plain(os.path.join(root, "CLAUDE.md")), "project": plain(os.path.join(root, project, rule, "CLAUDE.md")) if rule else ""}
    try:
        old = None
        if os.path.isfile(path + ".json"):
            with open(path + ".json", encoding="utf-8") as source:
                old = json.load(source)
        if not any(base.values()) and old is None:
            return []
        # A resumed conversation keeps the text it was first started with until it is compacted.
        seen = (old or {}).get("seen", {}) if resume else base
        os.makedirs(folder, 0o700, exist_ok=True)
        files = {".json": json.dumps({"base": base, "seen": seen})}
        parts = [title + "\n\n" + base[key] for key, title in (("all", "# \u6240\u6709\u9879\u76ee\u7684 CLAUDE.md"), ("project", "# \u5f53\u524d\u9879\u76ee\u7684 CLAUDE.md")) if base[key]]
        if parts:
            files[".md"] = "\u4ee5\u4e0b\u662f\u7528\u6237\u5199\u7684\u89c4\u5219\uff0c\u8bf7\u9075\u5b88\u3002\u6709\u51b2\u7a81\u65f6\uff0c\u4ee5\u540e\u9762\u66f4\u5177\u4f53\u7684\u4e3a\u51c6\u3002\n\n" + "\n\n".join(parts) + "\n"
        for ending, text in files.items():
            with open(path + ".new", "w", encoding="utf-8") as target:
                target.write(text)
            os.replace(path + ".new", path + ending)
        return ["--append-system-prompt-file", path + ".md"] if parts else []
    except (OSError, ValueError, AttributeError):
        return []


def send(fd, data):
    while data:
        n = os.write(fd, data)
        check(n > 0)
        data = data[n:]


def frame(fd, raw):
    msg = json.loads(raw)
    if isinstance(msg, list):
        check(len(msg) == 2 and all(type(v) is int and 2 <= v <= 1000 for v in msg))
        fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", msg[1], msg[0], 0, 0))
    else:
        check(isinstance(msg, str))
        send(fd, base64.b64decode(msg, validate=True))


# A conversation keeps running in its own process, so closing the client or losing the network does not end it. Only this
# account can reach it, over an abstract socket named after the conversation. Nothing is written to disk.
KEEP = 512 * 1024  # Recent screen output, held in memory for the next window.
LIMIT = 8
OUTPUT, ENDED, TAKEN = range(3)
MODES = re.compile(rb"\x1b\[\?([\d;]+)([hl])")
# Questions from the program to the terminal. Repeating them would make the new window type an answer.
QUERIES = re.compile(rb"\x1b\[[?>=]?[\d;]*[cn]|\x1b\[\?u|\x1b\[>\d*q|\x1b\[\??\d+\$p|\x1b\[1[1-9]t|\x1b\](?:4;\d+|\d+);\?(?:\x07|\x1b\\)|\x1bP[+$]q[^\x1b]*\x1b\\")


def name_of(project, conversation):
    return "justcode.terminal." + project + "." + conversation


def running(project, path="/proc/net/unix"):
    """Conversations of this workstation that still have a listening keeper."""
    found = set()
    with open(path, encoding="utf-8", errors="replace") as source:
        for line in source:
            part = line.split()
            if len(part) == 8 and part[3] == "00010000" and part[7].startswith("@" + name_of(project, "")):
                found.add(part[7].rsplit(".", 1)[1])
    return found


def mine(link):
    return struct.unpack("3i", link.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))[1] == os.getuid()


def join(name, message):
    link = socket.socket(socket.AF_UNIX)
    try:
        link.settimeout(5)
        link.connect("\0" + name)
        check(mine(link))
        link.sendall(json.dumps(message).encode() + b"\n")
        return link
    except (OSError, ValueError):
        link.close()
        return None


def enter(name):
    """Joins a running conversation. One that is just ending is waited for, so it can be started again cleanly."""
    for _ in range(40):
        link = join(name, {"attach": True})
        if link is None:
            return None
        try:
            # A living keeper always answers with the current screen.
            if link.recv(1, socket.MSG_PEEK):
                return link
        except OSError:
            pass
        link.close()
        time.sleep(.2)
    raise ValueError("terminal unavailable")


def ask(name, message):
    link = join(name, message)
    if link is None:
        return None
    with link:
        try:
            return json.loads(link.makefile("rb").readline(1024))
        except (OSError, ValueError):
            return None


def finish(name):
    """Ends one conversation and waits until it is gone."""
    if ask(name, {"stop": True}) is None:
        return False
    for _ in range(60):
        link = join(name, {"info": True})
        if link is None:
            return True
        link.close()
        time.sleep(.1)
    return False


def resting(home, conversation):
    """When the last answer was completed, or None while something may still be going on."""
    paths = glob.glob(os.path.join(glob.escape(home), ".claude", "projects", "*", conversation + ".jsonl"))
    if not paths:
        return 0
    with open(paths[0], "rb") as source:
        source.seek(max(0, os.path.getsize(paths[0]) - 262144))
        for raw in reversed(source.read().splitlines()):
            try:
                entry = json.loads(raw)
            except ValueError:
                continue
            if not isinstance(entry, dict) or entry.get("isSidechain") or entry.get("type") not in ("user", "assistant"):
                continue
            message = entry.get("message") if isinstance(entry.get("message"), dict) else {}
            stopped = entry["type"] == "user" and "[Request interrupted" in json.dumps(message.get("content"))
            done = entry["type"] == "assistant" and message.get("stop_reason") in ("end_turn", "stop_sequence")
            return os.path.getmtime(paths[0]) if stopped or done else None
    return None


# Where the official documentation says one conversation is stored. Nothing else in that folder is touched.
RECORDS = ("projects/*/{}.jsonl", "projects/*/{}.orphaned-*.jsonl", "projects/*/{}.jsonl.superseded-*", "projects/*/{}",
           "file-history/{}", "image-cache/{}", "session-env/{}", "tasks/{}", "debug/{}.txt", "todos/{}-*.json",
           "justcode/conversations/{}.json", "justcode/conversations/{}.md")


def records(home, conversation):
    root = os.path.realpath(os.path.join(home, ".claude"))
    found = []
    for pattern in RECORDS:
        for path in glob.glob(os.path.join(glob.escape(root), *pattern.format(conversation).split("/"))):
            # A folder that is really a link leads somewhere else and is left alone.
            if os.path.realpath(os.path.dirname(path)) == os.path.dirname(path):
                found.append(path)
    return found


def erase(project, home, conversation):
    """Ends one conversation and deletes its records for good. True only when nothing of it is left."""
    check(str(uuid.UUID(conversation)) == conversation)
    if conversation in running(project) and not finish(name_of(project, conversation)):
        return False
    for path in records(home, conversation):
        try:
            if os.path.isdir(path) and not os.path.islink(path):
                shutil.rmtree(path)
            else:
                os.unlink(path)
        except OSError:
            pass  # Reported by the check below.
    return not records(home, conversation)


def make_room(project, home):
    """The server memory is limited. The longest resting conversation nobody looks at gives way; a busy one never does."""
    others = running(project)
    if len(others) < LIMIT:
        return
    idle = []
    for conversation in others:
        since = resting(home, conversation)
        if since is not None and ask(name_of(project, conversation), {"info": True}) == {"attached": False}:
            idle.append((since, conversation))
    check(idle and finish(name_of(project, min(idle)[1])))


def size(fd, cols, rows):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))


class Screen:
    """Recent output, cut at a line, with the terminal modes set before the cut."""

    def __init__(self, keep=KEEP):
        self.keep, self.data, self.modes, self.whole = keep, bytearray(), {}, True

    def add(self, data):
        self.data += data
        if len(self.data) > self.keep * 2:
            at = self.data.find(b"\n", len(self.data) - self.keep) + 1 or len(self.data) - self.keep
            for numbers, on in MODES.findall(bytes(self.data[:at])):
                for number in numbers.split(b";"):
                    self.modes[number] = on
            del self.data[:at]
            self.whole = False

    def replay(self):
        start = b"" if self.whole else b"\x1b[0m" + b"".join(b"\x1b[?" + n + on for n, on in self.modes.items())
        return start + QUERIES.sub(b"", bytes(self.data))


def pack(kind, data=b""):
    return struct.pack(">BI", kind, len(data)) + data


class Keeper:
    def __init__(self, server, pid, fd):
        self.server, self.pid, self.fd = server, pid, fd
        self.screen, self.typed = Screen(), bytearray()
        self.view, self.out, self.line = None, bytearray(), b""
        self.shape, self.nudge = None, 0
        os.set_blocking(fd, False)

    def drop(self, kind=None):
        if self.view is None:
            return
        try:
            if kind is not None and not self.out:
                self.view.send(pack(kind))
            elif kind is not None:
                # Everything shown so far still belongs to that window.
                self.view.settimeout(2)
                self.view.sendall(bytes(self.out) + pack(kind))
        except OSError:
            pass
        self.view.close()
        self.view, self.out, self.line = None, bytearray(), b""

    def accept(self):
        """A new window, or a short question about this conversation. True when it should end."""
        link = self.server.accept()[0]
        try:
            link.settimeout(2)
            check(mine(link))
            raw = b""
            while not raw.endswith(b"\n"):
                part = link.recv(1)
                check(part and len(raw) < 256)
                raw += part
            message = json.loads(raw)
            if message == {"attach": True}:
                self.drop(TAKEN)
                link.setblocking(False)
                self.view, self.out = link, bytearray(pack(OUTPUT, self.screen.replay()))
                self.nudge = -1
                return False
            if message == {"stop": True}:
                link.sendall(b'{"ok": true}\n')
                link.close()
                return True
            if message == {"info": True}:
                link.sendall(json.dumps({"attached": self.view is not None}).encode() + b"\n")
        except (OSError, ValueError):
            pass
        link.close()
        return False

    def command(self, raw):
        """One line from the window. True when the user ended the conversation."""
        message = json.loads(raw)
        if message == {"stop": True}:
            return True
        if isinstance(message, list):
            check(len(message) == 2 and all(type(v) is int and 2 <= v <= 1000 for v in message))
            if self.nudge < 0 and self.shape is not None:
                # The program redraws completely when its size changes, which gives the new window a clean screen.
                size(self.fd, max(2, message[0] - 1), max(2, message[1] - 1))
                self.nudge = time.monotonic() + .2
            else:
                size(self.fd, *message)
                self.nudge = max(self.nudge, 0)
            self.shape = message
        else:
            check(isinstance(message, str))
            self.typed += base64.b64decode(message, validate=True)
            check(len(self.typed) <= 4 * 1024 * 1024)
        return False

    def read(self):
        chunk = self.view.recv(65536)
        check(chunk)
        self.line += chunk
        while b"\n" in self.line:
            raw, self.line = self.line.split(b"\n", 1)
            check(len(raw) <= 65536)
            if self.command(raw):
                return True
        check(len(self.line) <= 65536)
        return False

    def run(self):
        while True:
            wait = None
            if self.nudge > 0:
                wait = max(0, self.nudge - time.monotonic())
            watched = [self.server, self.fd] + ([self.view] if self.view else [])
            writes = ([self.view] if self.out else []) + ([self.fd] if self.typed else [])
            ready, writable, _ = select.select(watched, writes, [], wait)
            if self.nudge > 0 and time.monotonic() >= self.nudge:
                self.nudge = 0
                size(self.fd, *self.shape)
            if self.fd in ready:
                try:
                    data = os.read(self.fd, 65536)
                except BlockingIOError:
                    data = None
                except OSError as error:
                    if error.errno != 5:
                        raise
                    return
                if data == b"":
                    return
                if data:
                    self.screen.add(data)
                    if self.view:
                        self.out += pack(OUTPUT, data)
                        # A window that stopped reading must not hold up the conversation.
                        if len(self.out) > 16 * 1024 * 1024:
                            self.drop()
            if self.typed and self.fd in writable:
                try:
                    del self.typed[:os.write(self.fd, bytes(self.typed[:4096]))]
                except BlockingIOError:
                    pass
            view = self.view
            try:
                if view and view in writable:
                    del self.out[:view.send(bytes(self.out[:262144]))]
                if view and view in ready and self.read():
                    return
            except BlockingIOError:
                pass
            except (OSError, ValueError):
                self.drop()
            if self.server in ready and self.accept():
                return

    def close(self):
        try:
            os.close(self.fd)
        except OSError:
            pass
        self.reap()
        # The window hears about the end only when the same conversation could be opened again.
        self.server.close()
        self.drop(ENDED)

    def reap(self):
        for sig in (signal.SIGHUP, signal.SIGKILL):
            try:
                os.killpg(self.pid, sig)
            except ProcessLookupError:
                pass
            for _ in range(20):
                if os.waitpid(self.pid, os.WNOHANG)[0]:
                    return
                time.sleep(.1)


def keep(name, argv, env, executable):
    """Starts the official program in a process of its own. False when this conversation is already running."""
    server = socket.socket(socket.AF_UNIX)
    try:
        server.bind("\0" + name)
    except OSError:
        server.close()
        return False
    server.listen(8)
    first = os.fork()
    if first:
        server.close()
        os.waitpid(first, 0)
        return True
    try:
        os.setsid()
        if os.fork():
            os._exit(0)
        # Holding on to the connection's own streams would keep the closed connection alive.
        empty = os.open(os.devnull, os.O_RDWR)
        for number in (0, 1, 2):
            os.dup2(empty, number)
        pid, fd = pty.fork()
        if pid == 0:
            try:
                os.execve(executable, argv, env)
            finally:
                os._exit(1)
        keeper = Keeper(server, pid, fd)
        try:
            keeper.run()
        finally:
            # Still listening until the program is gone, so the same conversation cannot start twice.
            keeper.close()
    finally:
        os._exit(0)


def relay(link):
    """Passes bytes between the SSH connection and the keeper. Its end does not end the conversation."""
    link.settimeout(None)
    pending = b""
    while True:
        ready = select.select([0, link], [], [])[0]
        if link in ready:
            data = link.recv(262144)
            check(data)
            pending += data
            while len(pending) >= 5:
                kind, length = struct.unpack(">BI", pending[:5])
                if len(pending) < 5 + length:
                    break
                if kind != OUTPUT:
                    return 0 if kind == ENDED else 3
                send(1, pending[5:5 + length])
                pending = pending[5 + length:]
        if 0 in ready:
            data = os.read(0, 8192)
            if not data:
                return 0
            link.sendall(data)


def lasting(project, device, executable, command="justcode-terminal-v2"):
    check(os.geteuid() != 0 and os.path.isabs(executable) and os.access(executable, os.X_OK))
    # An older entry ends without this line, which tells the client to use the older command.
    send(1, command.encode() + b"\n")
    signal.alarm(25)
    raw = sys.stdin.buffer.raw.readline(1025)
    check(raw.endswith(b"\n") and len(raw) <= 1024)
    request = json.loads(raw)
    if set(request) == {"project", "stop"}:
        check(request["project"] == project and str(uuid.UUID(request["stop"])) == request["stop"])
        send(1, json.dumps({"state": "stopped" if finish(name_of(project, request["stop"])) else "none"}).encode() + b"\n")
        return 0
    if set(request) == {"project", "delete"}:
        check(request["project"] == project)
        send(1, json.dumps({"state": "deleted" if erase(project, os.environ["HOME"], request["delete"]) else "failed"}).encode() + b"\n")
        return 0
    # A client that only wants to return must not start a conversation that has just ended.
    only = request.pop("join", False) is True
    rule = request.get("rule")
    argv, env = launch(request, project, device, executable)
    name = name_of(project, request["id"])
    os.chdir(env["HOME"])
    state, link = "attached", enter(name)
    if link is None and only:
        send(1, b'{"state": "none"}\n')
        return 0
    if link is None:
        argv.extend(begin_rules(env["HOME"], project, rule, request["id"], request["resume"]))
    if link is None:
        try:
            make_room(project, env["HOME"])
        except ValueError:
            send(1, b'{"state": "full"}\n')
            return 0
        # A tool request may wait for the user to open the client again; by default it is given up after 30 minutes.
        state = "started" if keep(name, argv, dict(env, JUSTCODE_KEEPER=name, CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT="0"), executable) else "attached"
        link = enter(name)
        check(link)
    signal.alarm(0)
    with link:
        send(1, json.dumps({"state": state}).encode() + b"\n")
        return relay(link)


def serve(project, device, executable):
    check(os.geteuid() != 0 and os.environ.get("SSH_ORIGINAL_COMMAND") == "justcode-terminal-v1")
    check(os.path.isabs(executable) and os.access(executable, os.X_OK))
    signal.alarm(15)
    request = sys.stdin.buffer.readline(1025)
    check(request.endswith(b"\n") and len(request) <= 1024)
    request = json.loads(request)
    argv, env = launch(request, project, device, executable)
    # An older client must not open a second copy of a conversation that is still running.
    check(join(name_of(project, request["id"]), {"info": True}) is None)
    argv.extend(begin_rules(env["HOME"], project, None, request["id"], request["resume"]))
    os.chdir(env["HOME"])
    # Close-on-exec pipe distinguishes a missing executable from a started process.
    reader, writer = os.pipe()
    pid, fd = pty.fork()
    if pid == 0:
        os.close(reader)
        try:
            os.execve(executable, argv, env)
        except OSError:
            os.write(writer, b"x")
            os._exit(1)
    os.close(writer)
    try:
        check(not os.read(reader, 1))
        os.close(reader)
        signal.alarm(0)
        send(1, b"justcode-terminal-v1\n")
        pending = b""
        while True:
            ready = select.select([0, fd], [], [])[0]
            if fd in ready:
                try:
                    data = os.read(fd, 16384)
                except OSError as error:
                    if error.errno == 5:
                        break
                    raise
                if not data:
                    return
                send(1, data)
            if 0 in ready:
                chunk = os.read(0, 8192)
                if not chunk:
                    return
                pending += chunk
                while b"\n" in pending:
                    line, pending = pending.split(b"\n", 1)
                    check(len(line) <= 65536)
                    frame(fd, line)
                check(len(pending) <= 65536)
    finally:
        os.close(fd)
        for sig in (signal.SIGHUP, signal.SIGKILL):
            if os.waitpid(pid, os.WNOHANG)[0]:
                break
            os.killpg(pid, sig)
            time.sleep(.1)
        else:
            os.waitpid(pid, 0)


if __name__ == "__main__":
    try:
        # Read-only view of the same conversation, for the same authorized key.
        if os.environ.get("SSH_ORIGINAL_COMMAND") == "justcode-chat-v1" and os.path.isfile(CHAT):
            os.execv("/usr/bin/python3", ["/usr/bin/python3", "-I", "-B", CHAT, sys.argv[1]])
        if os.environ.get("SSH_ORIGINAL_COMMAND") in ("justcode-terminal-v2", "justcode-terminal-v4"):
            sys.exit(lasting(*sys.argv[1:4], os.environ["SSH_ORIGINAL_COMMAND"]))
        serve(*sys.argv[1:])
    except Exception:
        sys.exit(1)
