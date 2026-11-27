"""Set up Flamebound Ledger and its checked inventory service on a stopped Kiln host."""

import argparse
from hashlib import sha256
import json
import os
import re
from pathlib import Path
import subprocess
import sys
import tempfile
from zipfile import ZipFile


HERE = Path(__file__).resolve().parent
MOD = "kiln-storage-terminal"


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def checked_host(root):
    for manifest_path in sorted((HERE / "hosts").glob("*/manifest.json")):
        manifest = read(manifest_path)
        if all((root / name).is_file() and digest(root / name) in (hashes["original"], hashes["patched"])
               for name, hashes in manifest["files"].items()):
            return manifest_path.parent
    raise ValueError("The installed pair of Kiln.Items DLLs does not match a supported host build. No changes made.")


def kiln_tool(bundle):
    key = "windows" if os.name == "nt" else "linux"
    path = HERE / bundle["tools"][key]["path"]
    if digest(path) != bundle["tools"][key]["sha256"]:
        raise ValueError("The packaged kilnctl failed its checksum check. Extract the bundle again.")
    if os.name != "nt" and not os.access(path, os.X_OK):
        # Some zip extractors discard Unix permission bits.
        path.chmod(path.stat().st_mode | 0o100)
    return path


def checked_mod(bundle):
    archive = HERE / bundle["archive"]
    if digest(archive) != bundle["sha256"]:
        raise ValueError("The mod ZIP failed its checksum check. Extract the bundle again.")
    with ZipFile(archive) as z:
        manifest = json.loads(z.read(MOD + "/kiln.mod.json"))
        if manifest["id"] != MOD or manifest["version"] != bundle["version"]:
            raise ValueError("The mod manifest does not match the bundle.")
    return archive


def dropin_install(root, archive, version):
    mods = root / "kiln" / "mods"
    mods.mkdir(parents=True, exist_ok=True)
    matches = [path.parent for path in mods.glob("*/kiln.mod.json") if read(path).get("id") == MOD]
    if len(matches) > 1:
        raise ValueError("Multiple Ledger drop-ins found. Keep one copy before running setup.")
    target = matches[0] if matches else mods / MOD
    if target.is_symlink() or (target.exists() and not matches):
        raise ValueError(f"Cannot replace an unrelated folder or link: {target}")
    with tempfile.TemporaryDirectory(dir=mods.parent) as work, ZipFile(archive) as z:
        for name in z.namelist():
            parts = name.split("/")
            if parts[0] != MOD or "\\" in name or ".." in parts or ":" in name:
                raise ValueError(f"Unexpected path in mod ZIP: {name}")
        z.extractall(work)
        staging = Path(work) / MOD
        if target.exists() and all((target / file.relative_to(staging)).is_file() and
                                   digest(target / file.relative_to(staging)) == digest(file)
                                   for file in staging.rglob("*") if file.is_file()):
            print(f"Ledger {version} is already installed in {target}")
            return
        backup = None
        if target.exists():
            history = root / ".ledger-checked-moves-backup" / "mods"
            history.mkdir(parents=True, exist_ok=True)
            backup = Path(tempfile.mkdtemp(prefix="before-" + version + "-", dir=history)) / target.name
            target.rename(backup)
        try:
            staging.rename(target)
        except OSError:
            if backup:
                backup.rename(target)
            raise
        print(f"Installed Ledger {version} in {target}")
        if backup:
            print(f"Previous mod folder: {backup}")


def install_profile(cli, root, profile, archive, version, client):
    def output(*args):
        result = subprocess.run([cli, *args], check=True, text=True, stdout=subprocess.PIPE)
        return result.stdout

    current = output("profile", "show", profile)
    imported = output("library", "import", archive)
    print(imported, end="")
    entry = re.search(rf"^(?:imported|already)\s+kiln\s+{MOD}\s+{re.escape(version)}\s+"
                      r"\((kdh1:[a-f0-9]{64})\)$", imported, re.MULTILINE)
    if not entry:
        raise ValueError("Kiln did not report an imported Ledger entry.")
    desired = entry.group(1)
    current_entries = [line.split() for line in current.splitlines() if line.split()[:2] == ["kiln", MOD]]
    if ["kiln", MOD, version, desired] not in current_entries:
        # kilnctl profile add selects the first matching id/version in its library order.
        candidates = [line.split() for line in output("library", "list", "kiln").splitlines()
                      if line.split()[:3] == ["kiln", MOD, version]]
        if not candidates or candidates[0][3] != desired:
            raise ValueError(f"Several Ledger archives share version {version}. Select {desired} in the Kiln launcher.")
        subprocess.run([cli, "profile", "add", profile, f"kiln:{MOD}@{version}"], check=True)

    active = read(root / "kiln" / "profile.json").get("mods", {}).get("kiln", [])
    if any(m["id"] == MOD and m["hash"] == desired for m in active):
        return True
    if client:
        subprocess.run([cli, "client", "activate", profile, "--dir", root, "--real"], check=True)
        return True
    return False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("check", "install", "rollback-host"))
    parser.add_argument("root", type=Path, help="Enshrouded game or dedicated server folder containing kiln/")
    args = parser.parse_args()
    root = args.root.resolve()
    host = checked_host(root)
    bundle = read(HERE / "bundle.json")
    archive = checked_mod(bundle)
    profile_file = root / "kiln" / "profile.json"
    profile = read(profile_file)["id"] if profile_file.exists() else None
    client = (root / "enshrouded.exe").is_file()
    if not client and not (root / "enshrouded_server.exe").is_file():
        raise ValueError("Expected enshrouded.exe or enshrouded_server.exe in the selected installation.")
    print(f"Target {root}\nHost update {host.name}\nBundled mod {MOD} {bundle['version']}\n"
          f"Mod location: {('active profile ' + profile) if profile else 'kiln/mods drop-in'}", flush=True)
    host_command = [sys.executable, str(host / "install.py")]
    subprocess.run([*host_command, "check", root], check=True)
    if args.action == "check":
        return
    cli = kiln_tool(bundle)
    # This status command inspects the explicitly supplied game/server root. 0 = running, 3 = stopped.
    status = subprocess.run([cli, "client", "status", "--dir", root], capture_output=True, text=True)
    if status.returncode == 0:
        raise ValueError("Close the running game or stop the selected server before installing or rolling back.")
    if "steam     updating or validating the game" in status.stdout:
        raise ValueError("Wait for Steam to finish updating or validating this installation.")
    if status.returncode != 3:
        raise ValueError(status.stderr.strip() or "Kiln could not determine whether the host is running.")
    if args.action == "rollback-host":
        subprocess.run([*host_command, "rollback", root], check=True)
        return
    if profile:
        active = install_profile(cli, root, profile, archive, bundle["version"], client)
    else:
        dropin_install(root, archive, bundle["version"])
        active = True
    subprocess.run([*host_command, "install", root], check=True)
    if active:
        print(f"Ledger {bundle['version']} and the checked inventory service are ready.")
    else:
        print(f"Checked inventory service installed. Activate profile {profile} for this server in the Kiln launcher before starting it.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        raise SystemExit(str(error))
