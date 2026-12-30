"""On-demand desktop. Combined with the account checks and Ubuntu provisioning helpers."""
import contextlib
import secrets
import select
import signal
import socket
import time


def screen_args(display, authority, channel):
    # SSH authenticates the only transport. No VNC listener on any IP address.
    return ["/usr/bin/Xtigervnc", display, "-auth", str(authority), "-nolisten", "tcp", "-localhost=1",
            "-rfbport=-1", "-rfbunixpath", str(channel), "-SecurityTypes", "None",
            "-AcceptCutText=1", "-SendCutText=1", "-SendPrimary=0", "-SetPrimary=0",
            "-MaxCutText=262144", "-AllowOverride=desktop", "-desktop", "JustCode",
            "-geometry", "1440x900", "-depth", "24"]


def pipe_desktop(connection, client_in, client_out, alive):
    while alive():
        ready, _, _ = select.select([connection, client_in], [], [], 1)
        if client_in in ready:
            payload = os.read(client_in, 65536)
            if not payload:
                return
            connection.sendall(payload)
        if connection in ready:
            payload = connection.recv(65536)
            if not payload:
                return
            pending = memoryview(payload)
            while pending:
                pending = pending[os.write(client_out, pending):]


@contextlib.contextmanager
def desktop_process(args, env):
    task = subprocess.Popen(args, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                            stderr=subprocess.DEVNULL, start_new_session=True)
    try:
        yield task
    finally:
        if task.poll() is None:
            with contextlib.suppress(ProcessLookupError):
                os.killpg(task.pid, signal.SIGTERM)
            try:
                task.wait(timeout=3)
            except subprocess.TimeoutExpired:
                with contextlib.suppress(ProcessLookupError):
                    os.killpg(task.pid, signal.SIGKILL)
                task.wait(timeout=2)


def screen_user(options):
    if set(options) != {"mode", "user"} or options.get("mode") != "desktop" or os.geteuid() != 0:
        raise Stop("桌面需要已验证的维护连接。")
    user = options["user"]
    if not valid_user(user) or user == os.environ.get("SUDO_USER"):
        raise Stop("请选择独立的普通工作账户。")
    account = ordinary_account(user, False)
    if not account:
        raise Stop("找不到独立工作账户。")
    if (dependencies("screen") | dependencies("desktop")).difference(packages()):
        raise Stop("请先安装 XFCE 和远程桌面组件。")
    return account


def open_desktop(options):
    account = screen_user(options)
    lang = system_lang()
    if not re.fullmatch(r"[a-zA-Z_]+[.][uU][tT][fF]-?8", lang):
        lang = "C.UTF-8"
    os.chdir("/")
    os.setgroups([])
    os.setgid(account.pw_gid)
    os.setuid(account.pw_uid)
    if os.getuid() == 0 or os.getuid() != account.pw_uid:
        raise Stop("无法切换到普通账户。")
    os.chdir(account.pw_dir)
    os.umask(0o077)

    def finish(signum, frame):
        raise SystemExit(0)

    for sig in (signal.SIGHUP, signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, finish)
    with tempfile.TemporaryDirectory(prefix="jc-screen-", dir="/tmp") as private:
        folder = Path(private)
        if folder.stat().st_uid != os.getuid() or folder.stat().st_mode & 0o077:
            raise Stop("桌面临时目录权限异常。")
        authority = folder / "authority"
        channel = folder / "rfb"
        display = ":" + str(100 + secrets.randbelow(800))
        env = {"PATH": SYSTEM_PATH, "HOME": account.pw_dir, "USER": account.pw_name,
               "LOGNAME": account.pw_name, "SHELL": "/bin/bash", "LANG": lang,
               "XAUTHORITY": str(authority), "XDG_RUNTIME_DIR": private, "DISPLAY": display,
               "XDG_SESSION_TYPE": "x11", "XDG_CURRENT_DESKTOP": "XFCE", "XDG_SESSION_DESKTOP": "xfce"}
        authority.touch(mode=0o600, exist_ok=False)
        result = subprocess.run(["/usr/bin/xauth", "-q", "-f", str(authority)], env=env, timeout=8,
                                input=f"add {display} MIT-MAGIC-COOKIE-1 {secrets.token_hex(16)}\n".encode(),
                                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        if result.returncode or not authority.stat().st_size:
            raise Stop("无法建立独立的 X11 授权。")
        with desktop_process(screen_args(display, authority, channel), env) as server:
            for _ in range(150):
                if server.poll() is not None:
                    raise Stop("TigerVNC 启动失败，请检查安装版本或显示编号占用。")
                if channel.is_socket():
                    break
                time.sleep(.1)
            if not channel.is_socket() or channel.lstat().st_uid != os.getuid() or channel.lstat().st_mode & 0o077:
                raise Stop("未能建立私有桌面通道。")
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
                connection.connect(str(channel))
                # The private socket is single-use. No further connections can be made.
                channel.unlink()
                with desktop_process(["/usr/bin/dbus-run-session", "--", "/usr/bin/startxfce4"], env) as xfce:
                    for _ in range(100):
                        if server.poll() is not None or xfce.poll() is not None:
                            raise Stop("XFCE 会话提前退出。请检查桌面组件。")
                        wm = subprocess.run(["/usr/bin/xprop", "-root", "_NET_SUPPORTING_WM_CHECK"], env=env,
                                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=3)
                        if wm.returncode == 0 and b"0x" in wm.stdout:
                            break
                        time.sleep(.2)
                    else:
                        raise Stop("XFCE 窗口管理器未就绪。")
                    emit("desktop", user=account.pw_name, width=1440, height=900)
                    try:
                        pipe_desktop(connection, 0, 1, lambda: server.poll() is None and xfce.poll() is None)
                    except ConnectionError:
                        pass
