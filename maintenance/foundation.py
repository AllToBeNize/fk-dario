"""Fixed, administrator-only provisioning actions. Prepend to provision.py for foundation requests."""
import fnmatch
import glob
import hashlib
import re


# This is an unprivileged login shell, not an argument parser. Both sshd and
# this root-owned program must agree on the one allowed request.
STATUS_PROGRAM = r'''#!/usr/bin/python3 -I
import json, os, pwd, re, subprocess, sys
if (sys.argv[1:] != ["-c", "justcode-status-v1"] or
        os.environ.get("SSH_ORIGINAL_COMMAND") != "justcode-status-v1" or os.environ.get("SSH_TTY") or
        os.geteuid() == 0 or pwd.getpwuid(os.geteuid()).pw_name != "@ID@"):
    sys.exit(64)
try:
    version = subprocess.check_output(
        ["/usr/bin/dpkg-query", "-W", "-f=" + "$" + "{db:Status-Status} $" + "{Version}", "claude-code"],
        env={"LANG": "C", "PATH": "/usr/bin:/bin"}, stderr=subprocess.DEVNULL, timeout=8
    ).decode("ascii")
    match = re.fullmatch(r"installed ([0-9][0-9A-Za-z.+:~-]{0,79})", version)
    if not match:
        sys.exit(65)
    print(json.dumps({"protocol": 1, "id": "@ID@", "user": "@USER@", "version": match[1]}))
except (OSError, ValueError, subprocess.SubprocessError):
    sys.exit(66)
'''


def link_identity(user, public):
    # Only accept this client's canonical RSA-3072 public blob, no authorized_keys options.
    if not valid_user(user) or not isinstance(public, str) or len(public) != 544:
        raise Stop("工作账户或设备公钥格式错误。")
    try:
        raw = base64.b64decode(public, validate=True)
    except ValueError:
        raise Stop("设备公钥无效。") from None
    prefix = b"\0\0\0\x07ssh-rsa\0\0\0\x03\x01\0\x01\0\0\x01\x81\0"
    if (not raw.startswith(prefix) or len(raw) != len(prefix) + 384 or raw[len(prefix)] < 128
            or base64.b64encode(raw).decode() != public):
        raise Stop("不支持的设备公钥。")
    return "jcl_" + hashlib.sha256((user + ":" + public).encode("ascii")).hexdigest()[:24]


def ensure_directory(path):
    if not os.path.lexists(path):
        path.mkdir(mode=0o755)
        path.chmod(0o755)
    owned(path, True)


def fixed_file(path, content, mode):
    content = content.encode("ascii")
    if not os.path.lexists(path):
        with tempfile.TemporaryDirectory(dir=path.parent) as work:
            temp = Path(work) / "part"
            temp.write_bytes(content)
            temp.chmod(mode)
            os.link(temp, path)
    owned(path)
    if path.stat().st_mode & 0o7777 != mode or path.read_bytes() != content:
        raise Stop("已有同名通道文件内容或权限不同，未覆盖。")


def link_files(user, public, revoke):
    import pwd
    ident = link_identity(user, public)
    parent = Path("/var/lib/justcode-links")
    home = parent / ident
    shell = home / "status"
    keys = home / ".ssh" / "authorized_keys"
    line = 'restrict,command="justcode-status-v1" ssh-rsa ' + public + '\n'
    program = STATUS_PROGRAM.replace("@ID@", ident).replace("@USER@", user)
    try:
        account = pwd.getpwnam(ident)
    except KeyError:
        account = None
    for path in [Path("/var"), Path("/var/lib")]:
        owned(path, True)
    if account and (account.pw_dir != str(home) or account.pw_shell != str(shell)
                    or not 1000 <= account.pw_uid < 60000 or account.pw_gid < 1000
                    or set(os.getgrouplist(ident, account.pw_gid)) != {account.pw_gid}):
        raise Stop("同名身份与受限通道不符，未接管。")
    if revoke:
        for path in [parent, home, keys.parent]:
            if not os.path.lexists(path):
                return ident
            owned(path, True)
        if os.path.lexists(keys):
            owned(keys)
            if keys.read_bytes() != line.encode("ascii"):
                raise Stop("通道公钥与本机不符，拒绝删除。")
            keys.unlink()
        return ident
    if not Path("/usr/sbin/sshd").is_file():
        raise Stop("未检测到 OpenSSH 服务端，无法登记诊断身份。")
    for path in [parent, home, keys.parent]:
        ensure_directory(path)
    if os.path.lexists(keys.parent / "authorized_keys2"):
        raise Stop("诊断身份存在额外授权文件，未更改。")
    fixed_file(shell, program, 0o755)
    if not account:
        run("useradd", "-M", "-U", "-d", str(home), "-s", str(shell), ident)
        account = pwd.getpwnam(ident)
    if (account.pw_shell != str(shell) or account.pw_dir != str(home)
            or not 1000 <= account.pw_uid < 60000 or account.pw_gid < 1000
            or set(os.getgrouplist(ident, account.pw_gid)) != {account.pw_gid}
            or run("passwd", "-S", ident).stdout.split()[:2] != [ident, "L"]):
        raise Stop("诊断账户权限或状态不符合要求，拒绝授权。")
    import grp
    if grp.getgrgid(account.pw_gid).gr_name != ident:
        raise Stop("诊断身份的主组不匹配，拒绝授权。")
    no_sudo(ident)
    fixed_file(keys, line, 0o644)
    return ident


def foundation(options):
    if (set(options) != {"mode", "action", "user", "publicKey", "regionConfirmed"}
            or options["mode"] != "foundation" or options["action"] not in ("install", "attach", "revoke")
            or options["regionConfirmed"] is not (options["action"] != "revoke")
            or os.geteuid() != 0):
        raise Stop("请求无效，请确认维护权限、操作类型及实际使用地区。")
    user, public = options["user"], options["publicKey"]
    operation = options["action"]
    if not isinstance(user, str) or user.startswith("jcl_"):
        raise Stop("请使用普通工作账户。")
    ident = link_identity(user, public)
    if operation == "revoke":
        link_files(user, public, True)
        emit("done", item="revoke", user=user, device=ident)
        return
    note("1/4  核对系统、账户、可用空间与已有安装…")
    info = system_info()
    installed = packages()
    missing = "claude-code" not in installed
    if operation == "attach" and missing:
        raise Stop("请先安装 Claude Code，再登记工作机。")
    if info["free"] < 1024 and missing:
        raise Stop("请先为安装预留至少 1 GiB 可用空间。")
    if not Path("/usr/sbin/sshd").is_file():
        raise Stop("需要 Ubuntu OpenSSH Server。")
    check_source()
    if SOURCE.is_file():
        owned(KEY)
        owned(SOURCE)
        with tempfile.TemporaryDirectory() as temp:
            verify_key(KEY, temp)
    account = ordinary_account(user, False)
    if operation == "attach" and not account:
        raise Stop("请先创建普通账户。")
    if (shutil.which("claude", path="/usr/local/bin:/usr/local/sbin")
            or os.path.lexists("/home/" + user + "/.local/bin/claude")
            or (missing and shutil.which("claude", path=SYSTEM_PATH))):
        raise Stop("检测到其他 Claude 安装或路径冲突，不覆盖。")
    note("2/4  建立或核对独立工作账户及权限…")
    account = account or ordinary_account(user, True)
    note("3/4  核验官方软件源和普通账户下的 CLI 版本…")
    if missing:
        install_missing(dependencies("claude"), installed)
        install_claude()
        installed = packages()
    version = verify_binary(account, installed)
    note("4/4  登记仅允许查询状态的独立 SSH 公钥…")
    link_files(user, public, False)
    emit("done", item=operation, user=user, device=ident, cliVersion=version,
         package=installed["claude-code"])


# Lets one workstation in after its owner signed in as administrator: two public keys, each bound to one fixed
# program. Never changes the SSH service, the keys of others or existing files.
ENTRY = "/usr/local/lib/justcode"
ENTRY_FILES = ("status.py", "chat.py", "ask.py", "terminal.py")  # The entry itself comes last.

# Runs as the work account, so nothing in its home can lead a root process elsewhere.
ADD_LOGIN = """
import json, os, sys
from pathlib import Path
os.umask(0o077)
data = json.load(sys.stdin)
folder = Path.home().resolve() / ".ssh"
keys, temp = folder / "authorized_keys", folder / "authorized_keys.justcode-new"
if folder.is_symlink() or keys.is_symlink():
    sys.exit(2)
folder.mkdir(mode=0o700, exist_ok=True)
lines = keys.read_text().splitlines() if keys.exists() else []
lines = [x for x in lines if data["key"] not in x.split()] + [data["line"]]
if os.path.lexists(temp):
    temp.unlink()
with open(os.open(temp, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w") as out:
    out.write("\\n".join(lines) + "\\n")
    out.flush()
    os.fsync(out.fileno())
os.replace(temp, keys)
print("ready")
"""


def access_identity(user, value):
    if not isinstance(value, dict) or set(value) != {"device", "project", "publicKey"}:
        raise Stop("授权请求格式错误。")
    device = "jct_" + link_identity(user, value["publicKey"])[4:]
    if value["device"] != device or not isinstance(value["project"], str) or not re.fullmatch("[0-9a-f]{32}", value["project"]):
        raise Stop("授权请求与公钥不符。")
    return device, value["project"], value["publicKey"]


def has_key(folder, public, *words):
    """Whether a key file already lets this key in, and only for the given program."""
    keys = Path(folder) / ".ssh" / "authorized_keys"
    if keys.parent.is_symlink() or keys.is_symlink() or not keys.is_file() or keys.stat().st_size > 262144:
        return False
    return any(public in line.split() and "restrict," in line and all(word in line for word in words)
               for line in keys.read_text(errors="replace").splitlines())


def tool_config(device):
    """The adapter named by an existing configuration of this workstation, or None."""
    path = Path("/etc/justcode") / (device + ".json")
    if not os.path.lexists(path):
        return None
    owned(path)
    args = adapter_args(path)
    if args is None or args[4] != device:
        raise Stop("服务器上已有这台电脑的工具配置，但内容不符，没有改动。")
    return args[2]


def adapter_args(path):
    try:
        args = json.loads(path.read_text())["mcpServers"]["justcode"]["args"]
    except (OSError, ValueError, KeyError, TypeError):
        return None
    good = isinstance(args, list) and len(args) == 5 and all(isinstance(x, str) for x in args)
    return args if good and args[:2] == ["-I", "-B"] and args[3] == "mcp" and re.fullmatch(r"/[\w./-]+\.py", args[2]) else None


def root_file(path, data):
    """Creates a missing file. One that is there stays as it is; updates are a separate step."""
    if not os.path.lexists(path):
        with tempfile.TemporaryDirectory(dir=path.parent) as work:
            temp = Path(work) / "part"
            temp.write_bytes(data)
            temp.chmod(0o644)
            os.link(temp, path)
    owned(path)


def entry_files(files):
    folder = Path(ENTRY)
    ensure_directory(folder)
    if not os.path.lexists(folder / "terminal.py"):
        note("正在安装 JustCode 会话入口…")
        for name in ENTRY_FILES:
            compile(files[name], name, "exec")
            root_file(folder / name, files[name].encode("utf-8"))
    owned(folder / "terminal.py")
    # Other workstations may already use an adapter somewhere else. It is kept up to date in one place.
    for path in sorted(Path(x) for x in glob.glob("/etc/justcode/jct_*.json")):
        owned(path)
        args = adapter_args(path)
        if args and os.path.lexists(args[2]):
            owned(Path(args[2]))
            return args[2]
    compile(files["link.py"], "link.py", "exec")
    root_file(folder / "link.py", files["link.py"].encode("utf-8"))
    return str(folder / "link.py")


def ssh_allows(name, forwarding=False):
    """The SSH service is only asked, never changed. Its own restrictions stay in charge."""
    answer = run("/usr/sbin/sshd", "-T", "-C", f"user={name},host=localhost,addr=127.0.0.1", check=False)
    if answer.returncode:
        raise Stop("无法读取 SSH 服务设置，没有授权。")
    rules = {}
    for line in answer.stdout.splitlines():
        key, _, value = line.strip().partition(" ")
        rules.setdefault(key.lower(), []).extend(value.split())

    def listed(key):
        return any(fnmatch.fnmatchcase(name, x.split("@")[0]) for x in rules.get(key, []))
    if (rules.get("pubkeyauthentication") != ["yes"] or listed("denyusers") or listed("denygroups")
            or rules.get("allowusers") and not listed("allowusers") or rules.get("allowgroups") and not listed("allowgroups")
            or not {".ssh/authorized_keys", "%h/.ssh/authorized_keys"} & set(rules.get("authorizedkeysfile", []))
            or not {"any", "publickey"} & set(rules.get("authenticationmethods", ["any"]))
            or rules.get("forcecommand", ["none"]) != ["none"]):
        raise Stop(f"服务器的 SSH 设置不允许账户 {name} 用公钥登录。请先在 sshd 配置里放行，再重新连接。")
    if forwarding and (rules.get("allowtcpforwarding", ["yes"])[0] not in ("yes", "all", "remote")
                       or rules.get("disableforwarding", ["no"]) != ["no"]):
        raise Stop(f"服务器的 SSH 设置禁止端口转发，本机工具无法连接。请为账户 {name} 允许远程转发，再重新连接。")


def tool_account(device, line):
    import grp
    import pwd
    parent = Path("/var/lib/justcode-tools")
    home = parent / device
    keys = home / ".ssh" / "authorized_keys"
    try:
        account = pwd.getpwnam(device)
    except KeyError:
        account = None
    if account and account.pw_dir != str(home):
        raise Stop("服务器上已有这台电脑的工具账户，但不是由程序创建的，没有改动。")
    for path in (parent, home, keys.parent):
        ensure_directory(path)
    if os.path.lexists(keys.parent / "authorized_keys2"):
        raise Stop("工具账户存在额外授权文件，没有改动。")
    if not account:
        run("useradd", "-M", "-U", "-d", str(home), "-s", "/bin/sh", device)
        account = pwd.getpwnam(device)
    if (account.pw_dir != str(home) or account.pw_shell != "/bin/sh" or not 1000 <= account.pw_uid < 60000 or account.pw_gid < 1000
            or set(os.getgrouplist(device, account.pw_gid)) != {account.pw_gid} or grp.getgrgid(account.pw_gid).gr_name != device
            or run("passwd", "-S", device).stdout.split()[:2] != [device, "L"]):
        raise Stop("工具账户权限或状态不符合要求，拒绝授权。")
    no_sudo(device)
    ssh_allows(device, forwarding=True)
    fixed_file(keys, line, 0o644)


def tool_home(device):
    import pwd
    try:
        return pwd.getpwnam(device).pw_dir
    except KeyError:
        return None


def access(options):
    if set(options) != {"mode", "user", "terminal", "tool"} or os.geteuid() != 0:
        raise Stop("授权请求无效，或管理账户没有权限。")
    files = json.loads(sys.stdin.buffer.readline(1000000))
    if not isinstance(files, dict) or set(files) != {*ENTRY_FILES, "link.py"} or not all(isinstance(x, str) for x in files.values()):
        raise Stop("授权请求缺少会话入口文件。")
    user = options["user"]
    _, project, public = access_identity(user, options["terminal"])
    device, scope, tool = access_identity(user, options["tool"])
    if tool == public or user.startswith("jct_"):
        raise Stop("授权请求与公钥不符。")
    account = account_info(user)
    if account is None:
        raise Stop("工作账户还不存在。请先点「一键配置安全环境」。")
    home = tool_home(device)
    # The account is named after the key. One that somebody set up by hand elsewhere belongs to this key and stays as it is.
    by_hand = home is not None and home != "/var/lib/justcode-tools/" + device
    ready = home is not None and (by_hand or has_key(home, tool, "serve " + device, scope)) and tool_config(device) is not None
    inside = has_key(account.pw_dir, public, "terminal.py " + project + " " + device + " ") and os.path.lexists(ENTRY + "/terminal.py")
    if not (ready and inside):
        note("正在核对工作账户和 Claude Code…")
        account = ordinary_account(user, False)
        installed = packages()
        if "claude-code" not in installed:
            raise Stop("服务器还没有安装 Claude Code。请先点「一键配置安全环境」。")
        verify_binary(account, installed)
        executable = shutil.which("claude", path=SYSTEM_PATH)
        ssh_allows(user)
        link = entry_files(files)
        if not ready:
            note("正在授权这台电脑的工具通道…")
            port = 40000 + int(scope[:4], 16) % 20000
            if home is None or not has_key(home, tool, "serve " + device, scope):
                # Port 1 stands for "nothing": this key may only listen on its own loopback port.
                tool_account(device, f'restrict,port-forwarding,permitopen="127.0.0.1:1",permitlisten="127.0.0.1:{port}",'
                                     f'command="/usr/bin/python3 -I -B {link} serve {device} {scope} {user}" ssh-rsa {tool}\n')
            if tool_config(device) is None:
                ensure_directory(Path("/etc/justcode"))
                config = {"mcpServers": {"justcode": {"type": "stdio", "command": "/usr/bin/python3", "args": ["-I", "-B", link, "mcp", device],
                                                      "env": {"JUSTCODE_SESSION": "${JUSTCODE_SESSION:-}"}}}}
                fixed_file(Path("/etc/justcode") / (device + ".json"), json.dumps(config, indent=2) + "\n", 0o644)
        if not inside:
            note("正在授权这台电脑的会话…")
            line = f'restrict,command="/usr/bin/python3 -I -B {ENTRY}/terminal.py {project} {device} {executable}" ssh-rsa {public}'
            result = as_user(account, "/usr/bin/python3", "-I", "-c", ADD_LOGIN, stdin=json.dumps({"line": line, "key": public}))
            if result.stdout.strip() != "ready" or foreign_login(Path(account.pw_dir)):
                raise Stop("会话公钥登记后的复查没有通过。")
    emit("done", item="access", user=user, device=device, changed=not (ready and inside))
