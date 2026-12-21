"""Windows end-to-end TLS and DPAPI with a fake desktop."""
from pathlib import Path
import importlib.util
import os
import socket
import sqlite3
import subprocess
import tempfile
from unittest.mock import patch

binary = Path(os.getenv('CHECKS_DLL', 'tests/HazeRun.Checks/bin/Release/net8.0/HazeRun.Checks.dll')).resolve()
spec = importlib.util.spec_from_file_location('helper', Path('guest/hazerun.py'))
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
with tempfile.TemporaryDirectory() as folder:
    ctx, fingerprint = helper.context(Path(folder))
    with socket.socket() as reservation:
        reservation.bind(('127.0.0.1', 0))
        port = reservation.getsockname()[1]
    client = subprocess.Popen(['dotnet', str(binary), 'tls', str(port), fingerprint],
                              stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
    try:
        key = bytes.fromhex(client.stdout.readline().strip())
        assert len(key) == 32
        with helper.socketserver.TCPServer(('127.0.0.1', port), helper.Handler) as server:
            server.context, server.key = ctx, key
            server.timeout = 8
            server.database = sqlite3.connect(':memory:')
            client.stdin.write('ready\n')
            client.stdin.flush()
            with patch.object(helper, 'inventory', return_value={'test.desktop': 'Test'}), patch.object(helper.subprocess, 'Popen') as launch:
                for i in range(4):
                    server.handle_request()
                assert client.wait(timeout=12) == 0
                launch.assert_called_once()
            server.database.close()
            print(client.stdout.read().strip())
    finally:
        if client.poll() is None:
            client.kill()
        client.wait()
