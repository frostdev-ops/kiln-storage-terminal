# Flamebound Ledger 0.6.0

- **More chests and longer reach, set by the host.** The host's settings file (`kiln-storage-terminal-server.json`) has `maxBindings`, how many chests one ledger can bind (32 by default, up to 128), and `chestReach`, how far the ledger and each Flame Relay reach chests (6 m by default, 2 to 16 m). Changes apply at the next reading, with no restart. Lowering either keeps the chests a ledger already has.
- **Unbind all.** One button removes every binding of a ledger and returns their Ledger Pages to your backpack. It asks for a second press within six seconds and says how many chests and pages it covers. It waits until your backpack has room for all of the pages.
- **Missing chests say so.** A bound chest that was picked up or destroyed now reads "Missing: picked up or destroyed" instead of "Out of reach". Unbind it to get its page back.
- **Tools show as tools.** A Construction Hammer in a bound chest showed as "Single Terrain Block" with an orange cube, and the Decay Tool as "Big Shape". A building tool keeps the shape or brush you last picked with it; the ledger now names and draws it as the game does.
- **Crafted at the Alchemist.** The Flamebound Ledger and the Flame Relay are made at the Alchemist (Other Furniture), and Ledger Pages too (Resources), instead of the Carpenter and the Workbench. Ledgers, relays and pages you already have keep working.
- Thanks to Oryx593 for every idea and report in this release.
- **Needs Kiln 0.2.0-dev.31.35.** Older Kiln versions, and the Kiln 0.2.0-dev.32 beta test builds so far, do not load this release. Update Kiln on the host and on every player's game first.

**Download** `kiln-storage-terminal-0.6.0.zip` and import it into the Kiln Launcher. This release needs **Kiln 0.2.0-dev.31.35** or newer. The host and joining players need the same mod version: a 0.5 game cannot read a 0.6 host's ledger.
