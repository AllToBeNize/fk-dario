"""Ubuntu provisioning entry point. Only run from the separate VPS maintenance tool."""
import base64
import http.client
import ipaddress
import json
import os
from pathlib import Path
import platform
import re
import shutil
import socket
import stat
import subprocess
import sys
import tempfile
import urllib.request
from zoneinfo import available_timezones

# Each locale maps to a locale, XKB layout, optional Fcitx engine and its Ubuntu package.
LANGUAGES = {
    "en_US": ("美式英语", "us", "", ""),
    "en_GB": ("英国英语", "gb", "", ""),
    "en_SG": ("新加坡英语", "us", "", ""),
    "en_AU": ("澳大利亚英语", "us", "", ""),
    "en_CA": ("加拿大英语", "us", "", ""),
    "en_IE": ("爱尔兰英语", "ie", "", ""),
    "en_NZ": ("新西兰英语", "us", "", ""),
    "en_IN": ("印度英语", "us", "", ""),
    "ja_JP": ("日语", "jp", "mozc", "fcitx5-mozc"),
    "ko_KR": ("韩语", "kr", "hangul", "fcitx5-hangul"),
    "zh_CN": ("简体中文", "us", "pinyin", "fcitx5-pinyin"),
    "zh_TW": ("繁体中文", "us", "chewing", "fcitx5-chewing"),
    "de_DE": ("德语", "de", "", ""),
    "fr_FR": ("法语", "fr", "", ""),
    "fr_CA": ("加拿大法语", "ca", "", ""),
    "nl_NL": ("荷兰语", "us", "", ""),
    "it_IT": ("意大利语", "it", "", ""),
    "es_ES": ("西班牙语", "es", "", ""),
    "es_MX": ("墨西哥西班牙语", "latam", "", ""),
    "pt_BR": ("巴西葡萄牙语", "br", "", ""),
    "pt_PT": ("葡萄牙语", "pt", "", ""),
    "pl_PL": ("波兰语", "pl", "", ""),
    "sv_SE": ("瑞典语", "se", "", ""),
    "fi_FI": ("芬兰语", "fi", "", ""),
    "de_CH": ("瑞士德语", "ch", "", ""),
    "de_AT": ("奥地利德语", "at", "", ""),
    "tr_TR": ("土耳其语", "tr", "", ""),
}
COUNTRIES = {key[-2:]: key for key in LANGUAGES}
COUNTRIES["CA"] = "en_CA"
ENGINES = {"mozc": "Mozc", "hangul": "Hangul", "pinyin": "拼音", "chewing": "新酷音"}
KEY_FINGERPRINT = "31DDDE24DDFAB679F42D7BD2BAA929FF1A7ECACE"
KEY = Path("/etc/apt/keyrings/claude-code.asc")
SOURCE = Path("/etc/apt/sources.list.d/claude-code.list")
REPO = f"deb [signed-by={KEY}] https://downloads.claude.ai/claude-code/apt/stable stable main\n"
ACCOUNT = re.compile("[a-z_][a-z0-9_-]{0,30}")
ITEMS = ("account", "zone", "locale", "input", "git", "tmux", "desktop", "screen", "chrome", "claude", "chrome-shortcut",
         "cjk-fonts", "cjk-check")
SYSTEM_PATH = "/usr/sbin:/usr/bin:/sbin:/bin"


class Stop(Exception):
    pass


def emit(kind, **data):
    print(json.dumps(dict(kind=kind, **data), ensure_ascii=True), flush=True)


def note(text):
    emit("progress", text=text)


def run(*args, check=True, timeout=90, stdin=None, env=None, cwd=None):
    settings = {"PATH": SYSTEM_PATH, "LANG": "C.UTF-8", "DEBIAN_FRONTEND": "noninteractive",
                "HOME": "/root", "NEEDRESTART_MODE": "l"}
    settings.update(env or {})
    try:
        p = subprocess.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace",
                           input=stdin, env=settings, timeout=timeout, cwd=cwd)
    except FileNotFoundError:
        raise Stop(f"缺少系统命令 {args[0]}。请使用带 Python 3 和 systemd 的标准 Ubuntu Server。")
    except subprocess.TimeoutExpired:
        raise Stop(f"{args[0]} 超时，结果未知。请先检查服务器状态。")
    if check and p.returncode:
        # No raw remote output, paths, repository credentials or command lines in the UI.
        details = ""
        if args[0] == "apt-get":
            details = " 请检查软件源、网络、磁盘与 APT 锁。"
            missing = re.findall(r"Unable to locate package ([a-z0-9.+-]+)", p.stderr)
            if missing:
                details = " 缺少 " + ", ".join(missing[:8]) + "，请核对 Ubuntu universe 软件源。"
        elif args[0] == "curl":
            details = " 请检查 VPS 到官方软件下载站的 HTTPS 连接。"
        raise Stop(f"{args[0]} 失败，退出码 {p.returncode}。{details}")
    return p


def ingress():
    # Exclude the connecting workstation's address and ephemeral port.
    try:
        _, _, address, port = os.environ["SSH_CONNECTION"].split()
        if 1 <= int(port) <= 65535:
            return {"ip": str(ipaddress.ip_address(address)), "port": int(port)}
    except (KeyError, ValueError):
        pass
    return {}


def assigned_ips():
    if shutil.which("ip"):
        output = run("ip", "-j", "address", "show", "up", "scope", "global", check=False)
        return sorted({a["local"] for nic in json.loads(output.stdout or "[]")
                       for a in nic.get("addr_info", []) if a.get("scope") == "global"})
    return run("hostname", "-I", check=False).stdout.split()


def locate(service):
    # Only the VPS makes this request. No SSH address, account or other parameters.
    req = urllib.request.Request(service, headers={"User-Agent": "JustCode-VPS/0.1"})
    with urllib.request.urlopen(req, timeout=7) as source:
        data = json.loads(source.read(32768))
    if not isinstance(data, dict) or data.get("error") or data.get("success") is False:
        raise ValueError("location unavailable")
    address = ipaddress.ip_address(data["ip"])
    if not address.is_global or not re.fullmatch("[A-Z]{2}", data["country_code"]):
        raise ValueError("location unavailable")
    zone = data.get("timezone")
    if isinstance(zone, dict):
        zone = zone.get("id")
    if not isinstance(zone, str) or not zone:
        raise ValueError("invalid timezone")
    city = data.get("city")
    if not isinstance(city, str) or not re.fullmatch(r"[\w .’'-]{1,48}", city):
        city = ""
    return {"ip": str(address), "country": data["country_code"], "city": city, "zone": zone,
            "region": data.get("region_code")}


def location_for(zones):
    partial = {}
    for service in ("https://ipapi.co/json/", "https://ipwho.is/"):
        try:
            result = locate(service)
            if result["zone"] in zones:
                return result
            partial = result
        except (KeyError, ValueError, TypeError, OSError, http.client.HTTPException):
            continue
    note("无法确认出口时区。保留现有时区，可手动选择。")
    return partial


def suggest(geo, zones):
    region = geo.get("country", "")
    zone = geo.get("zone", "")
    language = COUNTRIES.get(region, "")
    if region == "CA" and (geo.get("region") == "QC" or zone == "America/Montreal"):
        language = "fr_CA"
    return {"zone": zone if zone in zones else "", "locale": language,
            "ambiguous": region in {"CA", "CH", "HK", "SG", "IN", "MO", "IE", "NZ"}}


def packages():
    return {line.split()[0]: line.split()[1] for line in
            run("dpkg-query", "-W", "-f=" + r"${Package} ${Version} ${db:Status-Status}\n").stdout.splitlines()
            if len(line.split()) == 3 and line.endswith(" installed")}


def zone_names():
    return sorted(t for t in available_timezones() if t == "UTC" or
                  ("/" in t and not t.startswith(("posix/", "right/"))))


def system_info():
    release = platform.freedesktop_os_release()
    arch = platform.machine()
    if release["ID"] != "ubuntu" or release.get("VERSION_ID") not in ("22.04", "24.04"):
        raise Stop("此版本仅支持 Ubuntu Server 22.04 / 24.04 LTS。")
    if arch not in ("x86_64", "aarch64"):
        raise Stop("此版本仅支持 x86_64 / ARM64。")
    memory = int(Path("/proc/meminfo").read_text().splitlines()[0].split()[1]) // 1024
    return {"os": release["PRETTY_NAME"], "arch": arch, "memory": memory,
            "free": shutil.disk_usage("/").free // (1024 ** 2)}


def current_zone():
    return run("timedatectl", "show", "-p", "Timezone", "--value").stdout.strip()


def input_label(locale):
    _, layout, engine, _ = LANGUAGES[locale]
    return f"{ENGINES[engine]} · {layout.upper()} 键盘" if engine else layout.upper() + " 键盘"


def snapshot(installed):
    # Installed packages do not prove which input method is active in an X11 session.
    return dict(current=current_zone(), lang=system_lang(), desktop="xfce4-session" in installed,
                reboot=Path("/run/reboot-required").exists(), claude=installed.get("claude-code", ""),
                engines=sorted({ENGINES[v[2]] for v in LANGUAGES.values() if v[3] and v[3] in installed}),
                git=installed.get("git", ""), tmux=installed.get("tmux", ""), chrome=installed.get(CHROME_PACKAGE, ""),
                screenVersion=installed.get("tigervnc-standalone-server", ""),
                screenReady=not dependencies("screen").difference(installed),
                desktopVersion=installed.get("xfce4-session", ""),
                desktopReady=not dependencies("desktop").difference(installed))


def probe(options):
    user = options.get("user", "justcode")
    if not valid_user(user):
        raise Stop("工作账户名无效。")
    info = system_info()
    zones = zone_names()
    geo = location_for(zones) if options.get("geo") is True else {}
    installed = packages()
    profiles = {k: f"{v[0]}  ({k})" for k, v in LANGUAGES.items()}
    emit("probe", **info, **snapshot(installed), **work_status(user, installed), addresses=assigned_ips(), ingress=ingress(),
         active=Path("/run/justcode-egress.json").exists(), cpu=os.cpu_count(),
         geo={k: v for k, v in geo.items() if k in ("ip", "country", "city")},
         suggestion=suggest(geo, zones),
         zones=zones, profiles=profiles, inputs={k: input_label(k) for k in LANGUAGES},
         privileged=os.geteuid() == 0 or (bool(shutil.which("sudo")) and
                    run("sudo", "-n", "true", check=False).returncode == 0))


def valid_user(user):
    return (isinstance(user, str) and ACCOUNT.fullmatch(user) and user not in ("root", "nobody")
            and not user.startswith("jcl_"))


def validate(options):
    required = {"mode", "item", "value", "user", "regionConfirmed"}
    if set(options) != required or options["mode"] != "apply":
        raise Stop("每次只能配置一个项目。")
    item, value = options["item"], options["value"]
    if not isinstance(item, str) or item not in ITEMS or not isinstance(value, str):
        raise Stop("配置项目或内容无效。")
    if not valid_user(options["user"]):
        raise Stop("工作账户名无效。")
    if type(options["regionConfirmed"]) is not bool or options["regionConfirmed"] != (item == "claude"):
        raise Stop("仅安装 Claude Code 时需要确认本人和 VPS 的实际所在地。")
    if item == "zone":
        if value not in zone_names():
            raise Stop("请选择有效的系统时区。")
    elif item in ("locale", "input"):
        if value not in LANGUAGES:
            raise Stop("请选择有效的语言或输入法。")
    elif value:
        raise Stop("此操作不接受额外的值。")


def dependencies(item, value=""):
    if item in ("git", "tmux"):
        return {item}
    if item in ("chrome", "claude"):
        return {"ca-certificates", "gnupg", "curl"}
    if item == "screen":
        return {"tigervnc-standalone-server", "xauth", "x11-utils", "dbus-daemon"}
    if item == "desktop":
        return {"xfce4", "xfce4-session", "dbus-x11", "xfce4-terminal", "xorg"}
    if item == "locale":
        language = {"zh_CN": "zh-hans", "zh_TW": "zh-hant"}.get(value, value[:2])
        return {"locales", "language-pack-" + language}
    if item == "input":
        wanted = {"x11-xkb-utils", "xkb-data"}
        package = LANGUAGES[value][3]
        if package:
            wanted.update(("fcitx5", package, "fcitx5-frontend-gtk3", "fcitx5-frontend-qt5",
                           "im-config", "fonts-noto-cjk", "dbus-x11"))
        return wanted
    return set()


def apt(*args, cwd=None):
    run("apt-get", "-o", "DPkg::Lock::Timeout=90", "-o", "Acquire::Retries=2",
        "-o", "APT::Update::Error-Mode=any", *args, timeout=1800, cwd=cwd)


def install_missing(wanted, installed):
    missing = sorted(wanted.difference(installed))
    if missing:
        note("正在更新 APT 索引…")
        apt("update")
        note("正在安装 " + "、".join(missing))
        apt("install", "-y", "--no-remove", "--no-install-recommends", *missing)
        if wanted.difference(packages()):
            raise Stop("安装后软件包复查失败。")
    elif wanted:
        note("基础软件包已就绪。")


def verify_key(path, temp):
    listing = run("gpg", "--batch", "--no-options", "--homedir", str(temp),
                  "--with-colons", "--show-keys", str(path)).stdout.splitlines()
    kinds = [line.split(":")[0] for line in listing]
    prints = [line.split(":")[9] for line in listing if line.startswith("fpr:") and line.count(":") >= 9]
    if kinds.count("pub") != 1 or "sec" in kinds or prints != [KEY_FINGERPRINT]:
        raise Stop("Claude Code 签名密钥和已核对的官方指纹不一致，已停止。")


def create_system_file(path, data):
    # Write complete files atomically and never overwrite a file created by the operator.
    path.parent.mkdir(mode=0o755, parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=path.parent) as folder:
        part = Path(folder) / "new"
        part.write_bytes(data)
        part.chmod(0o644)
        os.link(part, path)


def check_source():
    if SOURCE.is_symlink() or KEY.is_symlink() or (SOURCE.exists() and SOURCE.read_text().strip() != REPO.strip()):
        raise Stop("已有不同的 Claude 软件源或链接，未覆盖。请先检查软件源。")
    if SOURCE.exists() and not KEY.is_file():
        raise Stop("已有 Claude 软件源但缺少签名密钥，请先修复。")


def install_claude():
    check_source()
    note("正在核对 Claude Code 官方软件源与签名密钥…")
    with tempfile.TemporaryDirectory() as folder:
        if KEY.exists():
            verify_key(KEY, folder)
        else:
            path = Path(folder) / "key.asc"
            run("curl", "-q", "-fsSL", "--proto", "=https", "--proto-redir", "=https", "--max-time", "45", "-o", str(path),
                "https://downloads.claude.ai/keys/claude-code.asc")
            verify_key(path, folder)
            create_system_file(KEY, path.read_bytes())
    if not SOURCE.exists():
        create_system_file(SOURCE, REPO.encode())
    note("正在安装官方稳定版 Claude Code…")
    # Select the package from this repository only.
    scope = ("-o", f"Dir::Etc::sourcelist={SOURCE}", "-o", "Dir::Etc::sourceparts=-",
             "-o", "APT::Get::List-Cleanup=0")
    apt(*scope, "update")
    apt(*scope, "install", "-y", "--no-remove", "--no-install-recommends", "claude-code")
    if "claude-code" not in packages():
        raise Stop("未能核实 Claude Code 软件包。")



CHROME_KEY = "EB4C1BFD4F042F6DDDCCEC917721F63BD38B4796"
CHROME_PACKAGE = "google-chrome-stable"
CHROME_BINARY = "/opt/google/chrome/google-chrome"


def install_chrome():
    note("正在核对 Google Linux 签名密钥…")
    with tempfile.TemporaryDirectory() as folder:
        work = Path(folder)
        work.chmod(0o755)
        keys = work / "keys"
        keys.mkdir(mode=0o700)
        raw = work / "public.asc"
        keyring = work / "google.gpg"
        source = work / "chrome.list"
        run("curl", "-q", "-fsSL", "--proto", "=https", "--proto-redir", "=https", "--max-time", "60",
            "-o", str(raw), "https://dl.google.com/linux/linux_signing_key.pub")
        gpg = ("gpg", "--batch", "--no-options", "--homedir", str(keys))
        run(*gpg, "--import", str(raw))
        # The official bundle can include obsolete keys. Only export the approved primary key.
        run(*gpg, "--output", str(keyring), "--export", CHROME_KEY)
        listed = run(*gpg, "--with-colons", "--show-keys", str(keyring)).stdout.splitlines()
        prints = [line.split(":")[9] for line in listed if line.startswith("fpr:") and line.count(":") >= 9]
        if (not prints or prints[0] != CHROME_KEY or sum(x.startswith("pub:") for x in listed) != 1
                or any(x.startswith("sec:") for x in listed)):
            raise Stop("Google 软件签名主密钥指纹不匹配，停止安装。")
        keyring.chmod(0o644)
        source.write_text(f"deb [arch=amd64 signed-by={keyring}] https://dl.google.com/linux/chrome/deb/ stable main\n")
        source.chmod(0o644)
        # Isolate the package selection and indexes. Resolve dependencies separately from Ubuntu.
        lists = work / "lists"
        lists.mkdir(mode=0o755)
        scope = ("-o", f"Dir::Etc::sourcelist={source}", "-o", "Dir::Etc::sourceparts=-",
                 "-o", f"Dir::State::lists={lists}", "-o", "Dir::Cache::pkgcache=",
                 "-o", "Dir::Cache::srcpkgcache=", "-o", "Acquire::AllowInsecureRepositories=false")
        note("正在下载并校验 Google Chrome 稳定版…")
        apt(*scope, "update")
        apt(*scope, "download", CHROME_PACKAGE, cwd=folder)
        files = list(work.glob("*.deb"))
        if len(files) != 1 or files[0].is_symlink() or not files[0].is_file():
            raise Stop("Chrome 软件包下载不完整。")
        deb = str(files[0])
        if (run("dpkg-deb", "-f", deb, "Package").stdout.strip() != CHROME_PACKAGE or
                run("dpkg-deb", "-f", deb, "Architecture").stdout.strip() != "amd64"):
            raise Stop("Chrome 软件包名或架构不正确。")
        note("正在安装 Google Chrome 及所需的系统依赖…")
        apt("install", "-y", "--no-remove", "--no-install-recommends", deb)


def chrome_version(account, package):
    if not package or CHROME_BINARY not in run("dpkg-query", "-L", CHROME_PACKAGE).stdout.splitlines():
        raise Stop("Chrome 软件包或可执行文件未通过复查。")
    version = as_user(account, CHROME_BINARY, "--version").stdout.strip()
    match = re.fullmatch(r"Google Chrome (\d+(?:\.\d+){3})", version)
    if not match or package.split("-")[0] != match[1]:
        raise Stop("Chrome 稳定版版本与系统安装记录不符。")
    return match[1]

CHROME_LAUNCHER = """[Desktop Entry]
Type=Application
Version=1.0
Name=Google Chrome
Icon=google-chrome
Exec=/usr/bin/google-chrome-stable
Terminal=false
StartupNotify=true
"""

# Runs under the desktop UID. Use the same XDG special directory lookup as xfdesktop.
CHROME_SHORTCUT = r"""
from pathlib import Path
import ctypes, os, stat, sys
def check(path, body, write):
    home = Path.home().resolve()
    if path.resolve() != path or not path.is_relative_to(home):
        return "conflict"
    if write:
        path.mkdir(mode=0o700, parents=True, exist_ok=True)
    file = path / "Chrome.desktop"
    if os.path.lexists(file):
        meta = file.lstat()
        if (not stat.S_ISREG(meta.st_mode) or meta.st_nlink != 1 or meta.st_size != len(body)
                or meta.st_uid != os.geteuid() or file.read_bytes() != body):
            return "conflict"
    elif write:
        with file.open("xb") as dest:
            dest.write(body)
    else:
        return "missing"
    if write:
        file.chmod(0o700)
    return "ready" if file.read_bytes() == body and os.access(file, os.X_OK) else "missing"

if __name__ == "__main__":
    os.umask(0o077)
    glib = ctypes.CDLL("libglib-2.0.so.0")
    glib.g_get_user_special_dir.restype = ctypes.c_char_p
    name = glib.g_get_user_special_dir(0)
    desktop = Path(os.fsdecode(name)) if name else Path.home() / "Desktop"
    print(check(desktop, sys.stdin.buffer.read(), sys.argv[1:] == ["write"]))
"""


def chrome_shortcut(account, installed):
    version = chrome_version(account, installed.get(CHROME_PACKAGE))
    binary = Path("/usr/bin/google-chrome-stable")
    if not binary.samefile(CHROME_BINARY) or not os.access(binary, os.X_OK):
        raise Stop("Chrome 稳定版启动路径不符，未更改桌面。")
    for mode in ("write", "verify"):
        status = as_user(account, "/usr/bin/python3", "-I", "-c", CHROME_SHORTCUT, mode, stdin=CHROME_LAUNCHER)
        if status.stdout.strip() == "conflict":
            raise Stop("桌面已有同名文件或目录链接，已保留原状。")
        if status.stdout.strip() != "ready":
            raise Stop("Chrome 桌面快捷方式复查未通过。")
    return version


def system_lang():
    path = Path("/etc/default/locale")
    if path.exists():
        for line in path.read_text().splitlines():
            if line.startswith("LANG="):
                return line[5:].strip().strip("\"'")
    return ""


def apply_region(zone, locale):
    if zone:
        if current_zone() != zone:
            run("timedatectl", "set-timezone", zone)
        if current_zone() != zone:
            raise Stop("系统时区复查失败。")
        note("时区已核实 · " + zone)
    if locale:
        name = locale + ".UTF-8"
        if locale + ".utf8" not in run("locale", "-a").stdout.splitlines():
            run("locale-gen", name, timeout=300)
        if system_lang() != name:
            run("update-locale", "LANG=" + name, "LANGUAGE=" + locale + ":" + locale[:2])
        if system_lang() != name or locale + ".utf8" not in run("locale", "-a").stdout.splitlines():
            raise Stop("系统语言复查失败。")
        note("系统语言已核实 · " + name + "，下次登录生效。")


def account_info(user):
    import pwd
    try:
        account = pwd.getpwnam(user)
    except KeyError:
        return None
    if not 1000 <= account.pw_uid < 60000 or account.pw_shell.endswith(("false", "nologin")):
        raise Stop("目标用户不是可用的普通账户。")
    return account


def ensure_account(user):
    if not account_info(user):
        note("正在创建普通账户 " + user + "（不配置密码或 SSH 密钥）…")
        run("useradd", "-m", "-U", "-s", "/bin/bash", user)
    account = account_info(user)
    if account is None:
        raise Stop("未找到普通账户。")
    return account


def ordinary_account(user, create):
    if user == os.environ.get("SUDO_USER"):
        raise Stop("不能使用当前管理账户，请选择独立的普通工作账户。")
    account = account_info(user)
    if account is None:
        if os.path.lexists("/home/" + user):
            raise Stop("同名主目录已存在，不接管已有文件。请另选专用账户。")
        if not create:
            return None
        account = ensure_account(user)
    if (account.pw_dir != "/home/" + user or account.pw_shell != "/bin/bash"
            or account.pw_gid < 1000 or set(os.getgrouplist(user, account.pw_gid)) != {account.pw_gid}):
        raise Stop("需要独立普通工作账户，不接管自定义主目录、登录程序或附加组账户。")
    import grp
    if grp.getgrgid(account.pw_gid).gr_name != user:
        raise Stop("工作账户需要同名独立主组。")
    home = Path(account.pw_dir)
    meta = home.lstat()
    if (not stat.S_ISDIR(meta.st_mode) or meta.st_uid != account.pw_uid or meta.st_mode & 0o022
            or home.resolve() != home):
        raise Stop("工作账户主目录所有权或权限异常，未修改。")
    state = run("passwd", "-S", user).stdout.split()
    if len(state) < 2 or state[:2] != [user, "L"]:
        raise Stop("工作账户须禁用口令，已有登录账户不会被改动。")
    no_sudo(user)
    if foreign_login(home):
        raise Stop("该账户已有 SSH 登录配置，请选择独立的工作账户。")
    return account


# Logins this tool adds for a workstation. They reach one fixed program and nothing else.
TERMINAL_LOGIN = re.compile(r'restrict,command="/usr/bin/python3 -I -B /usr/local/lib/justcode/terminal\.py '
                            r'[0-9a-f]{32} jct_[0-9a-f]{24} /[\w./-]+" ssh-rsa [A-Za-z0-9+/=]+(?: .*)?')


def foreign_login(home):
    """Whether the account can be entered in any other way than through those."""
    folder = home / ".ssh"
    keys = folder / "authorized_keys"
    if os.path.lexists(folder / "authorized_keys2"):
        return True
    if not os.path.lexists(keys):
        return False
    if folder.is_symlink() or keys.is_symlink() or not keys.is_file() or keys.stat().st_size > 262144:
        return True
    lines = [line.strip() for line in keys.read_text(errors="replace").splitlines()]
    return any(line and not line.startswith("#") and not TERMINAL_LOGIN.fullmatch(line) for line in lines)


def no_sudo(user):
    if shutil.which("sudo", path=SYSTEM_PATH):
        # Fail closed if sudo cannot establish that no command is authorized.
        check = run("sudo", "-n", "-l", "-U", user, check=False,
                    env={"LANG": "C", "LC_ALL": "C", "LANGUAGE": "C", "COLUMNS": "1024"})
        # sudoers display_privs() returns success even for an empty list when queried by root.
        # Match the entire denial for this account and host, never the exit code alone.
        short_host = socket.gethostname().split(".", 1)[0]
        message = " ".join(check.stdout.split())
        denied = f"User {user} is not allowed to run sudo on {short_host}."
        if short_host and not check.stderr.strip():
            if check.returncode in (0, 1) and message == denied:
                return
            if check.returncode == 1 and message in (
                    f"{user} is not allowed to run sudo on {short_host}.",
                    f"Sorry, user {user} may not run sudo on {short_host}.",
                    f"{user} 사용자는 {short_host}에서 sudo를 실행하도록 허가받지 않았습니다."):
                return
        if message.startswith(f"User {user} may run the following commands on ") or (
                f"\nUser {user} may run the following commands on " in check.stdout):
            raise Stop("工作账户具有 sudo 授权。请选择无 sudo 权限的专用账户。")
        reason = "未识别的策略响应"
        content = (check.stdout + " " + check.stderr).lower()
        if "password" in content:
            reason = "授权检查需要口令"
        elif "resolve host" in content:
            reason = "本机名称解析异常"
        elif "sudoers" in content:
            reason = "sudoers 策略异常"
        elif not content.strip():
            reason = "没有返回策略结果"
        raise Stop(f"无法核实账户无 sudo 权限（{reason}，退出码 {check.returncode}）。")


def owned(path, folder=False):
    mode = path.lstat()
    correct_type = stat.S_ISDIR if folder else stat.S_ISREG
    if mode.st_uid != 0 or mode.st_mode & 0o022 or not correct_type(mode.st_mode):
        raise Stop("受管路径所有者或权限异常，未覆盖。")


def verify_binary(account, installed):
    # Existing packages must use the same approved signing source. Never run a PATH override.
    check_source()
    if not SOURCE.is_file() or not KEY.is_file() or not installed.get("claude-code"):
        raise Stop("未找到已核对的 Claude Code 稳定版软件源或软件包。")
    owned(KEY)
    owned(SOURCE)
    with tempfile.TemporaryDirectory() as temp:
        verify_key(KEY, temp)
    executable = shutil.which("claude", path=SYSTEM_PATH)
    if not executable or executable not in run("dpkg-query", "-L", "claude-code").stdout.splitlines():
        raise Stop("Claude 可执行文件与官方软件包清单不符。")
    owned(Path(executable).resolve(strict=True))
    actual = as_user(account, executable, "--version").stdout.strip()
    m = re.match(r"^(\d+\.\d+\.\d+)\b", actual)
    if not m or not re.match(re.escape(m[1]) + r"(?:$|[-+~])", installed["claude-code"]):
        raise Stop("工作账户的 Claude 版本与安装记录不一致。")
    return m[1]


def as_user(account, *args, stdin=None):
    identity = ["runuser", "-u", account.pw_name, "--"]
    if os.geteuid() != 0:
        identity = [] if os.geteuid() == account.pw_uid else ["sudo", "-n", "-u", account.pw_name, "--"]
    return run(*identity, "/usr/bin/env", "-i", "-C", account.pw_dir,
               "HOME=" + account.pw_dir, "USER=" + account.pw_name, "LANG=C.UTF-8",
               "PATH=" + SYSTEM_PATH, *args, stdin=stdin)


# Run with the target user's permissions. Preserve any pre-existing custom profiles.
WRITE_CONFIG = """
from pathlib import Path
import json, os, sys
os.umask(0o077)
home = Path.home().resolve()
changes = json.load(sys.stdin)
for relative, data in changes.items():
    file = home / relative
    if not file.resolve().is_relative_to(home) or file.is_symlink():
        print("conflict")
        break
    if file.exists() and (not file.is_file() or file.stat().st_size > 65536 or file.read_text() != data):
        print("conflict")
        break
else:
    if sys.argv[1:] == ["check"]:
        print("ready")
        sys.exit(0)
    for relative, data in changes.items():
        file = home / relative
        file.parent.mkdir(parents=True, exist_ok=True)
        if not file.exists():
            with file.open("x") as out:
                out.write(data)
        if file.read_text() != data:
            sys.exit(2)
    print("ready")
"""


def input_files(locale):
    _, layout, engine, _ = LANGUAGES[locale]
    files = {
        ".config/autostart/justcode-layout.desktop":
            f"[Desktop Entry]\nType=Application\nName=JustCode keyboard\nExec=/usr/bin/setxkbmap -layout {layout}\n"
    }
    if engine:
        files[".xinputrc"] = "run_im fcitx5\n"
        files[".config/fcitx5/profile"] = (
            f"[Groups/0]\nName=Default\nDefault Layout={layout}\nDefaultIM={engine}\n\n"
            f"[Groups/0/Items/0]\nName=keyboard-{layout}\nLayout=\n\n"
            f"[Groups/0/Items/1]\nName={engine}\nLayout=\n\n[GroupOrder]\n0=Default\n")
    return files


def configure_input(account, locale, check=False):
    result = as_user(account, "/usr/bin/python3", "-I", "-c", WRITE_CONFIG, "check" if check else "write",
                     stdin=json.dumps(input_files(locale)))
    if result.stdout.strip() != "ready":
        raise Stop("该用户已有其他键盘或输入法设置，保留原文件。请检查或改用新普通账户。")
    if not check:
        note("键盘和输入法配置已核实，下次进入该用户的 X11 桌面生效。")


# Only compare known files with the profiles this application writes. Do not return their contents.
READ_PROFILE = """
import json, os, sys
from pathlib import Path
home = Path.home().resolve()
def matches(relative, expected):
    path = home / relative
    try:
        return (path.resolve().is_relative_to(home) and not path.is_symlink() and
                path.is_file() and path.stat().st_size <= 65536 and path.read_text() == expected)
    except (OSError, ValueError, RuntimeError):
        return False
profiles = json.load(sys.stdin)
found = [name for name, files in profiles.items() if all(matches(k, v) for k,v in files.items())]
cli = home / ".local/bin/claude"
print(json.dumps({"profiles":found, "native":cli.is_file() and os.access(cli, os.X_OK)}))
"""


def work_status(user, installed):
    result = dict(user=user, account="unknown", inputVerified="", configured=[], profileKnown=False,
                  otherClaude=bool(shutil.which("claude", path="/usr/local/bin:" + SYSTEM_PATH)) and
                  "claude-code" not in installed)
    try:
        account = account_info(user)
    except Stop:
        result.update(account="invalid")
        return result
    if not account:
        result.update(account="missing")
        return result
    result.update(account="present")
    profiles = {input_label(k): input_files(k) for k in LANGUAGES
                if not dependencies("input", k).difference(installed)}
    try:
        # Inspect as the work account, including on machines where its home is private.
        report = as_user(account, "/usr/bin/python3", "-I", "-c", READ_PROFILE, stdin=json.dumps(profiles))
        data = json.loads(report.stdout)
        found = [x for x in profiles if x in data["profiles"]]
        engines = [x for x in found if ".xinputrc" in profiles[x]]
        result.update(configured=found, profileKnown=True,
                      inputVerified="、".join(engines or found),
                      otherClaude=result["otherClaude"] or (data["native"] is True and "claude-code" not in installed))
    except (Stop, ValueError, KeyError, TypeError, OSError):
        pass  # A read-only connection may not have access to another account's files.
    return result


def font_coverage(account):
    # fc-match alone can return a fallback without the requested character.
    samples = {"zh": "中文网页", "ko": "한글설정", "ja": "カタカナあ"}
    result = {}
    for key, sample in samples.items():
        charset = " ".join(f"{ord(c):x}" for c in sorted(set(sample)))
        matches = as_user(account, "/usr/bin/fc-list", "-f", r"%{family}\n", ":charset=" + charset).stdout
        result[key] = "noto" if "Noto Sans CJK" in matches else ("other" if matches.strip() else "none")
    return result


def cjk_fonts(account, installed, install):
    package = "fonts-noto-cjk"
    if install and package not in installed:
        args = ("install", "--no-install-recommends", "--no-remove", "--no-upgrade", package)
        preview = run("apt-get", "-s", *args, check=False)
        changes = re.findall(r"^(?:Inst|Conf|Remv|Purg) (\S+)", preview.stdout, re.M)
        if preview.returncode or set(changes) != {package}:
            raise Stop("字体包安装计划异常，未安装。请核对软件源和待处理依赖。")
        note("仅安装 fonts-noto-cjk…")
        result = run("apt-get", "-y", "-o", "DPkg::Lock::Timeout=25", "-o", "Acquire::Retries=1",
                     "-o", "Acquire::http::Timeout=20", *args, timeout=420, check=False)
        if result.returncode:
            error = result.stderr.lower()
            reason = next((label for match, label in (
                ("could not get lock", "软件包管理器忙"), ("resolve", "域名解析失败"),
                ("hash sum mismatch", "软件包校验不符"), ("404", "镜像缺包"),
                ("403", "镜像拒绝请求"), ("timed out", "下载超时"),
                ("failed to fetch", "下载失败"), ("dpkg", "安装失败")) if match in error), "软件源异常")
            raise Stop(f"字体包安装失败（{reason}，退出码 {result.returncode}）。")
        installed = packages()
    if install:
        if package not in installed:
            raise Stop("未能核实字体包安装结果。")
        as_user(account, "/usr/bin/fc-cache", "-f", "/usr/share/fonts/opentype/noto")
    coverage = font_coverage(account)
    if install and set(coverage.values()) != {"noto"}:
        raise Stop("已安装字体包，但普通账户字形覆盖复查未通过。")
    return dict(package=installed.get(package, ""), coverage=coverage, lang=system_lang())


def apply(options):
    validate(options)
    if os.geteuid() != 0:
        raise Stop("安装需要 root 或免密 sudo。")
    item, value, user = options["item"], options["value"], options["user"]
    info = system_info()
    installed = packages()
    account = None
    version = ""
    if item in ("cjk-fonts", "cjk-check"):
        account = account_info(user)
        if not account or account.pw_dir != "/home/" + user or user == os.environ.get("SUDO_USER"):
            raise Stop("请先核对独立工作账户。")
        emit("done", item=item, user=user, value="", **cjk_fonts(account, installed, item == "cjk-fonts"))
        return
    if item == "chrome-shortcut":
        account = account_info(user)
        if not account or account.pw_dir != "/home/" + user or user == os.environ.get("SUDO_USER"):
            raise Stop("请先核对独立工作账户。")
        version = chrome_shortcut(account, installed)
        emit("done", item=item, value="", user=user, cliVersion=version, shortcut=True)
        return
    if item == "screen" and dependencies("desktop").difference(installed):
        raise Stop("请先安装 XFCE 桌面。")
    if item in ("input", "chrome", "claude"):
        account = ordinary_account(user, False) if item == "claude" else account_info(user)
        if not account:
            raise Stop("请先在「工作账户」一行创建普通账户。")
    if item == "input":
        configure_input(account, value, check=True)
    add_chrome = item == "chrome" and CHROME_PACKAGE not in installed
    if item == "chrome" and info["arch"] != "x86_64":
        raise Stop("当前 Chrome 安装流程只适用于 Ubuntu amd64。")
    if add_chrome and (os.path.lexists("/opt/google/chrome") or os.path.lexists("/usr/bin/google-chrome")):
        raise Stop("已有未受管的 Chrome 安装，未覆盖。")
    add_claude = item == "claude" and "claude-code" not in installed
    if add_claude:
        check_source()
        if SOURCE.exists():
            with tempfile.TemporaryDirectory() as folder:
                verify_key(KEY, folder)
        if shutil.which("claude", path="/usr/local/bin:" + SYSTEM_PATH) or (
                Path(account.pw_dir) / ".local/bin/claude").exists():
            raise Stop("检测到其他方式安装的 Claude Code，未覆盖。")
        if info["memory"] < 3800:
            note("可用物理内存偏少，建议使用 4 GB 或以上机型。")
    wanted = dependencies(item, value)
    if (wanted.difference(installed) or add_claude or add_chrome) and info["free"] < (3072 if item == "desktop" else 1024):
        raise Stop("根分区空间不足，安装桌面至少预留 3 GiB，基础安装至少预留 1 GiB。")
    install_missing(wanted, installed)
    if item == "account":
        ensure_account(user)
    elif item == "zone":
        apply_region(value, "")
    elif item == "locale":
        apply_region("", value)
    elif item == "input":
        configure_input(account, value)
    elif item == "chrome":
        if add_chrome:
            install_chrome()
        version = chrome_version(account, packages().get(CHROME_PACKAGE))
    elif item == "claude":
        if add_claude:
            install_claude()
        # Re-check after package changes before running the CLI under the chosen identity.
        account = ordinary_account(user, False)
        if not account:
            raise Stop("工作账户已变化，请重新检测。")
        version = verify_binary(account, packages())
    note("正在从 VPS 复查本项状态…")
    final_packages = packages()
    actual = snapshot(final_packages)
    work = work_status(user, final_packages)
    if (wanted.difference(final_packages)
            or (item == "zone" and actual["current"] != value)
            or (item == "locale" and actual["lang"] != value + ".UTF-8")
            or (item == "account" and work["account"] != "present")
            or (item == "input" and input_label(value) not in work["configured"])
            or (item == "chrome" and not actual["chrome"])
            or (item == "claude" and not actual["claude"])):
        raise Stop("本项复查未通过，请重新检测。")
    emit("done", item=item, value=value, **actual, **work, free=system_info()["free"], cliVersion=version)


def main(options):
    if not isinstance(options, dict):
        raise Stop("配置参数格式错误。")
    if options.get("mode") == "probe":
        probe(options)
    elif options.get("mode") == "desktop" and "open_desktop" in globals():
        open_desktop(options)
    else:
        import fcntl
        with open("/run/justcode-setup.lock", "a") as lock:
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise Stop("已有配置任务在运行。请稍后重新检测。")
            if options.get("mode") == "foundation" and "foundation" in globals():
                foundation(options)
            elif options.get("mode") == "access" and "access" in globals():
                access(options)
            else:
                apply(options)


if __name__ == "__main__":
    try:
        main(json.loads(base64.b64decode(sys.argv[1], validate=True)))
    except Stop as exc:
        emit("error", text=str(exc))
        sys.exit(2)
    except Exception as exc:
        emit("error", text="维护中断（" + type(exc).__name__ + "）。请核对系统状态，已完成的步骤不会回滚。")
        sys.exit(3)
