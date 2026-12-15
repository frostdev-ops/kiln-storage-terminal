# Testing Flamebound Ledger

## Offline

```sh
dotnet test tests -c Release
kiln lint .
```

The unit tests load the mod in Kiln.TestKit and check the relay network, the particle wire format and, since 0.7.0,
the four relay looks: their blocks, their cooked model ids, and that each look's flame point sits inside its own amber
crystal in the glTF. Since 0.7.2 they also check the six recipes in `content/ledger.json`: each unlocks with the
Alchemist (`"unlock": "base"` from the Alchemist Apprentice Set), keeps its tab and cost, and the relays keep the GUIDs
their blocks gave them (the GUIDs Kiln 0.2.0-dev.32.8 logged for 0.7.1's relay recipes).

`kiln lint .` up to 0.2.0-dev.32.15 reports KL401 "no item" for `kiln-storage-terminal.flame-relay-sconce`, `-brazier` and
`-hanging` in `content/ledger.json`: those items come from `blocks/relay.json`, which that linter does not read for a data
pack's names (the stone relay passes only because the code names it). Kiln defines the block items and builds the
recipes from them in the game, so these three are expected. The 0.2.0-dev.32.24 and 32.25 linters read the blocks and report only
KL502 infos for the cooked textures (the cook makes them on the player's machine); anything else it reports is not expected.

Since 0.8.0 they also check the rules behind the screen (LedgerScreenTests): the stock's order and search, the chest
search and the chest states in words, the foot's message badges, the hint lists per view and device, the tile and slot
grids, short counts, the split amount and that a typed amount moves only on Enter. The screen itself is drawn offline
with Kiln's UI preview (tools/ui-preview in the Kiln repository): the mod's built DLL in a preview scene, with a reading
put into its panel.

The manifest and TestKit require Kiln 0.2.0-dev.33.5 or newer. The pinned 33.5 SDK supplies API 0.2.62 and the `kilnBuild` stamp. Server and client use Ledger channel 11. Upgrade both together.

### Cross-base links (0.10.0)

The focused filter is `FullyQualifiedName~CrossBase`. The real TestKit loader checks registration, server settings and manifest fields. `CrossBaseWorld` supplies in-memory Kiln services to the production server handlers. Writes round-trip through JSON, and a move callback can revoke membership or disconnect a reader between steps. These tests exercise target discovery, binding, reads, moves, refunds, reloads, overlapping altars, cycles, stale visits, chain breaks and message budgets. `CrossBaseReviewTests` also holds transactions open across cancellation and world teardown, changes the home base mid-withdrawal, round-trips a legacy paid binding, and checks the pulse sent to an observer alone at a relay outpost. They do not exercise the native transaction, streaming, the game client or an actual save.

Existing `flamebound-ledger.bindings` data accepts optional links and chest base anchors. Each link records altar GUIDs at both ends and the target prop's placement when applicable. World authorizations use `flamebound-ledger.base-claims` version 1. Only explicit operator actions create them. A link never grants another reader permission. Entity numbers, temporary base indices and display names are unsuitable for saved ownership. A link whose last matching altar is gone needs a new link. New same-base bindings still work without membership services. A previously remote binding keeps its authorization checks when the bases overlap.

Channel 11 paginates nearby chests and link targets within the negotiated byte limit. The server keeps only the current page of witnesses. A nearby scan reports occupied binding slots so the client can show the correct batch size without hiding individual choices. A reading too small for even shortened binding names keeps the link list available for removal.

### Chest view and nicknames (0.8.1)

`ChestViewTests` checks the 0.8.1 messages (channel version "9"): a rename and a reading that names a bound chest round
trip, and a request is refused when it names a chest it may not, carries a nickname it may not, or carries one with a
control character or over 48 bytes; a take from a chest names its chest and chest slot, never a backpack slot or an item
instance, and takes one item or (quantity 0) the whole stack. A reading carries the picked chest's slots (ordinary slots
only, in order, empty ones counted, at most 512) and refuses rows out of order, past the chest's slots, without an item,
count or slot, or a view on a reply without the ledger's contents. At Kiln's smallest message limit (1 KiB) 32 nicknamed
bindings stay actionable: the chest's stacks give way first (the view says so), then names are cut, the nickname keeping
at least half; 40 bindings still fit with 3 bytes of names each. The stock comes before a chest's stacks when only one
fits, and a chest's stacks still come when the stock is too large either way. The largest list (128 bindings with the
longest names and nicknames), 4,096 stock rows and a full 512-slot chest fit the channel's limit.

Saved bindings: 0.8.0's shape (no `Nickname`) reads as no nickname, through JSON and on a ledger in Kiln.TestKit, and a
ledger whose bindings hold an empty, untrimmed, control-character or over-long nickname is refused as invalid. The
host's checks for Rename and for a take from a chest are tested as far as the kit goes (no base service): the reader's own
visit, its request order and the change window. The screen's rules: the Chests search matches a chest's own name or its
nickname, a chest's slots are read once per pick after the host's 350 ms reading limit and a 200 ms settle (a reading that
comes back without them is not repeated, and a chest picked or shown again is read again before its old slots are offered),
cells sit at their slots with names made once, and the hints for the chest view. A drag's held icon is the size of the icon
it was picked up by (a stored item's 58-unit well, also inside a taller tile at a larger text size, or a backpack slot),
keeps the grab point of a press on that icon, is held a quarter of its side in from its top-left corner after a press
anywhere else on the tile (its name, its margins), scales its grab with an icon the screen makes smaller, and stays on
screen.

`BackpackSlotTests` (0.8.1, the owner's backpack): a slot the game left an old item id in at count 0 (`InventorySlot.IsEmpty`)
is sent as an empty slot and the whole 56-slot backpack decodes as a joined player's client does (a row with an item and no
count is still refused: what kept joined players' backpacks from arriving since 0.5.0); every slot keeps its place, equipped
ones flagged; a full backpack of flagged pieces fits Kiln's smallest message limit. The host refuses to deposit a ghost or an
equipped piece and takes a ghost as an empty target, never an equipped one; the reader's view does the same. Stock and a
chest's view leave ghosts out and mark single pieces; unknown or equipped flags on stock or chest rows are refused. Single
pieces have no count plate (a stack of one keeps its "1"), the held icon of one has no count, and the backpack and a chest
keep the game's eight columns.

0.8.1 test builds made before the single-piece and equipped flags changed the channel-9 rows: don't mix them with later
0.8.1 builds on one host and its players (never published; every 0.8.1 build says channel version 9).

Not verified offline, only in a game: drawing the slot grid, the rename box, a held icon and the eight-column backpack,
which slots the game marks equipped (eternal spells chosen as ammunition, by the owner's report), a take moving the items (Kiln's checked
moves are not modelled by the kit), Esc / B in the rename box, and typing a nickname with a controller (Steam's keyboard).

### Views and tooltips (0.8.2)

`ItemViewsTests` checks the Items tab's three views: Tiles keep 0.8.0's grid, Icons are square slots of at most 64 units
with more to a row, List rows are at least 360 units wide and one line (grown with the text size) tall; a stored item's icon
(the one a drag holds it by) sits inside its cell in each view; the picker's names are the views in order; a panel switches
views and an unknown one is ignored; the Items hints are the same in every view. The choice round trips through the
client config (`itemsView`, written as its name, Tiles by default and for an unknown value), a change from elsewhere
applies, and a choice on its way to the file is not taken back by another entry's save. A pick on the render thread while
the tick thread raises another entry's change (3000 rounds, the pick timed to land inside the change) ends with the
screen and the file on the same view every round; 0.8.2's first build lost the pick in some rounds (the screen on the
old view, the file on the new one). A switch keeps the first item in
view first (with the same part of its row above the top), scrolls a picked item below the view up to its bottom and one
above down to its top, leaves the view when the pick is in it or no longer listed, and shows the top of a pick taller than
the view.

The look (channel version "10"): four bytes, zero for an unknown part, so the default is none and Customization is not;
levels form a range, clamped to a byte; a slot's look is its registry category, its own rarity (else its type's) and, for
gear only, its level; a stored item's is the highest rarity and the range of levels over its stacks (ghosts left out); it
round trips on stock, chest and backpack rows, and a bad rarity or level range is refused. The tooltip's words: the rarity
and level line ("Up to Epic · Levels 5–12" for several pieces), the type line (the game's caption, else the category), the
tags, the count line, markup removed from the game's texts, a tip's description cut at a word, and no ids; names take their
rarity's colour from Uncommon up; a tip goes under its cell, else over it, else beside it, always inside the window. The game's
texts not read yet are asked again after 2 seconds (what was read is kept), a change of the game's text language reads
them again (none kept from the old language), and the game's item view lines leave out the name and repeats. A tip's
wrapped lines are kept per scale, text scale and settings revision: lines wrapped at 80 % are not reused at 100 % (where
they would be too wide), nor after a font change at the same size.

Not verified offline, only in a game: drawing the three views, the picker and the tooltips (the rarity colour on the
names, through a theme override of the text's colour token), the game's caption and description in a joined player's
game and in other languages, the host's looks on a dedicated server (which reads the item registry), the game item view
lines (Kiln's `ui.item_detail` capture after the player inspects an item in the game's inventory), and the choice kept in
the real client config across a restart.

### Moves within the backpack (0.8.2)

`BackpackMoveTests` checks moves within the reader's backpack, which the host makes with Kiln's `Items.MoveWithin` (Kiln
0.2.0-dev.32.11): a move (a stack into an empty slot, onto the same item, onto another item or a piece of gear, a piece
into an empty slot) round trips with both slots as the reader saw them, and a request is refused for the same slot twice,
no target, a count outside 1 to the stack's, a piece counted as more than one, an empty target with a count or a piece, a
piece without its stamp, or a chest's fields; other item requests carry no target. A backpack reading says whether the
host moves within it (needs a newer Kiln, off now, available), across its parts at Kiln's smallest message limit, and an
unknown or contradictory value is refused. The host's checks before Kiln is asked: equipped slots stay (either side),
gear Kiln cannot check by its stamp and slots of other pages are refused, a slot that no longer holds what the reader saw
(another count, a ghost, another item or piece, an item where the reader saw none) is "changed", part of a stack onto
another item is "no room", and an empty slot that keeps an old item id is empty. Each Kiln result becomes one answer
(moved, merged in part, no room, changed, refused, off), all but "off" with a fresh reading. A move needs the reader's own
visit, in order (TestKit has no base service, so a valid one stops at the reader's checks). The gestures: a drag moves,
merges or swaps the whole stack, Shift half of it (rounded up), never onto a full stack (when the reader knows the max
stack) and never part of a stack onto another item; pieces of one item swap; equipped and unchecked gear stay; every
planned move is a valid request the host takes as it is; the drop's tip and each answer's message; the carried stack's
hints. The binding: Kiln 32.11's `MoveWithin` signature binds and calls through, an older `Items` or another signature
leaves the moves off and says it needs 32.11, and on the Kiln 32.24 the tests build with (since 0.9.0) the binding finds
`MoveWithin`, while the test kit runs no moves, so they are off and say they are not available right now.

Untested offline: a successful real move. No test has run the ledger's host Rearrange against a running Kiln; the test
kit's `Items.MovesWithinAvailable` is false, so the call through to Kiln is tested only with a stand-in `Items` class of
32.11's signature (the signature 32.24 still has).

Not verified offline, only in a game: Kiln's move itself (host-tested by Kiln only), the drag, Shift-drag, the amount box
and the controller's carry in the ledger, which empty slots the game's selection still names (Kiln refuses those), and
the moves on a dedicated server and for a joined player.

### Collision regression (0.8.0)

`LedgerCollisionTests` compares the placed box, the item's placement collider and the placement AABB with all corners
of the Ledger glTF's mesh bounds after node rotation and translation (X mirrored into game space), rounded outward to
one millimetre. It also checks the new geometry-specific Jolt hash and the unchanged template GUID and storage slot.
The regression failed before the override and passes with it. The original chest was read with Kiln's read-only KFC
reader: `Prop_Storage_24_T1_Box` places `Prop_Decoration_T1_Storage_24`, with one static box in collider group 0, shape
0, for both server and client. Its top is 1.008748 m; the Ledger model's top is 0.687388 m. The new box's top is 0.688 m.
`content/ledger.json` sets the same reflected fields as Kiln's published `PropBlock` collider compiler, retaining the
chest's inventory components, collision flags and the mod's released item/template GUIDs. The shape's new hash is
FNV-1a of `BlockIds.Derive("kiln-storage-terminal", "collider",
"flamebound-ledger:box:0,0.347,0.03:0.438,0.341,0.308")`; update it if the geometry changes.

The four relay blocks already use `visual.model` without `visual.like`: Kiln 32.9 derives their bounds and collision
from those glTFs (a box for floor/wall looks, the enclosing capsule for the hanging look). They need no raw overrides.
`assets/physics.json` is for cloth and bone chains, not a placed prop's solid collision. No model cook or game launch
was used for this fix; actual jumping/standing behaviour and already-placed Ledgers are unverified in a game client.

## In the game (0.7.2 recipe unlock)

Use a world that has the Alchemist and a character that has not picked up Paper, Leather, Bronze Bars, Amber, Wax or
Copper Bars in that world (free crafting off). The game keeps those pickups per world: a character that carries these
materials in from another world still counts as never having picked them up here, which is how a player carrying 111
Copper Bars saw none of the recipes with 0.7.1.

1. At the Alchemist, Other Furniture lists the Flamebound Ledger and the four Flame Relay looks, and Resources lists the
   Ledger Page, whenever the menu lists the Alchemist Apprentice Set. With 0.7.1 that character saw none of them.
2. Each can be crafted for its usual cost, with no sheltered spot needed and no wait, as in 0.7.1.
3. Before the Alchemist is unlocked in a world, none of them is listed, like the Alchemist Apprentice Set.
4. Dedicated server, 0.7.2 on the server and in the player's game: the same lists in the joined player's game, and
   crafting gives the item (the server crafts by recipe id, and 0.7.2 keeps every id).

## In the game (0.7.0 relay looks)

What only a real game shows. Use a world with a Flame Altar base, a placed Flamebound Ledger and a bound chest.

1. At the Alchemist (Other Furniture), the Flame Relay, Flame Relay Sconce, Flame Relay Brazier and Hanging Flame Relay
   are listed with their own icons, each for 2 Copper Bars, 2 Amber and 1 Wax.
2. Sconce: the ghost under the cursor snaps to a wall only, faces out of it, and is the bracket with the crystal (not a
   banner). Placed, its back plate sits flat on the wall.
3. Brazier: places on the floor like the stone relay; the ghost is the brazier.
4. Hanging relay: the ghost snaps to a ceiling only and hangs down from it on its chain; placed, the ceiling rose touches
   the ceiling.
5. Place one of each look, each within 12 m of the ledger or a connected relay, and a chest near each. **Find chests**
   lists those chests; **Show range** draws a chest ring around every relay, the hanging one and the sconce included.
6. Bind a chest near the sconce and one near the hanging relay. The amber motes leave each chest, enter the crystal of
   the look it passes (in front of the sconce's wall plate, inside the hanging cage, above the brazier's embers), and
   settle into the ledger's seal. Each relay's crystal glows where its crystal is.
7. Chain looks: ledger, then a sconce, then a hanging relay 12 m further, then a chest by the last one. The chest reads
   in the ledger; pick up the middle relay and it reads Out of reach; put it back and it returns.
8. A world with Flame Relays placed by 0.6.0: they still stand as the stone relay, still link, and their chests still
   read in the ledger.
9. Dedicated server: the server's `kiln/logs/kiln.log` may warn that the relay's iconModel or cursorModel is not a
   model the game has loaded. That is Kiln, not the mod, and goes away with Kiln 0.2.0-dev.32.3.
