"""Hooks of a JustCode conversation: changed rules, see rules(), and AskUserQuestion.

The second lets the user answer in the JustCode window instead of the terminal dialog.

Listens on a socket only this account can use, stores nothing, and never answers by itself. Without a connected window
it ends silently and the official dialog appears as usual."""
import difflib
import json
import os
import socket
import struct
import sys
import time
import uuid

PATIENCE = 20  # Seconds without the window before the official dialog takes over.


def address(session):
    return "\0justcode-ask-" + session


def same_user(connection):
    raw = connection.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, struct.calcsize("3i"))
    return struct.unpack("3i", raw)[1] == os.getuid()


def receive(connection, limit):
    data = b""
    while not data.endswith(b"\n"):
        part = connection.recv(65536)
        if not part or len(data) + len(part) > limit:
            raise ValueError("incomplete")
        data += part
    return json.loads(data)


def decide(message, use, questions):
    """The hook output for one message from the window, or None when it is not a valid answer to these questions."""
    if not isinstance(message, dict) or message.get("use") != use:
        return None
    output = {"hookEventName": "PreToolUse"}
    if message.get("skip") is True:
        return dict(output, permissionDecision="deny",
                    permissionDecisionReason="The user chose to skip these questions. Continue with your best judgment and state your assumptions.")
    answers = message.get("answers")
    if not isinstance(answers, dict) or set(answers) != {x["question"] for x in questions}:
        return None
    if not all(isinstance(x, str) and 0 < len(x.strip()) and len(x) <= 8000 for x in answers.values()):
        return None
    return dict(output, permissionDecision="allow", updatedInput={"questions": questions, "answers": answers})


def watched():
    """False while the conversation runs on without a window. The question then waits for the user to come back."""
    name = os.environ.get("JUSTCODE_KEEPER", "")
    if not name:
        return True
    try:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as keeper:
            keeper.settimeout(2)
            keeper.connect("\0" + name)
            if not same_user(keeper):
                return True
            keeper.sendall(b'{"info": true}\n')
            return receive(keeper, 1024).get("attached") is not False
    except (OSError, ValueError):
        return True


def serve(server, use, questions, allowed=same_user, now=time.monotonic, present=watched):
    server.settimeout(1)
    seen = now()
    while now() - seen < PATIENCE:
        if not present():
            seen = now()
        try:
            connection = server.accept()[0]
        except socket.timeout:
            continue
        with connection:
            try:
                connection.settimeout(2)
                if not allowed(connection):
                    continue
                message = receive(connection, 262144)
                seen = now()
                if message == {"get": True}:
                    reply, decision = {"use": use, "questions": questions}, None
                else:
                    decision = decide(message, use, questions)
                    reply = {"ok": decision is not None}
                connection.sendall(json.dumps(reply).encode() + b"\n")
            except (OSError, ValueError):
                continue
            if decision is not None:
                return decision
    return None


ROOM = 9000  # The official limit for one hook is 10,000 characters.
LAYERS = {"account": "账号", "all": "所有项目", "project": "当前项目"}


def rule_text(path):
    """None when the file cannot be read as it should be. That is not the same as an empty rule."""
    try:
        if not os.path.lexists(path):
            return ""
        if os.path.realpath(path) != path or not os.path.isfile(path) or os.path.getsize(path) > 40000:
            return None
        with open(path, encoding="utf-8") as source:
            return source.read().strip()
    except (OSError, ValueError):
        return None


def told(old, new, room):
    if not new:
        return "已清空，之前的内容不再适用。"
    if len(new) <= room:
        return "现在的完整内容如下，取代之前的：\n\n" + new
    text = "\n".join(list(difflib.unified_diff(old.splitlines(), new.splitlines(), lineterm="", n=2))[2:]) if old else new
    start = "改动如下，其余不变：\n\n" if old else "内容如下：\n\n"
    return start + (text if len(text) <= room else text[:room] + "\n\n（内容太长，后面的没有附上，新对话会带上完整内容。）")


def rules(data, home, project, rule):
    """Text of the CLAUDE.md files that changed since this conversation last heard of them, or None."""
    session, event = data["session_id"], data["hook_event_name"]
    if str(uuid.UUID(session)) != session or event not in ("UserPromptSubmit", "SessionStart"):
        return None
    root = os.path.join(os.path.realpath(home), ".claude")
    path = os.path.join(root, "justcode", "conversations", session + ".json")
    now = {"account": rule_text(os.path.join(root, "CLAUDE.md")), "all": rule_text(os.path.join(root, "justcode", "CLAUDE.md")),
           "project": rule_text(os.path.join(root, "justcode", project, rule, "CLAUDE.md")) if rule != "-" else ""}
    try:
        with open(path, encoding="utf-8") as source:
            state = json.load(source)
    except (OSError, ValueError):
        state = {"base": {}, "seen": {}}
    # Compaction brings back the text of the start. The account's own file is read again by the official client.
    seen = dict(state["base"] if event == "SessionStart" else state["seen"])
    if "account" not in seen and now["account"] is not None:
        seen["account"] = now["account"]
    changed = [key for key in LAYERS if now[key] is not None and now[key] != seen.get(key, "")]
    parts = ["## " + LAYERS[key] + "的 CLAUDE.md\n\n" + told(seen.get(key, ""), now[key], ROOM // len(changed) - 200) for key in changed]
    seen.update({key: now[key] for key in changed})
    if seen != state["seen"]:
        try:
            os.makedirs(os.path.dirname(path), 0o700, exist_ok=True)
            with open(path + ".new", "w", encoding="utf-8") as target:
                json.dump(dict(state, seen=seen), target)
            os.replace(path + ".new", path)
        except OSError:
            pass  # Said once more with the next message.
    return "用户改了规则，从现在起按新的执行。有冲突时，以后面更具体的为准。\n\n" + "\n\n".join(parts) if parts else None


def main():
    if sys.argv[1:2] == ["rules"]:
        data = json.loads(sys.stdin.buffer.read(4 * 1024 * 1024))
        text = rules(data, os.environ["HOME"], *sys.argv[2:4])
        if text:
            print(json.dumps({"hookSpecificOutput": {"hookEventName": data["hook_event_name"], "additionalContext": text}}), flush=True)
        return
    data = json.loads(sys.stdin.buffer.read(1024 * 1024))
    session, questions = data["session_id"], data["tool_input"]["questions"]
    if data["tool_name"] != "AskUserQuestion" or str(uuid.UUID(session)) != session or not all(isinstance(x["question"], str) for x in questions):
        return
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as server:
        server.bind(address(session))
        server.listen(4)
        decision = serve(server, str(data.get("tool_use_id") or uuid.uuid4()), questions)
    if decision is not None:
        print(json.dumps({"hookSpecificOutput": decision}), flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        pass  # The official dialog appears instead.
