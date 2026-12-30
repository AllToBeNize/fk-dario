"""Offline tests. No administrative privileges or actual package operations."""
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maintenance"))
import provision as p


def options(**changes):
    defaults = dict(mode="apply", item="git", value="", user="justcode", regionConfirmed=False)
    return dict(defaults, **changes)


class CjkFontTest(unittest.TestCase):
    def test_no_extra_install_or_implicit_language_change(self):
        p.validate(options(item="cjk-fonts"))
        self.assertRaises(p.Stop, p.validate, options(item="cjk-fonts", value="custom"))
        with patch.object(p, "run") as run, patch.object(p, "as_user") as ordinary, \
                patch.object(p, "system_lang", return_value="ko_KR.UTF-8"):
            ordinary.return_value.stdout = ""
            result = p.cjk_fonts(object(), {}, False)
            run.assert_not_called()
            self.assertEqual({"none"}, set(result["coverage"].values()))
            run.return_value = SimpleNamespace(returncode=0, stdout="Inst fonts-noto-cjk\nInst extra\n")
            self.assertRaises(p.Stop, p.cjk_fonts, object(), {}, True)
            self.assertEqual(1, run.call_count)
            self.assertIn("-s", run.call_args.args)

    def test_install_verify_and_no_reinstall(self):
        installed = {"fonts-noto-cjk": "fixture"}
        with patch.object(p, "run") as run, patch.object(p, "as_user") as ordinary, \
                patch.object(p, "packages", return_value=installed), patch.object(p, "system_lang", return_value="ko_KR.UTF-8"), \
                patch.object(p, "note"):
            run.return_value = SimpleNamespace(returncode=0, stdout="Inst fonts-noto-cjk\nConf fonts-noto-cjk\n")
            ordinary.return_value.stdout = "Noto Sans CJK KR\n"
            for initial in ({}, installed):
                result = p.cjk_fonts(object(), initial, True)
                self.assertEqual({"zh":"noto","ko":"noto","ja":"noto"}, result["coverage"])
            self.assertEqual(2, run.call_count)
            self.assertEqual("fonts-noto-cjk", run.call_args.args[-1])
            self.assertIn("--no-install-recommends", run.call_args.args)
            ordinary.return_value.stdout = ""
            self.assertRaises(p.Stop, p.cjk_fonts, object(), installed, True)


class ChromeShortcutTest(unittest.TestCase):
    def test_user_launcher_only_no_package_install(self):
        p.validate(options(item="chrome-shortcut"))
        self.assertRaises(p.Stop, p.validate, options(item="chrome-shortcut", value="arbitrary"))
        self.assertEqual(set(), p.dependencies("chrome-shortcut"))
        namespace = dict(__name__="fixture")
        exec(p.CHROME_SHORTCUT, namespace)
        check = namespace["check"]
        body = p.CHROME_LAUNCHER.encode()
        self.assertIn(b"Exec=/usr/bin/google-chrome-stable\n", body)
        self.assertNotIn(b"--no-sandbox", body)
        with tempfile.TemporaryDirectory() as tmp, patch.object(Path, "home", return_value=Path(tmp)), \
                patch.object(os, "geteuid", create=True, return_value=Path(tmp).stat().st_uid):
            desktop = Path(tmp) / "Desktop"
            self.assertEqual("missing", check(desktop, body, False))
            self.assertEqual("ready", check(desktop, body, True))
            self.assertEqual("ready", check(desktop, body, False))
            self.assertEqual("ready", check(desktop, body, True))
            file = desktop / "Chrome.desktop"
            file.write_bytes(b"unrelated")
            self.assertEqual("conflict", check(desktop, body, True))
            self.assertEqual(b"unrelated", file.read_bytes())
            self.assertEqual("conflict", check(Path(tmp).parent, body, True))


class RegionTest(unittest.TestCase):
    def test_matching_zone_and_input(self):
        for country, zone, language, keyboard, im in (
                ("US", "America/Los_Angeles", "en_US", "us", ""),
                ("US", "America/New_York", "en_US", "us", ""),
                ("JP", "Asia/Tokyo", "ja_JP", "jp", "mozc"),
                ("KR", "Asia/Seoul", "ko_KR", "kr", "hangul"),
                ("SG", "Asia/Singapore", "en_SG", "us", ""),
                ("DE", "Europe/Berlin", "de_DE", "de", ""),
                ("GB", "Europe/London", "en_GB", "gb", ""),
                ("TW", "Asia/Taipei", "zh_TW", "us", "chewing")):
            with self.subTest(country=country, zone=zone):
                match = p.suggest(dict(country=country, zone=zone), [zone, "UTC"])
                self.assertEqual((zone, language), (match["zone"], match["locale"]))
                self.assertEqual((keyboard, im), p.LANGUAGES[language][1:3])

    def test_missing_or_unrecognized_fields(self):
        self.assertFalse(p.suggest({}, ["UTC"])["zone"])
        self.assertFalse(p.suggest(dict(country="ZZ", zone="UTC"), ["UTC"])["locale"])
        self.assertFalse(p.suggest(dict(country="US", zone="invalid"), ["UTC"])["zone"])

    def test_geolocation(self):
        geo = dict(country_code="JP", timezone="Asia/Tokyo", ip="2001:4860:4860::8888")
        with patch.object(p.urllib.request, "urlopen", return_value=io.BytesIO(json.dumps(geo).encode())) as url:
            self.assertEqual("Asia/Tokyo", p.location_for(["Asia/Tokyo"])["zone"])
            url.assert_called_once()
            self.assertEqual("https://ipapi.co/json/", url.call_args.args[0].full_url)
        with patch.object(p.urllib.request, "urlopen", return_value=io.BytesIO(b'{"ip":"127.0.0.1","country_code":"JP"}')):
            self.assertRaises(ValueError, p.locate, "https://ipapi.co/json/")

    def test_location_fallback_and_multilingual_region(self):
        reply = dict(ip="2001:4860:4860::8888", country_code="CA", region_code="QC",
                     timezone={"id": "America/Toronto"})
        zones = ["America/Toronto"]
        with patch.object(p.urllib.request, "urlopen", side_effect=[TimeoutError, io.BytesIO(json.dumps(reply).encode())]) as url:
            geo = p.location_for(zones)
            self.assertEqual("https://ipwho.is/", url.call_args.args[0].full_url)
            self.assertEqual("fr_CA", p.suggest(geo, zones)["locale"])

    def test_probe_has_no_writes_and_geo_optional(self):
        work = patch.object(p, "account_info", return_value=None)
        work.start()
        self.addCleanup(work.stop)
        commands = []
        def read_only(*args, **kw):
            commands.append(args[0])
            return SimpleNamespace(stdout={"timedatectl": "UTC", "dpkg-query": "git 1 installed\n"}[args[0]])
        with patch.object(p, "system_info", return_value={}), patch.object(p.os, "geteuid", return_value=0, create=True), \
                patch.object(p, "assigned_ips", return_value=[]), patch.object(p, "run", read_only), \
                patch.object(p, "locate", side_effect=TimeoutError) as geo, patch.object(p, "emit") as out:
            p.main(dict(mode="probe", geo=False))
            geo.assert_not_called()
            p.main(dict(mode="probe", geo=True))
            self.assertEqual(geo.call_count, 2)
            self.assertEqual("", out.call_args.kwargs["suggestion"]["zone"])
            self.assertEqual(["dpkg-query", "timedatectl"] * 2, commands)

    def test_package_and_profile_selection(self):
        for language, meta in p.LANGUAGES.items():
            wanted = p.dependencies("input", language)
            files = p.input_files(language)
            if meta[2]:
                self.assertIn(meta[3], wanted)
                self.assertIn("DefaultIM=" + meta[2], files[".config/fcitx5/profile"])
            else:
                self.assertNotIn("fcitx5", wanted)
            self.assertNotIn("xfce4", wanted)
            self.assertNotIn("claude-code", wanted)
        self.assertIn("language-pack-zh-hans", p.dependencies("locale", "zh_CN"))
        self.assertIn("language-pack-zh-hant", p.dependencies("locale", "zh_TW"))

    def test_snapshot_distinguishes_installed_packages_and_verified_profile(self):
        with patch.object(p, "current_zone", return_value="UTC"), patch.object(p, "system_lang", return_value="en_US.UTF-8"):
            result = p.snapshot({"fcitx5-mozc":"1", "git":"2", "claude-code":"3"})
        self.assertEqual(result["engines"], ["Mozc"])
        self.assertNotIn("inputVerified", result)
        self.assertEqual("3", result["claude"])
        self.assertEqual("US 键盘", p.input_label("en_US"))

    def test_input_profile_writes_and_preserves_custom_config(self):
        with tempfile.TemporaryDirectory() as directory:
            def write(mode="write"):
                result = subprocess.run([sys.executable, "-I", "-c", p.WRITE_CONFIG, mode], capture_output=True,
                                        text=True, input=json.dumps(p.input_files("ja_JP")), check=True,
                                        env=dict(os.environ, HOME=directory, USERPROFILE=directory))
                return result.stdout.strip()
            self.assertEqual("ready", write("check"))
            self.assertFalse((Path(directory) / ".config").exists())
            self.assertEqual("ready", write())
            self.assertEqual("ready", write())
            def inspect():
                result = subprocess.run([sys.executable, "-I", "-c", p.READ_PROFILE], capture_output=True,
                                        text=True, input=json.dumps({"Mozc":p.input_files("ja_JP")}), check=True,
                                        env=dict(os.environ, HOME=directory, USERPROFILE=directory))
                return json.loads(result.stdout)["profiles"]
            self.assertEqual(["Mozc"], inspect())
            profile = Path(directory) / ".config/fcitx5/profile"
            self.assertIn("DefaultIM=mozc", profile.read_text())
            profile.write_text("custom\n")
            self.assertEqual([], inspect())
            self.assertEqual("conflict", write())
            self.assertEqual("custom\n", profile.read_text())


class ProvisionTest(unittest.TestCase):
    def setUp(self):
        self.start(patch.object(p, "zone_names", return_value=["Asia/Tokyo", "UTC"]))
        self.start(patch.object(p.os, "geteuid", return_value=0, create=True))
        self.output = self.start(patch.object(p, "emit"))
        self.info = self.start(patch.object(p, "system_info", return_value=dict(memory=4096, free=20000)))

    def start(self, context):
        self.addCleanup(context.stop)
        return context.start()

    def test_validate_safeguards(self):
        for changes in (dict(user="root"), dict(user="-x"), dict(input=1), dict(locale="de"),
                        dict(zone="invalid"), dict(locale=""), dict(mode="unknown"), dict(claude=True),
                        dict(extra=True), dict(zone="", locale="", input=False, tools=False)):
            with self.subTest(changes=changes):
                self.assertRaises(p.Stop, p.validate, options(**changes))
        p.validate(options(item="claude", regionConfirmed=True))
        p.validate(options(item="zone", value="UTC"))
        for changes in (dict(item="claude"), dict(item="all"), dict(item="input"), dict(item="zone", value="other"),
                        dict(item="tools"), dict(item="account", value="extra"), dict(regionConfirmed=True)):
            self.assertRaises(p.Stop, p.validate, options(**changes))

    def test_packages_stay_separate(self):
        self.assertEqual(p.dependencies("git"), {"git"})
        self.assertEqual(p.dependencies("tmux"), {"tmux"})
        self.assertNotIn("locales", p.dependencies("input", "ja_JP"))
        self.assertNotIn("fcitx5", p.dependencies("locale", "ja_JP"))
        self.assertEqual(p.dependencies("zone", "UTC"), set())

    def test_no_silent_user_creation(self):
        self.start(patch.object(p, "account_info", return_value=None))
        self.start(patch.object(p, "packages", return_value={}))
        write = self.start(patch.object(p, "ensure_account"))
        apt = self.start(patch.object(p, "apt"))
        self.assertRaises(p.Stop, p.apply, options(item="input", value="ja_JP"))
        self.assertRaises(p.Stop, p.apply, options(item="claude", regionConfirmed=True))
        apt.assert_not_called()
        write.assert_not_called()

    def test_claude_rejects_admin_before_dependencies_or_cli(self):
        self.start(patch.object(p, "packages", return_value={}))
        install = self.start(patch.object(p, "install_missing"))
        execute = self.start(patch.object(p, "as_user"))
        login = SimpleNamespace(pw_dir="/home/justcode", pw_uid=1100, pw_gid=1100, pw_shell="/bin/bash")
        self.start(patch.object(p, "account_info", return_value=login))
        groups = self.start(patch.object(p.os, "getgrouplist", return_value=[1100, 27], create=True))
        with patch.dict(p.os.environ, {"SUDO_USER":"justcode"}):
            self.assertRaises(p.Stop, p.apply, options(item="claude", regionConfirmed=True))
        groups.assert_not_called()
        with patch.dict(p.os.environ, {"SUDO_USER":"operator"}):
            self.assertRaises(p.Stop, p.apply, options(item="claude", regionConfirmed=True))
        groups.assert_called_once()
        install.assert_not_called()
        execute.assert_not_called()

    def test_claude_rechecks_account_after_package_changes(self):
        installed = {k:"1" for k in p.dependencies("claude")}
        self.start(patch.object(p, "packages", return_value=installed))
        self.start(patch.object(p, "check_source"))
        self.start(patch.object(p.Path, "exists", return_value=False))
        self.start(patch.object(p.shutil, "which", return_value=None))
        self.start(patch.object(p, "install_missing"))
        install = self.start(patch.object(p, "install_claude"))
        self.start(patch.object(p, "ordinary_account", side_effect=[
            SimpleNamespace(pw_dir="/home/justcode"), p.Stop("account changed")]))
        verify = self.start(patch.object(p, "verify_binary"))
        self.assertRaisesRegex(p.Stop, "account changed", p.apply, options(item="claude", regionConfirmed=True))
        install.assert_called_once()
        verify.assert_not_called()

    def test_claude_uses_shared_verifier_and_does_not_assume_login(self):
        installed = {k:"1" for k in p.dependencies("claude")}
        installed["claude-code"] = "2.1.0-1"
        account = SimpleNamespace(pw_name="justcode")
        self.start(patch.object(p, "packages", return_value=installed))
        lookup = self.start(patch.object(p, "ordinary_account", return_value=account))
        self.start(patch.object(p, "snapshot", return_value={"claude":"2.1.0-1"}))
        self.start(patch.object(p, "work_status", return_value={"user":"justcode","account":"present"}))
        verify = self.start(patch.object(p, "verify_binary", return_value="2.1.0"))
        install = self.start(patch.object(p, "install_claude"))
        p.apply(options(item="claude", regionConfirmed=True))
        lookup.assert_called_with("justcode", False)
        verify.assert_called_once_with(account, installed)
        install.assert_not_called()
        self.assertEqual(self.output.call_args.kwargs["cliVersion"], "2.1.0")
        self.assertNotIn("loggedIn", self.output.call_args.kwargs)

    def test_unsupported_system(self):
        with patch.object(p.platform, "freedesktop_os_release", return_value={"ID": "other"}):
            self.assertRaises(p.Stop, REAL_SYSTEM_INFO)

    def test_key_pin(self):
        good = f"pub::::::::::\nfpr:::::::::{p.KEY_FINGERPRINT}:\n"
        with patch.object(p, "run") as run:
            for raw in ("", good.replace(p.KEY_FINGERPRINT, "0"), good * 2, "sec:\n" + good):
                run.return_value.stdout = raw
                self.assertRaises(p.Stop, p.verify_key, "key", "folder")
            run.return_value.stdout = good
            p.verify_key("key", "folder")

    def test_repository_install(self):
        with tempfile.TemporaryDirectory() as tmp:
            key = Path(tmp) / "key"
            source = Path(tmp) / "source"
            self.start(patch.object(p, "KEY", key))
            self.start(patch.object(p, "SOURCE", source))
            def fake(*args):
                if args[0] == "curl":
                    Path(args[args.index("-o") + 1]).write_bytes(b"fixture")
                elif args[0] == "gpg":
                    return SimpleNamespace(stdout=f"pub::::::::::\nfpr:::::::::{p.KEY_FINGERPRINT}:\n")
                else:
                    self.fail("unknown command")
            self.start(patch.object(p, "run", fake))
            calls = self.start(patch.object(p, "apt"))
            self.start(patch.object(p, "packages", return_value={"claude-code": "1"}))
            p.install_claude()
            self.assertEqual(key.read_bytes(), b"fixture")
            self.assertEqual(source.read_text(), p.REPO)
            self.assertEqual(calls.call_args.args[-1], "claude-code")
            self.assertIn(f"Dir::Etc::sourcelist={source}", calls.call_args.args)
            source.write_text("custom")
            self.assertRaises(p.Stop, p.install_claude)
            self.assertEqual("custom", source.read_text())

    def test_chrome_signed_source_is_scoped(self):
        def command(*args, **kw):
            if args[0] == "curl":
                self.assertEqual(args[-1], "https://dl.google.com/linux/linux_signing_key.pub")
            elif args[0] == "gpg" and "--export" in args:
                self.assertEqual(args[-1], p.CHROME_KEY)
                Path(args[args.index("--output") + 1]).write_bytes(b"fixture")
            elif args[0] == "gpg" and "--show-keys" in args:
                return SimpleNamespace(stdout=f"pub::::::::::\nfpr:::::::::{p.CHROME_KEY}:\n")
            elif args[0] == "dpkg-deb":
                return SimpleNamespace(stdout=p.CHROME_PACKAGE if args[-1] == "Package" else "amd64")
            elif args[0] == "apt-get":
                if "download" in args:
                    self.assertEqual(args[-1], "google-chrome-stable")
                    folder = Path(kw["cwd"])
                    line = (folder / "chrome.list").read_text()
                    self.assertIn("signed-by=", line)
                    self.assertIn("https://dl.google.com/linux/chrome/deb/ stable main", line)
                    self.assertIn("Dir::Etc::sourceparts=-", args)
                    (folder / "package.deb").write_bytes(b"package")
                elif "install" in args:
                    self.assertIn("--no-remove", args)
                    self.assertTrue(Path(args[-1]).exists())
                else:
                    self.assertIn("update", args)
            else:
                self.assertIn("--import", args)
        run = self.start(patch.object(p, "run", side_effect=command))
        p.install_chrome()
        self.assertEqual("apt-get", run.call_args.args[0])
        self.assertTrue(run.call_args.args[-1].endswith("package.deb"))
        self.assertNotIn("claude", str(run.call_args_list))

    def test_chrome_unexpected_signer_aborts(self):
        def command(*args):
            if "--output" in args:
                Path(args[args.index("--output") + 1]).write_bytes(b"fixture")
            return SimpleNamespace(stdout="pub::::::::::\nfpr:::::::::unexpected:\n")
        self.start(patch.object(p, "run", side_effect=command))
        apt = self.start(patch.object(p, "apt"))
        self.assertRaises(p.Stop, p.install_chrome)
        apt.assert_not_called()

    def test_chrome_install_separate_and_no_reinstall(self):
        self.info.return_value.update(arch="x86_64")
        account = object()
        self.start(patch.object(p, "account_info", return_value=account))
        self.start(patch.object(p.os.path, "lexists", return_value=False))
        self.start(patch.object(p, "current_zone", return_value="UTC"))
        self.start(patch.object(p, "system_lang", return_value="C.UTF-8"))
        self.start(patch.object(p, "work_status", return_value={"user": "justcode", "account": "present"}))
        self.start(patch.object(p, "install_missing"))
        self.start(patch.object(p, "chrome_version", return_value="1.2.3.4"))
        packages = {"ca-certificates":"1", "gnupg":"1", "curl":"1"}
        self.start(patch.object(p, "packages", side_effect=lambda: packages.copy()))
        chrome = self.start(patch.object(p, "install_chrome",
                                      side_effect=lambda: packages.update({p.CHROME_PACKAGE:"1.2.3.4-1"})))
        claude = self.start(patch.object(p, "install_claude"))
        for _ in range(2):
            p.apply(options(item="chrome"))
            self.assertEqual(self.output.call_args.kwargs["chrome"], "1.2.3.4-1")
            self.assertEqual(self.output.call_args.kwargs["claude"], "")
        chrome.assert_called_once()
        claude.assert_not_called()
        self.assertRaises(p.Stop, p.validate, options(item="chrome", regionConfirmed=True))
        self.assertRaises(p.Stop, p.validate, options(item="chrome", value="other"))
        self.info.return_value["arch"] = "aarch64"
        self.assertRaises(p.Stop, p.apply, options(item="chrome"))

    def test_chrome_version_uses_ordinary_account(self):
        account = object()
        self.start(patch.object(p, "run", return_value=SimpleNamespace(stdout=p.CHROME_BINARY)))
        invoke = self.start(patch.object(p, "as_user", return_value=SimpleNamespace(stdout="Google Chrome 1.2.3.4\n")))
        self.assertEqual("1.2.3.4", p.chrome_version(account, "1.2.3.4-1"))
        invoke.assert_called_once_with(account, p.CHROME_BINARY, "--version")
        self.assertRaises(p.Stop, p.chrome_version, account, "2.3.4.5-1")

    def test_first_install_then_repeat(self):
        state = dict(lang="", zone="UTC", locales="", accounts={}, installed={}, writes=[])
        def fake(*args, **kw):
            name = args[0]
            if name == "timedatectl" and args[1] == "show":
                return SimpleNamespace(stdout=state["zone"])
            if name == "locale":
                return SimpleNamespace(stdout=state["locales"])
            state["writes"].append(name)
            if name == "apt-get" and "install" in args:
                state["installed"].update({k:"1" for k in args[args.index("--no-install-recommends")+1:]})
            elif name == "apt-get" and "update" in args:
                pass
            elif name == "timedatectl":
                state["zone"] = args[-1]
            elif name == "update-locale":
                state["lang"] = args[1].split("=")[1]
            elif name == "locale-gen":
                state["locales"] = "ja_JP.utf8"
            elif name == "useradd":
                state["accounts"][args[-1]] = object()
            else:
                self.fail("unexpected command")
        self.start(patch.object(p, "run", fake))
        self.start(patch.object(p, "system_lang", lambda: state["lang"]))
        self.start(patch.object(p, "packages", lambda: state["installed"]))
        self.start(patch.object(p, "account_info", state["accounts"].get))
        configure = self.start(patch.object(p, "configure_input"))
        self.start(patch.object(p, "as_user", return_value=SimpleNamespace(stdout=json.dumps(
            dict(profiles=["Mozc · JP 键盘"], native=False)))))
        p.apply(options(item="git"))
        self.assertEqual(state["installed"], {"git":"1"})
        self.assertFalse(state["accounts"])
        p.apply(options(item="account"))
        self.assertEqual(state["installed"], {"git":"1"})
        p.apply(options(item="input", value="ja_JP"))
        self.assertIn("fcitx5-mozc", state["installed"])
        self.assertNotIn("locales", state["installed"])
        self.assertEqual(state["zone"], "UTC")
        self.assertEqual(state["lang"], "")
        self.assertEqual(self.output.call_args.kwargs["inputVerified"], "Mozc · JP 键盘")
        configure.assert_called_with(state["accounts"]["justcode"], "ja_JP")
        p.apply(options(item="zone", value="Asia/Tokyo"))
        self.assertEqual(state["zone"], "Asia/Tokyo")
        self.assertEqual(state["lang"], "")
        p.apply(options(item="locale", value="ja_JP"))
        self.assertEqual(state["lang"], "ja_JP.UTF-8")
        self.assertEqual(self.output.call_args.args[0], "done")
        self.assertEqual(self.output.call_args.kwargs["item"], "locale")
        self.assertNotIn("xfce4", state["installed"])
        p.apply(options(item="desktop"))
        self.assertIn("xfce4", state["installed"])
        self.assertNotIn("tmux", state["installed"])
        state["writes"].clear()
        p.apply(options(item="desktop"))
        self.assertFalse(state["writes"])

    def test_apt_failure_stops_before_region_and_users(self):
        self.start(patch.object(p, "packages", return_value={}))
        self.start(patch.object(p, "account_info", return_value=None))
        self.start(patch.object(p, "current_zone", return_value="UTC"))
        self.start(patch.object(p, "apt", side_effect=p.Stop("test failure")))
        region = self.start(patch.object(p, "apply_region"))
        users = self.start(patch.object(p, "ensure_account"))
        self.assertRaises(p.Stop, p.apply, options())
        region.assert_not_called()
        users.assert_not_called()
        self.assertNotIn("done", [x.args[0] for x in self.output.call_args_list])

    def test_no_writes_without_admin(self):
        with patch.object(p.os, "geteuid", return_value=1000), patch.object(p, "run") as run:
            self.assertRaises(p.Stop, p.apply, options())
            run.assert_not_called()


REAL_SYSTEM_INFO = p.system_info
if __name__ == "__main__":
    unittest.main()
