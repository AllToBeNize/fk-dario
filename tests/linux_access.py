"""Lets synthetic workstations in on a throwaway Linux system and tries their keys against a real sshd.

Changes accounts and system files, so it only starts as root inside a container or namespace marked with JUSTCODE_THROWAWAY=1.
Needs openssh-server and openssh-client. No network, no real Claude Code."""
import base64
import hashlib
import json
import os
import pwd
import socket
import subprocess
import tempfile
import threading
import time
import zlib
from pathlib import Path

assert os.environ.get("JUSTCODE_THROWAWAY") == "1" and os.geteuid() == 0
ROOT = Path(__file__).resolve().parent.parent
WORK = Path(tempfile.mkdtemp())
PORT, USER = 2222, "justcode"
FILES = {name: (ROOT / "gateway" / name).read_text(encoding="utf-8") for name in ("status.py", "chat.py", "ask.py", "terminal.py", "link.py")}


def sh(*args, **kw):
    return subprocess.run(args, capture_output=True, text=True, timeout=60, **kw)


def program():
    source = "\n".join((ROOT / "maintenance" / name).read_text(encoding="utf-8") for name in ("foundation.py", "provision.py"))
    # The package itself cannot be installed offline; everything else runs as shipped.
    at = source.rfind('if __name__ == "__main__":')
    return source[:at] + "packages = lambda: {'claude-code': '2.1.0-1'}\nverify_binary = lambda account, installed: '2.1.0'\n" + source[at:]


class Computer:
    def __init__(self, name):
        self.keys = {}
        for kind in ("terminal", "tool"):
            path = WORK / (name + "-" + kind)
            sh("ssh-keygen", "-q", "-t", "rsa", "-b", "3072", "-m", "PEM", "-N", "", "-f", str(path), check=True)
            public = path.with_suffix(".pub").read_text().split()[1]
            self.keys[kind] = (path, {"device": "jct_" + hashlib.sha256((USER + ":" + public).encode()).hexdigest()[:24],
                                      "project": hashlib.sha256((public + "\nall").encode()).hexdigest()[:32], "publicKey": public})
        self.device, self.scope = self.keys["tool"][1]["device"], self.keys["tool"][1]["project"]
        self.port = 40000 + int(self.scope[:4], 16) % 20000

    def let_in(self, **changes):
        options = dict({"mode": "access", "user": USER, "terminal": self.keys["terminal"][1], "tool": self.keys["tool"][1]}, **changes)
        code = base64.b64encode(zlib.compress(program().encode())).decode()
        done = sh("/usr/bin/python3", "-I", "-B", "-c", 'import base64,zlib;exec(compile(zlib.decompress(base64.b64decode("%s")),"justcode","exec"))' % code,
                  base64.b64encode(json.dumps(options).encode()).decode(), input=json.dumps(FILES) + "\n")
        lines = [json.loads(x) for x in done.stdout.splitlines()]
        assert lines, done.stderr
        return lines[-1]

    def ssh(self, kind, *args, account=None):
        name = account or (USER if kind == "terminal" else self.device)
        return ["ssh", "-F", "none", "-i", str(self.keys[kind][0]), "-p", str(PORT), "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=no",
                "-o", "UserKnownHostsFile=/dev/null", "-o", "LogLevel=ERROR", "-o", "ExitOnForwardFailure=yes", *args[:-1], name + "@127.0.0.1", args[-1]]

    def load(self):
        link = subprocess.Popen(self.ssh("terminal", "justcode-chat-v1"), stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        link.stdin.write(json.dumps({"project": self.keys["terminal"][1]["project"], "load": True}).encode() + b"\n")
        link.stdin.flush()
        line = link.stdout.readline()
        if not line:
            link.stdin.close()
            raise AssertionError(link.stderr.read().decode())
        link.kill()
        link.communicate()
        return json.loads(line)

    def tools(self, port=None):
        """The whole way back: forced program, reverse port and the proof on it."""
        offer = {"device": self.device, "project": self.scope, "session": "a" * 20, "connection": "b" * 32, "token": "c" * 64}
        with socket.create_server(("127.0.0.1", 0)) as server:
            server.settimeout(15)
            seen = []

            def answer():
                try:
                    peer = server.accept()[0]
                    with peer:
                        seen.append(json.loads(peer.makefile("rb").readline()))
                        peer.sendall(b"verified\n")
                        time.sleep(3)
                except OSError:
                    pass
            waiting = threading.Thread(target=answer, daemon=True)
            waiting.start()
            forward = "127.0.0.1:%d:127.0.0.1:%d" % (port or self.port, server.getsockname()[1])
            link = subprocess.Popen(self.ssh("tool", "-R", forward, "justcode-tools-v1"), stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
            try:
                link.stdin.write(json.dumps(offer).encode() + b"\n")
                link.stdin.flush()
                line = link.stdout.readline()
            except BrokenPipeError:
                line = b""
            link.kill()
            link.wait()
            return line == b"ready " + b"b" * 32 + b"\n" and seen == [offer]


def refused(command):
    done = sh(*command, input="")
    return done.returncode != 0 and "uid=" not in done.stdout


def tree():
    found = {}
    for top in ("/etc/justcode", "/usr/local/lib/justcode", "/var/lib/justcode-tools", "/home/" + USER + "/.ssh"):
        for path in sorted(Path(top).rglob("*")) if os.path.isdir(top) else []:
            found[str(path)] = (path.stat().st_uid, path.stat().st_mode, path.read_bytes() if path.is_file() else b"")
    return found


os.makedirs("/run/sshd", exist_ok=True)
for made in ("/usr/local/lib/justcode", "/etc/justcode", "/var/lib/justcode-tools"):
    assert not os.path.exists(made)
Path("/usr/bin/claude").write_text("#!/bin/sh\nexec sleep 60\n")
os.chmod("/usr/bin/claude", 0o755)
sh("ssh-keygen", "-A", check=True)
first, second = Computer("first"), Computer("second")

assert "一键配置" in first.let_in()["text"]  # No work account yet.
sh("useradd", "-m", "-U", "-s", "/bin/bash", USER, check=True)
config = Path("/etc/ssh/sshd_config")
config.write_text("Port %d\nListenAddress 127.0.0.1\nUsePAM yes\nPasswordAuthentication no\nAllowUsers root\n" % PORT)
answer = first.let_in()
assert answer["kind"] == "error" and "SSH 设置" in answer["text"], answer
assert not Path("/home/" + USER + "/.ssh").exists() and not Path("/var/lib/justcode-tools").exists()
config.write_text(config.read_text().replace("AllowUsers root\n", ""))
service = subprocess.Popen(["/usr/sbin/sshd", "-D", "-e"], stderr=open(WORK / "sshd.log", "w"))
time.sleep(1)
try:
    assert refused(first.ssh("terminal", "id"))
    answer = first.let_in()
    assert answer["kind"] == "done" and answer["changed"] is True and answer["device"] == first.device, answer
    assert first.load()["k"] == "load"
    assert first.tools(), (WORK / "sshd.log").read_text()
    print("both keys work")

    before = tree()
    assert first.let_in()["changed"] is False and tree() == before
    for kind in ("terminal", "tool"):
        assert refused(first.ssh(kind, "id")) and refused(first.ssh(kind, "-tt", "id"))
    assert refused(first.ssh("terminal", "id", account=first.device)) and refused(first.ssh("tool", "id", account=USER))
    assert not first.tools(first.port + 1 if first.port < 59999 else 40000)
    for forward in ("-W", ):
        for kind in ("terminal", "tool"):
            done = sh(*first.ssh(kind, forward, "127.0.0.1:%d" % PORT, "x")[:-1], input="")
            assert "SSH-2.0" not in done.stdout and done.returncode != 0, done
    print("nothing else is reachable")

    assert not second.tools() and second.let_in()["changed"] is True
    assert second.load()["k"] == "load" and second.tools() and first.load()["k"] == "load" and first.tools()
    assert len(Path("/home/" + USER + "/.ssh/authorized_keys").read_text().splitlines()) == 2
    print("a second computer keeps the first")

    # Limits written for the account by the status line reach both.
    home = pwd.getpwnam(USER).pw_dir
    for spent, used in ((0, None), (9, 12)):
        report = {"session_id": "11111111-1111-4111-8111-111111111111", "cost": {"total_api_duration_ms": spent}}
        if used:
            report["rate_limits"] = {"five_hour": {"used_percentage": used, "resets_at": time.time() + 3600}}
        sh("runuser", "-u", USER, "--", "env", "HOME=" + home, "/usr/bin/python3", "-I", "-B", "/usr/local/lib/justcode/status.py", input=json.dumps(report), check=True)
    assert first.load()["limits"]["five"][0] == second.load()["limits"]["five"][0] == 12
    print("limits are the same on both")

    third = Computer("third")
    wrong = dict(third.keys["tool"][1], device=first.device)
    assert third.let_in(tool=wrong)["kind"] == "error" and third.let_in(user="root")["kind"] == "error"
    keys = Path("/home/" + USER + "/.ssh/authorized_keys")
    kept = keys.read_text()
    keys.write_text(kept + "ssh-rsa " + third.keys["terminal"][1]["publicKey"] + "\n")
    before = tree()
    assert "已有 SSH 登录配置" in third.let_in()["text"] and tree() == before
    assert first.let_in()["changed"] is False
    keys.write_text(kept)
    print("other logins are left alone")

    # A tool account from the manual steps, with its home elsewhere: only the missing terminal key is added.
    sh("useradd", "-m", "-U", "-s", "/bin/sh", third.device, check=True)
    assert "不是由程序创建的" in third.let_in()["text"]
    made = Path("/etc/justcode") / (third.device + ".json")
    made.write_text((Path("/etc/justcode") / (first.device + ".json")).read_text().replace(first.device, third.device))
    before = made.read_bytes()
    assert third.let_in()["changed"] is True and third.load()["k"] == "load" and made.read_bytes() == before
    assert not Path("/var/lib/justcode-tools", third.device).exists() and third.let_in()["changed"] is False
    print("a manual setup is kept")
finally:
    service.terminate()
print("ok")
