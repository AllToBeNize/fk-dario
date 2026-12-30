"""Fixed network diagnostics and an optional, volatile, account-only IPv4 preference."""
import base64
import http.client
import ipaddress
import json
import os
from pathlib import Path
import re
import signal
import socket
import ssl
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor


class NetworkError(Exception):
    pass


HOSTS = ("claude.ai", "api.anthropic.com", "downloads.claude.ai")
MARKERS = ("is_datacenter", "is_proxy", "is_vpn", "is_tor", "is_mobile")
STATE = Path("/run/justcode-egress.json")
TABLE = 48271
PREF = 31971


def command(*args, allow_missing=False):
    p = subprocess.run(["ip", *args], env={"PATH": "/usr/sbin:/usr/bin:/sbin:/bin", "LC_ALL": "C"},
                       text=True, capture_output=True, timeout=6)
    if p.returncode:
        if allow_missing and any(msg in p.stderr for msg in ("No such file or directory", "No such process", "FIB table does not exist")):
            return ""
        raise NetworkError("系统拒绝了网络操作，请检查 iproute2、权限及现有策略。")
    return p.stdout


def available():
    result = {}
    for link in json.loads(command("-j", "address", "show", "up", "scope", "global")):
        for item in link.get("addr_info", []):
            if item.get("scope") != "global" or any(item.get(k) for k in ("tentative", "dadfailed", "deprecated")):
                continue
            ip = ipaddress.ip_address(item["local"])
            if not (ip.is_unspecified or ip.is_loopback or ip.is_link_local or ip.is_multicast):
                result[str(ip)] = link["ifname"]
    return result


def public_ip(value):
    ip = ipaddress.ip_address(value)
    if not isinstance(value, str) or not ip.is_global or ip.is_multicast or ip.is_reserved or "%" in value:
        raise ValueError("public address required")
    return str(ip)


def query(source):
    # The caller never supplies a lookup target. Only query the request's own exit.
    client = http.client.HTTPSConnection("api.ipquery.io", timeout=7, context=ssl.create_default_context(),
                                         source_address=(source, 0) if source else None)
    try:
        client.request("GET", "/?format=json", headers={"Accept": "application/json", "User-Agent": "JustCode/0.2"})
        response = client.getresponse()
        if response.status != 200:
            raise NetworkError("IPQuery HTTP " + str(response.status))
        payload = json.loads(response.read(32768))
        address = public_ip(payload["ip"])
        if source and ipaddress.ip_address(address).version != ipaddress.ip_address(source).version:
            raise ValueError("unexpected IP family")
        risk = payload.get("risk")
        risk = risk if isinstance(risk, dict) else {}
        score = risk.get("risk_score")
        if type(score) not in (float, int) or not 0 <= score <= 100:
            score = None
        markers = {key: risk[key] for key in MARKERS if type(risk.get(key)) is bool}
        return {"ip": address, "score": score, "markers": markers}
    finally:
        client.close()


def reason(error):
    if isinstance(error, NetworkError):
        return str(error)
    if isinstance(error, ssl.SSLCertVerificationError):
        return "证书验证失败"
    if isinstance(error, ssl.SSLError):
        return "TLS 握手失败"
    if isinstance(error, socket.gaierror):
        return "DNS 解析失败或地址族不匹配"
    if isinstance(error, TimeoutError):
        return "连接超时"
    if isinstance(error, OSError):
        return "连接或源地址绑定失败"
    return "结果不可用"


def tls(host, source):
    start = time.monotonic()
    try:
        # Verify the server certificate and SNI. Never send an HTTP or model request.
        context = ssl.create_default_context()
        with socket.create_connection((host, 443), timeout=6, source_address=(source, 0) if source else None) as sock:
            with context.wrap_socket(sock, server_hostname=host) as secure:
                return {"host": host, "ok": True, "ms": round((time.monotonic() - start) * 1000),
                        "local": secure.getsockname()[0]}
    except (OSError, ValueError) as exc:
        return {"host": host, "ok": False, "error": reason(exc)}


def inspect_path(source):
    if source and source not in available():
        raise NetworkError("所选地址未分配给当前 VPS，或网卡已离线。请重新连接检测。")
    result = {"source": source}
    with ThreadPoolExecutor(max_workers=3) as pool:
        checks = [pool.submit(tls, host, source) for host in HOSTS]
        try:
            result.update(query(source))
        except (OSError, ValueError, KeyError, TypeError, http.client.HTTPException, NetworkError) as exc:
            result["error"] = reason(exc)
        result["checks"] = [x.result() for x in checks]
    return result


def get_account(user):
    import pwd
    import grp
    try:
        account = pwd.getpwnam(user)
    except KeyError:
        raise NetworkError("请先完成普通工作账户的初始化，再重新连接。")
    groups = {grp.getgrgid(g).gr_name for g in os.getgrouplist(user, account.pw_gid)}
    if (not 1000 <= account.pw_uid < 60000 or account.pw_uid == int(os.environ.get("SUDO_UID", "-1"))
            or {"sudo", "admin", "wheel", "root"} & groups or account.pw_shell.endswith(("false", "nologin"))):
        raise NetworkError("只支持独立的普通工作账户，不能选择 SSH 管理员或系统用户。")
    return account


def verify_as(account, expected):
    # Fork only in the single-threaded apply process. The child drops privileges before networking.
    child = os.fork()
    if child == 0:
        try:
            signal.alarm(18)
            os.chdir("/")
            os.environ.clear()
            os.setgroups([])
            os.setgid(account.pw_gid)
            os.setuid(account.pw_uid)
            # An unspecified IPv4 bind leaves source selection to the routing policy.
            matched = query("0.0.0.0")["ip"] == expected
            os._exit(0 if matched else 1)
        except BaseException:
            os._exit(2)
    return os.waitpid(child, 0)[1] == 0


def steps(uid, source, dev, gateway):
    if (type(uid) is not int or not 1000 <= uid < 60000 or not re.fullmatch(r"[A-Za-z0-9_.:-]{1,15}", dev)
            or ipaddress.ip_address(public_ip(source)).version != 4):
        raise NetworkError("只支持网卡已分配的公网 IPv4 和独立普通账户。")
    route = ["table", str(TABLE), "default"]
    if gateway:
        route += ["via", str(ipaddress.IPv4Address(gateway))]
    route += ["dev", dev, "onlink", "src", source] if gateway else ["dev", dev, "src", source]
    owner = ["uidrange", f"{uid}-{uid}"]
    # Preserve more specific routes (e.g. private subnets) before selecting the alternate default.
    return [("route", route),
            ("rule", ["priority", str(PREF), *owner, "lookup", "main", "suppress_prefixlength", "0"]),
            ("rule", ["priority", str(PREF + 1), *owner, "lookup", str(TABLE)])]


def new_state(account, source):
    dev = available().get(source)
    if not dev:
        raise NetworkError("不能应用未分配的源地址。")
    rules = json.loads(command("-4", "-j", "rule", "show"))
    if sorted(x["priority"] for x in rules) != [0, 32766, 32767]:
        raise NetworkError("检测到自定义 IPv4 策略，只支持检测，未修改现有规则。")
    routes = json.loads(command("-4", "-j", "route", "show", "table", "all"))
    if any(str(x.get("table", "main")) not in ("local", "main", "default", "253", "254", "255") for x in routes):
        raise NetworkError("检测到自定义路由表，不应用临时设置。")
    defaults = [r for r in routes if r.get("dst") == "default" and str(r.get("table", "main")) in ("main", "254")]
    if len(defaults) != 1 or defaults[0].get("dev") != dev or defaults[0].get("nexthops"):
        raise NetworkError("只支持单一默认路由所在网卡的地址。")
    return dict(uid=account.pw_uid, source=source, dev=dev, gateway=defaults[0].get("gateway"))


def undo(changes):
    for kind, args in reversed(changes):
        try:
            command("-4", kind, "del", *args, allow_missing=True)
        except Exception:
            raise NetworkError("撤回未确认，请核对网络策略。临时规则会随 VPS 重启消失。")
    STATE.unlink(missing_ok=True)


def bind_user(user, source):
    if STATE.exists():
        raise NetworkError("已有临时出口配置，请先还原再应用。")
    account = get_account(user)
    state = new_state(account, source)
    changes = steps(**state)
    if query(source)["ip"] != source:
        raise NetworkError("公网出口与源地址不同，可能存在 NAT。未修改路由。")
    with STATE.open("x", encoding="ascii") as out:
        os.fchmod(out.fileno(), 0o600)
        json.dump(state, out)
    completed = []
    try:
        for kind, args in changes:
            try:
                command("-4", kind, "add", *args)
            except subprocess.TimeoutExpired:
                # The kernel may already have processed the request.
                completed.append((kind, args))
                raise
            completed.append((kind, args))
        if not verify_as(account, source):
            raise NetworkError("普通账户的出口复查未通过。")
    except Exception:
        undo(completed)
        raise NetworkError("设置或普通账户复查失败，已撤回本次更改。")
    return {"text": f"已验证 {user} 的 IPv4 出口为 {source}，重启前有效。", "active": True}


def protected_state():
    meta = STATE.stat()
    return not STATE.is_symlink() and meta.st_uid == 0 and not meta.st_mode & 0o077


def restore():
    if not STATE.exists():
        return {"text": "当前没有 JustCode 临时出口设置。", "active": False}
    if not protected_state():
        raise NetworkError("维护状态文件异常，已停止。")
    state = json.loads(STATE.read_text(encoding="ascii"))
    undo(steps(**state))
    return {"text": "已移除本工具创建的临时 IPv4 策略。", "active": False}


def main(options):
    if not isinstance(options, dict) or set(options) != {"mode", "source", "user"}:
        raise NetworkError("未知的网络配置字段。")
    mode, source, user = options["mode"], options["source"], options["user"]
    if not isinstance(source, str) or not isinstance(user, str):
        raise NetworkError("无效的地址或账户。")
    if mode == "check" and not user:
        return inspect_path(source)
    if mode not in ("bind", "restore") or os.geteuid() != 0:
        raise NetworkError("更改临时设置需要独立管理权限。")
    import fcntl
    with open("/run/justcode-setup.lock", "a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise NetworkError("另一个维护任务正在进行。")
        signal.signal(signal.SIGHUP, signal.SIG_IGN)
        if mode == "restore" and not source and not user:
            return restore()
        if mode == "bind" and source and re.fullmatch("[a-z_][a-z0-9_-]{0,30}", user):
            return bind_user(user, source)
        raise NetworkError("请指定普通工作账户和网卡地址。")


if __name__ == "__main__":
    try:
        data = main(json.loads(base64.b64decode(sys.argv[1], validate=True)))
        print(json.dumps(dict(kind="network", **data)), flush=True)
    except Exception as exc:
        print(json.dumps(dict(kind="error", text=reason(exc))), flush=True)
        sys.exit(2)
