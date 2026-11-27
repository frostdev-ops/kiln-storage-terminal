# Flamebound Ledger host setup

Install this bundle on the machine running the world. It contains the ordinary Ledger mod, the two Kiln inventory services needed for exact drag-and-drop, and the official Kiln profile management tool for Linux x86-64 and Windows x64. Other players only need the ZIP under `mod/`.

1. Close Enshrouded or stop the dedicated server.
2. Open a terminal in the folder containing the downloaded ZIP. Copy its full filename into the command below.
3. Run the command for your installation. Supply the folder containing `kiln/` and `enshrouded.exe` or `enshrouded_server.exe`.

   ```sh
   python3 flamebound-ledger-host-setup-VERSION.zip install "/path/to/Enshrouded"
   ```

   Windows PowerShell with Python 3.9 or later:

   ```powershell
   py -3 flamebound-ledger-host-setup-VERSION.zip install "C:\Program Files (x86)\Steam\steamapps\common\Enshrouded"
   ```

The public installer supports Kiln dev.31.21 and dev.31.22. It recognizes the installed Kiln build from both file hashes, verifies the bundled archive and executable, imports the mod into the active launcher profile, and activates that profile on a game client. A dedicated server using a launcher profile needs that updated profile activated for the server in the launcher. An installation using the default `kiln/mods` folder gets the mod there, with its previous folder moved to `.ledger-checked-moves-backup/mods/`. If you have selected a custom launcher data location, use the same user account and `KILN_DATA_DIR` setting you use with Kiln.

Run the same command with `check` in place of `install` to see the selected target and whether its two host DLLs are original or updated. To restore the two original DLLs with the host stopped, use `rollback-host` in place of `install`. The launcher’s previous-version action can roll back the mod itself. For a standalone drop-in, the installer prints the saved mod folder to restore. Roll back the host pair before upgrading Kiln. The normal mod remains usable for browsing and bulk actions on a stock host.

Version, source commit, original and updated hashes, the complete Kiln patch, and licenses are in each `hosts/` subfolder. The native service runs under Kiln's normal checks for separately built services. Its build-identity warning is expected. The `tools/` subfolder contains the official dev.31.22 kilnctl binaries and their third-party notices.
