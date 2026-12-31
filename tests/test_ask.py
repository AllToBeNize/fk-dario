import json
import socket
import threading
import unittest

from gateway import ask

QUESTIONS = [{"question": "用哪种布局？", "header": "布局", "options": [{"label": "居中"}, {"label": "靠左"}]},
             {"question": "要哪些功能？", "header": "功能", "options": [{"label": "A"}, {"label": "B"}], "multiSelect": True}]
ANSWERS = {"用哪种布局？": "居中", "要哪些功能？": "A, 自己写的"}


class AskTests(unittest.TestCase):
    def test_decisions(self):
        good = ask.decide({"use": "t1", "answers": ANSWERS}, "t1", QUESTIONS)
        self.assertEqual(good, {"hookEventName": "PreToolUse", "permissionDecision": "allow", "updatedInput": {"questions": QUESTIONS, "answers": ANSWERS}})
        self.assertEqual(ask.decide({"use": "t1", "skip": True}, "t1", QUESTIONS)["permissionDecision"], "deny")
        for bad in (None, {}, {"use": "t2", "answers": ANSWERS}, {"use": "t1", "answers": {"用哪种布局？": "居中"}}, {"use": "t1", "answers": dict(ANSWERS, x="1")},
                    {"use": "t1", "answers": dict(ANSWERS, **{"要哪些功能？": " "})}, {"use": "t1", "answers": dict(ANSWERS, **{"要哪些功能？": 1})}):
            self.assertIsNone(ask.decide(bad, "t1", QUESTIONS))

    def test_round_trip(self):
        # A loopback socket stands in for the Linux-only abstract socket.
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            server.listen(4)
            result = []
            worker = threading.Thread(target=lambda: result.append(ask.serve(server, "t1", QUESTIONS, lambda _: True)))
            worker.start()

            def send(message):
                with socket.create_connection(server.getsockname(), 5) as client:
                    client.sendall(json.dumps(message).encode() + b"\n")
                    return ask.receive(client, 65536)

            self.assertEqual(send({"get": True}), {"use": "t1", "questions": QUESTIONS})
            self.assertEqual(send({"use": "old", "answers": ANSWERS}), {"ok": False})
            self.assertEqual(send({"use": "t1", "answers": ANSWERS}), {"ok": True})
            worker.join(5)
            self.assertEqual(result[0]["updatedInput"]["answers"], ANSWERS)

    def test_no_window_falls_back(self):
        clock = iter(range(0, 1000, 10))
        with socket.socket() as server:
            server.bind(("127.0.0.1", 0))
            server.listen(1)
            self.assertIsNone(ask.serve(server, "t1", QUESTIONS, lambda _: True, lambda: next(clock)))


if __name__ == "__main__":
    unittest.main()
