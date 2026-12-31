import importlib.util
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

SOURCE = Path(__file__).resolve().parent.parent / "maintenance" / "entry.py"
spec = importlib.util.spec_from_file_location("entry_update", SOURCE)
entry = importlib.util.module_from_spec(spec)
spec.loader.exec_module(entry)

OLD, NEW, STATUS, CHAT = b"old = 1\n", "new = 1\n", "status = 1\n", "chat = 1\n"
LINK = "link = 2\n"


class EntryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = folder.name
        config = tempfile.TemporaryDirectory()
        self.addCleanup(config.cleanup)
        self.config = config.name
        self.write("terminal.py", OLD)
        # Ownership is a Linux property and is checked separately below.
        for name, value in (("trusted", self.trusted), ("os.fchmod", lambda *_: None)):
            target = mock.patch.object(entry, name, value) if "." not in name else mock.patch.object(entry.os, "fchmod", value, create=True)
            target.start()
            self.addCleanup(target.stop)

    @staticmethod
    def trusted(path, directory=False):
        os.lstat(path)

    def write(self, name, data):
        Path(self.folder, name).write_bytes(data)

    def files(self):
        return {p.name: p.read_bytes() for p in Path(self.folder).iterdir()}

    def run_entry(self, action="install", check=lambda path: None, known=None):
        return entry.run({"action": action, "files": {"terminal.py": NEW, "status.py": STATUS, "chat.py": CHAT, "ask.py": CHAT},
                          "known": [entry.digest(OLD)] if known is None else known,
                          "link": {"text": LINK, "known": [entry.digest(b"link = 1\n")]}}, self.folder, check, self.config)

    def adapter(self, data):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        path = Path(folder.name, "link.py")
        path.write_bytes(data)
        Path(self.config, "jct_" + "a" * 24 + ".json").write_text(json.dumps(
            {"mcpServers": {"justcode": {"command": "/usr/bin/python3", "args": ["-I", "-B", str(path), "mcp", "jct_x"]}}}))
        return path

    def test_adapter_is_updated_with_a_backup(self):
        path = self.adapter(b"link = 1\n")
        self.assertEqual(self.run_entry("check"), {"state": "outdated", "tools": "current"})
        result = self.run_entry()
        self.assertEqual((result["state"], result["tools"], path.read_text()), ("installed", "current", LINK))
        self.assertEqual(Path(str(path) + ".backup-" + result["backup"]).read_bytes(), b"link = 1\n")
        self.assertEqual(self.run_entry(), {"state": "current", "tools": "current"})
        path.write_bytes(b"link = 1\n")
        self.assertEqual(self.run_entry("check"), {"state": "outdated", "tools": "current"})

    def test_changed_adapter_is_kept(self):
        path = self.adapter(b"mine\n")
        self.assertEqual(self.run_entry()["tools"], "changed")
        self.assertEqual(path.read_bytes(), b"mine\n")

    def test_adapter_returns_after_a_failure(self):
        path = self.adapter(b"link = 1\n")
        def fail(_):
            raise entry.Refused("probe")
        with self.assertRaisesRegex(entry.Refused, "probe"):
            self.run_entry(check=fail)
        self.assertEqual(path.read_bytes(), b"link = 1\n")

    def test_check_does_not_write(self):
        self.assertEqual(self.run_entry("check"), {"state": "outdated", "tools": "missing"})
        self.assertEqual(self.files(), {"terminal.py": OLD})

    def test_install_backs_up_and_repeats_safely(self):
        result = self.run_entry()
        self.assertEqual(result["state"], "installed")
        self.assertEqual(self.files(), {"terminal.py": NEW.encode(), "status.py": STATUS.encode(), "chat.py": CHAT.encode(), "ask.py": CHAT.encode(),
                                        "terminal.py.backup-" + result["backup"]: OLD})
        self.assertEqual(self.run_entry(), {"state": "current", "tools": "missing"})

    def test_server_changes_are_kept(self):
        with self.assertRaisesRegex(entry.Refused, "changed"):
            self.run_entry(known=[])
        self.assertEqual(self.files(), {"terminal.py": OLD})

    def test_failed_probe_restores_everything(self):
        def fail(path):
            raise entry.Refused("probe")
        with self.assertRaisesRegex(entry.Refused, "probe"):
            self.run_entry(check=fail)
        files = self.files()
        self.assertEqual(files["terminal.py"], OLD)
        self.assertNotIn("status.py", files)
        self.assertNotIn("chat.py", files)

    def test_missing_entry_is_not_created(self):
        os.unlink(os.path.join(self.folder, "terminal.py"))
        with self.assertRaisesRegex(entry.Refused, "missing"):
            self.run_entry()
        self.assertEqual(self.files(), {})


class OwnershipTests(unittest.TestCase):
    def test_owner_mode_and_links(self):
        def info(mode, uid=0):
            return mock.Mock(st_mode=mode, st_uid=uid)
        for value, good in ((info(0o100644), True), (info(0o100664), False), (info(0o100644, 1000), False), (info(0o120777), False)):
            with mock.patch.object(entry.os, "lstat", return_value=value):
                if good:
                    entry.trusted("x")
                else:
                    self.assertRaises(entry.Refused, entry.trusted, "x")


if __name__ == "__main__":
    unittest.main()
