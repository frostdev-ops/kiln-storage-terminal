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

`kiln lint .` (0.2.0-dev.32.6) reports KL401 "no item" for `kiln-storage-terminal.flame-relay-sconce`, `-brazier` and
`-hanging` in `content/ledger.json`: those items come from `blocks/relay.json`, which the linter does not read for a data
pack's names (the stone relay passes only because the code names it). Kiln defines the block items and builds the
recipes from them in the game, so these three are expected; anything else it reports is not.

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
