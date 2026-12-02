# Changelog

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
