"""Deleting one conversation. Synthetic folders only; the Linux process part is replaced."""
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

from test_status import load

terminal = load("terminal")
ONE, TWO = "00000000-0000-4000-8000-000000000001", "00000000-0000-4000-8000-000000000002"
PROJECT = "a" * 32


def names(conversation):
    return ["projects/p/%s.jsonl", "projects/q/%s.jsonl", "projects/p/%s.orphaned-5-x.jsonl", "projects/p/%s.jsonl.superseded-5",
            "projects/p/%s/subagents/a.jsonl", "projects/p/%s/tool-results/b.txt", "file-history/%s/c", "image-cache/%s/1.png",
            "session-env/%s/e", "tasks/%s/1.json", "debug/%s.txt", "todos/%s-agent.json"]


class EraseTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.home = folder.name
        self.root = Path(folder.name, ".claude")
        self.keep = [".credentials.json", "settings.json", "history.jsonl", "projects/p/memory/MEMORY.md", "projects/p/note.jsonl"]
        for name in [x % ONE for x in names(ONE)] + [x % TWO for x in names(TWO)] + self.keep:
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("x")
        self.active = set()
        for name, value in (("running", lambda project: self.active), ("finish", mock.Mock(return_value=True))):
            patch = mock.patch.object(terminal, name, value)
            patch.start()
            self.addCleanup(patch.stop)

    def files(self):
        return {x.relative_to(self.root).as_posix() for x in self.root.rglob("*") if x.is_file()}

    def test_only_this_conversation_goes(self):
        self.assertTrue(terminal.erase(PROJECT, self.home, ONE))
        self.assertEqual(self.files(), {x % TWO for x in names(TWO)} | set(self.keep))
        terminal.finish.assert_not_called()
        self.assertTrue(terminal.erase(PROJECT, self.home, ONE), "already gone")

    def test_running_one_is_ended_first(self):
        self.active = {ONE}
        terminal.finish.return_value = False
        before = self.files()
        self.assertFalse(terminal.erase(PROJECT, self.home, ONE))
        self.assertEqual(self.files(), before)
        terminal.finish.return_value = True
        self.assertTrue(terminal.erase(PROJECT, self.home, ONE))
        terminal.finish.assert_called_with(terminal.name_of(PROJECT, ONE))

    def test_only_a_plain_number_is_accepted(self):
        before = self.files()
        for bad in ("*", "", "..", "../" + ONE, ONE.upper().replace("0", "A"), ONE + "*", "{" + ONE + "}", None, 5):
            with self.assertRaises((ValueError, AttributeError, TypeError)):
                terminal.erase(PROJECT, self.home, bad)
        self.assertEqual(self.files(), before)

    def test_leftovers_are_reported(self):
        with mock.patch.object(terminal.os, "unlink", side_effect=PermissionError):
            self.assertFalse(terminal.erase(PROJECT, self.home, ONE))

    def test_links_are_not_followed(self):
        outside = Path(self.home, "outside")
        outside.mkdir()
        (outside / (ONE + ".jsonl")).write_text("keep")
        (outside / "inner.txt").write_text("keep")
        if os.name == "nt":
            # A junction needs no special permission and leads elsewhere just the same.
            import _winapi
            _winapi.CreateJunction(str(outside), str(self.root / "projects" / "link"))
            self.assertTrue(terminal.erase(PROJECT, self.home, ONE))
            self.assertEqual(sorted(x.name for x in outside.iterdir()), [ONE + ".jsonl", "inner.txt"])
            return
        try:
            os.symlink(outside, self.root / "projects" / "link", target_is_directory=True)
            os.symlink(outside, self.root / "projects" / "r" , target_is_directory=True)
            (self.root / "projects" / "s").mkdir()
            os.symlink(outside, self.root / "projects" / "s" / ONE, target_is_directory=True)
        except OSError:
            self.skipTest("links need a permission here")
        self.assertTrue(terminal.erase(PROJECT, self.home, ONE))
        self.assertEqual(sorted(x.name for x in outside.iterdir()), [ONE + ".jsonl", "inner.txt"])
        self.assertFalse(os.path.lexists(self.root / "projects" / "s" / ONE))

    def test_request(self):
        def ask(request):
            sent = []
            stdin = mock.Mock()
            stdin.buffer.raw.readline.return_value = json.dumps(request).encode() + b"\n"
            with mock.patch.object(terminal, "send", lambda fd, data: sent.append(data)), mock.patch.object(terminal.sys, "stdin", stdin), \
                    mock.patch.object(terminal.os, "geteuid", lambda: 1001, create=True), mock.patch.object(terminal.os, "access", lambda *_: True), \
                    mock.patch.object(terminal.os.path, "isabs", lambda _: True), mock.patch.object(terminal.signal, "alarm", mock.Mock(), create=True), \
                    mock.patch.dict(os.environ, {"HOME": self.home}):
                self.assertEqual(terminal.lasting(PROJECT, "jct_" + "b" * 24, "/usr/bin/claude"), 0)
            return json.loads(sent[1])["state"]
        with self.assertRaises(ValueError):
            ask({"project": "b" * 32, "delete": ONE})
        self.assertIn("projects/p/%s.jsonl" % ONE, self.files())
        self.assertEqual(ask({"project": PROJECT, "delete": ONE}), "deleted")
        self.assertNotIn("projects/p/%s.jsonl" % ONE, self.files())


if __name__ == "__main__":
    unittest.main()
