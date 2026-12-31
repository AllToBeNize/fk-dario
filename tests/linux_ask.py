"""Linux only: the real hook process and the real client side over the abstract socket. Synthetic questions, no Claude."""
import json
import os
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)
from gateway import chat  # noqa: E402

SESSION = "00000000-0000-4000-8000-000000000001"
QUESTIONS = [{"question": "布局？", "header": "布局", "options": [{"label": "居中", "description": ""}, {"label": "靠左", "description": ""}], "multiSelect": False}]


def hook():
    process = subprocess.Popen([sys.executable, "-I", "-B", os.path.join(ROOT, "gateway", "ask.py")], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    process.stdin.write(json.dumps({"session_id": SESSION, "tool_name": "AskUserQuestion", "tool_use_id": "t1", "tool_input": {"questions": QUESTIONS}}).encode())
    process.stdin.close()
    for _ in range(50):
        found = chat.ask(SESSION, {"get": True})
        if found:
            return process, found
        time.sleep(.1)
    raise AssertionError("hook did not listen")


assert chat.ask(SESSION, {"get": True}) is None
long = "长" * 4000
for message, decision in (({"use": "t1", "answers": {"布局？": long}}, "allow"), ({"use": "t1", "skip": True}, "deny")):
    process, found = hook()
    assert found == {"use": "t1", "questions": QUESTIONS}
    assert chat.ask(SESSION, {"use": "t1", "answers": {}}) == {"ok": False}
    assert chat.ask(SESSION, message) == {"ok": True}
    output = json.loads(process.stdout.read())["hookSpecificOutput"]
    assert process.wait(5) == 0 and output["permissionDecision"] == decision
    if decision == "allow":
        assert output["updatedInput"] == {"questions": QUESTIONS, "answers": message["answers"]}
assert chat.ask(SESSION, {"get": True}) is None
process, _ = hook()
second = subprocess.run([sys.executable, "-I", "-B", os.path.join(ROOT, "gateway", "ask.py")], capture_output=True, timeout=10,
                        input=json.dumps({"session_id": SESSION, "tool_name": "AskUserQuestion", "tool_input": {"questions": QUESTIONS}}).encode())
assert second.returncode == 0 and not second.stdout
if os.getuid() == 0:
    other = "import sys;sys.path.insert(0,%r);from gateway import chat;print(chat.ask(%r,{'get':True}))" % (ROOT, SESSION)
    assert subprocess.run([sys.executable, "-B", "-c", other], capture_output=True, user=65534, timeout=10).stdout.strip() == b"None"
process.kill()
process.wait()
print("linux question channel passed")
