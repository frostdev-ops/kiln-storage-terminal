# Flamebound Ledger 0.7.1

- **Bound chests next to a chest of the same kind no longer read as missing after a restart.** When the server starts again, Kiln can give a chest's saved data to a neighbouring chest of the same kind (one within half a metre, as in a stacked or tightly packed storage wall). Two such chests could swap their ledger marks, and both then showed "Missing: picked up or destroyed" although nothing had moved. The ledger now puts each mark back on the chest standing where it was bound the next time it is read: those chests come back with their items and their pages, with no need to unbind and bind them again.
- A chest that was really picked up or destroyed still reads as missing. Changing the chest reach or moving relays never makes a chest missing: they only decide whether a chest is in reach.
- When the ledger puts marks back, the server log says so in one line (`Flamebound Ledger: ... bound chest mark(s) were on a neighbouring chest`).
- Thanks to Oryx593 for reporting the missing chests.
- **Needs Kiln 0.2.0-dev.31.35** or newer, 0.2.0-dev.32 and its patches included. Update Kiln on the host and on every player's game first.

**Download** `kiln-storage-terminal-0.7.1.zip` and import it into the Kiln Launcher. This release needs **Kiln 0.2.0-dev.31.35** or newer. The fix runs on the host (the dedicated server, or the player hosting the world); the host and joining players need the same mod version.
