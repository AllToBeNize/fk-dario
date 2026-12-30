"""Linux forced entry. Only a pre-authorized interactive Claude Code process."""
import base64
import fcntl
import json
import os
import pty
import re
import select
import signal
import struct
import sys
import termios
import time
import uuid


def check(value):
    if not value:
        raise ValueError("terminal unavailable")


def launch(request, project, device, executable):
    check(set(request) == {"project", "id", "resume", "model", "effort", "mode", "link"})
    check(re.fullmatch("[0-9a-f]{32}", project) and request["project"] == project)
    check(re.fullmatch("jct_[0-9a-f]{24}", device))
    check(str(uuid.UUID(request["id"])) == request["id"] and type(request["resume"]) is bool)
    check(request["mode"] in ("plan", "default", "allpass"))
    allpass = request["mode"] == "allpass"
    argv = [executable, "--resume" if request["resume"] else "--session-id", request["id"],
            "--permission-mode", "bypassPermissions" if allpass else ("plan" if request["mode"] == "plan" else "default"),
            "--tools", "", "--strict-mcp-config"]
    for key, allowed in (("model", ("sonnet", "opus", "haiku")),
                         ("effort", ("low", "medium", "high", "xhigh", "max"))):
        if request[key] is not None:
            check(request[key] in allowed)
            argv.extend(["--" + key, request[key]])
    env = {"HOME": os.environ["HOME"], "PATH": "/usr/local/bin:/usr/bin:/bin",
           "TERM": "xterm-256color", "LANG": "C.UTF-8"}
    if request["link"] is not None:
        check(re.fullmatch("[0-9a-f]{20}", request["link"]))
        env["JUSTCODE_SESSION"] = request["link"]
        argv.extend(["--mcp-config", "/etc/justcode/" + device + ".json"])
    return argv, env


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


def serve(project, device, executable):
    check(os.geteuid() != 0 and os.environ.get("SSH_ORIGINAL_COMMAND") == "justcode-terminal-v1")
    check(os.path.isabs(executable) and os.access(executable, os.X_OK))
    signal.alarm(15)
    request = sys.stdin.buffer.readline(1025)
    check(request.endswith(b"\n") and len(request) <= 1024)
    argv, env = launch(json.loads(request), project, device, executable)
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
        serve(*sys.argv[1:])
    except Exception:
        sys.exit(1)
