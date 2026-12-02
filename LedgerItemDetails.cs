using System.Globalization;
using System.Text.RegularExpressions;
using Kiln;

namespace KilnStorageTerminal;

/// <summary>
/// What a tip and the inspector say about an item (0.8.2), closer to the game's own item view: its name (in its rarity's
/// colour), the line under it (the game's caption, else the category), its rarity and level, how many there are where it is
/// shown, a few tags, and the game's description. The host sends the category, rarity and levels (<see cref="ItemLook"/>);
/// the texts are the player's game's own, read on the client (<see cref="LedgerItemTexts"/>). No raw ids anywhere.
/// </summary>
internal sealed record ItemTipText(string Name, ItemRarity? Rarity, string? TypeLine, string? Meta, string? Count, string? Tags,
    string? Description);

internal static partial class ItemDetails
{
    /// <summary>A tip's description: at most this many characters (the inspector shows all of it).</summary>
    internal const int TipDescription = 180;

    internal static string? CategoryWord(ItemCategory? category) => category switch
    {
        ItemCategory.Customization => "Customization",
        ItemCategory.Equipment => "Armour",
        ItemCategory.Weapons => "Weapon",
        ItemCategory.Tools => "Tool",
        ItemCategory.Instrument => "Instrument",
        ItemCategory.FishingRod => "Fishing rod",
        ItemCategory.BuildTools => "Building tool",
        ItemCategory.Consumables => "Consumable",
        ItemCategory.Ammunition => "Ammunition",
        ItemCategory.Materials => "Material",
        ItemCategory.Blueprints => "Blueprint",
        ItemCategory.Currency => "Currency",
        ItemCategory.Collectibles => "Collectible",
        ItemCategory.AnimalFood => "Animal food",
        ItemCategory.WeaponGem => "Weapon gem",
        ItemCategory.ColorPalette => "Dye",
        _ => null
    };

    internal static string RarityWord(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Common => "Common",
        ItemRarity.Uncommon => "Uncommon",
        ItemRarity.Rare => "Rare",
        ItemRarity.Epic => "Epic",
        ItemRarity.Legendary => "Legendary",
        _ => "Unknown rarity"
    };

    /// <summary>"Level 12", or "Levels 5–12" for a stored item whose pieces differ; null without a level.</summary>
    internal static string? LevelText(ItemLook look) => !look.HasLevel ? null
        : look.LevelMin == look.LevelMax ? $"Level {look.LevelMin}" : $"Levels {look.LevelMin}–{look.LevelMax}";

    /// <summary>The rarity and level line ("Rare · Level 12"); null when neither is known. For <paramref name="several"/>
    /// pieces of gear (a stored item) the rarity is the highest of them: "Up to Epic · Levels 5–12".</summary>
    internal static string? Meta(ItemLook look, bool several = false)
    {
        var level = LevelText(look);
        string? rarity = look.RarityOf is { } r ? several && look.HasLevel ? $"Up to {RarityWord(r)}" : RarityWord(r) : null;
        return rarity is null ? level : level is null ? rarity : $"{rarity} · {level}";
    }

    /// <summary>The line under the name: the game's caption for the item ("Two-Handed Sword"), else its category's word.</summary>
    internal static string? TypeLine(string? caption, ItemLook look) =>
        !string.IsNullOrWhiteSpace(caption) ? caption.Trim() : CategoryWord(look.CategoryOf);

    /// <summary>The small tags under a tip: the category when the caption took the type line, and states the game shows.</summary>
    internal static string? Tags(string? caption, ItemLook look, bool equipped = false, bool broken = false)
    {
        var tags = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(caption) && CategoryWord(look.CategoryOf) is { } word &&
            !string.Equals(word, caption.Trim(), StringComparison.CurrentCultureIgnoreCase))
            tags.Add(word);
        if (equipped) tags.Add("Equipped");
        if (broken) tags.Add("Broken");
        return tags.Count == 0 ? null : string.Join(" · ", tags);
    }

    /// <summary>How many, where: "1,234 in the ledger", "20 in this slot" (none for one single piece: the name says it).</summary>
    internal static string? CountLine(long count, bool single, string where) =>
        count <= 0 || single && count == 1 ? null : $"{count.ToString("N0", CultureInfo.CurrentCulture)} {where}";

    /// <summary>A description cut for a tip: whole words, at most <paramref name="max"/> characters and an ellipsis.</summary>
    internal static string? Cut(string? text, int max = TipDescription)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = Spaces().Replace(text.Trim(), " ");
        if (text.Length <= max) return text;
        int cut = text.LastIndexOf(' ', Math.Max(0, max - 1));
        return (cut > max / 2 ? text[..cut] : text[..(max - 1)]).TrimEnd(' ', ',', ';', ':') + "…";
    }

    /// <summary>A game text without its markup (&lt;b&gt;, &lt;color=...&gt;, ...).</summary>
    internal static string? Plain(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var plain = Spaces().Replace(Markup().Replace(text, ""), " ").Trim();
        return plain.Length == 0 ? null : plain;
    }

    internal static ItemTipText Tip(string name, ItemLook look, string? caption, string? description, string? count,
        bool equipped = false, bool several = false) =>
        new(name, look.RarityOf, TypeLine(caption, look), Meta(look, several), count, Tags(caption, look, equipped), Cut(description));

    [GeneratedRegex(@"<[^<>]{1,64}>")]
    private static partial Regex Markup();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>
/// The player's game's texts for items, kept a while: the caption (the game's line under an item's name) and the
/// description, in the language the game shows. Both are read without waiting (Kiln reads a language's table in the
/// background on its first use), so a text that is not there yet is asked again a little later. A change of the game's
/// text language (<see cref="Content.TextLanguage"/>) forgets every kept text, so they are read again in the new one.
/// Render thread.
/// </summary>
internal sealed class LedgerItemTexts
{
    internal const long RetryMs = 2000;
    private const int MaxEntries = 512;
    private readonly Func<ItemId, string?> _caption;
    private readonly Func<ItemId, string?> _description;
    private readonly Func<string?> _language;
    private readonly Dictionary<ItemId, Entry> _cache = [];
    // the language the kept texts are in (null: the game's texts are not available)
    private string? _cachedIn;

    private sealed record Entry(string? Caption, string? Description, long ReadAt);

    internal LedgerItemTexts(Func<ItemId, string?>? caption = null, Func<ItemId, string?>? description = null,
        Func<string?>? language = null)
    {
        _caption = caption ?? GameCaption;
        _description = description ?? GameDescription;
        _language = language ?? GameLanguage;
    }

    /// <summary>The caption and description of <paramref name="item"/> (the item the game shows), null where it has none or
    /// the game's text is not read yet.</summary>
    internal (string? Caption, string? Description) Of(ItemId item, long now)
    {
        if (item.IsNone) return (null, null);
        var language = Language();
        if (!string.Equals(language, _cachedIn, StringComparison.Ordinal))
        {
            // the player switched the game's language: the kept texts are in the old one
            _cache.Clear();
            _cachedIn = language;
        }
        if (_cache.TryGetValue(item, out var known) &&
            (known.Caption is not null && known.Description is not null || now - known.ReadAt < RetryMs))
            return (known.Caption, known.Description);
        if (_cache.Count >= MaxEntries) _cache.Clear();
        var entry = new Entry(known?.Caption ?? Read(_caption, item), known?.Description ?? Read(_description, item), now);
        _cache[item] = entry;
        return (entry.Caption, entry.Description);
    }

    internal void Clear() => _cache.Clear();

    private static string? Read(Func<ItemId, string?> source, ItemId item)
    {
        try { return ItemDetails.Plain(source(item)); }
        catch (KilnUnavailableException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private string? Language()
    {
        try { return _language(); }
        catch (KilnUnavailableException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string? GameLanguage() => Content.TextLanguage;

    private static string? GameCaption(ItemId item) =>
        Items.TextTags(item) is { Caption: not 0 } tags ? Content.TextIn(tags.Caption, null) : null;

    private static string? GameDescription(ItemId item) => Items.Description(item);
}

/// <summary>
/// The game's own item view of an item, when the player looked at that item in the game's inventory in this session: the
/// lines its detail panel drew (power, armour, the stats a spell or tool shows), as Kiln captures them
/// (<c>Ui.Values.ItemDetail</c>). Nothing when the capture is off or the item was not looked at. Kept a second per item.
/// </summary>
internal sealed class LedgerGameView
{
    private const long KeepMs = 1000;
    private const int MaxLines = 14;
    private readonly Dictionary<(ItemId, int, ItemRarity?), (long At, string[] Lines)> _seen = [];

    internal string[] Lines(ItemId item, string name, ItemLook look, long now)
    {
        if (item.IsNone) return [];
        int level = look.HasLevel && look.LevelMin == look.LevelMax ? look.LevelMin : 0;
        var rarity = look.HasLevel && look.LevelMin == look.LevelMax ? look.RarityOf : null;
        var key = (item, level, rarity);
        if (_seen.TryGetValue(key, out var kept) && now - kept.At < KeepMs) return kept.Lines;
        if (_seen.Count >= 64) _seen.Clear();
        var lines = Read(item, name, level, rarity);
        _seen[key] = (now, lines);
        return lines;
    }

    internal static string[] Of(IEnumerable<string?> texts, string name)
    {
        var lines = new List<string>();
        foreach (var text in texts)
        {
            if (ItemDetails.Plain(text) is not { } line || string.Equals(line, name, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (lines.Count > 0 && lines[^1] == line) continue;
            lines.Add(line);
            if (lines.Count >= MaxLines) break;
        }
        return lines.ToArray();
    }

    private static string[] Read(ItemId item, string name, int level, ItemRarity? rarity)
    {
        try
        {
            if (!Capabilities.Is(Ui.Values.ItemDetailCapability)) return [];
            var detail = Ui.Values.ItemDetail(item, level > 0 ? level : null, rarity);
            return detail is { Ok: true, Snapshot: { } snapshot } ? Of(snapshot.Lines.Select(line => line.Text), name) : [];
        }
        catch (KilnUnavailableException) { return []; }
        catch (InvalidOperationException) { return []; }
    }
}
