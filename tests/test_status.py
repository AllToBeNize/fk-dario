import importlib.util
import json
import os
import sys
import tempfile
import types
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent / "gateway"


def load(name):
    for missing in ("fcntl", "pty", "termios"):  # Linux only; launch() does not use them.
        if missing not in sys.modules:
            try:
                __import__(missing)
            except ImportError:
                sys.modules[missing] = types.ModuleType(missing)
    spec = importlib.util.spec_from_file_location("gateway_" + name, ROOT / (name + ".py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class StatusTests(unittest.TestCase):
    def test_account(self):
        status = load("status")
        data = {"rate_limits": {"five_hour": {"used_percentage": 23.4, "resets_at": 1000 + 2 * 3600 + 13 * 60},
                                "seven_day": {"used_percentage": 41, "resets_at": 1000 + 3 * 86400 + 4 * 3600}},
                "context_window": {"used_percentage": 35, "total_input_tokens": 70600, "context_window_size": 200000}, "cost": {"total_cost_usd": 1.204},
                "session_id": "secret", "cwd": "/home/private"}
        line = status.account(data, 1000)
        self.assertEqual(line, "\u25c8 5h 23.4% 2h13m  7d 41% 3d4h  ctx 35% 71k/200k  $1.20")

    def test_current_model_and_effort(self):
        status = load("status")
        self.assertEqual(status.choice({"model": {"display_name": "Opus 5.6 (1M context)"}, "effort": {"level": "high"}}), "  effort high  model Opus 5.6 (1M context)")
        self.assertEqual(status.choice({"model": {"display_name": "Haiku 5.5"}}), "  model Haiku 5.5")
        for data in (None, {}, {"model": {"display_name": "\u001b[31mx"}, "effort": {"level": "x"}}, {"model": {"display_name": "a  b"}}, {"model": {"display_name": "x" * 41}}):
            self.assertEqual(status.choice(data), "")

    def test_missing_or_wrong_values(self):
        status = load("status")
        empty = "\u25c8 5h -  7d -  ctx -  $-"
        for data in (None, [], {}, {"rate_limits": None, "cost": {"total_cost_usd": "x"}},
                     {"rate_limits": {"five_hour": {"used_percentage": True, "resets_at": "\u001b[31m"}}, "context_window": {"used_percentage": None}}):
            self.assertEqual(status.account(data, 1000), empty)

    def test_launch_adds_status_only_when_installed(self):
        terminal = load("terminal")
        os.environ.setdefault("HOME", "/home/fixture")
        request = {"project": "a" * 32, "id": "11111111-1111-4111-8111-111111111111", "resume": False,
                   "model": None, "effort": None, "mode": "default", "link": None}
        launch = lambda: terminal.launch(request, "a" * 32, "jct_" + "b" * 24, "/usr/bin/claude")[0]
        original = terminal.STATUS
        with tempfile.TemporaryDirectory() as folder:
            try:
                terminal.STATUS = os.path.join(folder, "status file.py")
                self.assertNotIn("--settings", launch())
                Path(terminal.STATUS).write_text("")
                argv = launch()
                line = json.loads(argv[argv.index("--settings") + 1])["statusLine"]
                self.assertEqual(line["type"], "command")
                self.assertIn("'" + terminal.STATUS + "'", line["command"])
                self.assertIn("--strict-mcp-config", argv)
                self.assertNotIn("hooks", json.loads(argv[argv.index("--settings") + 1]))
                Path(folder, "ask.py").write_text("")
                argv = launch()
                hook = json.loads(argv[argv.index("--settings") + 1])["hooks"]["PreToolUse"]
                self.assertEqual([x["matcher"] for x in hook], ["AskUserQuestion"])
                self.assertEqual(argv[argv.index("--tools") + 1], "AskUserQuestion")
            finally:
                terminal.STATUS = original


if __name__ == "__main__":
    unittest.main()
