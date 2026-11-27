"""Entry point for running an intact host setup ZIP with Python."""
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

with TemporaryDirectory(prefix="flamebound-ledger-setup-") as work:
    with ZipFile(sys.argv[0]) as bundle:
        bundle.extractall(work)
    raise SystemExit(subprocess.call([sys.executable, str(Path(work) / "setup.py"), *sys.argv[1:]]))
