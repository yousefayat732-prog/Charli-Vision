"""Exercise the actual Python native libraries in the installed candidate.

This is a functional regression check, not a vulnerability clearance.
"""
import contextlib
import sqlite3
import ssl
import tempfile
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


def main():
    context = ssl.create_default_context()
    if not context.check_hostname or context.verify_mode != ssl.CERT_REQUIRED:
        raise RuntimeError("TLS certificate verification disabled")
    with urllib.request.urlopen("https://pypi.org/simple/", context=context, timeout=30) as response:
        if response.status != 200 or not response.read(64):
            raise RuntimeError("TLS smoke failed")
    with tempfile.TemporaryDirectory() as directory:
        path = Path(directory) / "database.sqlite"
        backup = Path(directory) / "backup.sqlite"
        with contextlib.closing(sqlite3.connect(path)) as db:
            if db.execute("PRAGMA journal_mode=WAL").fetchone()[0] != "wal":
                raise RuntimeError("WAL unavailable")
            db.execute("CREATE TABLE sample (id INTEGER PRIMARY KEY, value TEXT)")
            db.commit()
        def write(index):
            with contextlib.closing(sqlite3.connect(path, timeout=10)) as db:
                db.execute("INSERT INTO sample VALUES (?, ?)", (index, "verified"))
                db.commit()
                return db.execute("SELECT value FROM sample WHERE id=?", (index,)).fetchone()[0]
        with ThreadPoolExecutor(max_workers=4) as pool:
            if list(pool.map(write, range(20))) != ["verified"] * 20:
                raise RuntimeError("Concurrent access failed")
        with contextlib.closing(sqlite3.connect(path)) as db, contextlib.closing(sqlite3.connect(backup)) as copy:
            db.execute("ALTER TABLE sample ADD COLUMN version INTEGER DEFAULT 1")
            db.commit()
            if db.execute("PRAGMA integrity_check").fetchone() != ("ok",):
                raise RuntimeError("DB integrity failed")
            db.backup(copy)
        with contextlib.closing(sqlite3.connect(backup)) as db:
            if db.execute("PRAGMA integrity_check").fetchone() != ("ok",):
                raise RuntimeError("Backup integrity failed")
            if db.execute("SELECT count(*),sum(version) FROM sample").fetchone() != (20, 20):
                raise RuntimeError("Backup or migration failed")
    print("NATIVE_FUNCTIONAL_SMOKE_PASS", sqlite3.sqlite_version, ssl.OPENSSL_VERSION)
    print("Not a security clearance for the pinned OpenSSL build.")


if __name__ == "__main__":
    main()