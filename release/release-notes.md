# Flamebound Ledger 0.10.0

Needs Kiln 0.2.0-dev.33.5 or newer. Install the same Ledger version on the host and all players.

- Link your Flame Altar bases from **Chests → Cross-base links**. Choose a remote ledger, a Flame Relay or a nearby border, then bind chests as usual. Existing same-base bindings and pages carry over.
- The server checks access at both ends and along every chain. Use `/ledger status` to check access. The host or a server admin can authorize bases without Kiln memberships and share them with trusted players.
- Each ledger supports up to 16 direct links. Hosts can set `maxBaseLinks` to zero to suspend cross-base reach without deleting links. Unlinking leaves bindings intact so an authorized editor can recover their pages.
- Use **Next page** for long lists. Even with one binding slot left, you can choose any reachable chest. **Bind all** works on the current page.

# Flamebound Ledger 0.9.2

Needs Kiln 0.2.0-dev.32.25 or newer.

- **Back to a single .kiln file:** double-click it, drag it onto the Kiln launcher, or copy it into kiln/mods/.
- **Models work as a .kiln:** Kiln 0.2.0-dev.32.25 now sets up the Ledger and Flame Relay models for a .kiln file, and fixes the crash on servers when holding modded items.
- **If you extracted 0.9.1's folder by hand:** delete the kiln-storage-terminal folder in kiln/mods/. A folder wins over a .kiln file, so the old version would keep loading.
- Nothing else changed. Your settings, bindings, pages and placed ledgers are kept.

# Flamebound Ledger 0.9.1

Needs Kiln 0.2.0-dev.32.24 or newer.

- **Fixes missing models and a server crash:** the Ledger and Flame Relay models were missing in the game with Kiln 0.2.0-dev.32.24, and holding modded items could crash the game on servers.
- **A normal mod folder again:** the Kiln launcher handles it like before. Import the zip in the launcher, or extract it into kiln/mods/. If you copied the .kiln file into kiln/mods/ by hand, delete it (kiln-storage-terminal.kiln or kiln-storage-terminal-0.9.0.kiln).
- The single .kiln file comes back once Kiln is updated.
- Nothing else changed. Your settings, bindings, pages and placed ledgers are kept.

# Flamebound Ledger 0.9.0

Needs Kiln 0.2.0-dev.32.24 or newer.

- **Now ships as a single .kiln file:** double-click it, drag it onto the Kiln launcher, or copy it into kiln/mods/. Your settings are kept. If you copied an older version in by hand, delete its old folder first.
- Your bindings, pages and placed ledgers are kept: they are saved with your world, not in the mod.
- Moving items within your backpack is on for everyone now, since every Kiln that loads this version has it.

# Flamebound Ledger 0.8.2

- **Pick how the Items tab looks.** A view picker beside the order switches between **Tiles** (icon, name and count, as before), **Icons** (the game's square slots with a count; the name is in the tooltip) and **List** (compact rows with the name and count). Each player's choice is kept in their own client config. Picking, drag and drop, split, the controller, the letter search and the inspector work the same in every view, and on a switch the item you picked stays in view.
- **Tooltips like the game's.** Point at a stored item, a backpack slot or a chest's slot to see its name in its rarity's colour (Uncommon and up), the game's line under it (such as the weapon type), rarity and level, how many there are, tags such as **Equipped**, and the start of the game's description. The texts come from your own game, in its language, and follow it when you switch languages.
- **More in the inspector.** It shows the same details with the whole description. If you looked at the item in the game's own inventory this session, it also lists what the game's item view said (power, armour, stats). A stored item made of several pieces of gear shows its highest rarity and its range of levels, such as "Up to Epic · Levels 5–12".
- **Move items within your backpack.** Drag a stack onto another backpack slot to move it there, add it to a stack of the same item (up to its max stack) or swap the two, as in the game's own inventory. **Shift-drag** moves half the stack and **Ctrl-drag** asks how many. With a controller, press A on a stack to pick it up and A on another slot to put it there; B lets it go. Equipped items stay where they are. The host moves the items only while both slots still hold what you saw, then reads your backpack again.

Also since 0.8.0:

- **See what is in one chest.** Pick a bound chest on the **Chests** tab and the inspector shows that chest's own slots, empty ones too, with each item's icon and count.
- **Take from that chest directly.** Click a stack to take one item into your backpack; **Shift-click** takes the whole stack. With a controller, A takes one item and the left face button the whole stack. The game puts the items where they fit in your backpack.
- **Give a chest a name of its own in the ledger.** **Rename** on a bound chest sets a nickname, so two chests that the game names the same can be told apart. Only the ledger shows the nickname: the chest keeps its own name in the game, and the ledger still shows that name under the nickname. Clear the nickname to show the chest's own name again. The Chests tab's search finds a chest by either name. Renaming needs base-edit permission, as binding does. With a controller, typing a name needs an on-screen keyboard, such as Steam's.
- **The backpack matches the game's.** It shows eight slots to a row, as the game's inventory screen does, with every slot in its place. Empty slots no longer show an item with a "0". Equipped items that stay in your backpack, such as a spell chosen as ammunition, show in their place, dimmed, and the ledger leaves them there. Gear, tools and cans show no count, as in the game.
- **Joined players get their backpack again.** On a dedicated server, or in another player's world, a backpack with such an empty slot did not arrive in earlier versions, so drag and drop and the other transfers stayed off. That is fixed.
- **Dragging an item by its name holds it under the cursor.** The held icon now sits at the cursor instead of where the tile's icon was.
- **Quick stack**, **Take all** and **Unbind** work as before.

Before you update:

- Your bindings, pages and placed ledgers are kept. Chests bound by earlier versions have no nickname until you give them one.
- **Moving items within the backpack requires Kiln 0.2.0-dev.32.11 or newer on the host.** With an older Kiln on the host, everything else works and the backpack's inspector says that moves need the newer Kiln.
- **Everyone needs 0.8.2: the host and every player.** The ledger's messages changed, so an older version cannot read a 0.8.2 host's ledger, or the other way around.
- **Needs Kiln 0.2.0-dev.32.9** or newer for everything else, as 0.8.0 does.

**Download** `kiln-storage-terminal-0.8.2.zip` and import it into the Kiln Launcher. This release needs **Kiln 0.2.0-dev.32.9** or newer, and **Kiln 0.2.0-dev.32.11** or newer on the host for moves within the backpack; the host and joining players need the same mod version.
