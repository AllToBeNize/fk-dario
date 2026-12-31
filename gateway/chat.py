"""View of one official transcript, and the user's own answers to questions Claude asks in it.

Started by terminal.py for the same authorized key. Follows only the requested session of this account,
writes only the CLAUDE.md files named in rule_path, and never reads credentials. Of the settings it reads which plugins are on."""
import collections
import glob
import hashlib
import json
import os
import re
import runpy
import select
import socket
import stat
import struct
import sys
import time
import uuid

VERSION = 9
HISTORY = 1500
LINE = 24 * 1024 * 1024


def check(value):
    if not value:
        raise ValueError("chat unavailable")


def cut(value, limit):
    """Shortens long strings inside tool input so one call cannot flood the client."""
    if isinstance(value, str):
        return value if len(value) <= limit else value[:limit] + "…"
    if isinstance(value, dict):
        return {str(k)[:80]: cut(v, limit) for k, v in list(value.items())[:40]}
    if isinstance(value, list):
        return [cut(v, limit) for v in value[:40]]
    return value


def plain(content):
    if isinstance(content, str):
        return content
    if not isinstance(content, list):
        return ""
    return "\n".join(x["text"] for x in content if isinstance(x, dict) and x.get("type") == "text" and isinstance(x.get("text"), str))


def clean(text):
    """User text as typed. Returns None for entries the official client adds by itself."""
    text = re.sub(r"<system-reminder>.*?</system-reminder>", "", text, flags=re.S)
    name = re.search(r"<command-name>\s*(.*?)\s*</command-name>", text, re.S)
    if name:
        args = re.search(r"<command-args>\s*(.*?)\s*</command-args>", text, re.S)
        return (name[1] + " " + (args[1] if args else "")).strip()
    if re.match(r"\s*<(local-command|command-|bash-|task-notification)", text):
        return None
    return text.strip() or None


def events(entry):
    if not isinstance(entry, dict) or entry.get("isSidechain"):
        return
    kind, base = entry.get("type"), {"id": entry.get("uuid"), "at": entry.get("timestamp")}
    if kind == "system" and entry.get("subtype") == "compact_boundary":
        yield dict(base, k="note", t="compact")
    if kind == "attachment":
        # A message sent while Claude was working is stored as an attachment of the running turn.
        extra = entry.get("attachment")
        if isinstance(extra, dict) and extra.get("type") == "queued_command" and extra.get("commandMode", "prompt") == "prompt":
            text = clean(plain(extra.get("prompt")))
            if text:
                yield dict(base, k="user", t=cut(text, 60000))
    message = entry.get("message")
    if kind not in ("user", "assistant") or not isinstance(message, dict):
        return
    content = message.get("content")
    if kind == "user":
        if isinstance(content, list):
            for part in content:
                if isinstance(part, dict) and part.get("type") == "tool_result":
                    yield dict(base, k="result", tool=part.get("tool_use_id"), error=part.get("is_error") is True,
                               t=cut(plain(part.get("content")), 6000))
        if entry.get("isMeta") or entry.get("isCompactSummary"):
            return
        text = clean(plain(content))
        if text and text.startswith("[Request interrupted"):
            yield dict(base, k="note", t="stopped")
        elif text:
            yield dict(base, k="user", t=cut(text, 60000))
        return
    for part in content if isinstance(content, list) else []:
        if not isinstance(part, dict):
            continue
        if part.get("type") == "text" and isinstance(part.get("text"), str) and part["text"].strip():
            yield dict(base, k="text", t=cut(part["text"], 200000), error=entry.get("isApiErrorMessage") is True)
        elif part.get("type") == "tool_use":
            yield dict(base, k="tool", tool=part.get("id"), name=str(part.get("name"))[:120], input=cut(part.get("input"), 20000))


class Reader:
    """Turns appended transcript lines into events. After a rewind, later entries of the old branch are withdrawn."""

    def __init__(self):
        self.order = {}
        self.answered = 0

    def feed(self, raw):
        try:
            entry = json.loads(raw)
        except ValueError:
            return []
        if not isinstance(entry, dict):
            return []
        found = list(events(entry))
        parent = self.order.get(entry.get("parentUuid"))
        number = len(self.order) + 1
        if isinstance(entry.get("uuid"), str):
            self.order.setdefault(entry["uuid"], number)
        if entry.get("type") == "user" and any(x["k"] == "user" for x in found) and parent is not None and parent < self.answered:
            found.insert(0, {"k": "cut", "n": parent})
            self.answered = parent
        if any(x["k"] == "text" for x in found):
            self.answered = number
        for item in found:
            item.setdefault("n", number)
        return found


def locate(home, session):
    for path in glob.glob(os.path.join(glob.escape(home), ".claude", "projects", "*", session + ".jsonl")):
        info = os.lstat(path)
        if stat.S_ISREG(info.st_mode) and (not hasattr(os, "getuid") or info.st_uid == os.getuid()):
            return path
    return None


def lines(source):
    """Complete lines only. An unfinished one is read again later; an oversized one is skipped."""
    while True:
        start = source.tell()
        raw = source.readline(LINE)
        if not raw:
            return
        if not raw.endswith(b"\n"):
            if len(raw) < LINE:
                source.seek(start)
                return
            while raw and not raw.endswith(b"\n"):
                raw = source.readline(LINE)
            continue
        yield raw


def ask(session, message):
    """Talks to the waiting question hook of this conversation. None when nothing is being asked."""
    if not hasattr(socket, "SO_PEERCRED"):
        return None
    try:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as link:
            link.settimeout(2)
            link.connect("\0justcode-ask-" + session)
            peer = link.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, struct.calcsize("3i"))
            check(struct.unpack("3i", peer)[1] == os.getuid())
            link.sendall(json.dumps(message).encode() + b"\n")
            data = b""
            while not data.endswith(b"\n"):
                part = link.recv(65536)
                check(part and len(data) < 1024 * 1024)
                data += part
            return json.loads(data)
    except (OSError, ValueError):
        return None


def follow(home, session, write, ended, question=ask):
    path = locate(home, session)
    if path is None:
        write({"k": "live", "v": VERSION})
        while path is None:
            if ended(.5):
                return
            path = locate(home, session)
    reader = Reader()
    with open(path, "rb") as source:
        recent = collections.deque(maxlen=HISTORY)
        for raw in lines(source):
            for item in reader.feed(raw):
                if item["k"] == "cut":
                    recent = collections.deque((x for x in recent if x["n"] <= item["n"]), maxlen=HISTORY)
                else:
                    recent.append(item)
        for item in recent:
            write(item)
        write({"k": "live", "v": VERSION})
        asked = None
        while not ended(.3):
            for raw in lines(source):
                for item in reader.feed(raw):
                    write(item)
            found = question(session, {"get": True})
            use = found.get("use") if isinstance(found, dict) else None
            if use != asked:
                write({"k": "ask", "use": use, "questions": found["questions"]} if use else {"k": "asked"})
                asked = use


def picture(home, session, wanted):
    """An image the user attached earlier, as the official transcript kept it after view_image."""
    path, use = locate(home, session), None
    if path is None:
        return None
    with open(path, "rb") as source:
        for raw in lines(source):
            if (use or wanted).encode() not in raw:
                continue
            try:
                content = json.loads(raw)["message"]["content"]
            except (ValueError, KeyError, TypeError):
                continue
            for part in content if isinstance(content, list) else []:
                if not isinstance(part, dict):
                    continue
                if part.get("type") == "tool_use" and str(part.get("name")).endswith("view_image") and \
                        isinstance(part.get("input"), dict) and part["input"].get("id") == wanted and isinstance(part.get("id"), str):
                    use = part["id"]
                elif use and part.get("type") == "tool_result" and part.get("tool_use_id") == use:
                    for item in part["content"] if isinstance(part.get("content"), list) else []:
                        image = item.get("source") if isinstance(item, dict) and item.get("type") == "image" else None
                        if isinstance(image, dict) and isinstance(image.get("data"), str) and len(image["data"]) <= 4 * 1024 * 1024:
                            return image["data"]
                    use = None
    return None


def memory_size():
    with open("/proc/meminfo", encoding="ascii") as source:
        values = dict(line.split(":", 1) for line in source)
    total, free = (int(values[key].split()[0]) for key in ("MemTotal", "MemAvailable"))
    return [total - free, total]


def disk_size():
    info = os.statvfs("/")
    return [(info.f_blocks - info.f_bfree) * info.f_frsize // 1024, info.f_blocks * info.f_frsize // 1024]


def processor_name():
    with open("/proc/cpuinfo", encoding="utf-8", errors="replace") as source:
        return next(line.split(":", 1)[1].strip()[:80] for line in source if line.startswith("model name"))


def load(write, ended, project=""):
    """Server load for the title bar, measured by the status line helper next to this file."""
    folder = os.path.dirname(os.path.abspath(__file__))
    status = runpy.run_path(os.path.join(folder, "status.py"))
    keeper = status["attempt"](lambda: runpy.run_path(os.path.join(folder, "terminal.py"))["running"])
    while True:
        # Conversations that kept running on the server, by number only.
        write({"k": "load", "v": VERSION, "limits": status["attempt"](lambda: status["shared"](time.time())), "running": status["attempt"](lambda: sorted(keeper(project))), **{name: status["attempt"](status[key]) for name, key in (("cpu", "processor"), ("memory", "memory"), ("disk", "disk"))},
               "size": {name: status["attempt"](read) for name, read in (
                   ("cores", os.cpu_count), ("model", processor_name), ("memory", memory_size), ("disk", disk_size))}})
        if ended(3):
            return


def header(path):
    """The few plain values at the top of a SKILL.md. Its instructions are not read out."""
    with open(path, encoding="utf-8", errors="replace") as source:
        lines = source.read(65536).splitlines()
    values, key = {}, None
    if not lines or lines[0].strip() != "---":
        return values
    for line in lines[1:]:
        if line.strip() == "---":
            break
        found = re.match(r"([A-Za-z_-]+):\s*(.*)$", line)
        if found:
            key, value = found.group(1), found.group(2).strip()
            values[key] = "" if re.fullmatch(r"[>|][+-]?", value) else value
        elif key and line[:1].isspace() and line.strip():
            values[key] = (values[key] + " " + line.strip()).strip()
    return {k: v[1:-1] if len(v) > 1 and v[0] == v[-1] and v[0] in "'\"" else v for k, v in values.items()}


def skills(home):
    """Skills of this account the user can type: its own, those synced from claude.ai, and those of plugins that are on."""
    root = os.path.join(home, ".claude")

    def read(name):
        try:
            with open(os.path.join(root, name), encoding="utf-8") as source:
                data = json.load(source)
            return data if isinstance(data, dict) else {}
        except (OSError, ValueError):
            return {}
    places = [("个人", os.path.join(root, "skills"), ""), ("claude.ai 同步", os.path.join(root, "skills", "synced"), "")]
    enabled, plugins = read("settings.json").get("enabledPlugins"), read("plugins/installed_plugins.json").get("plugins")
    for name, installed in (plugins.items() if isinstance(plugins, dict) else ()):
        if isinstance(enabled, dict) and enabled.get(name) is False:
            continue
        for item in installed if isinstance(installed, list) else [installed]:
            if isinstance(item, dict) and isinstance(item.get("installPath"), str):
                short = name.split("@")[0]
                places.append(("插件 " + short[:60], os.path.join(item["installPath"], "skills"), short + ":"))
    found = {}
    for source, folder, prefix in places:
        for path in sorted(glob.glob(os.path.join(glob.escape(folder), "*", "SKILL.md"))):
            try:
                values = header(path)
            except OSError:
                continue
            if values.get("user-invocable", "").lower() == "false":
                continue
            name = values.get("name", "")
            if not re.fullmatch(r"[\w.-]{1,64}", name):
                name = os.path.basename(os.path.dirname(path))
            found.setdefault(prefix + name, {"name": prefix + name, "about": values.get("description", "")[:500], "source": source,
                                             "manual": values.get("disable-model-invocation", "").lower() == "true"})
    return list(found.values())[:300]


RULE_LIMIT = 40000


def rule_path(home, project, key):
    """CLAUDE.md of the account, of all JustCode projects, or of a single one. The client cannot name any other file."""
    check(isinstance(key, str) and re.fullmatch("([0-9a-f]{32}|all)?", key) and re.fullmatch("[0-9a-f]{32}", project))
    root = os.path.join(os.path.realpath(home), ".claude")
    if key == "all":
        return os.path.join(root, "justcode", "CLAUDE.md")
    return os.path.join(root, "justcode", project, key, "CLAUDE.md") if key else os.path.join(root, "CLAUDE.md")


def rule_read(path):
    """Text of the file, empty without one. None when it is not a plain, short text file in its own place."""
    try:
        if not os.path.lexists(path):
            return "" if os.path.realpath(path) == path else None
        if os.path.realpath(path) != path or not os.path.isfile(path) or os.path.getsize(path) > RULE_LIMIT:
            return None
        with open(path, encoding="utf-8", newline="") as source:
            return source.read()
    except (OSError, ValueError):
        return None


def rule(home, project, request):
    """Reads one file, or replaces it when it still is what the user was looking at."""
    path = rule_path(home, project, request["rule"])
    now = rule_read(path)
    if now is None or "text" not in request:
        return {"k": "rule"} if now is None else {"k": "rule", "text": now}
    text = request["text"]
    check(isinstance(text, str) and "\0" not in text and len(text.encode("utf-8")) <= RULE_LIMIT)
    if hashlib.sha256(now.encode("utf-8")).hexdigest() != request["before"]:
        return {"k": "rule", "text": now, "ok": False}
    if text:
        os.makedirs(os.path.dirname(path), 0o700, exist_ok=True)
        temp = path + ".justcode-new"
        try:
            with open(temp, "w", encoding="utf-8", newline="") as target:
                target.write(text)
                target.flush()
                os.fsync(target.fileno())
            os.replace(temp, path)
        finally:
            if os.path.lexists(temp):
                os.unlink(temp)
    elif os.path.lexists(path):
        os.unlink(path)
    return {"k": "rule", "text": text, "ok": rule_read(path) == text}


def main(project):
    check(os.geteuid() != 0 and os.environ.get("SSH_ORIGINAL_COMMAND") == "justcode-chat-v1")
    raw = sys.stdin.buffer.readline(262144)
    check(raw.endswith(b"\n"))
    request = json.loads(raw)
    check(request.pop("project") == project and set(request) in ({"id"}, {"id", "picture"}, {"id", "answer"}, {"load"}, {"skills"}, {"rule"}, {"rule", "text", "before"}))
    if "id" in request:
        check(str(uuid.UUID(request["id"])) == request["id"])

    def write(item):
        sys.stdout.buffer.write(json.dumps(item, ensure_ascii=False).encode("utf-8", "replace") + b"\n")
        sys.stdout.buffer.flush()

    def ended(wait):
        # The client never sends more input, so readable means the connection has closed.
        return bool(select.select([0], [], [], wait)[0])

    if "rule" in request:
        write(rule(os.environ["HOME"], project, request))
    elif "skills" in request:
        write({"k": "skills", "items": skills(os.environ["HOME"])})
    elif "load" in request:
        load(write, ended, project)
    elif "answer" in request:
        answer = request["answer"]
        check(isinstance(answer, dict) and set(answer) in ({"use", "answers"}, {"use", "skip"}))
        write({"k": "answered", "ok": (ask(request["id"], answer) or {}).get("ok") is True})
    elif "picture" in request:
        check(re.fullmatch("img-[0-9a-f]{16}", request["picture"]))
        write({"k": "picture", "data": picture(os.environ["HOME"], request["id"], request["picture"])})
    else:
        follow(os.environ["HOME"], request["id"], write, ended)


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except Exception:
        # No request data or conversation text in diagnostics.
        sys.exit(1)
