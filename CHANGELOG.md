# Changelog

## 0.10.0

Needs Kiln 0.2.0-dev.33.5 or newer. Install the same Ledger version on the host and all players.

- Link your Flame Altar bases from **Chests → Cross-base links**. Choose a remote ledger, a Flame Relay or a nearby border, then bind chests as usual. Existing same-base bindings and pages carry over.
- The server checks access at both ends and along every chain. Use `/ledger status` to check access. The host or a server admin can authorize bases without Kiln memberships and share them with trusted players.
- Each ledger supports up to 16 direct links. Hosts can set `maxBaseLinks` to zero to suspend cross-base reach without deleting links. Unlinking leaves bindings intact so an authorized editor can recover their pages.
- Use **Next page** for long lists. Even with one binding slot left, you can choose any reachable chest. **Bind all** works on the current page.

## 0.9.2

Needs Kiln 0.2.0-dev.32.25 or newer.

- Back to a single .kiln file: double-click it, drag it onto the Kiln launcher, or copy it into kiln/mods/.
- Kiln 0.2.0-dev.32.25 now sets up the Ledger and Flame Relay models for a .kiln file, and fixes the crash on servers when holding modded items.
- If you extracted 0.9.1's folder into kiln/mods/ by hand, delete the kiln-storage-terminal folder there. A folder wins over a .kiln file, so the old version would keep loading.
- Nothing else changed. Your settings, bindings, pages and placed ledgers are kept.

## 0.9.1

Needs Kiln 0.2.0-dev.32.24 or newer.

- Fixes the Ledger and Flame Relay models missing in the game with Kiln 0.2.0-dev.32.24, and a crash on servers when holding modded items.
- Ships as a normal mod folder again, so the Kiln launcher handles it like before: import the zip in the launcher, or extract it into kiln/mods/.
- If you copied the .kiln file into kiln/mods/ by hand, delete it (kiln-storage-terminal.kiln or kiln-storage-terminal-0.9.0.kiln).
- The single .kiln file comes back once Kiln is updated.
- Nothing else changed. Your settings, bindings, pages and placed ledgers are kept.

## 0.9.0

Needs Kiln 0.2.0-dev.32.24 or newer.

- Now ships as a single .kiln file: double-click it, drag it onto the Kiln launcher, or copy it into kiln/mods/. Your settings are kept. If you copied an older version in by hand, delete its old folder first.
- Your bindings, pages and placed ledgers are kept: they are saved with your world, not in the mod.
- Moving items within your backpack is on for everyone now, since every Kiln that loads this version has it.

## 0.8.2

- Add a view picker beside the order on the Items tab: **Tiles** (icon, name and count, as before), **Icons** (the game's square slots with a count, the name in the tooltip) or **List** (compact rows with the name and count). Each player's choice is kept in their own client config (`itemsView`, default Tiles). Picking, drag and drop, split, controller navigation, the letter search and the inspector work the same in every view. On a switch, the picked item stays in view, or else the first item that was in view. The backpack keeps the game's eight slots to a row in every view.
- Show game-like tooltips on stored items, backpack slots and a chest's slots: the name in its rarity's colour (Uncommon and up), the game's line under it (such as the weapon type), rarity and level, how many there are, tags such as Equipped, and the start of the game's description. No item ids are shown. The texts follow the game's language when you change it, and the tooltip wraps its lines again when you change the text size or the UI scale.
- Show the same details in the inspector, with the name in its rarity's colour and the whole description. When you looked at the item in the game's own inventory this session, the inspector also lists what the game's item view said (power, armour, stats), as last seen.
- A stored item made of several pieces of gear shows its highest rarity and its range of levels ("Up to Epic · Levels 5–12").
- Move items within your backpack in the ledger: drag a stack onto another backpack slot to move it there, add it to a stack of the same item (up to its max stack) or swap the two, as the game's own inventory does. Shift-drag moves half the stack; Ctrl-drag asks how many. With a controller, press A on a stack to pick it up and A on another slot to put it there; B lets it go. Equipped items stay where they are. The host makes each move with Kiln's checked move within one inventory, only while both slots still hold what you saw, and then reads your backpack again; a slot that changed meanwhile moves nothing. This needs Kiln 0.2.0-dev.32.11 or newer on the host. With an older Kiln the ledger works as before, and the backpack's inspector and a drag onto another slot say that moving within the backpack needs that Kiln.
- Change the ledger's network messages (channel version 10; stock, chest and backpack rows also carry each item's category, rarity and level, an item request can name a second backpack slot, and the backpack says whether the host moves items within it): the host and every player need 0.8.2. Don't mix 0.8.1 test builds with 0.8.2.

## 0.8.1

- Show a picked bound chest's own items on the Chests tab: a grid of its slots, empty ones included, read each time the chest is picked or shown again. Click a stack to take one item into the backpack; Shift-click, or the controller's left face button, takes the whole stack. Moves go through Kiln's checked moves on the host, as the Items tab's do.
- Add **Rename** for bound chests: a nickname that only the ledger shows, saved with the binding in the ledger. The chest keeps its own name in the game, and the ledger shows that name under the nickname. Clear the nickname to show the chest's own name again. Search on the Chests tab finds a chest by either name. Renaming needs base-edit permission, as binding does.
- Keep Quick stack, Take all and Unbind as before.
- Show the backpack as the game does. A slot the game left an old item id in after the stack moved out (gear you put on, a stack used up) is empty again: the ledger showed it as that item with a count of 0. On a dedicated server, or when joining another player's world, such a slot also kept the whole backpack from arriving since 0.5.0, so transfers stayed off; that is fixed.
- Keep every backpack slot in its place, eight to a row as the game's inventory screen shows them. An equipped item that stays in a backpack slot, such as a spell chosen as ammunition, now shows there, dimmed and with a tooltip; the ledger leaves it in place instead of hiding the slot.
- Draw no count on single pieces (gear, tools, cans), as the game does, in the backpack, a chest's slots and the held icon. Stacks keep their count, a stack of one too.
- Keep a dragged item's icon under the cursor, at the size of the icon you picked it up by. A drag that starts on a tile's name, or anywhere else on the tile off its icon, now holds the icon a quarter of its size in from its top-left corner, instead of leaving it where the tile's icon was; a drag that starts on the icon or a backpack slot keeps its grab point, also on the taller tiles of larger text sizes.
- Change the ledger's network messages (channel version 9; item rows also say whether they are a single piece or equipped): the host and every player need 0.8.1. Bindings saved by earlier versions load unchanged, without nicknames.

## 0.8.0

- Rebuild the Ledger screen on Kiln's public UiKit: the game's window, font, buttons, slots, sounds and controller glyphs, with a list and inspector that follow the player's size and text settings.
- Show stored items as searchable, sortable tiles above the backpack. Keep drag/drop, checked transfers, split amounts, controller navigation, the letter search and range guides.
- Put the network and range details on the Chests tab, beside bound chests with their state in words. Keep Ledger Pages, Find chests, binding and unbinding, Quick stack and Take all.
- Resize the Ledger's solid and placement collision to its own model instead of its taller chest template. Keep the item/template identities and storage behaviour. Thanks to Oryx593 for the hitbox report. Verified against model bounds offline; jumping/standing in the game is not yet verified.
- Build with the published Kiln 0.2.0-dev.32.9 SDK and TestKit (mod API 0.2.37). Require that Kiln version on the host and every client, including in offline loader tests.
- Retain 0.7.2's Alchemist recipe unlocks and recipe identities.

## 0.7.2

- Unlock all six recipes with the Alchemist Apprentice Set as soon as the world has the Alchemist. Ingredient pickups are no longer required in each world; materials brought from another world no longer leave the recipes hidden. Thanks to Urarak for the report.
- Keep the same crafting menus, costs and recipe identities. Move the relay recipes from blocks into the content pack so they can name their unlock requirement.

## 0.7.1

- Restore bound chest marks that neighbouring chests of the same kind received after a restart, without rebinding or losing their Ledger Pages. Thanks to Oryx593 for the missing-chest report.
