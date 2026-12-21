"""Start separate .NET processes against disposable SQLite fixtures only."""
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile

binary = Path(os.getenv("CHECKS_DLL", "tests/HazeRun.Checks/bin/Release/net8.0/HazeRun.Checks.dll")).resolve()


def check(folder, expected):
    result = subprocess.run(["dotnet", str(binary), "recovery", str(folder)], check=True,
                            capture_output=True, text=True, timeout=25)
    assert result.stdout.strip() == expected, result.stdout


with tempfile.TemporaryDirectory() as directory:
    folder = Path(directory).resolve()
    db = sqlite3.connect(folder / "library.db")
    try:
        db.execute("PRAGMA journal_mode=WAL")
        db.execute("CREATE TABLE items(kind TEXT, id TEXT, data TEXT NOT NULL, PRIMARY KEY(kind,id))")
        db.execute("PRAGMA user_version=1")
        vm = dict(Id='test-vm', Name='Example', Folder=str(folder), Iso=str(folder/'original.iso'),
                  Resources=dict(Ram=512, Cores=1, Disk=2))
        pin = dict(Id='guest.desktop', Name='Guest', Target='VM:test-vm', Source='Guest')
        db.executemany("INSERT INTO items VALUES(?,?,?)", [
            ('settings', 'theme', '"Dark"'), ('vm', 'test-vm', json.dumps(vm)), ('vm', 'malformed', '{'),
            ('pin', 'pin', json.dumps(pin))])
        db.commit()
        db.execute("BEGIN IMMEDIATE")
        check(folder, "Locked")
        db.rollback()
        assert db.execute("PRAGMA user_version").fetchone()[0] == 1
        check(folder, "Migrated")
        check(folder, "Migrated")
        assert db.execute("PRAGMA user_version").fetchone()[0] == 2
        assert db.execute("SELECT data FROM items WHERE id='malformed'").fetchone()[0] == '{'
        assert json.loads(db.execute("SELECT data FROM items WHERE id='test-vm'").fetchone()[0]) == vm
        backup = next((folder/'Backups').glob('*/library.db'))
        assert (backup.parent/'disks.json').exists()
        restore = folder/'restored'
        restore.mkdir()
        (restore/'library.db').write_bytes(backup.read_bytes())
        check(restore, "Migrated")
        db.execute("PRAGMA user_version=99")
        check(folder, "Newer")
        assert db.execute("PRAGMA user_version").fetchone()[0] == 99
    finally:
        db.close()
print("PASS locked WAL, repeated v1 migration, malformed row retention, restore, unsupported schema")
