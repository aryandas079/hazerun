"""Protocol tests with disposable replay state and mocked desktop activation."""
import hmac
import importlib.util
import json
from pathlib import Path
import secrets
import sqlite3
import tempfile
import time
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("helper", Path(__file__).resolve().parents[1]/"guest"/"hazerun.py")
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
key = secrets.token_bytes(32)
helper.windows = False


def request(action, uid="", nonce=None, op=None, secret=key, age=0):
    nonce = nonce or secrets.token_hex(16)
    body = json.dumps(dict(action=action, id=uid, operation=op or secrets.token_hex(16),
                           nonce=nonce, time=int(time.time()) - age)).encode()
    tag = hmac.digest(secret, body, 'sha256').hex().encode()
    result = helper.dispatch(key, database, tag + b' ' + body)
    signature, data = result.rstrip().split(b' ', 1)
    assert hmac.compare_digest(signature.decode(), hmac.digest(key, nonce.encode()+data, 'sha256').hex())
    return json.loads(data)


def reject(error, *args, **kwargs):
    try:
        request(*args, **kwargs)
    except error:
        return
    raise AssertionError("accepted invalid request")


with tempfile.TemporaryDirectory() as folder, patch.dict(helper.os.environ, {'XDG_DATA_HOME': folder, 'XDG_DATA_DIRS': folder}):
    database = sqlite3.connect(Path(folder)/'requests.db')
    uid, nonce, op = 'demo.desktop', secrets.token_hex(16), secrets.token_hex(16)
    reject(ValueError, "ready", secret=secrets.token_bytes(32))
    reject(ValueError, "ready", age=120)
    reject(ValueError, "execute")
    request("ready", nonce=nonce)
    assert request("list") == {}
    entry = Path(folder)/'applications'/uid
    entry.parent.mkdir()
    entry.write_text("[Desktop Entry]\nType=Application\nName=Example\nExec=example\n")
    assert request("list") == {uid: 'Example'}
    with patch.object(helper.subprocess, "Popen") as launch:
        assert request("open", uid, op=op)['status'] == 'accepted'
        database.close()
        database = sqlite3.connect(Path(folder)/'requests.db')
        reject(sqlite3.IntegrityError, "ready", nonce=nonce)
        assert request("open", uid, op=op)['status'] == 'already requested'
        entry.write_text(entry.read_text() + 'Hidden=true\n')
        reject(ValueError, "open", uid)
        entry.unlink()
        assert request('list') == {}
        launch.assert_called_once_with(["gtk-launch", uid])
    database.close()
print("PASS identity, freshness, restart replay, duplicate delivery, live inventory and launch allowlist")
