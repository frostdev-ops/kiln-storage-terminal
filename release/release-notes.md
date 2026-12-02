# Flamebound Ledger 0.8.1

- **See what is in one chest.** Pick a bound chest on the **Chests** tab and the inspector shows that chest's own slots, empty ones too, with each item's icon and count. Point at a stack (or focus it with a controller) to see its name.
- **Take from that chest directly.** Click a stack to take one item into your backpack; **Shift-click** takes the whole stack. With a controller, A takes one item and the left face button the whole stack. The game puts the items where they fit in your backpack.
- **Give a chest a name of its own in the ledger.** **Rename** on a bound chest sets a nickname, so two chests that the game names the same can be told apart. Only the ledger shows the nickname: the chest keeps its own name in the game, and the ledger still shows that name under the nickname. Clear the nickname to show the chest's own name again. The Chests tab's search finds a chest by either name. Renaming needs base-edit permission, as binding does. With a controller, typing a name needs an on-screen keyboard, such as Steam's.
- **Quick stack**, **Take all** and **Unbind** work as before.
- **The backpack matches the game's.** It shows eight slots to a row, as the game's inventory screen does, with every slot in its place. Empty slots no longer show an item with a "0". Equipped items that stay in your backpack, such as a spell chosen as ammunition, show in their place, dimmed, and the ledger leaves them there. Gear, tools and cans show no count, as in the game.
- **Joined players get their backpack again.** On a dedicated server, or in another player's world, a backpack with such an empty slot did not arrive in earlier versions, so drag and drop and the other transfers stayed off. That is fixed.
- **Dragging an item by its name holds it under the cursor.** The held icon now sits at the cursor instead of where the tile's icon was.
- Your bindings, pages and placed ledgers are kept. Chests bound by earlier versions have no nickname until you give them one.
- **The host and every player need 0.8.1.** The ledger's messages changed, so a 0.8.0 game cannot read a 0.8.1 host's ledger, or the other way around.
- **Needs Kiln 0.2.0-dev.32.9** or newer, as 0.8.0 does.

**Download** `kiln-storage-terminal-0.8.1.zip` and import it into the Kiln Launcher. This release needs **Kiln 0.2.0-dev.32.9** or newer; the host and joining players need the same mod version.
