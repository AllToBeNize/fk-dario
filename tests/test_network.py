"""No external connections or privileged commands. All addresses are test fixtures."""
import json
import os
from pathlib import Path
import socket
import ssl
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "maintenance"))
import network as n
import provision


LOCAL = "192.0.2.11"
ACCOUNT = SimpleNamespace(pw_uid=1100)


class NetworkTests(unittest.TestCase):
    def test_ssh_server_endpoint_only(self):
        with patch.dict(os.environ, SSH_CONNECTION="192.0.2.24 45678 192.0.2.11 22"):
            self.assertEqual({"ip": LOCAL, "port": 22}, provision.ingress())
        with patch.dict(os.environ, SSH_CONNECTION="invalid"):
            self.assertEqual({}, provision.ingress())

    def test_reputation(self):
        with patch.object(n.http.client, "HTTPSConnection") as connect:
            reply = connect.return_value.getresponse.return_value
            reply.status = 200
            reply.read.return_value = json.dumps(dict(ip="2001:4860:4860::8888", risk=dict(
                risk_score=0, is_datacenter=True, is_mobile="no", other="untrusted"))).encode()
            self.assertEqual(n.query(""), {"ip":"2001:4860:4860::8888", "score":0, "markers":{"is_datacenter":True}})
            self.assertEqual(connect.call_args.args[0], "api.ipquery.io")
            self.assertEqual(connect.return_value.request.call_args.args, ("GET", "/?format=json"))
            reply.read.return_value = b'{"ip":"2001:4860:4860::8888","risk":{"risk_score":false}}'
            self.assertIsNone(n.query("")["score"])
            reply.status = 429
            self.assertRaisesRegex(n.NetworkError, "429", n.query, "")

    def test_unknown_egress_never_becomes_good_score(self):
        with patch.object(n, "query", side_effect=TimeoutError), patch.object(n, "tls", return_value={"ok":True}) as tls:
            result = n.main(dict(source="", mode="check", user=""))
        self.assertNotIn("score", result)
        self.assertIn("超时", result["error"])
        self.assertEqual({c.args[0] for c in tls.call_args_list}, set(n.HOSTS))

    def test_tls_does_not_submit_a_request(self):
        with patch.object(n.socket, "create_connection") as connect, patch.object(n.ssl, "create_default_context") as context:
            secure = context.return_value.wrap_socket.return_value.__enter__.return_value
            secure.getsockname.return_value = (LOCAL, 1234)
            self.assertTrue(n.tls(n.HOSTS[0], LOCAL)["ok"])
            self.assertEqual(connect.call_args.kwargs["source_address"], (LOCAL, 0))
            secure.sendall.assert_not_called()
            secure.send.assert_not_called()
            for exc, label in [(ssl.SSLCertVerificationError(), "证书"), (socket.gaierror(), "DNS"), (TimeoutError(), "超时")]:
                connect.side_effect = exc
                self.assertIn(label, n.tls(n.HOSTS[0], "")["error"])

    def test_unassigned_or_offline(self):
        with patch.object(n, "available", return_value={}), patch.object(n, "query") as query:
            self.assertRaises(n.NetworkError, n.inspect_path, LOCAL)
            self.assertRaises(n.NetworkError, n.new_state, ACCOUNT, LOCAL)
            query.assert_not_called()
        self.assertRaises(n.NetworkError, n.main, dict(mode="check", user="", source="", target="invalid"))
        for value in (LOCAL, "127.0.0.1", "0.0.0.0", "::1", "224.0.0.1"):
            self.assertRaises(ValueError, n.public_ip, value)

    def test_interface_list(self):
        interfaces = [dict(ifname="eth0", addr_info=[
            dict(scope="global", local=LOCAL), dict(scope="link", local="fe80::1"),
            dict(scope="global", local="192.0.2.12", tentative=True)])]
        with patch.object(n, "command", return_value=json.dumps(interfaces)):
            self.assertEqual(n.available(), {LOCAL:"eth0"})


class RouteTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.mock(n, "STATE", Path(folder.name) / "state")
        self.mock(n.os, "fchmod", create=True)
        self.mock(n, "get_account", return_value=ACCOUNT)
        self.mock(n, "public_ip", side_effect=str)  # permit reserved TEST-NET addresses only in the simulation
        self.mock(n, "available", return_value={LOCAL:"eth0"})
        self.query = self.mock(n, "query", return_value={"ip":LOCAL})
        self.verify = self.mock(n, "verify_as", return_value=True)
        self.rules = [{"priority": i} for i in (0,32766,32767)]
        self.routes = [dict(dst="default", dev="eth0", gateway="192.0.2.1")]
        self.writes = []
        self.fail_op = None
        self.mock(n, "command", side_effect=self.ip)

    def mock(self, *args, **kwargs):
        ctx = patch.object(*args, **kwargs)
        self.addCleanup(ctx.stop)
        return ctx.start()

    def ip(self, *args, **kw):
        if args[:2] == ("-4","-j"):
            return json.dumps(self.rules if args[2] == "rule" else self.routes)
        if self.fail_op == (args[1], args[2]):
            raise n.NetworkError("fixture")
        self.writes.append(args)

    def test_apply_verify_and_restore_own_changes(self):
        self.assertTrue(n.bind_user("justcode", LOCAL)["active"])
        self.verify.assert_called_once_with(ACCOUNT, LOCAL)
        self.assertTrue(n.STATE.is_file())
        self.assertRaises(n.NetworkError, n.bind_user, "justcode", LOCAL)
        self.assertEqual(len(self.writes), 3)
        self.assertEqual(self.writes[0][3:5], ("table",str(n.TABLE)))
        self.assertTrue(all("1100-1100" in row for row in self.writes[1:]))
        self.mock(n, "protected_state", return_value=True)
        self.assertFalse(n.restore()["active"])
        self.assert_undone()
        self.assertFalse(n.restore()["active"])

    def assert_undone(self):
        adds = [row[:2]+row[3:] for row in self.writes if row[2] == "add"]
        dels = [row[:2]+row[3:] for row in self.writes if row[2] == "del"]
        self.assertTrue(adds)
        self.assertEqual(adds, list(reversed(dels)))
        self.assertFalse(n.STATE.exists())

    def test_no_change_if_nat_or_custom_routes(self):
        self.query.return_value = {"ip":"192.0.2.99"}
        self.assertRaisesRegex(n.NetworkError, "NAT", n.bind_user, "justcode", LOCAL)
        self.query.return_value = {"ip":LOCAL}
        self.routes.append(dict(dst="default", dev="eth1"))
        self.assertRaises(n.NetworkError, n.bind_user, "justcode", LOCAL)
        self.rules.append({"priority":100})
        self.assertRaises(n.NetworkError, n.bind_user, "justcode", LOCAL)
        self.assertFalse(self.writes)

    def test_verify_mismatch_rolls_back(self):
        self.verify.return_value = False
        self.assertRaisesRegex(n.NetworkError, "已撤回", n.bind_user, "justcode", LOCAL)
        self.assert_undone()

    def test_partial_apply_rolls_back(self):
        self.fail_op = ("rule", "add")
        self.assertRaisesRegex(n.NetworkError, "已撤回", n.bind_user, "justcode", LOCAL)
        self.assert_undone()

    def test_rollback_failure_retains_recovery_record(self):
        self.fail_op = ("rule", "del")
        self.verify.return_value = False
        self.assertRaisesRegex(n.NetworkError, "未确认", n.bind_user, "justcode", LOCAL)
        self.assertTrue(n.STATE.exists())


if __name__ == "__main__":
    unittest.main()
