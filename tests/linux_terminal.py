"""Workstation WSL only. Synthetic CLI, no network or credentials."""
import base64
import json
import os
from pathlib import Path
import select
import subprocess
import sys
import uuid
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from gateway import terminal

project = "a" * 32
device = "jct_" + "b" * 24
req = dict(id=str(uuid.UUID(int=1)), project=project, resume=False, mode="default",
           model=None, effort="high", link="c" * 20)
argv, env = terminal.launch(req, project, device, "/fixture")
assert argv[-1] == "/etc/justcode/" + device + ".json"
assert argv[argv.index("--permission-mode") + 1] == "default"
assert "--restricted" not in argv and "--allowedTools" not in argv
assert argv[argv.index("--tools") + 1] == "AskUserQuestion" and "--strict-mcp-config" in argv
assert env["JUSTCODE_SESSION"] == req["link"]
plan, _ = terminal.launch({**req, "mode": "plan"}, project, device, "/fixture")
assert plan[plan.index("--permission-mode") + 1] == "plan" and "--restricted" not in plan
allpass, _ = terminal.launch({**req, "mode": "allpass"}, project, device, "/fixture")
assert allpass[allpass.index("--permission-mode") + 1] == "bypassPermissions"
assert "--restricted" not in allpass
assert allpass[allpass.index("--tools") + 1] == "AskUserQuestion" and "--strict-mcp-config" in allpass
assert allpass[allpass.index("--mcp-config") + 1] == "/etc/justcode/" + device + ".json"
for bad in (dict(project="b"*32), dict(link="../"), dict(mode="bypassPermissions"),
            dict(model="--help"), dict(resume=1), dict(command="other")):
    try:
        terminal.launch({**req, **bad}, project, device, "/fixture")
        raise AssertionError("accepted")
    except ValueError:
        pass

if len(sys.argv) > 1:
    original = os.execve

    def fixture(path, args, environment):
        assert args == argv and environment == env
        original(sys.executable, [sys.executable, "-IB", "-c",
                 "import os;print('online',flush=True);s=input();print(os.get_terminal_size().columns,s,flush=True)"], env)

    with patch.object(os, "geteuid", return_value=1001), patch.object(os, "access", return_value=True), \
            patch.object(os, "execve", fixture):
        terminal.serve(project, device, "/fixture")
else:
    with subprocess.Popen([sys.executable, "-IB", __file__, "fixture"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, bufsize=0, env=dict(HOME=os.getcwd(),
                          SSH_ORIGINAL_COMMAND="justcode-terminal-v1")) as child:
        def line():
            assert select.select([child.stdout], [], [], 5)[0]
            return child.stdout.readline().decode().strip()
        child.stdin.write(json.dumps(req).encode()+b"\n")
        assert line() == "justcode-terminal-v1"
        value = line()
        assert value == "online", value
        child.stdin.write(b'[94,30]\n"' + base64.b64encode("中文\r".encode()) + b'"\n')
        assert line() == "中文" and line() == "94 中文"
        assert child.wait(timeout=5) == 0
    print("PTY, UTF-8, resize, options, project and MCP binding passed")
