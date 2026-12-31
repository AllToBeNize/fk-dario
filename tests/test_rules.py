"""CLAUDE.md files on the server, and the read-only list of skills. Synthetic data only."""
import hashlib
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from test_status import load

PROJECT, DEVICE = "a" * 32, "jct_" + "b" * 24


KEY, OTHER, ID = "c" * 32, "d" * 32, "11111111-1111-4111-8111-111111111111"


def mark(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


class RuleTests(unittest.TestCase):
    def launch(self, home, **extra):
        request = {"project": PROJECT, "id": "11111111-1111-4111-8111-111111111111", "resume": False,
                   "model": None, "effort": None, "mode": "default", "link": None, **extra}
        with mock.patch.dict(os.environ, {"HOME": home}):
            return load("terminal").launch(request, PROJECT, DEVICE, "/usr/bin/claude")[0]

    def test_a_project_gets_only_its_own_file(self):
        with tempfile.TemporaryDirectory() as home:
            home = os.path.realpath(home)
            chat = load("chat")
            self.assertEqual(chat.rule(home, PROJECT, {"rule": KEY}), {"k": "rule", "text": ""})
            self.assertTrue(chat.rule(home, PROJECT, {"rule": KEY, "text": "合成\n--x", "before": mark("")})["ok"])
            self.assertEqual(chat.rule(home, PROJECT, {"rule": KEY})["text"], "合成\n--x")
            for other in ("", OTHER):
                self.assertEqual(chat.rule(home, PROJECT, {"rule": other})["text"], "")
            self.assertEqual(chat.rule(home, "e" * 32, {"rule": KEY})["text"], "")
            start = load("terminal").begin_rules
            flags = start(home, PROJECT, KEY, ID, False)
            self.assertEqual(flags[0], "--append-system-prompt-file")
            self.assertIn("合成\n--x", Path(flags[1]).read_text(encoding="utf-8"))
            for other in (OTHER, None):
                self.assertEqual(start(home, PROJECT, other, ID[:-1] + "2", False), [])
            # Emptied means gone, and the next conversation starts without it.
            self.assertTrue(chat.rule(home, PROJECT, {"rule": KEY, "text": "", "before": mark("合成\n--x")})["ok"])
            self.assertEqual(start(home, PROJECT, KEY, ID, False), [])
            # Erasing a conversation takes these notes along.
            self.assertEqual(len(load("terminal").records(home, ID)), 2)

    def test_the_account_file_is_the_official_one(self):
        with tempfile.TemporaryDirectory() as home:
            home = os.path.realpath(home)
            chat, path = load("chat"), Path(home, ".claude", "CLAUDE.md")
            path.parent.mkdir()
            path.write_bytes("一\r\n二".encode("utf-8"))
            self.assertEqual(chat.rule(home, PROJECT, {"rule": ""})["text"], "一\r\n二")
            # Changed elsewhere: nothing is written, and the present text comes back.
            self.assertEqual(chat.rule(home, PROJECT, {"rule": "", "text": "三", "before": mark("旧")}), {"k": "rule", "text": "一\r\n二", "ok": False})
            self.assertTrue(chat.rule(home, PROJECT, {"rule": "", "text": "三", "before": mark("一\r\n二")})["ok"])
            self.assertEqual(path.read_text(encoding="utf-8"), "三")
            self.assertEqual(os.listdir(path.parent), ["CLAUDE.md"])
            path.write_bytes(b"x" * 40001)
            self.assertEqual(chat.rule(home, PROJECT, {"rule": "", "text": "", "before": mark("")}), {"k": "rule"})
            path.write_bytes(b"\xff\xfe")
            self.assertEqual(chat.rule(home, PROJECT, {"rule": ""}), {"k": "rule"})

    def test_changes_reach_the_next_message_once(self):
        with tempfile.TemporaryDirectory() as home:
            home = os.path.realpath(home)
            ask, start = load("ask"), load("terminal").begin_rules

            def put(name, text):
                path = Path(home, ".claude", name)
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(text, encoding="utf-8")

            def next_message(event="UserPromptSubmit", rule=KEY):
                return ask.rules({"session_id": ID, "hook_event_name": event}, home, PROJECT, rule)
            self.assertIsNone(next_message())
            project = "justcode/%s/%s/CLAUDE.md" % (PROJECT, KEY)
            put("CLAUDE.md", "账号甲")
            put("justcode/CLAUDE.md", "共用甲")
            put(project, "项目甲")
            put("justcode/%s/%s/CLAUDE.md" % (PROJECT, OTHER), "别的项目")
            text = Path(start(home, PROJECT, KEY, ID, False)[1]).read_text(encoding="utf-8")
            self.assertLess(text.index("共用甲"), text.index("项目甲"))
            self.assertNotIn("别的项目", text)
            self.assertIsNone(next_message())
            put(project, "项目乙")
            text = next_message()
            self.assertIn("项目乙", text)
            self.assertNotIn("共用甲", text)
            self.assertIsNone(next_message())
            put("CLAUDE.md", "账号乙")
            self.assertIn("账号乙", next_message())
            # Compaction brings the start text back, so the difference is told again. So does a resume afterwards.
            text = next_message("SessionStart")
            self.assertIn("项目乙", text)
            self.assertNotIn("账号", text)
            self.assertIsNone(next_message())
            start(home, PROJECT, KEY, ID, True)
            self.assertIsNone(next_message())
            put("justcode/CLAUDE.md", "")
            self.assertIn("已清空", next_message())
            # A file that cannot be read is no reason to call it emptied.
            put(project, "x" * 40001)
            self.assertIsNone(next_message())
            self.assertNotIn("别的项目", str(next_message()))

    def test_long_rules_fit_the_official_limit(self):
        ask = load("ask")
        old = "\n".join("第 %d 行" % i for i in range(4000))
        text = ask.told(old, old.replace("第 77 行", "改过的行"), 8800)
        self.assertIn("+改过的行", text)
        self.assertLess(len(text), 400)
        self.assertLess(len(ask.told("", old, 8800)), 9000)
        self.assertIn("没有附上", ask.told("", old, 8800))

    def test_an_old_conversation_gets_the_rules_too(self):
        with tempfile.TemporaryDirectory() as home:
            home = os.path.realpath(home)
            path = Path(home, ".claude/justcode/CLAUDE.md")
            path.parent.mkdir(parents=True)
            path.write_text("共用", encoding="utf-8")
            load("terminal").begin_rules(home, PROJECT, None, ID, True)
            self.assertIn("共用", load("ask").rules({"session_id": ID, "hook_event_name": "UserPromptSubmit"}, home, PROJECT, "-"))

    def test_no_other_file_can_be_named(self):
        with tempfile.TemporaryDirectory() as home:
            for bad in ("../x", "C" * 32, KEY + "\n", KEY + "/..", None, 5):
                with self.assertRaises(Exception):
                    load("chat").rule(home, PROJECT, {"rule": bad})
            for bad in ("../x", "", 5, ["a"], KEY + "\n"):
                with self.assertRaises(ValueError):
                    self.launch(home, rule=bad)
            for bad in ("a\0b", "长" * 14000, 5):
                with self.assertRaises(Exception):
                    load("chat").rule(home, PROJECT, {"rule": KEY, "text": bad, "before": mark("")})
            with self.assertRaises(ValueError):
                self.launch(home, extra="x")
            self.assertEqual(os.listdir(home), [])

    def test_the_command_is_greeted_by_its_own_name(self):
        terminal = load("terminal")
        for command in ("justcode-terminal-v2", "justcode-terminal-v4"):
            sent, stdin = [], mock.Mock()
            stdin.buffer.raw.readline.return_value = b"{}"
            with mock.patch.object(terminal, "send", lambda fd, data: sent.append(data)), mock.patch.object(terminal.sys, "stdin", stdin), \
                    mock.patch.object(terminal.os, "geteuid", lambda: 1001, create=True), mock.patch.object(terminal.os, "access", lambda *_: True), \
                    mock.patch.object(terminal.os.path, "isabs", lambda _: True), mock.patch.object(terminal.signal, "alarm", mock.Mock(), create=True):
                with self.assertRaises(ValueError):
                    terminal.lasting(PROJECT, DEVICE, "/usr/bin/claude", command)
            self.assertEqual(sent, [command.encode() + b"\n"])
            stdin.buffer.raw.readline.assert_called_once_with(1025)


class StartTests(unittest.TestCase):
    """The way from a client's request to the official process, stopped right before anything Linux only."""

    class Reached(Exception):
        pass

    def open(self, command, link, **extra):
        terminal, calls = load("terminal"), []
        request = {"project": PROJECT, "id": ID, "resume": True, "model": None, "effort": None, "mode": "default", "link": None, **extra}
        stdin = mock.Mock()
        stdin.buffer.raw.readline.return_value = json.dumps(request).encode() + b"\n"

        def begin(*args):
            calls.append(args)
            raise self.Reached

        def attached(*_):
            raise self.Reached
        with mock.patch.dict(os.environ, {"HOME": "/home/fixture"}), mock.patch.object(terminal, "send", attached if link else lambda *_: None), \
                mock.patch.object(terminal.sys, "stdin", stdin), mock.patch.object(terminal, "begin_rules", begin), \
                mock.patch.object(terminal, "enter", lambda _: link), mock.patch.object(terminal.os, "chdir", lambda _: None), \
                mock.patch.object(terminal.os, "geteuid", lambda: 1001, create=True), mock.patch.object(terminal.os, "access", lambda *_: True), \
                mock.patch.object(terminal.os.path, "isabs", lambda _: True), mock.patch.object(terminal.signal, "alarm", mock.Mock(), create=True):
            if link:
                terminal.send = lambda fd, data: None if data.startswith(b"justcode") else attached()
            try:
                terminal.lasting(PROJECT, DEVICE, "/usr/bin/claude", command)
            except self.Reached:
                pass
        return calls

    def test_a_new_process_gets_its_rules(self):
        self.assertEqual(self.open("justcode-terminal-v4", None, rule=KEY), [("/home/fixture", PROJECT, KEY, ID, True)])
        self.assertEqual(self.open("justcode-terminal-v2", None), [("/home/fixture", PROJECT, None, ID, True)])

    def test_a_running_one_keeps_what_it_has(self):
        self.assertEqual(self.open("justcode-terminal-v4", mock.MagicMock(), rule=KEY), [])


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
