"""Opt-in HazeRun guest helper. Run only in a signed-in graphical session."""
import configparser
import getpass
import hashlib
import hmac
import json
import os
import pathlib
import re
import shutil
import socketserver
import sqlite3
import subprocess
import time

windows = os.name == 'nt'


def inventory():
    if windows:
        command = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress -InputObject @(Get-StartApps | Select-Object Name,AppID)"
        raw = subprocess.check_output(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command', command], timeout=20)
        return {x['AppID']: x['Name'] for x in json.loads(raw)}
    apps, seen = {}, set()
    desktop = set(os.getenv('XDG_CURRENT_DESKTOP', '').split(':'))
    roots = [os.getenv('XDG_DATA_HOME', str(pathlib.Path.home()/'.local/share')),
             *os.getenv('XDG_DATA_DIRS', '/usr/local/share:/usr/share').split(':')]
    for root in roots:
        if not os.path.isabs(root):
            continue
        for path in (pathlib.Path(root)/'applications').glob('*.desktop'):
            if path.name in seen or not re.fullmatch(r'[\w][\w.-]*\.desktop', path.name):
                continue
            seen.add(path.name)
            cfg = configparser.ConfigParser(interpolation=None, strict=False)
            try:
                cfg.read(path, encoding='utf-8')
                entry = cfg['Desktop Entry']
                if entry.get('Type') != 'Application' or not entry.get('Exec'):
                    continue
                if entry.getboolean('Hidden', False) or entry.getboolean('NoDisplay', False):
                    continue
                if entry.get('TryExec') and not shutil.which(entry['TryExec']):
                    continue
                if entry.get('OnlyShowIn') and not desktop.intersection(entry['OnlyShowIn'].strip(';').split(';')):
                    continue
                if entry.get('NotShowIn') and desktop.intersection(entry['NotShowIn'].strip(';').split(';')):
                    continue
                apps[path.name] = entry['Name']
            except (KeyError, ValueError, configparser.Error, OSError):
                continue
    return apps


def dispatch(key, database, envelope):
    tag, body = envelope.rstrip(b'\n').split(b' ', 1)
    if not hmac.compare_digest(hmac.digest(key, body, 'sha256'), bytes.fromhex(tag.decode())):
        raise ValueError('identity')
    msg = json.loads(body)
    now = int(time.time())
    nonce, op = msg['nonce'], msg['operation']
    if not all(re.fullmatch('[a-f0-9]{32}', x) for x in (nonce, op)) or abs(now - int(msg['time'])) > 60:
        raise ValueError('expired')
    if msg['action'] not in ('ready', 'list', 'open'):
        raise ValueError('unsupported')
    with database:
        database.execute("CREATE TABLE IF NOT EXISTS seen(id TEXT PRIMARY KEY, expires INTEGER)")
        database.execute("DELETE FROM seen WHERE expires < ?", (now,))
        database.execute("INSERT INTO seen VALUES(?,?)", (nonce, now + 125))
    result = {}
    if msg['action'] == 'list':
        result = inventory()
    if msg['action'] == 'open':
        code = msg['id']
        if code not in inventory():
            raise ValueError('removed')
        # Commit before activation. After a crash, prefer manual verification to a duplicate.
        with database:
            inserted = database.execute("INSERT OR IGNORE INTO seen VALUES(?,?)", ('open:' + op, now + 86400)).rowcount
        if inserted:
            subprocess.Popen(["explorer.exe", "shell:AppsFolder\\" + code] if windows else ["gtk-launch", code])
        result = {'status': 'accepted' if inserted else 'already requested'}
    payload = json.dumps(result).encode()
    signature = hmac.digest(key, nonce.encode() + payload, 'sha256').hex().encode()
    return signature + b' ' + payload + b'\n'


class Handler(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.settimeout(8)
        try:
            with self.server.context.wrap_socket(self.request, server_side=True) as channel:
                with channel.makefile('rb') as stream:
                    envelope = stream.readline(4097)
                    if len(envelope) <= 4096 and envelope.endswith(b'\n'):
                        channel.sendall(dispatch(self.server.key, self.server.database, envelope))
        except (KeyError, TypeError, ValueError, OSError, sqlite3.Error, subprocess.SubprocessError):
            return


def context(folder):
    import ssl
    cert, private = folder/'helper.pem', folder/'private.pem'
    if cert.exists() != private.exists():
        raise FileNotFoundError("Helper certificate and private key must both exist or both be removed before regenerating.")
    if not cert.exists() and not private.exists():
        openssl = shutil.which('openssl')
        if not openssl:
            raise FileNotFoundError("Install OpenSSL and ensure openssl is on PATH to initialize the guest helper.")
        subprocess.run([openssl, 'req', '-new', '-x509', '-newkey', 'rsa:3072', '-nodes',
                        '-days', '365', '-subj', '/CN=HazeRun', '-keyout', str(private), '-out', str(cert)], check=True)
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    ctx.load_cert_chain(cert, private)
    fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(cert.read_text())).hexdigest()
    return ctx, fingerprint


if __name__ == "__main__":
    if not windows and not (os.getenv('DISPLAY') or os.getenv('WAYLAND_DISPLAY')):
        raise SystemExit("Sign in to a graphical desktop first.")
    import ssl
    os.umask(0o077)
    folder = pathlib.Path.home()/'.hazerun'
    folder.mkdir(mode=0o700, exist_ok=True)
    tls, fingerprint = context(folder)
    print("Verify this certificate SHA-256 in HazeRun:", fingerprint)
    key = bytes.fromhex(getpass.getpass("Pairing key from HazeRun: ").strip())
    if len(key) != 32:
        raise ValueError("Need 32 bytes")
    with socketserver.TCPServer(('10.0.2.15', 19967), Handler) as server:
        server.context, server.key = tls, key
        server.database = sqlite3.connect(folder/'requests.db')
        print("Listening on the guest NAT interface. Press Ctrl+C to disconnect.")
        try:
            server.serve_forever()
        finally:
            server.database.close()
