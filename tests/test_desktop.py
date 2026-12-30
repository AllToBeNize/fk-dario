"""Desktop transport tests with synthetic users. No desktop, server or Bash process is started."""
import socket
from pathlib import Path
from types import ModuleType, SimpleNamespace
import unittest
from unittest.mock import patch

base = Path(__file__).resolve().parents[1] / "maintenance"
p = ModuleType("screen_fixture")
code = b"\n".join((base / file).read_bytes() for file in ("desktop.py", "foundation.py", "provision.py"))
exec(compile(code, "screen", "exec"), p.__dict__)


class DesktopTests(unittest.TestCase):
    def test_private_socket_and_explicit_clipboard_only(self):
        args = p.screen_args(":413", "/fixture/authority", "/fixture/rfb")
        self.assertIn("-rfbport=-1", args)
        self.assertIn("-localhost=1", args)
        self.assertEqual("tcp", args[args.index("-nolisten") + 1])
        self.assertEqual("/fixture/rfb", args[args.index("-rfbunixpath") + 1])
        self.assertEqual("/fixture/authority", args[args.index("-auth") + 1])
        self.assertIn("-AcceptCutText=1", args)
        self.assertIn("-SendCutText=1", args)
        self.assertIn("-SendPrimary=0", args)
        self.assertIn("-SetPrimary=0", args)
        self.assertIn("-MaxCutText=262144", args)
        self.assertIn("-AllowOverride=desktop", args)

    def test_session_requires_ordinary_account_and_components(self):
        user = SimpleNamespace(pw_name="fixture")
        valid = dict(mode="desktop", user="fixture")
        with patch.object(p.os, "geteuid", create=True, return_value=0) as uid, \
                patch.object(p, "ordinary_account", return_value=user) as lookup, \
                patch.object(p, "packages", return_value={}) as pkgs:
            for request in [dict(valid, user="root"), dict(valid, user="jcl_fixture"), dict(mode="desktop"),
                            dict(valid, command="extra"), dict(valid, port=1), dict(valid, mode="other")]:
                self.assertRaises(p.Stop, p.screen_user, request)
            lookup.assert_not_called()
            self.assertRaises(p.Stop, p.screen_user, valid)
            pkgs.return_value = p.dependencies("desktop") | p.dependencies("screen")
            self.assertNotIn("claude-code", pkgs.return_value)
            self.assertEqual(user, p.screen_user(valid))
            lookup.assert_called_with("fixture", False)
            uid.return_value = 1001
            self.assertRaises(p.Stop, p.screen_user, valid)

    def test_channel_exit_and_partial_writes(self):
        left, right = socket.socketpair()
        with left, right, \
                patch.object(p.select, "select", side_effect=[([left, 0], [], []), ([0], [], [])]), \
                patch.object(p.os, "read", side_effect=[b"input", b""]), \
                patch.object(p.os, "write", return_value=2) as output:
            right.sendall(b"data")
            p.pipe_desktop(left, 0, 1, lambda: True)
            self.assertEqual(b"input", right.recv(5))
            self.assertEqual([b"data", b"ta"], [bytes(c.args[1]) for c in output.call_args_list])

    def test_session_cleanup_on_error(self):
        with patch.object(p.subprocess, "Popen") as launch, patch.object(p.os, "killpg", create=True) as stop:
            child = launch.return_value
            child.poll.return_value = None
            child.pid = 777
            with self.assertRaises(RuntimeError):
                with p.desktop_process(["fixture"], {}):
                    raise RuntimeError("fixture")
            stop.assert_called_once_with(777, p.signal.SIGTERM)
            child.wait.assert_called_once()


if __name__ == "__main__":
    unittest.main()
