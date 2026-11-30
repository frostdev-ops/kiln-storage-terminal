using Kiln;

namespace KilnStorageTerminal;

// What the game shows for an item in an inventory (0.6.0, fix for Oryx593's report). A building tool's slot holds the
// shape or brush last picked with it: the Construction Hammer's slot holds e.g. Blueprint_Terrain_05m ("Single Terrain
// Block 0,5m"), the Decay Tool's Building_Decay_Shape_Big ("Big Shape"). The game's item view shows such an item as its
// tool (docs/re/building.md, "In an inventory" and "The pick"), while Kiln's Items.DisplayName and ui.ItemIconTrimmed
// name and draw the item in the slot. The ledger keeps the real item for moves and shows the tool's name and icon.
internal static class LedgerItemFaces
{
    internal const string Hammer = "Tool_Quickbuilder_Hammer";
    internal const string DecayTool = "Tool_Building_Decay";
    internal const string OvergrowthTool = "Tool_Building_Overgrowth";
    private const uint BlueprintFlag = 0x8;

    /// <summary>The tool's debug name for an item the game shows as that tool, null for an item shown as itself.</summary>
    internal static string? ToolOf(string debugName, uint flags)
    {
        if (debugName.StartsWith("Building_Decay_Shape", StringComparison.Ordinal)) return DecayTool;
        if (debugName.StartsWith("Building_Overgrowth_Shape", StringComparison.Ordinal)) return OvergrowthTool;
        // Every other blueprint (building and terrain shapes, a mod's shapes too) shows as the Construction Hammer. The
        // tools themselves (the hammer, its improved form) show as themselves.
        if ((flags & BlueprintFlag) != 0 && !debugName.StartsWith("Tool_", StringComparison.Ordinal)) return Hammer;
        return null;
    }

    /// <summary>The item the game shows for <paramref name="item"/>: the item itself unless it is a tool's shape or brush.
    /// Host side (needs the item registry).</summary>
    internal static ItemId Shown(ItemId item)
    {
        try
        {
            if (item.IsNone || !Items.Available || Items.Get(item) is not { } info ||
                ToolOf(info.Name, info.Flags) is not { } tool ||
                Items.Lookup(tool) is not { } shown || !string.Equals(shown.Name, tool, StringComparison.Ordinal))
                return item;
            return shown.Id;
        }
        catch (KilnUnavailableException) { return item; }
    }
}
