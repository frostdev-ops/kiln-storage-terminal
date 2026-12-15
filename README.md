# Flamebound Ledger

![Flamebound Ledger promotional art](media/flamebound-ledger-cover.jpg)

A placeable storage ledger for Enshrouded. Embervale’s crafters set amber into a stone register so the Flame could recall what they had laid away. A Flame Relay carries that memory to the next hearthstone and brings distant coffers into the same ledger.

## Craft and bind

1. Craft the **Flamebound Ledger** at the Alchemist (Other Furniture) with **6 Paper, 4 Leather, 2 Bronze Bars, and 2 Amber**. Place it within a Flame Altar base.
2. Craft **Ledger Pages** at the Alchemist (Resources), each from **1 Paper and 1 Wax**. Binding a chest uses one page from your backpack.
3. Use **Read** on the ledger. On its **Chests** tab, select **Find chests** to list the unbound ordinary and magic chests in reach. Bind one chest or use **Bind all**. By default the ledger reaches chests within **6 m** and keeps up to **32 bindings**. The host can change both (see [Host settings](#host-settings)).
4. To extend its reach, craft a **Flame Relay** at the Alchemist (Other Furniture) with **2 Copper Bars, 2 Amber, and 1 Wax**. Place it within **12 m** of the ledger or a connected relay. Each connected relay reaches chests as far as the ledger does (6 m by default). By default the network stays in one Flame Altar base. You can [link other bases](#link-your-bases). Distances are measured in three dimensions, from where the relay is placed.
   The relay comes in four looks, all at the same place in the Alchemist's menu and for the same cost: the stone **Flame Relay** for the floor, the **Flame Relay Sconce** for a wall, the **Flame Relay Brazier** for the floor, and the **Hanging Flame Relay** for a ceiling. They are one kind of relay: any look links to any other, with the same reach, and the amber motes travel through each one's crystal.
5. Read the ledger to see a single searchable, scrolling inventory with game item icons, item names and combined counts. Pick a bound chest on the **Chests** tab to see its own slots and take from them (see [Inventory and controls](#inventory-and-controls)): **Quick stack** deposits matching backpack stacks into it, and **Take all** moves what fits from it to the backpack after confirmation. Both actions use the game’s inventory transactions. **Rename** gives the chest a nickname that only the ledger shows, to tell chests with the same name apart.
6. If a chest loses its path to the ledger, its items disappear from the combined inventory and its binding reads **Out of reach**. Reconnect a relay path to restore access or choose **Unbind** to remove the saved link. A bound chest that was picked up or destroyed reads **Missing** instead: unbind it to get its page back. **Refresh** updates counts and reach.
7. **Unbind all** (on the Chests tab, in the **Flamebound Ledger** row's details) removes every binding of the ledger and returns their pages. It asks for a second press, within six seconds, and shows what it will do. It needs backpack room for all of those pages first.

Ledgers, relays, and pages made before 0.6.0 keep working: only their recipes moved from the Carpenter and the Workbench to the Alchemist. Flame Relays placed before 0.7.0 are the stone look and keep working unchanged.

All six recipes are listed at the Alchemist as soon as your world has the Alchemist, together with the Alchemist Apprentice Set. Before 0.7.2 they were listed only once your character had picked up one of their ingredients in that world (the game's rule for recipes that need no unlock; it counts pickups per world, so materials brought in from another world did not count), so a character could find none of them.

## Link your bases

1. Check **/ledger status** while standing inside each base. To link them you need inventory access, permission to edit bases and access to both bases. Members and owners assigned by Kiln can use their bases immediately. A base with overlapping altars must allow you under every applicable record.
2. For a base with no membership record, the host or a server admin can stand there and use **/ledger authorize** or **Chests → Cross-base links → Authorize this base**. The player who authorized it can use `/ledger trust "Player Name"` there to share it with an online player, `/ledger untrust "Player Name"` to revoke access, or `/ledger unclaim` to release the authorization. Use a unique online name. These commands affect only Ledger links in this world. If bases merge, you can still revoke or release your own grants. Kiln-managed altars keep their own membership rules.
3. Place a ledger or a relay at the outpost. Back at the ledger you want to use, choose **Chests → Cross-base links → Link another base**, select the outpost and choose **Link base**. Coordinates distinguish multiple ledgers or relays of the same name. A remote ledger also follows its own authorized links. A remote relay starts a chain from that relay. **Adjacent relay bridge** lets the usual 12 m relay hops and chest radius cross a nearby border. It adds no extra reach.
4. Choose **Find chests** and bind the chests you want as usual. Links work in one direction. Each ledger keeps its own list of chests and pays one page per binding. If there are several ledgers at the outpost, **Prepare this ledger as a target** there puts that ledger first in the picker for up to ten minutes. Completing the link or leaving the session clears that choice.

The host must have the remote props loaded. **Anchor unavailable** or **Missing** can mean the outpost is unloaded. Visit it and refresh before unlinking a target or unbinding a chest. If a list is too long for one message, use **Next page** to cycle through it. **Bind all** takes chests from the current page in order, including any hidden by search, until the ledger runs out of pages or binding slots.

Readers need inventory access and permission at every base along the path. The server checks each read and move. A missing base, lost membership or broken chain removes those items from stock. **Refresh** after restoring the route. If you replace the last original altar or a linked prop, unlink the old target and link the new one. When you replace all the original altars at an outpost, also unbind and rebind its chests. **Unlink** keeps the paid bindings. An authorized editor at the original ledger can **Unbind** them for their pages, even if the outpost is gone. Your existing same-base bindings work without any setup.

## Ledger Pages

Each bound chest keeps one Ledger Page inside the ledger. The chest panel shows how many pages you carry. **Bind all** binds as many chests as you have pages for, in the order shown, and says how many it skipped. **Unbind** returns the chest’s page to your backpack. If your backpack has no room for it, the ledger refuses to unbind until you make room.

Chests bound before version 0.5.1 stay bound for free. They are marked **Bound before Ledger Pages**, and unbinding them returns no page.

A page that could not be returned stays in the ledger as a spare. If the server stops between taking a page and saving its binding, the page also stays as a spare. Spare pages pay for your next bindings. **Take back** returns spare pages and any other items the ledger’s own slot kept from older versions. The game does not let you pick up a ledger while it holds pages, so unbind its chests or take the pages back first.

Inventory access is required to read the ledger or move items. Base-edit permission is required to bind, unbind, rename, or take items back from the ledger. Where altar zones overlap, the mod uses the base the game reports. The new version retains existing ledger items and chest bindings.

## Host settings

The host's `kiln/config/kiln-storage-terminal-server.json` (editable from the Kiln Launcher) holds three rules. They apply to every player on that host, take effect at the next reading, and need no restart. Joining players need nothing: each reading carries the host's values.

| Setting | Default | Range | What it does |
|---|---|---|---|
| `maxBindings` | 32 | 1 to 128 | How many chests one ledger can bind. Lowering it keeps the chests a ledger already has; it binds no more until it is under the limit. |
| `maxBaseLinks` | 16 | 0 to 16 | Direct links per ledger. Lowering the cap keeps existing links. Zero suspends cross-base reach until re-enabled. |
| `chestReach` | 6 | 2 to 16 m | How far the ledger and each connected relay reach chests. Relays still link within 12 m. Chests beyond a lowered reach stay bound but read Out of reach. |

The limits are there for cost: every reading lists all bound chests and reads each chest in reach, and a host with Kiln's smallest network message limit (1 KiB) can send about 40 bindings per reading with no base links. Link names and targets take space too. Raise the message limit if the ledger reports that a reading is too large. A reach above 16 m would cover most of a starting base from one spot, so relays remain the way to go farther.

## Tools in chests

A Construction Hammer, Decay Tool, or Overgrowth Tool keeps the shape or brush you last picked with it. The game shows such an item as its tool in an inventory, and so does the ledger, with the tool's name and icon. Moving it moves the item as it is, picked shape included.

## Inventory and controls

The ledger opens in Kiln's game look (0.8.0): the game's framed window with the list beside a framed inspector, as on the pages of Kiln's own menu. Its **Items** tab shows the combined contents of the bound chests as tiles with each item's icon, name and count, and your backpack's slots under them, empty slots included. Since 0.8.1 the backpack is laid out as the game's inventory screen: eight slots to a row, every slot in its place. An equipped item that stays in a backpack slot (such as a spell chosen as ammunition) shows in its place, dimmed; the ledger does not move it. Gear, tools and cans show no count, as in the game. Search by name, sort **By name** or **Most first**, and pick a tile or a slot to see it in the inspector, with **Withdraw**, **Deposit** and **Split**.

The view picker beside the order (0.8.2) shows the stored items as **Tiles** (icon, name and count), **Icons** (the game's square slots with a count; the name is in the tooltip) or **List** (compact rows with the name and count). Everything above works the same in each view. Your choice is kept in your own client config (`itemsView` in `kiln-storage-terminal-client.json`), so each player has their own; a pick made while another setting changes (such as the motes switch) is the one that stays, on screen and in the file. On a switch the picked item stays in view, or else the first item that was in view. The backpack keeps the game's eight slots to a row in every view. Pointing at a stored item or a slot shows a tooltip like the game's: the name in its rarity's colour (Uncommon and up), the game's line under it (such as the weapon type), rarity and level, how many there are, tags such as **Equipped**, and the start of the game's description. The inspector shows the same with the whole description. If you looked at the item in the game's own inventory this session, it also lists what the game's item view said (power, armour, stats), as last seen. A stored item made of several pieces of gear shows its highest rarity and its range of levels. The host sends the category, rarity and level; the texts come from your own game, in its language, and are read again when you switch the game to another language. The tooltip wraps its lines again when you change the text size or the UI scale. **Move whole stacks** in the inspector moves a stack instead of one item. Pick up an item by its icon and release it over the other side. The icon follows your grip, its original slot dims, and the destination lights up under your pointer. A held backpack stack shows its quantity. When withdrawing a stack from combined storage, the badge reads **Stack** because the amount depends on which chest supplies it.

Drag a backpack stack onto another backpack slot (0.8.2) to move it there, add it to a stack of the same item (up to its max stack) or swap the two, as in the game's own inventory. **Shift-drag** moves half the stack and **Ctrl-drag** asks how many (into an empty slot or onto the same item; only a whole stack swaps). With a controller, press A on a backpack stack to pick it up and A on another slot to put it there; B lets it go. Equipped items stay where they are. The host moves the items only while both slots still hold what you saw, and then reads your backpack again. If backpack moves are unavailable on the host, the backpack inspector says so.

Drop a backpack item anywhere on the stored items to deposit it. The ledger fills matching partial stacks first. When a new stack is needed it favors chests that already hold that item and chooses a chest with room for the amount. Drop a stored item onto an empty or matching backpack slot to withdraw there. **Withdraw** lets the game choose space in your backpack.

**Shift-drag** picks up one physical stack. **Shift-click** moves one stack to the first empty slot in the other inventory. Bound chests are checked in binding order. **Ctrl-click**, or **Split** in the inspector, opens **Split stack** and leaves at least one item behind. **Ctrl-drag** asks for a quantity after you drop the item and keeps the backpack slot you chose when withdrawing. Set the amount with the slider, or pick **One**, **Half** or **All**, then **Move**. Click the slider's number to type an amount: Enter moves it at once, a click elsewhere only keeps it. On a controller, focus an item and press the top face button to split.

Use the D-pad to navigate and the normal confirm control to select; the focused tile is picked as you move, and the inspector follows it. The left and right shoulder buttons switch between storage and backpack. The left face button transfers the focused item in the direction of the other inventory. You can also pick a stored item, pick an empty or matching backpack slot, and use **Withdraw into slot** in the inspector. Open **Letters** beside the search field to enter a search with the controller: it offers only letters that continue an item name. Back or right-face Cancel dismisses the current view, then closes the ledger. The hint bar at the foot shows the keys of the device you use. These controls use the gamepad input Kiln receives through XInput, including compatible Steam Input mappings.

The **Chests** tab starts with **Flamebound Ledger**, **Ledger range** and **Cross-base links**. Each bound chest below them shows its state (**In reach**, **Out of reach**, **Missing**, **No access** or **Base missing**). Pick a row to see it in the inspector. **Flamebound Ledger** shows the network: the chests bound, in reach, missing and out of reach, Ledger Pages with **Take back**, **Unbind all** and **Find chests**. **Ledger range** shows the chest reach, the relay links, the connected relays, the range guides with **Show range**, and the amber motes switch. A bound chest shows its own slots (0.8.1), empty ones included, with its state, **Quick stack**, **Take all**, **Rename** and **Unbind**. The ledger reads the chest's slots each time you pick it or come back to it. Click a stack to take one item into your backpack, or **Shift-click** to take the whole stack; on a controller, A takes one item and the left face button the whole stack. The game puts the items where they fit, and the host checks that the slot still holds that item when the move runs.

**Rename** sets a nickname for a bound chest, kept with its binding in the ledger, so chests that the game names the same can be told apart. The list and the inspector show the nickname, with the chest's own name under it; the chest keeps its own name in the game. Clear the nickname to show the chest's own name again. Nicknames are up to 48 bytes (48 Latin letters, fewer in other scripts). The Chests tab finds a chest by either name or by its linked base. On a controller, typing a nickname needs an on-screen keyboard, such as Steam's.

Soft amber motes drift from bound chests into the relay crystals, emerge again, and settle into the ledger’s bronze seal. Each mote takes a slightly different path and pace. Switch off **Show the motes and relay light** (under **Amber motes** in the **Ledger range** row's details on the Chests tab) to hide the motes and relay light in your game. The choice is saved in your Kiln profile. Breaking a link stops new motes along that branch. Replacing it restores the saved connections.

Choose **Show range** (in the **Ledger range** row's details, or in the Items tab's inspector while nothing is picked) to see the ledger's reach in the world for 45 seconds. Amber marks the chest range (the host's reach, 6 m by default) and blue the 12 m relay range. The ledger samples the voxel terrain for its outlines. Dots show level guides at relay anchors and wherever terrain sampling has a gap. Alt+L or both bumpers plus the top face button toggles the current survey. Both shortcuts can be rebound in Kiln. The survey shows up to 65 centers within 768 m of this ledger. It does not limit the distance of remote links. Reopen the ledger after changing the network to take a fresh survey.

## Models and UI

The ledger and the four relay looks share carved limestone, bronze, and amber. Every model and its matching inventory icon was made in Blender. The ledger's screen is drawn with Kiln's UI kit (`UiKit`): the game's own font, frames, slots, buttons, sounds and controller glyphs, read from your game by Kiln at run time, with game inventory icons and an item-name search. It follows your Kiln size and text size. [Kiln model workflow](https://frostdev.io/kiln/wiki/models) · [Kiln UI kit](https://github.com/frostdev-ops/kiln/blob/main/docs/kiln/modding/ui-kit.md)

The Ledger's solid and placement collision now follow its own model, rather than the taller cloned chest. Thanks to Oryx593 for the hitbox report. This correction is checked offline against the model's bounds; jumping on it has not been verified in the game. The relays already derive their collision from their own models.

- `art/flamebound-ledger.blend`, `art/flame-relay.blend`, `art/flame-relay-sconce.blend`, `art/flame-relay-brazier.blend` and `art/flame-relay-hanging.blend` contain the editable models, materials, and render scenes.
- `assets/models/` and `assets/icons/` contain the runtime source assets.
- `blender -b -t 4 --python art/build_ledger.py` and `blender -b -t 4 --python art/build_relay.py` regenerate the assets. `art/build_relay.py` builds the stone relay by default, and the other looks with `-- sconce`, `-- brazier` or `-- hanging`; it prints each look's flame point, which `LedgerReach.RelayLooks` holds. `blender -b -t 4 --python art/build_ledger_page.py` renders the Ledger Page icon.

## Install

Flamebound Ledger 0.10.0 needs **Kiln 0.2.0-dev.33.5** or newer (mod API 0.2.62). On Kiln 0.2.0-dev.32.25 through 33.4 keep Ledger 0.9.2. For 32.24 keep 0.9.1. Install the same release of the mod on the host and all clients, then restart the session. The Kiln launcher cooks the original models and textures locally. [Kiln runtime](https://github.com/frostdev-ops/kiln/releases) · [Nexus Mods](https://www.nexusmods.com/enshrouded/mods/438) · [Flamebound Ledger releases](https://github.com/frostdev-ops/kiln-storage-terminal/releases)

Flamebound Ledger ships as a single file, `kiln-storage-terminal-<version>.kiln` (the Nexus zip holds just that file). Double-click it, drag it onto the Kiln launcher, or copy it into `kiln/mods/`. To update, install the new `.kiln` the same way, or replace the old file: don't keep two versions side by side.

0.9.1 came as a mod folder, because Kiln 0.2.0-dev.32.24 did not set up the models inside a `.kiln`. If you extracted 0.9.1 into `kiln/mods/` by hand, delete the `kiln-storage-terminal` folder there: a folder wins over a `.kiln` with the same id, so the old version would keep loading. Your settings are kept, and so are your bindings, pages and placed ledgers: they are saved with your world, not in the mod.

Individual drag, quick-move, split, and controller transfers use Kiln’s checked inventory moves on the host, which ship in Kiln itself from 0.2.0-dev.31.30. Joining players need nothing extra. The host checks that the selected item, quantity, and gear instance still match when the move executes. If a slot changed while you dragged, it refuses the transfer. Quick stack, Take all, binding, and Ledger Pages use the stock Kiln inventory service.

## Build from source

Use .NET 10 and the published dev.33.5 Kiln SDK and CLI to build from source. `nuget.config`, `Kiln.Sdk` and `Kiln.TestKit` are pinned to that release. The SDK supplies mod API 0.2.62 and the manifest's `kilnBuild` stamp. Tests keep the same Kiln floor as the release.

The packaged relay shader uses Kiln’s advanced particle hooks. When custom shaders are disabled, Kiln uses the same soft motes on a straight path. After editing `shaders/relay-drift.hlsl`, regenerate its packaged hook with `kiln-vfxcook shader build --mod .`.

```sh
kiln cook .
kiln build -c Release
dotnet test tests -c Release
kiln lint .
kiln pack -c Release -o dist/
```

`kiln pack` (or `dotnet build -c Release -t:KilnPack -p:KilnPackageOutputPath=dist/`) writes `kiln-storage-terminal-<version>.kiln` and the release zip that holds only it.

The 0.10.0 cross-base checks use Kiln.TestKit and an in-memory server model. Live world streaming, save reloads, transfers, the picker and rendering across bases still need in-game confirmation.

For earlier versions, the dedicated lab verified bindings after restart, transfers through two relays, and checked target slots. For 0.5.1 it also moved real Ledger Pages between a character’s backpack and the ledger, including a full backpack, too few pages, and a restart. For 0.6.0 it checked Unbind all with a full and then a freed backpack, a removed chest reading Missing beside one out of reach, a lowered chest reach, and that the game's shape items name the hammer and the Decay Tool. The 0.7.0 relay looks are covered by unit tests (blocks, cooked model ids, each flame inside its crystal) and by the in-game steps in [docs/TESTING.md](docs/TESTING.md). The 0.7.1 fix for neighbouring chests of one kind that come back from a restart with each other's marks is covered by unit tests of the state that restart leaves; it has not run in the game. The 0.7.2 recipe unlock is checked by unit tests of the content pack, against the game's crafting menu code (builds 26430625 and 27063612) and against its recipe data on game builds from October 2026 to the 2026-12-01 updates, client and dedicated server; it has not run in the game. The 0.8.0 screen is covered by unit tests of its rules (order, chest search, states in words, hints, grids, the split amount) and was drawn offline with Kiln's UI preview at 1080p, at the largest Kiln size and with a controller; it has not run in the game yet. The 0.8.1 chest view and nicknames are covered by unit tests of their messages (a reading with one chest's slots, a take from one chest slot, a rename, their size at Kiln's smallest message limit), of saved bindings with and without nicknames, of the host's checks the test kit can reach, and of the screen's rules (the search by nickname, when a chest is read); taking from a chest and renaming have not run in the game. The 0.8.1 backpack fixes (empty slots that keep an old item id, equipped slots, the eight-column layout, no count on single pieces, the held icon under the cursor) are covered by unit tests of the messages and the screen's rules; they have not run in the game. The 0.8.2 views and tooltips are covered by unit tests of each view's grid and icon, the client config round trip (also with the render thread picking a view while the tick thread saves another setting), the scroll kept on a switch, the item look on the wire and over a stored item's stacks, the tooltip's words, the item texts read again after a language change and a tip's lines wrapped again after a text size change; they have not been drawn or run in the game. The 0.8.2 moves within the backpack are covered by unit tests of the request and its checks, the host's checks of both slots, each Kiln result's answer and message, the gestures and the binding to Kiln 32.11's move (since 0.9.0 the tests build with Kiln 32.24, where the binding finds the move; the test kit runs no moves, so they are off there); Kiln's move itself was tested on its host only, no test has made a real move through the ledger's host, and the ledger's use of it has not run in the game. The particle shader was validated and rendered offscreen with the game’s shaders. The revised particles were also tested in the game before the visibility toggle was added.

Flamebound Ledger is an unofficial mod for Enshrouded. Source and original mod assets are released under the [MIT license](LICENSE).

## Support

[![Support Kiln and our mods on Ko-fi](https://frostdev.io/kiln/support/ko-fi-banner.png)](https://ko-fi.com/frostdev_ops)

Kiln and our mods are free. If they make your Enshrouded better, you can support us on [Ko-fi](https://ko-fi.com/frostdev_ops).
