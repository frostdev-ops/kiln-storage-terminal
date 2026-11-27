# Checked inventory moves for Flamebound Ledger

This host update lets the terminal compare a dragged stack with its current slot inside Kiln’s inventory transaction. Gear must have the same item entity and stamp. A drop on a specific slot checks that slot and commits only when the full requested amount lands there. An ordinary mod client can use this capability on a patched host.

## Install or restore

1. Choose the archive matching the host exactly. `dev.31.21` and `dev.31.22` target those public Kiln releases. `dev32-5e440a8b` targets the specific integration-lab build dated November 27, 2026. The installer checks the SHA-256 of **both** original files. An unrecognized host needs a build based on its own source.
2. Stop the dedicated server. For a locally hosted or solo world, close the game. Extract this archive in a separate folder. Install the normal Flamebound Ledger mod on the host and every playing client through Kiln.
3. From the extracted folder, run these commands with Python 3.9 or newer. Give the directory containing `kiln/` as the final argument. On Windows, `py -3` can be used in place of `python3`.

   ```sh
   python3 install.py check "/path/to/game-or-server"
   python3 install.py install "/path/to/game-or-server"
   python3 install.py check "/path/to/game-or-server"
   ```

   The two entries should now read `updated`. Start the host. The changes apply to `kiln/host/Kiln.Items.dll` and `kiln/services/kiln-items.dll`; originals go under `.ledger-checked-moves-backup/` beside `kiln/`. Joining players need only the regular mod. Give this host update to someone who also hosts a world of their own.

4. To roll back, stop the host and run `python3 install.py rollback "/path/to/game-or-server"` from the same extracted package. Both entries should read `original` on the next `check`. If interrupted while replacing files, rerun the same command with the host still stopped. Roll back before updating Kiln. When a launcher reinstalls the original files, the terminal returns to browsing until the corresponding checked-move update is installed again.

## Build and compatibility

The archive’s `manifest.json` lists the original and updated SHA-256 hashes and source commit. It includes the Kiln changes under `source/` and the applicable license notices. The payload is a separately built update to the inventory service. Kiln retains its normal build-identity check. On these target hosts the loader reports that the separate native service loaded without internal tables. That leaves a less detailed diagnostic if a crafting-preview hook conflicts, and Kiln uses its external-module shutdown phase for this service. A future integrated runtime built with the patch uses the regular service shutdown phase.

To rebuild, start with a clean separate checkout of the source commit in the manifest and apply the package’s patch with `git apply source/checked-moves.patch` (use the actual path to the extracted patch). In the checkout run:

```sh
native/build.sh kiln-items items-move-test
dotnet build managed/services/Kiln.Items -c Release
wine native/build/cmake/bin/items-tests/items-move-test.exe checked
```

The native build uses Kiln’s documented clang-cl/xwin toolchain on Linux. The old request prefix and move calls remain compatible. The managed service probes a checked-move bit in the native status table, and a host without it refuses checked moves. The ordinary mod compiles against the public dev.31.21 MDK.
