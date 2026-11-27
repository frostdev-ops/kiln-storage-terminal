"""Build the combined host installer from an explicit Ledger package and two exact host updates."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


MOD = "kiln-storage-terminal"
SOURCE = Path(__file__).resolve().parent


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("mod", type=Path)
    p.add_argument("--update", type=Path, action="append", required=True)
    p.add_argument("--kiln-release", type=Path, required=True, help="Extracted Kiln release directory (the newest supported host) with runtime/kilnctl and runtime/kilnctl.exe")
    p.add_argument("--out", type=Path, required=True)
    args = p.parse_args()
    with ZipFile(args.mod) as z:
        manifest = json.loads(z.read(MOD + "/kiln.mod.json"))
        if manifest['id'] != MOD:
            raise ValueError("Expected the Flamebound Ledger mod")
    args.out.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(args.out, "w", compression=ZIP_DEFLATED) as z:
        entry = "mod/" + args.mod.name
        z.write(args.mod, entry)
        info = {"archive": entry, "version": manifest["version"], "sha256": sha256(args.mod.read_bytes()).hexdigest(), "tools":{}}
        for key, binary in (("linux", "kilnctl"), ("windows", "kilnctl.exe")):
            command = args.kiln_release / "runtime" / binary
            entry = "tools/" + binary
            z.write(command, entry)
            info["tools"][key] = {"path":entry, "sha256":sha256(command.read_bytes()).hexdigest()}
        z.write(args.kiln_release / "THIRD-PARTY-NOTICES.txt", "tools/THIRD-PARTY-NOTICES.txt")
        z.writestr("bundle.json", json.dumps(info, indent=2) + "\n")
        z.write(SOURCE / "run_bundle.py", "__main__.py")
        z.write(SOURCE / "setup.py", "setup.py")
        z.write(SOURCE / "HOST-SETUP.md", "README.md")
        for update in args.update:
            with ZipFile(update) as host:
                target = json.loads(host.read("manifest.json"))["target"]
                for entry in host.namelist():
                    z.writestr("hosts/" + target + "/" + entry, host.read(entry))
    print(args.out.resolve())


if __name__ == "__main__":
    main()
