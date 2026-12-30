"""Fixed, administrator-only provisioning actions. Prepend to provision.py for foundation requests."""
import hashlib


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
