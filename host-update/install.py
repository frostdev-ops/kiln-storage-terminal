"""Install or restore the two Kiln inventory DLLs from this extracted host update."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile


FILES = ("kiln/host/Kiln.Items.dll", "kiln/services/kiln-items.dll")
PACKAGE = Path(__file__).resolve().parent


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def replace(source, target, expected):
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as tmp:
        name = Path(tmp.name)
    try:
        shutil.copy2(source, name)
        if digest(name) != expected:
            raise ValueError(f"File changed while copying: {source}")
        os.replace(name, target)
    finally:
        name.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("check", "install", "rollback"))
    parser.add_argument("root", type=Path, help="Installed game/server folder containing kiln/")
    args = parser.parse_args()
    root = args.root.resolve()
    manifest = json.loads((PACKAGE / "manifest.json").read_text(encoding="utf-8"))
    backups = root / ".ledger-checked-moves-backup" / manifest["target"]
    operations = []
    for relative in FILES:
        current = root / relative
        original = manifest["files"][relative]["original"]
        patched = manifest["files"][relative]["patched"]
        replacement = PACKAGE / "payload" / relative
        backup = backups / relative
        if current.is_symlink() or not current.is_file():
            raise ValueError(f"Expected an installed file at {current}")
        if not current.resolve().is_relative_to(root):
            raise ValueError(f"Installed file points outside {root}: {current}")
        if digest(replacement) != patched:
            raise ValueError(f"Package failed its SHA-256 check: {replacement}")
        existing = digest(current)
        if existing not in (original, patched):
            raise ValueError(f"{current} is a different build (SHA-256 {existing})")
        if backup.exists() and digest(backup) != original:
            raise ValueError(f"Backup failed its SHA-256 check: {backup}")
        if existing == patched and args.action in ("install", "rollback") and not backup.is_file():
            raise ValueError(f"Restore the original file from this exact Kiln build; backup missing: {backup}")
        print(f"{relative}: {'original' if existing == original else 'updated'}")
        if args.action == "install" and existing == original:
            operations.append((replacement, current, patched, backup, original))
        elif args.action == "rollback" and existing == patched:
            operations.append((backup, current, original, replacement, patched))
    # Preflight both files before any mutation. Preserve the originals outside Kiln's load paths.
    if args.action == "install":
        for _, current, _, backup, original in operations:
            if not backup.exists():
                replace(current, backup, original)
    applied = []
    try:
        for source, current, expected, undo, previous in operations:
            replace(source, current, expected)
            applied.append((undo, current, previous))
    except (OSError, ValueError):
        for undo, current, previous in reversed(applied):
            replace(undo, current, previous)
        raise
    if operations:
        print(f"{args.action} complete. Backups: {backups}")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError) as error:
        raise SystemExit(str(error))
