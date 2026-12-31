"""Status line for the official CLI. Prints percentages only; reads no credentials, paths or conversation text.

Keeps the last account limits in one small file of this account, so every workstation shows the same numbers."""
import json
import os
import re
import sys
import time


def percent(value):
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not 0 <= value <= 1000:
        return None
    return round(value)


def limit(value):
    # One decimal helps the client estimate how much a single conversation used.
    return None if percent(value) is None else format(round(value, 1), "g")


def tokens(window):
    used, size = window.get("total_input_tokens"), window.get("context_window_size")
    if any(isinstance(x, bool) or not isinstance(x, int) or not 0 <= x < 10**9 for x in (used, size)) or not size:
        return ""
    return " %dk/%dk" % (round(used / 1000), round(size / 1000))


def show(name, value, extra=""):
    return name + " " + ("-" if value is None else str(value) + "%") + extra


def left(reset, now):
    if isinstance(reset, bool) or not isinstance(reset, (int, float)) or not 0 < reset - now < 31 * 86400:
        return ""
    minutes = int(reset - now) // 60
    if minutes >= 1440:
        return " %dd%dh" % (minutes // 1440, minutes % 1440 // 60)
    return " %dh%dm" % (minutes // 60, minutes % 60)


def section(data, *names):
    for name in names:
        data = data.get(name) if isinstance(data, dict) else None
    return data if isinstance(data, dict) else {}


def account(data, now):
    five, week = section(data, "rate_limits", "five_hour"), section(data, "rate_limits", "seven_day")
    window = section(data, "context_window")
    cost = section(data, "cost").get("total_cost_usd")
    money = "%.2f" % cost if isinstance(cost, (int, float)) and not isinstance(cost, bool) and 0 <= cost < 1e6 else "-"
    return "  ".join((
        "\u25c8 " + show("5h", limit(five.get("used_percentage")), left(five.get("resets_at"), now)),
        show("7d", limit(week.get("used_percentage")), left(week.get("resets_at"), now)),
        show("ctx", percent(window.get("used_percentage")), tokens(window)), "$" + money))


def limits_path():
    home = os.environ.get("HOME", "")
    return os.path.join(os.path.realpath(home), ".claude", "justcode", "limits.json") if os.path.isabs(home) else None


def number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def stored(path):
    """What was kept before. Anything unexpected counts as nothing."""
    try:
        if os.path.realpath(path) != path or os.path.getsize(path) > 16384:
            return {}
        with open(path, encoding="utf-8") as source:
            data = json.load(source)
    except (OSError, ValueError):
        return {}
    if not isinstance(data, dict):
        return {}
    result = {}
    for name in ("five", "week"):
        value = data.get(name)
        if isinstance(value, list) and len(value) == 2 and percent(value[0]) is not None and (value[1] is None or number(value[1])):
            result[name] = value
    if number(data.get("at")):
        result["at"] = data["at"]
    seen = data.get("seen")
    result["seen"] = {k: v for k, v in seen.items() if number(v)} if isinstance(seen, dict) else {}
    return result


def newer(old, new, fresh):
    """One limit as [used, reset]. A conversation repeats the numbers of its own last reply, so only a new reply is certain."""
    if new is None or old is None or fresh:
        return old if new is None else new
    if new[1] is None:
        return old
    if old[1] is None or new[1] > old[1] + 600:
        return new
    return old if new[1] < old[1] - 600 else [max(old[0], new[0]), old[1]]


def keep(data, now):
    """Remembers the limits after a reply in any conversation of this account."""
    path, session = limits_path(), data.get("session_id") if isinstance(data, dict) else None
    spent = section(data, "cost").get("total_api_duration_ms")
    if path is None or not isinstance(session, str) or not re.fullmatch("[0-9a-f-]{36}", session) or not number(spent):
        return
    before = stored(path)
    seen = dict(before.get("seen", {}))
    fresh = session in seen and seen[session] != spent
    after = {}
    for name, official in (("five", "five_hour"), ("week", "seven_day")):
        part = section(data, "rate_limits", official)
        used, reset = part.get("used_percentage"), part.get("resets_at")
        new = None if percent(used) is None else [round(used, 1), reset if left(reset, now) else None]
        after[name] = newer(before.get(name), new, fresh)
    same = all(after[name] == before.get(name) for name in after)
    if same and seen.get(session) == spent:
        return
    seen.pop(session, None)
    seen[session] = spent  # The latest ones are at the end.
    has = any(section(data, "rate_limits", name) for name in ("five_hour", "seven_day"))
    after.update(at=now if has and (fresh or not same) else before.get("at", now), seen=dict(list(seen.items())[-40:]))
    os.makedirs(os.path.dirname(path), 0o700, exist_ok=True)
    temp = "%s.%d" % (path, os.getpid())
    try:
        with open(temp, "w", encoding="utf-8") as target:
            json.dump(after, target)
        os.replace(temp, path)
    finally:
        if os.path.lexists(temp):
            os.unlink(temp)


def shared(now):
    """The kept limits for the clients: [used, seconds until the reset], and how long ago they were reported."""
    path = limits_path()
    data = stored(path) if path else {}
    result = {name: [data[name][0], None if data[name][1] is None else int(data[name][1] - now)] for name in ("five", "week") if name in data}
    return dict(result, age=max(0, int(now - data.get("at", now)))) if result else None


def choice(data):
    """Model and effort in use. The model comes last because its name may contain spaces."""
    effort, model = section(data, "effort").get("level"), section(data, "model").get("display_name")
    text = "  effort " + effort if effort in ("low", "medium", "high", "xhigh", "max") else ""
    return text + ("  model " + model if isinstance(model, str) and re.fullmatch(r"[A-Za-z0-9][\w.()-]*( [\w.()-]+)*", model, re.A) and len(model) <= 40 else "")


def ticks(line):
    values = [int(x) for x in line.split()[1:9]]
    return sum(values), values[3] + values[4]


def processor():
    def read():
        with open("/proc/stat", encoding="ascii") as source:
            return ticks(source.readline())
    total, idle = read()
    time.sleep(.2)
    total2, idle2 = read()
    return percent(100 * (1 - (idle2 - idle) / (total2 - total))) if total2 > total else None


def memory():
    with open("/proc/meminfo", encoding="ascii") as source:
        values = dict(line.split(":", 1) for line in source)
    total, free = (int(values[key].split()[0]) for key in ("MemTotal", "MemAvailable"))
    return percent(100 * (total - free) / total)


def disk():
    info = os.statvfs("/")
    used = info.f_blocks - info.f_bfree
    return percent(100 * used / (used + info.f_bavail))


def attempt(function):
    try:
        return function()
    except Exception:
        return None


def main():
    data = attempt(lambda: json.loads(sys.stdin.buffer.read(262144)))
    sys.stdout.reconfigure(encoding="utf-8")
    print(account(data, time.time()))
    attempt(lambda: keep(data, time.time()))
    print("  ".join(("\u25c8 " + show("cpu", attempt(processor)), show("mem", attempt(memory)), show("disk", attempt(disk)))) + choice(data))


if __name__ == "__main__":
    main()
