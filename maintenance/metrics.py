"""Read-only aggregate counters for an authenticated maintenance connection."""
import shutil
import sys


def snapshot():
    with open("/proc/stat", encoding="ascii") as source:
        row = source.readline().split()
    if row[0] != "cpu" or len(row) < 9:
        raise ValueError()
    # guest and guest_nice are already included in user and nice.
    counters = [int(value) for value in row[1:9]]
    with open("/proc/meminfo", encoding="ascii") as source:
        memory = {line.split(":")[0]: int(line.split()[1]) for line in source
                  if line.startswith(("MemTotal:", "MemAvailable:"))}
    total, available = memory["MemTotal"], memory["MemAvailable"]
    try:
        disk = shutil.disk_usage("/")
        disk_total, disk_used = disk.total // 1024, disk.used // 1024
    except OSError:
        # Zero capacity means unavailable, without losing CPU or RAM samples.
        disk_total = disk_used = 0
    return sum(counters), counters[3] + counters[4], total, available, disk_total, disk_used


def serve(reader, writer):
    print(*snapshot(), file=writer, flush=True)
    while reader.readline(3) == b"?\n":
        print(*snapshot(), file=writer, flush=True)


if __name__ == "__main__":
    try:
        serve(sys.stdin.buffer, sys.stdout)
    except (OSError, ValueError, KeyError, IndexError):
        sys.exit(1)
