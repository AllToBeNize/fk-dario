"""Update the fixed session entry. Runs once as root over the management connection. No network, accounts or services."""
import glob
import hashlib
import json
import os
import stat
import subprocess
import sys
import time

FOLDER = "/usr/local/lib/justcode"
NAMES = ("status.py", "chat.py", "ask.py", "terminal.py")  # The entry is replaced last, once its helpers are in place.


CONFIG = "/etc/justcode"


class Refused(Exception):
    pass


def digest(data):
    return hashlib.sha256(data).hexdigest()


def trusted(path, directory=False):
    info = os.lstat(path)
    kind = stat.S_ISDIR if directory else stat.S_ISREG
    if not kind(info.st_mode) or info.st_uid != 0 or info.st_mode & 0o022:
        raise Refused("ownership")


def read(path):
    try:
        trusted(path)
    except FileNotFoundError:
        return None
    with open(path, "rb") as source:
        return source.read(262144)


def write(path, data):
    temp = path + ".new"
    fd = os.open(temp, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o644)
    try:
        with os.fdopen(fd, "wb") as target:
            target.write(data)
            target.flush()
            os.fchmod(target.fileno(), 0o644)
            os.fsync(target.fileno())
        os.replace(temp, path)
    finally:
        if os.path.exists(temp):
            os.unlink(temp)


def probe(path):
    result = subprocess.run(["/usr/bin/python3", "-I", "-B", path], input=b"{}", capture_output=True, timeout=10,
                            user="nobody", group="nogroup", extra_groups=[], cwd="/", env={"PATH": "/usr/bin:/bin"})
    lines = result.stdout.decode("utf-8").splitlines()
    if result.returncode or len(lines) != 2 or not all(line.startswith("\u25c8 ") for line in lines) or "mem -" in lines[1]:
        raise Refused("probe")


def adapters(config):
    """Tool adapters named by the administrator's own configuration. The client cannot choose a path."""
    found = {}
    for path in sorted(glob.glob(os.path.join(glob.escape(config), "jct_*.json"))):
        trusted(path)
        with open(path, encoding="utf-8") as source:
            args = json.load(source)["mcpServers"]["justcode"]["args"]
        if len(args) != 5 or args[:2] != ["-I", "-B"] or args[3] != "mcp" or not os.path.isabs(args[2]) or not args[2].endswith(".py"):
            raise Refused("adapter")
        trusted(os.path.dirname(args[2]), True)
        found[args[2]] = read(args[2])
    return found


def tools(link, config):
    """What to replace, and a word for the client. An adapter that somebody changed is left alone."""
    try:
        found = adapters(config)
    except (Refused, OSError, ValueError, KeyError, TypeError):
        return {}, "changed"
    new = link["text"].encode("utf-8")
    old = {path: data for path, data in found.items() if data != new}
    if any(data is None or digest(data) not in link["known"] for data in old.values()):
        return {}, "changed"
    return old, "current" if found else "missing"


def run(request, folder=FOLDER, check=probe, config=CONFIG):
    files = {name: request["files"][name].encode("utf-8") for name in NAMES}
    if set(request) != {"action", "files", "known", "link"} or request["action"] not in ("check", "install"):
        raise Refused("request")
    trusted(folder, True)
    before = {name: read(os.path.join(folder, name)) for name in NAMES}
    if before["terminal.py"] is None:
        raise Refused("missing")
    old, note = tools(request["link"], config)
    if before == files and not old:
        return {"state": "current", "tools": note}
    # Never overwrite an entry somebody changed on the server.
    if digest(before["terminal.py"]) not in request["known"] + [digest(files["terminal.py"])]:
        raise Refused("changed")
    if request["action"] == "check":
        return {"state": "outdated", "tools": note}
    for name in NAMES:
        compile(files[name], name, "exec")
    adapter = request["link"]["text"].encode("utf-8")
    compile(adapter, "link.py", "exec")
    stamp = time.strftime("%Y%m%d-%H%M%S")
    for name in NAMES:
        if before[name] is not None:
            write(os.path.join(folder, name + ".backup-" + stamp), before[name])
    for path, data in old.items():
        write(path + ".backup-" + stamp, data)
    try:
        for path in old:
            write(path, adapter)
        for name in NAMES:
            path = os.path.join(folder, name)
            write(path, files[name])
            if name == "status.py":
                check(path)
        if any(read(os.path.join(folder, name)) != files[name] for name in NAMES) or any(read(path) != adapter for path in old):
            raise Refused("verify")
    except BaseException:
        for path, data in old.items():
            write(path, data)
        for name in reversed(NAMES):
            path = os.path.join(folder, name)
            if before[name] is None:
                if os.path.lexists(path):
                    os.unlink(path)
            else:
                write(path, before[name])
        raise
    return {"state": "installed", "backup": stamp, "tools": note}


def main():
    try:
        result = run(json.loads(sys.stdin.buffer.readline(400000)))
    except Refused as error:
        result = {"state": "refused", "reason": str(error)}
    except Exception:
        result = {"state": "refused", "reason": "failed"}
    print(json.dumps(result), flush=True)


if __name__ == "__main__":
    main()
