using Kiln;

namespace KilnStorageTerminal;

/// <summary>
/// What a tip and the inspector show of an item beyond its name and count (0.8.2), as the host's world has it: the game's
/// category, its rarity (a piece of gear: its own; a stored item: the highest of its pieces) and its level (a stored item:
/// the range of its pieces' levels). The host reads it from its item registry and the slots it reads; a joined player's game
/// has no item registry to read it from. Four bytes on the wire, each 0 when that part is unknown (so <c>default</c> is
/// <see cref="None"/>): the category and the rarity as the game's value + 1, the lowest and highest level.
/// </summary>
internal readonly record struct ItemLook(byte Category = 0, byte Rarity = 0, byte LevelMin = 0, byte LevelMax = 0)
{
    internal const int Bytes = 4;
    internal static readonly ItemLook None = default;

    /// <summary>The game's category, when the host knows it and this version does too.</summary>
    internal ItemCategory? CategoryOf => Category > 0 && Enum.IsDefined((ItemCategory)(Category - 1)) ? (ItemCategory)(Category - 1) : null;

    /// <summary>The rarity, when known.</summary>
    internal ItemRarity? RarityOf => Rarity is > 0 and <= 5 ? (ItemRarity)(Rarity - 1) : null;

    internal bool HasLevel => LevelMin > 0;

    internal static ItemLook Of(ItemCategory? category, ItemRarity? rarity, int levelMin = 0, int levelMax = 0)
    {
        byte lo = Level(levelMin), hi = Level(levelMax);
        if (lo == 0 || hi == 0) lo = hi = (byte)Math.Max(lo, hi);
        if (lo > hi) (lo, hi) = (hi, lo);
        return new(category is { } c && (byte)c < byte.MaxValue ? (byte)((byte)c + 1) : (byte)0,
            rarity is { } r && Enum.IsDefined(r) ? (byte)((byte)r + 1) : (byte)0, lo, hi);
    }

    private static byte Level(int level) => (byte)Math.Clamp(level, 0, byte.MaxValue);

    /// <summary>One read slot's look: its type's category from <paramref name="catalog"/> (the host passes
    /// <see cref="Catalog"/>; none: the slot's own facts only), the slot's rarity (else its type's) and, for gear, its
    /// level.</summary>
    internal static ItemLook Of(InventorySlot slot, Func<ItemId, ItemInfo?>? catalog = null)
    {
        if (slot.IsEmpty || slot.Count <= 0) return None;
        var info = catalog?.Invoke(slot.Item);
        return Of(info?.Category, slot.Rarity ?? info?.Rarity, slot.IsGear ? slot.Level : 0, slot.IsGear ? slot.Level : 0);
    }

    /// <summary>Two looks of one item together (a stored item over its stacks): the known category, the higher rarity and
    /// both level ranges.</summary>
    internal ItemLook With(ItemLook other)
    {
        byte lo = !HasLevel ? other.LevelMin : !other.HasLevel ? LevelMin : Math.Min(LevelMin, other.LevelMin);
        byte hi = Math.Max(LevelMax, other.LevelMax);
        return new(Category != 0 ? Category : other.Category, Math.Max(Rarity, other.Rarity), lo, hi);
    }

    internal void Encode(NetWriter w) => w.Byte(Category).Byte(Rarity).Byte(LevelMin).Byte(LevelMax);

    internal static ItemLook Decode(ref NetReader r)
    {
        var look = new ItemLook(r.Byte(), r.Byte(), r.Byte(), r.Byte());
        if (look.Rarity > 5 || look.LevelMin > look.LevelMax || (look.LevelMin == 0) != (look.LevelMax == 0))
            throw new NetFormatException("Invalid item look.");
        return look;
    }

    /// <summary>The host's item registry (none on a joined player's game, and in a test without it).</summary>
    internal static ItemInfo? Catalog(ItemId item)
    {
        try { return item.IsNone || !Items.Available ? null : Items.Get(item); }
        catch (KilnUnavailableException) { return null; }
    }
}
