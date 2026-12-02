using System.Text.Json.Nodes;
using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.7.2: every recipe of the mod is listed at the Alchemist as soon as the world has the Alchemist.
//
// A recipe without a knowledge requirement (Kiln's default "unlock": "always") is shown by the game's crafting menu only
// once the player has picked up one of its ingredients: the game's rule for requirement-less recipes. Paper, Leather,
// Bronze Bars, Amber, Wax and Copper Bars all have that lock in the game's item knowledge (recipe lock, Pickup trigger),
// and the pickups are player knowledge kept in the world's save, so a character that had not picked up any of them in
// that world saw none of the six recipes (0.6.0 to 0.7.1), whatever it carried in from another world, while the
// Alchemist's own recipes showed. "unlock": "base" copies the requirement of the base recipe instead: the Alchemist
// Apprentice Set's, which is the Alchemist's own unlock (NPC_Workshop_Alchemist01's unlockRequirement, SimpleBool
// 0x6da00be7 = 1; the same in the game's data from October 2026 to the 2026-12-01 updates, client and dedicated
// server). Needs nothing newer than Kiln 0.2.0-dev.31.35, which reads "base" and "unlock" in a data pack.
public sealed class RecipeUnlockTests
{
    private const string Mod = "kiln-storage-terminal";
    private const string Alchemist = "0xc86873f9";
    private const string OtherFurniture = "0xc86873f9/a8419106-81c9-46e8-86ea-ef45c884ba21";
    private const string Resources = "0xc86873f9/cf73af1a-9618-422f-ba2f-32a332a23787";
    // A recipe of the Alchemist's starting tier (Alchemist Apprentice Set), whose requirement is the Alchemist's unlock, and
    // which asks for no props, levels or water: only its requirement and its sheltered bed differ from a recipe without a base.
    private const string UnlockedWithTheAlchemist = "Armor_T1_Grassland_Apprentice_Boots";
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "KilnStorageTerminal.mod");

    private static readonly string[] Relays = ["flame-relay", "flame-relay-sconce", "flame-relay-brazier", "flame-relay-hanging"];

    private static JsonArray Recipes() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "content/ledger.json")))!["recipes"]!["add"]!.AsArray();

    /// <summary>The recipe that makes <paramref name="item"/> (a block or item name without the mod's prefix).</summary>
    internal static JsonNode Recipe(string item) =>
        Recipes().Single(r => (string?)r!["outputs"]![0]!["item"] == $"{Mod}.{item}")!;

    [Fact]
    public void EveryRecipeUnlocksWithTheAlchemistNotWithItsIngredients()
    {
        var recipes = Recipes();
        Assert.Equal(6, recipes.Count);
        foreach (var r in recipes)
        {
            var name = (string?)r!["name"];
            Assert.Equal(Alchemist, (string?)r["station"]);
            Assert.Equal(UnlockedWithTheAlchemist, (string?)r["base"]);
            Assert.Equal("base", (string?)r["unlock"]);
            // A recipe without a base asks for no sheltered bed (Kiln clears it): 0.7.1's recipes did not, and these don't.
            Assert.False((bool)r["fields"]!["requiresSheltered"]!, name);
            Assert.Equal(new[] { "requiresSheltered" }, r["fields"]!.AsObject().Select(f => f.Key));
            Assert.Null(r["duration"]);
            Assert.Null(r["water"]);
            Assert.Single(r["outputs"]!.AsArray());
            Assert.Equal(1, (int)r["outputs"]![0]!["count"]!);
        }
        Assert.Equal(recipes.Count, recipes.Select(r => (string?)r!["guid"]).Distinct().Count());
        Assert.Equal(recipes.Count, recipes.Select(r => (string?)r!["name"]).Distinct().Count());
    }

    [Fact]
    public void TheRecipesKeepTheirTabsAndCosts()
    {
        Assert.Equal(OtherFurniture, (string?)Recipe("flamebound-ledger")["menuGroup"]);
        Assert.Equal(Resources, (string?)Recipe("ledger-page")["menuGroup"]);
        Assert.Equal("Material_T4_Paper:6,Material_T3_Leather:4,Material_T3_Bronze_Bar:2,Material_T2_Amber:2", Costs(Recipe("flamebound-ledger")));
        Assert.Equal("Material_T4_Paper:1,Material_T1_Wax:1", Costs(Recipe("ledger-page")));
        foreach (var relay in Relays)
        {
            Assert.Equal(OtherFurniture, (string?)Recipe(relay)["menuGroup"]);
            Assert.Equal("Material_T2_Copper_Bar:2,Material_T2_Amber:2,Material_T1_Wax:1", Costs(Recipe(relay)));
        }
    }

    [Fact]
    public void TheRelayRecipesKeepTheIdentityTheirBlocksGaveThem()
    {
        // 0.7.1 made them from blocks/relay.json: same GUID and name, so the recipe ids (and Kiln's record of them for the
        // crafting menu's "new" mark) stay what they were.
        foreach (var relay in Relays)
        {
            var r = Recipe(relay);
            Assert.Equal($"{Mod}.{relay}.recipe", (string?)r["name"]);
            Assert.Equal(BlockIds.Derive(Mod, "recipe", relay).ToString(), (string?)r["guid"]);
        }
        // The GUIDs Kiln 0.2.0-dev.32.8 logged for 0.7.1's recipes in a player's game ("new content: recipe ... defined").
        Assert.Equal("b9ee38b9-0ef0-597b-99fa-282f7f1cf894", (string?)Recipe("flame-relay")["guid"]);
        Assert.Equal("c78ee952-a2d9-5a3e-9498-f1a2d0d97637", (string?)Recipe("flame-relay-sconce")["guid"]);
        Assert.Equal("74727122-7140-5efe-a315-b71639c4e47c", (string?)Recipe("flame-relay-brazier")["guid"]);
        Assert.Equal("493b2d8b-d836-5e01-ac86-6f94334bb8d5", (string?)Recipe("flame-relay-hanging")["guid"]);
        Assert.Equal("641cf44f-668f-57e5-a39a-1a0eddc6ff2a", (string?)Recipe("flamebound-ledger")["guid"]);
        Assert.Equal("23755a3c-57e6-5977-bc3c-429ac78296fc", (string?)Recipe("ledger-page")["guid"]);
    }

    private static string Costs(JsonNode recipe) =>
        string.Join(",", recipe["inputs"]!.AsArray().Select(i => $"{(string?)i!["item"]}:{(int)i["count"]!}"));
}
