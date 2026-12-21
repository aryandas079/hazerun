"""Opt-in desktop helper. Run manually in the VM's signed-in GUI session."""
import configparser, getpass, hashlib, hmac, http.server, json, os, pathlib, secrets, subprocess, time

windows = os.name == 'nt'
def inventory():
    if windows:
        command = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress -InputObject @(Get-StartApps | Select-Object Name,AppID)"
        raw = subprocess.check_output(['powershell.exe','-NoProfile','-NonInteractive','-Command',command],timeout=20)
        return {x['AppID']:x['Name'] for x in json.loads(raw)}
    apps = {}
    for path in pathlib.Path('/usr/share/applications').glob('*.desktop'):
        cfg = configparser.ConfigParser(interpolation=None, strict=False)
        try:
            cfg.read(path,encoding='utf-8')
            entry = cfg['Desktop Entry']
            if entry.get('Type')=='Application' and not entry.getboolean('NoDisplay',False) and not path.name.startswith('-'):
                apps[path.name] = entry['Name']
        except (KeyError, ValueError, configparser.Error):
            continue
    return apps

class Handler(http.server.BaseHTTPRequestHandler):
    def log_message(self,*args): pass
    def do_POST(self):
        try:
            n=int(self.headers.get("Content-Length","0"))
            if self.path!='/apps' or not 0<n<=4096: return self.send_error(400)
            body=self.rfile.read(n)
            sig=hmac.digest(key,body,"sha256")
            if not hmac.compare_digest(sig,bytes.fromhex(self.headers.get('X-Signature',''))): return self.send_error(403)
            msg=json.loads(body)
            now=time.time()
            nonce=msg["nonce"]
            for ident,until in list(seen.items()):
                if until<now: del seen[ident]
            if abs(now-msg['time'])>60 or nonce in seen: return self.send_error(403)
            seen[nonce]=now+125
            result={}
            if msg["action"]=="list": result=apps
            elif msg["action"]=="open" and msg["id"] in apps:
                code=msg["id"]
                subprocess.Popen(["explorer.exe","shell:AppsFolder\\"+code] if windows else ["gtk-launch",code])
            elif msg["action"]!="ready": return self.send_error(404)
            payload=json.dumps(result).encode()
            self.send_response(200)
            self.send_header("Content-Length",str(len(payload)))
            self.send_header("X-Signature",hmac.digest(key,nonce.encode()+payload,"sha256").hex())
            self.end_headers()
            self.wfile.write(payload)
        except (KeyError, TypeError, ValueError, OSError):
            self.send_error(400)

if __name__=="__main__":
    key=bytes.fromhex(getpass.getpass("Pairing key from HazeRun: ").strip())
    if len(key)!=32: raise ValueError("Need 32 bytes")
    apps=inventory()
    seen={}
    print("Ready with",len(apps),"apps. Press Ctrl+C to disconnect.")
    class Server(http.server.HTTPServer):
        def get_request(self):
            sock,address=super().get_request()
            sock.settimeout(5)
            return sock,address
    Server(('0.0.0.0',19967),Handler).serve_forever()
