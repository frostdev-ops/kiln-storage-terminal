# Testing Flamebound Ledger

## Offline

```sh
dotnet test tests -c Release
kiln lint .
```

The unit tests load the mod in Kiln.TestKit and check the relay network, the particle wire format and, since 0.7.0,
the four relay looks: their blocks, their cooked model ids, and that each look's flame point sits inside its own amber
crystal in the glTF.

Since 0.8.0 they also check the rules behind the screen (LedgerScreenTests): the stock's order and search, the chest
search and the chest states in words, the foot's message badges, the hint lists per view and device, the tile and slot
grids, short counts, the split amount and that a typed amount moves only on Enter. The screen itself is drawn offline
with Kiln's UI preview (tools/ui-preview in the Kiln repository): the mod's built DLL in a preview scene, with a reading
put into its panel.

The manifest needs Kiln 0.2.0-dev.32.9 or newer (`"dependencies": {"kiln": ">=0.2.0-dev.32.9"}`), and Kiln.TestKit's
loader checks it against the Kiln version of the SDK it comes from. A released SDK knows its version; one packed from an
unreleased Kiln tree says `0.2.0-dev`, which the floor refuses (every test that loads the mod fails with "needs Kiln
>=0.2.0-dev.32.9"). Against such a feed run `dotnet test tests -c Release -p:LedgerKilnFloor=false`; release zips are
packed without that switch.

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
