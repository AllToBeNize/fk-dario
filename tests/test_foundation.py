"""Exercise the exact bundled setup script without SSH, package changes, or real accounts."""
import base64
import contextlib
import io
import json
from pathlib import Path
import stat
import sys
import tempfile
from types import ModuleType, SimpleNamespace as Obj
import unittest
from unittest.mock import Mock, patch

root = Path(__file__).resolve().parents[1] / "maintenance"
p = ModuleType("provision_fixture")
exec(compile((root / "foundation.py").read_bytes() + b"\n" + (root / "provision.py").read_bytes(),
             "fixture", "exec"), p.__dict__)
# A synthetic public field in SSH wire format. No private key or login data.
def field(value):
    return len(value).to_bytes(4, "big") + value


def public(first=150):
    value = field(b"ssh-rsa") + field(b"\x01\x00\x01") + field(bytes([0, first]) + bytes(382) + b"\x01")
    return base64.b64encode(value).decode()


def request(**kw):
    return dict(dict(mode="foundation", action="install", user="justcode", publicKey=public(), regionConfirmed=True), **kw)


class Setup(unittest.TestCase):
    def setUp(self):
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        self.uid = self.fake(p.os, "geteuid", return_value=0, create=True)
        self.fake(p.os.path, "lexists", return_value=False)
        self.fake(p.shutil, "which", return_value=None)
        self.fake(p.Path, "is_file", side_effect=[True, False] * 10)
        self.fake(p, "note")
        self.emit = self.fake(p, "emit")
        self.info = self.fake(p, "system_info", return_value={"free": 2048})
        self.fake(p, "check_source")
        self.account = self.fake(p, "ordinary_account", return_value=Obj(pw_name="justcode"))
        self.installed = self.fake(p, "packages", return_value={"claude-code": "2.1.0-1"})
        self.deps = self.fake(p, "install_missing")
        self.install = self.fake(p, "install_claude")
        self.verify = self.fake(p, "verify_binary", return_value="2.1.0")
        self.links = self.fake(p, "link_files")

    def fake(self, *args, **kwargs):
        return self.stack.enter_context(patch.object(*args, **kwargs))

    def test_validate_before_writes(self):
        for changes in ({"regionConfirmed": False}, {"regionConfirmed": 1}, {"user": "root"}, {"user": "jcl_x"},
                        {"publicKey": public() + "\n"}, {"publicKey": "A" * 544}, {"user": "../name"},
                        {"action": "unknown"}, {"extra": True}):
            with self.subTest(changes=list(changes)):
                self.assertRaises(p.Stop, p.foundation, request(**changes))
        self.uid.return_value = 1000
        self.assertRaises(p.Stop, p.foundation, request())
        self.info.assert_not_called()
        self.links.assert_not_called()

    def test_install_and_readback(self):
        self.account.side_effect = [None, Obj(pw_name="justcode")]
        self.installed.side_effect = [{}, {"claude-code": "2.1.0-1"}]
        p.foundation(request())
        self.deps.assert_called_once_with({"gnupg", "ca-certificates", "curl"}, {})
        self.install.assert_called_once_with()
        self.verify.assert_called_once()
        self.links.assert_called_once_with("justcode", public(), False)
        self.assertEqual(self.emit.call_args.kwargs["cliVersion"], "2.1.0")
        self.assertNotIn(public(), str(self.emit.call_args))

    def test_existing_package_not_upgraded(self):
        p.foundation(request())
        p.foundation(request(action="attach"))
        self.install.assert_not_called()
        self.deps.assert_not_called()
        self.assertEqual(self.verify.call_count, 2)

    def test_revoke_only_selected_key(self):
        p.foundation(request(action="revoke", regionConfirmed=False))
        self.links.assert_called_once_with("justcode", public(), True)
        self.account.assert_not_called()
        self.install.assert_not_called()
        self.verify.assert_not_called()

    def test_insufficient_disk_or_missing_attach_prerequisite(self):
        self.installed.return_value = {}
        self.assertRaises(p.Stop, p.foundation, request(action="attach"))
        self.info.return_value = {"free": 512}
        self.assertRaises(p.Stop, p.foundation, request())
        self.install.assert_not_called()
        self.account.assert_not_called()
        self.links.assert_not_called()

    def test_failed_verification_stops_before_registration(self):
        self.verify.side_effect = p.Stop("version mismatch")
        self.assertRaises(p.Stop, p.foundation, request())
        self.links.assert_not_called()
        self.emit.assert_not_called()


class Limits(unittest.TestCase):
    def test_one_key_per_user_and_device(self):
        values = {p.link_identity(user, public(n)) for n in (140, 155) for user in ("first", "second")}
        self.assertEqual(len(values), 4)
        for value in values:
            self.assertRegex(value, r"^jcl_[0-9a-f]{24}$")

    def test_only_unprivileged_accounts(self):
        account = Obj(pw_dir="/home/justcode", pw_shell="/bin/bash", pw_uid=1001, pw_gid=1001)
        with patch.object(p, "account_info", return_value=account), \
                patch.object(p.os, "getgrouplist", return_value=[1001, 27], create=True):
            self.assertRaises(p.Stop, p.ordinary_account, "justcode", False)
        with patch.object(p.shutil, "which", return_value="/usr/bin/sudo"), patch.object(p, "run") as run, \
                patch("socket.gethostname", return_value="fixture"):
            for code, msg in [(0, "allowed"), (1, "cannot check")]:
                run.return_value = Obj(stdout=msg, stderr="", returncode=code)
                self.assertRaises(p.Stop, p.no_sudo, "justcode")
            run.return_value = Obj(stdout="User justcode is not allowed to run sudo on fixture.", stderr="", returncode=1)
            p.no_sudo("justcode")
            self.assertEqual("C", run.call_args.kwargs["env"]["LC_ALL"])
            for message in ["justcode is not allowed to run sudo on fixture.",
                            "Sorry, user justcode may not run sudo on fixture.",
                            "User justcode is not allowed to run\nsudo on fixture.",
                            "justcode 사용자는 fixture에서 sudo를 실행하도록 허가받지 않았습니다."]:
                run.return_value = Obj(stdout=message, stderr="", returncode=1)
                p.no_sudo("justcode")
            for message in ["User someone is not allowed to run sudo on fixture.",
                            "User justcode is not allowed to run sudo on fixture.\nother output"]:
                run.return_value = Obj(stdout=message, stderr="", returncode=1)
                self.assertRaises(p.Stop, p.no_sudo, "justcode")

    def test_root_listing_success_still_requires_an_exact_denial(self):
        denied = "User justcode is not allowed to run sudo on fixture.\n"
        allowed = "User justcode may run the following commands on fixture:\n    (ALL) ALL\n"
        with patch.object(p.shutil, "which", return_value="/usr/bin/sudo"), patch.object(p, "run") as run, \
                patch("socket.gethostname", return_value="fixture.example"):
            run.return_value = Obj(stdout=denied, stderr="", returncode=0)
            p.no_sudo("justcode")
            for code, stdout, stderr in [(0, "", ""), (0, allowed, ""), (0, denied + allowed, ""),
                                         (0, denied, "policy error"), (0, "", denied), (2, denied, ""),
                                         (0, denied.replace("fixture", "other"), ""),
                                         (0, denied.replace("justcode", "other"), "")]:
                with self.subTest(code=code, stdout=stdout, stderr=stderr):
                    run.return_value = Obj(stdout=stdout, stderr=stderr, returncode=code)
                    self.assertRaises(p.Stop, p.no_sudo, "justcode")

    def test_managed_file_refuses_unsafe_owner_or_permissions(self):
        for uid, mode in ((1000, stat.S_IFREG | 0o644), (0, stat.S_IFREG | 0o666), (0, stat.S_IFLNK | 0o777)):
            path = Mock()
            path.lstat.return_value = Obj(st_uid=uid, st_mode=mode)
            self.assertRaises(p.Stop, p.owned, path)

    def test_registration_and_revocation_are_scoped_and_repeatable(self):
        user = "justcode"
        with tempfile.TemporaryDirectory() as folder:
            base = Path(folder)
            def local(name):
                return base / name.lstrip("/")
            def account(ident):
                home = local("/var/lib/justcode-links") / ident
                return Obj(pw_dir=str(home), pw_shell=str(home / "status"), pw_uid=1002, pw_gid=1002)
            local("/var/lib").mkdir(parents=True)
            local("/usr/sbin").mkdir(parents=True)
            local("/usr/sbin/sshd").touch()
            groups = Obj(getgrgid=lambda gid: Obj(gr_name=active))
            with patch.dict(sys.modules, {"pwd": Obj(getpwnam=account), "grp": groups}), \
                    patch.object(p, "Path", side_effect=local), patch.object(p, "owned"), \
                    patch.object(p, "ensure_directory", side_effect=lambda path: path.mkdir(exist_ok=True)), \
                    patch.object(p, "no_sudo"), patch.object(p, "run") as run, \
                    patch.object(p.os, "getgrouplist", return_value=[1002], create=True):
                # Windows does not preserve POSIX permission bits.
                def write(path, content, mode):
                    if path.exists():
                        self.assertEqual(path.read_text(), content)
                    path.write_bytes(content.encode("ascii"))
                with patch.object(p, "fixed_file", side_effect=write):
                    files = []
                    for n in [150, 151]:
                        active = p.link_identity(user, public(n))
                        run.return_value = Obj(stdout=active + " L")
                        for _ in range(2):
                            self.assertEqual(p.link_files(user, public(n), False), active)
                        home = Path(account(active).pw_dir)
                        key = home / ".ssh/authorized_keys"
                        self.assertEqual(key.read_text(), 'restrict,command="justcode-status-v1" ssh-rsa ' + public(n) + "\n")
                        files.append(key)
                    p.link_files(user, public(), True)
                    p.link_files(user, public(), True)
                    self.assertFalse(files[0].exists())
                    self.assertTrue(files[1].exists())
                    files[1].write_text("unmanaged")
                    self.assertRaises(p.Stop, p.link_files, user, public(151), True)
                    self.assertEqual(files[1].read_text(), "unmanaged")

    def status(self, command="justcode-status-v1", args=None, uid=1001, name="jcl_fixture", tty=False, version="installed 2.1.0-1"):
        env = {"SSH_ORIGINAL_COMMAND": command}
        if tty:
            env["SSH_TTY"] = "fixture"
        code = p.STATUS_PROGRAM.replace("@ID@", "jcl_fixture").replace("@USER@", "justcode")
        capture = io.StringIO()
        with patch.dict(sys.modules, {"pwd": Obj(getpwuid=lambda _: Obj(pw_name=name))}), \
                patch.dict(p.os.environ, env, clear=True), patch.object(p.os, "geteuid", return_value=uid, create=True), \
                patch.object(sys, "argv", ["status"] + (["-c", "justcode-status-v1"] if args is None else args)), \
                patch.object(p.subprocess, "check_output", return_value=version.encode()) as check, \
                contextlib.redirect_stdout(capture):
            exec(compile(code, "status", "exec"), {})
            self.assertEqual(check.call_args.args[0][0], "/usr/bin/dpkg-query")
        return json.loads(capture.getvalue())

    def test_status_response(self):
        self.assertEqual(self.status(), dict(protocol=1, user="justcode", version="2.1.0-1", id="jcl_fixture"))

    def test_status_rejects_unexpected_invocations(self):
        for args in (dict(command=""), dict(command="other"), dict(args=[]), dict(args=["-c", "other"]),
                     dict(tty=True), dict(uid=0), dict(name="justcode"), dict(version="unknown")):
            with self.subTest(args=args):
                self.assertRaises(SystemExit, self.status, **args)


if __name__ == "__main__":
    unittest.main()
