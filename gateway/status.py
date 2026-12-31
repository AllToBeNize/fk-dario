"""Status line for the official CLI. Prints percentages only; reads no credentials, paths or conversation text."""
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
    print("  ".join(("\u25c8 " + show("cpu", attempt(processor)), show("mem", attempt(memory)), show("disk", attempt(disk)))) + choice(data))


if __name__ == "__main__":
    main()
