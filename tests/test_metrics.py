"""Synthetic /proc snapshots, no host statistics or network access."""
from io import BytesIO, StringIO
from pathlib import Path
from types import SimpleNamespace
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maintenance"))
import metrics


class MetricsTests(unittest.TestCase):
    def test_counters_skip_guest_and_use_available_memory(self):
        stats = StringIO("cpu  25 5 12 100 20 4 3 1 20 2\ncpu0 1 2 3 4 5 6 7 8\n")
        memory = StringIO("MemFree: 1 kB\nMemTotal: 4000 kB\nMemAvailable: 1600 kB\n")
        disk = SimpleNamespace(total=10240, used=4096, free=5120)
        with patch("builtins.open", side_effect=[stats, memory]) as source, \
                patch("shutil.disk_usage", return_value=disk) as usage:
            self.assertEqual(metrics.snapshot(), (170, 120, 4000, 1600, 10, 4))
            usage.assert_called_once_with("/")
            self.assertEqual([call.args[0] for call in source.call_args_list], ["/proc/stat", "/proc/meminfo"])

    def test_disk_unavailable_keeps_cpu_and_ram(self):
        stats = StringIO("cpu 1 1 2 2 3 3 4 4\n")
        memory = StringIO("MemTotal: 4000 kB\nMemAvailable: 1600 kB\n")
        with patch("builtins.open", side_effect=[stats, memory]), patch("shutil.disk_usage", side_effect=OSError):
            self.assertEqual(metrics.snapshot(), (20, 5, 4000, 1600, 0, 0))

    def test_missing_data_not_reported_as_zero(self):
        with patch("builtins.open", return_value=StringIO("cpu0 1 1 2 2 3 3 4 4\n")):
            with self.assertRaises(ValueError):
                metrics.snapshot()
        with patch("builtins.open", side_effect=[StringIO("cpu 1 1 2 2 3 3 4 4\n"), StringIO("MemFree: 4 kB\n")]):
            with self.assertRaises(KeyError):
                metrics.snapshot()

    def test_only_fixed_requests_and_stop_on_eof_or_unknown_operation(self):
        for payload in (b"?\n", b"?\nwrite\n?\n", b"?\nother\n"):
            output = StringIO()
            with patch.object(metrics, "snapshot", return_value=(8, 2, 4, 3, 10, 9)):
                metrics.serve(BytesIO(payload), output)
            self.assertEqual(output.getvalue(), "8 2 4 3 10 9\n" * 2)
