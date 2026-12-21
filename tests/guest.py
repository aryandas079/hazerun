"""Protocol regression checks. No real desktop apps are started."""
import hashlib
import hmac
import http.client
import importlib.util
import json
from pathlib import Path
import secrets
import threading
import time
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("helper", Path(__file__).resolve().parents[1]/"guest"/"hazerun.py")
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
helper.apps = {"org.test.app.desktop": "Test"}
helper.key = secrets.token_bytes(32)
helper.seen = {}
helper.windows = False

with helper.http.server.HTTPServer(("127.0.0.1", 0), helper.Handler) as server:
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()

    def request(action, expected, uid="", nonce=None, key=helper.key):
        nonce = nonce or secrets.token_hex(16)
        payload = json.dumps(dict(action=action, id=uid, nonce=nonce, time=int(time.time()))).encode()
        tag = hmac.digest(key, payload, "sha256").hex()
        con = http.client.HTTPConnection(*server.server_address, timeout=3)
        con.request("POST", "/apps", payload, {"X-Signature": tag})
        response = con.getresponse()
        body = response.read()
        assert response.status == expected, (response.status, body)
        con.close()
        if expected == 200:
            assert hmac.compare_digest(response.getheader("X-Signature"), hmac.digest(key, nonce.encode()+body, "sha256").hex())
            return json.loads(body)

    try:
        request("ready", 403, key=secrets.token_bytes(32))
        request("ready", 200, nonce="once")
        request("ready", 403, nonce="once")
        assert request("list", 200) == helper.apps
        with patch.object(helper.subprocess, "Popen") as launch:
            request("open", 404, "unknown")
            request("unknown", 404)
            launch.assert_not_called()
            request("open", 200, "org.test.app.desktop")
            launch.assert_called_once_with(["gtk-launch", "org.test.app.desktop"])
        print("PASS guest pairing, replay rejection, inventory and launch allowlist")
    finally:
        server.shutdown()
        thread.join()
