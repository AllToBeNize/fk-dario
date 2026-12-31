"""Rules handed to a new conversation, and the read-only list of skills. Synthetic data only."""
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from test_status import load

PROJECT, DEVICE = "a" * 32, "jct_" + "b" * 24


class RuleTests(unittest.TestCase):
    def launch(self, **extra):
        request = {"project": PROJECT, "id": "11111111-1111-4111-8111-111111111111", "resume": False,
                   "model": None, "effort": None, "mode": "default", "link": None, **extra}
        with mock.patch.dict(os.environ, {"HOME": "/home/fixture"}):
            return load("terminal").launch(request, PROJECT, DEVICE, "/usr/bin/claude")[0]

    def test_rules_become_one_argument(self):
        text = "合成规则\n--dangerously-skip-permissions; $(x)"
        argv = self.launch(rules=text)
        self.assertEqual(argv[argv.index("--append-system-prompt") + 1], text)
        self.assertNotIn("--append-system-prompt", self.launch())

    def test_wrong_rules_are_refused(self):
        for bad in ("", "-x", "a\0b", 5, None, ["a"], "长" * 40000):
            with self.assertRaises(ValueError):
                self.launch(rules=bad)
        with self.assertRaises(ValueError):
            self.launch(extra="x")

    def test_the_command_is_greeted_by_its_own_name(self):
        terminal = load("terminal")
        for command, size in (("justcode-terminal-v2", 1025), ("justcode-terminal-v3", 262145)):
            sent, stdin = [], mock.Mock()
            stdin.buffer.raw.readline.return_value = b"{}"
            with mock.patch.object(terminal, "send", lambda fd, data: sent.append(data)), mock.patch.object(terminal.sys, "stdin", stdin), \
                    mock.patch.object(terminal.os, "geteuid", lambda: 1001, create=True), mock.patch.object(terminal.os, "access", lambda *_: True), \
                    mock.patch.object(terminal.os.path, "isabs", lambda _: True), mock.patch.object(terminal.signal, "alarm", mock.Mock(), create=True):
                with self.assertRaises(ValueError):
                    terminal.lasting(PROJECT, DEVICE, "/usr/bin/claude", command)
            self.assertEqual(sent, [command.encode() + b"\n"])
            stdin.buffer.raw.readline.assert_called_once_with(size)


class SkillTests(unittest.TestCase):
    def test_list(self):
        with tempfile.TemporaryDirectory() as home:
            def put(name, text):
                path = Path(home, ".claude", name)
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(text, encoding="utf-8")
                return path
            put("skills/tidy/SKILL.md", "---\nname: tidy-up\ndescription: >\n  first line\n  second line\ndisable-model-invocation: true\n---\nsecret body")
            put("skills/plain/SKILL.md", "no header")
            put("skills/hidden/SKILL.md", "---\nuser-invocable: false\ndescription: x\n---\n")
            put("skills/.trash/old/SKILL.md", "---\nname: old\n---\n")
            put("skills/odd/SKILL.md", "---\nname: \"bad name;\"\ndescription: 'quoted'\n---\n")
            for plugin in ("kit", "off"):
                put("plugins/cache/%s/skills/deploy/SKILL.md" % plugin, "---\ndescription: ship it\n---\n")
            put("plugins/installed_plugins.json", json.dumps({"version": 2, "plugins": {
                x + "@market": [{"installPath": str(Path(home, ".claude/plugins/cache", x))}] for x in ("kit", "off")}}))
            put("settings.json", json.dumps({"enabledPlugins": {"kit@market": True, "off@market": False}, "env": {"KEY": "private"}}))
            found = load("chat").skills(home)
        self.assertEqual({x["name"]: x["about"] for x in found}, {"tidy-up": "first line second line", "plain": "", "odd": "quoted", "kit:deploy": "ship it"})
        self.assertEqual([x["name"] for x in found if x["manual"]], ["tidy-up"])
        self.assertNotIn("private", json.dumps(found))
        self.assertNotIn("secret body", json.dumps(found))

    def test_nothing_installed(self):
        with tempfile.TemporaryDirectory() as home:
            self.assertEqual(load("chat").skills(home), [])


if __name__ == "__main__":
    unittest.main()
