"""PreToolUse hook for AskUserQuestion. Lets the user answer in the JustCode window instead of the terminal dialog.

Listens on a socket only this account can use, stores nothing, and never answers by itself. Without a connected window
it ends silently and the official dialog appears as usual."""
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


def main():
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
