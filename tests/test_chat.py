import json
import tempfile
import unittest
from pathlib import Path

from gateway import chat

SESSION = "00000000-0000-4000-8000-000000000001"


def entry(number, kind, content, parent=None, **extra):
    return dict(type=kind, uuid=str(number), parentUuid=None if parent is None else str(parent), timestamp="2026-01-01T00:00:00Z",
                message={"role": kind, "content": content}, **extra)


class ChatTests(unittest.TestCase):
    def kinds(self, *entries):
        reader = chat.Reader()
        return [(x["k"], x.get("t")) for item in entries for x in reader.feed(json.dumps(item))]

    def test_messages_tools_and_results(self):
        reader = chat.Reader()
        out = []
        for item in (entry(1, "user", "改一下"),
                     entry(2, "assistant", [{"type": "thinking", "thinking": "hidden"}, {"type": "text", "text": "好"}], 1),
                     entry(3, "assistant", [{"type": "tool_use", "id": "t1", "name": "edit", "input": {"text": "x" * 30000}}], 2),
                     entry(4, "user", [{"type": "tool_result", "tool_use_id": "t1", "is_error": True, "content": [{"type": "text", "text": "failed"}]}], 3)):
            out += reader.feed(json.dumps(item))
        self.assertEqual([x["k"] for x in out], ["user", "text", "tool", "result"])
        self.assertLess(len(out[2]["input"]["text"]), 20002)
        self.assertEqual((out[3]["tool"], out[3]["error"], out[3]["t"]), ("t1", True, "failed"))
        self.assertNotIn("hidden", json.dumps(out))

    def test_internal_entries_are_left_out(self):
        self.assertEqual(self.kinds(
            entry(1, "user", "meta", isMeta=True), entry(2, "user", "side", isSidechain=True), entry(3, "user", "summary", isCompactSummary=True),
            entry(4, "user", "<local-command-stdout>x</local-command-stdout>"),
            entry(5, "user", "<command-name>/compact</command-name><command-args></command-args>"),
            entry(6, "user", "问题<system-reminder>secret</system-reminder>"), entry(7, "user", "[Request interrupted by user]"),
            {"type": "system", "subtype": "compact_boundary", "uuid": "8"}, {"type": "future", "uuid": "9"}, [1], 5),
            [("user", "/compact"), ("user", "问题"), ("note", "stopped"), ("note", "compact")])

    def test_queued_message(self):
        item = {"type": "attachment", "uuid": "1", "attachment": {"type": "queued_command", "prompt": "补充"}}
        self.assertEqual(self.kinds(item), [("user", "补充")])
        item["attachment"]["commandMode"] = "task-notification"
        self.assertEqual(self.kinds(item), [])

    def test_rewind_withdraws_the_old_branch(self):
        base = [entry(1, "user", "一"), entry(2, "assistant", [{"type": "text", "text": "答一"}], 1),
                entry(3, "user", "二", 2), entry(4, "assistant", [{"type": "text", "text": "答二"}], 3)]
        self.assertEqual([k for k, _ in self.kinds(*base, entry(5, "user", "改问", 2))], ["user", "text", "user", "text", "cut", "user"])
        self.assertNotIn("cut", [k for k, _ in self.kinds(*base, entry(5, "user", "三", 4))])

    def test_follow_waits_and_reads_whole_lines(self):
        with tempfile.TemporaryDirectory() as home:
            folder = Path(home, ".claude", "projects", "-home-x")
            folder.mkdir(parents=True)
            path = folder / (SESSION + ".jsonl")
            first, second = json.dumps(entry(1, "user", "一")).encode(), json.dumps(entry(2, "user", "二", 1)).encode()
            steps = iter([lambda: path.write_bytes(first + b"\n" + second[:20]), lambda: path.open("ab").write(second[20:] + b"\n"), lambda: None])
            out = []

            def ended(_):
                step = next(steps, None)
                if step is None:
                    return True
                step()
                return False

            # Only this account's own regular files count; Windows has no owner check.
            chat.follow(home, SESSION, out.append, ended)
            self.assertEqual([(x["k"], x.get("t")) for x in out], [("live", None), ("user", "一"), ("live", None), ("user", "二")])
            self.assertIsNone(chat.locate(home, SESSION.replace("1", "2")))


class ExtraTests(unittest.TestCase):
    def test_questions_are_reported_once(self):
        with tempfile.TemporaryDirectory() as home:
            folder = Path(home, ".claude", "projects", "-home-x")
            folder.mkdir(parents=True)
            (folder / (SESSION + ".jsonl")).write_text("", encoding="utf-8")
            waiting = {"use": "t1", "questions": [{"question": "?"}]}
            states, turns, out = iter([None, waiting, waiting, None, None]), iter([False] * 5 + [True]), []
            chat.follow(home, SESSION, out.append, lambda _: next(turns), lambda *_: next(states))
            self.assertEqual([x["k"] for x in out], ["live", "ask", "asked"])
            self.assertEqual(out[1]["questions"], waiting["questions"])

    def test_picture_comes_from_the_viewed_image_only(self):
        wanted = "img-0123456789abcdef"
        with tempfile.TemporaryDirectory() as home:
            folder = Path(home, ".claude", "projects", "-home-x")
            folder.mkdir(parents=True)
            use = {"type": "tool_use", "id": "t9", "name": "mcp__justcode__view_image", "input": {"id": wanted}}
            image = {"type": "image", "source": {"type": "base64", "media_type": "image/png", "data": "QUJD"}}
            rows = [entry(1, "user", "看 " + wanted), entry(2, "assistant", [use], 1),
                    entry(3, "user", [{"type": "tool_result", "tool_use_id": "other", "content": [image]}], 2),
                    entry(4, "user", [{"type": "tool_result", "tool_use_id": "t9", "content": [image]}], 3)]
            path = folder / (SESSION + ".jsonl")
            path.write_text("".join(json.dumps(x) + "\n" for x in rows), encoding="utf-8")
            self.assertEqual(chat.picture(home, SESSION, wanted), "QUJD")
            self.assertIsNone(chat.picture(home, SESSION, "img-0000000000000000"))
            path.write_text("".join(json.dumps(x) + "\n" for x in rows[:3]), encoding="utf-8")
            self.assertIsNone(chat.picture(home, SESSION, wanted))

    def test_load_survives_missing_values(self):
        out, waits = [], []
        chat.load(out.append, lambda wait: waits.append(wait) or len(waits) == 2)
        self.assertEqual([set(x) for x in out], [{"k", "v", "cpu", "memory", "disk", "size", "running", "limits"}] * 2)
        self.assertEqual(set(out[0]["size"]), {"cores", "model", "memory", "disk"})
        self.assertGreater(out[0]["size"]["cores"], 0)


if __name__ == "__main__":
    unittest.main()
