# Flamebound Ledger

![Flamebound Ledger promotional art](media/flamebound-ledger-cover.jpg)

A placeable storage ledger for Enshrouded. Embervale’s crafters set amber into a stone register so the Flame could recall what they had laid away. A Flame Relay carries that memory to the next hearthstone and brings distant coffers into the same ledger.

## Craft and bind

1. Craft the **Flamebound Ledger** at the Carpenter with **6 Paper, 4 Leather, 2 Bronze Bars, and 2 Amber**. Place it within a Flame Altar base.
2. Craft **Ledger Pages** at the Carpenter, each from **1 Paper and 1 Wax**. Binding a chest uses one page from your backpack.
3. Use **Read** on the ledger. Select **Find chests** to preview unbound ordinary and magic chests in reach. Bind one chest or use **Bind all shown**. The ledger reaches chests within **6 m** and keeps up to **32 bindings**.
4. To extend its reach, craft a **Flame Relay** at a Workbench with **2 Copper Bars, 2 Amber, and 1 Wax**. Place it within **12 m** of the ledger or a connected relay. Each connected relay reaches chests within **6 m** of itself. Every hop and chest must be in the same Flame Altar base. Distances are measured in three dimensions.
5. Read the ledger to see a single searchable, scrolling inventory with game item icons and combined counts. **Quick stack** deposits matching backpack stacks into the chosen chest. **Take all** moves what fits from that chest to the backpack after confirmation. Both actions use the game’s inventory transactions.
6. If a chest loses its path to the ledger, its items disappear from the combined inventory and its binding reads **Out of reach**. Reconnect a relay path to restore access or choose **Unbind** to remove the saved link. **Refresh** updates counts and reach.

## Ledger Pages

Each bound chest keeps one Ledger Page inside the ledger. The chest panel shows how many pages you carry. **Bind all** binds as many chests as you have pages for, in the order shown, and says how many it skipped. **Unbind** returns the chest’s page to your backpack. If your backpack has no room for it, the ledger refuses to unbind until you make room.

Chests bound before version 0.5.1 stay bound for free. They are marked **Bound before Ledger Pages**, and unbinding them returns no page.

A page that could not be returned stays in the ledger as a spare. If the server stops between taking a page and saving its binding, the page also stays as a spare. Spare pages pay for your next bindings. **Take back** returns spare pages and any other items the ledger’s own slot kept from older versions. The game does not let you pick up a ledger while it holds pages, so unbind its chests or take the pages back first.

Inventory access is required to read the ledger or move items. Base-edit permission is required to bind, unbind, or take items back from the ledger. Where altar zones overlap, the mod uses the base the game reports. The new version retains existing ledger items and chest bindings. Chests previously bound outside the new 6 m reach need a relay path.

## Inventory and controls

The upper grid combines the contents of the linked chests. The lower grid shows your backpack, including empty slots. Choose **Amount** to move one item or a stack. Pick up an item by its icon and release it over the other grid. The icon follows your grip, its original slot dims, and the destination lights up under your pointer. A held backpack stack shows its quantity. When withdrawing a stack from combined storage, the badge reads **Stack** because the amount depends on which chest supplies it.

Drop a backpack item anywhere on the storage pane to deposit it. The ledger fills matching partial stacks first. When a new stack is needed it favors chests that already hold that item and chooses a chest with room for the amount. Drop a stored item onto an empty or matching backpack slot to withdraw there. **Withdraw** lets the game choose space in your backpack.

**Shift-drag** picks up one physical stack. **Shift-click** moves one stack to the first empty slot in the other inventory. Bound chests are checked in binding order. **Ctrl-click** opens **Split stack** and leaves at least one item behind. **Ctrl-drag** asks for a quantity after you drop the item and keeps the backpack slot you chose when withdrawing. Set the amount with the slider or type a quantity and press Enter. On a controller, focus an item and press the top face button to split.

Use the D-pad to navigate and the normal confirm control to select. The left and right shoulder buttons switch between storage and backpack. The left face button transfers the focused item in the direction of the other inventory. You can also select a stored item, select an empty or matching backpack slot, and activate **Withdraw here**. Open **Keys** beside the search field to enter a search with the controller. Back or right-face Cancel dismisses the current view, then closes the ledger. These controls use the gamepad input Kiln receives through XInput, including compatible Steam Input mappings.

Soft amber motes drift from bound chests into the relay crystals, emerge again, and settle into the ledger’s bronze seal. Each mote takes a slightly different path and pace. Use **Hide particles** at the top of the ledger to hide the motes and relay light in your game. The choice is saved in your Kiln profile. **Show particles** brings them back. Breaking a link stops new motes along that branch. Replacing it restores the saved connections.

Choose **Show range** at the ledger to see its reach in the world for 45 seconds. Amber marks the 6 m chest range and blue the 12 m relay range. The ledger samples the voxel terrain for its outlines. Dots show level guides at relay anchors and wherever terrain sampling has a gap. Alt+L or both bumpers plus the top face button toggles the current survey. Both shortcuts can be rebound in Kiln. Reopen the ledger after changing the network to take a fresh survey.

## Models and UI

The ledger and relay share carved limestone, bronze, and amber. Both models and their matching inventory icons were made in Blender. The fullscreen ledger uses Kiln’s game font and an amber-and-slate theme, with game inventory icons and an item-name search. [Kiln model workflow](https://frostdev.io/kiln/wiki/models) · [Kiln UI themes](https://frostdev.io/kiln/wiki/ui-looks)

- `art/flamebound-ledger.blend` and `art/flame-relay.blend` contain the editable models, materials, and render scenes.
- `assets/models/` and `assets/icons/` contain the runtime source assets.
- `blender -b -t 4 --python art/build_ledger.py` and `blender -b -t 4 --python art/build_relay.py` regenerate the assets. `blender -b -t 4 --python art/build_ledger_page.py` renders the Ledger Page icon.

## Install

The release targets **Kiln 0.2.0-dev.31.30** or newer. The Kiln 0.2.0-dev.32 beta 1 test build is based on 0.2.0-dev.31.24 and does not load it. Import and enable the same release of the mod on the host and all clients, then restart the session. The Kiln launcher cooks the original models and textures locally. [Kiln runtime](https://github.com/frostdev-ops/kiln/releases/tag/v0.2.0-dev.31.30) · [Flamebound Ledger releases](https://github.com/frostdev-ops/kiln-storage-terminal/releases)

Individual drag, quick-move, split, and controller transfers use Kiln’s checked inventory moves on the host, which ship in Kiln itself from 0.2.0-dev.31.30. Joining players need nothing extra. The host checks that the selected item, quantity, and gear instance still match when the move executes. If a slot changed while you dragged, it refuses the transfer. Quick stack, Take all, binding, and Ledger Pages use the stock Kiln inventory service.

## Build from source

Use .NET 10 and the dev.31.30 Kiln CLI to build from source. The NuGet source is pinned to the matching MDK.

The packaged relay shader uses Kiln’s advanced particle hooks. When custom shaders are disabled, Kiln uses the same soft motes on a straight path. After editing `shaders/relay-drift.hlsl`, regenerate its packaged hook with `kiln-vfxcook shader build --mod .`.

```sh
kiln cook .
kiln build -c Release
dotnet test tests -c Release
kiln lint .
kiln pack -c Release -o dist/
```

The dedicated lab verified bindings after restart, transfers through two relays, and checked target slots. For 0.5.1 it also moved real Ledger Pages between a character’s backpack and the ledger, including a full backpack, too few pages, and a restart. The particle shader was validated and rendered offscreen with the game’s shaders. The revised particles were also tested in the game before the visibility toggle was added.

Flamebound Ledger is an unofficial mod for Enshrouded. Source and original mod assets are released under the [MIT license](LICENSE).

## Support

[![Support Kiln and our mods on Ko-fi](https://frostdev.io/kiln/support/ko-fi-banner.png)](https://ko-fi.com/frostdev_ops)

Kiln and our mods are free. If they make your Enshrouded better, you can support us on [Ko-fi](https://ko-fi.com/frostdev_ops).
