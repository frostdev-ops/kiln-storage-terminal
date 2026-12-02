using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// The ledger's pieces on top of Kiln's UI kit (UiKit, 0.2.0-dev.32.9): the item slot of the game's inventory, an item's or the
// mod's picture in the inspector's motif, counts that fit a slot, and the foot buttons Kiln's own pages place. Everything
// takes its colours from the tokens and its art from the game (read by Kiln at run time), so the ledger follows Kiln's look
// and the player's size and text settings. Render thread only.
internal static class LedgerLook
{
    internal const string ModId = "kiln-storage-terminal";
    /// <summary>A bound or nearby chest: the game's crate (its building blocks' icon; Kiln's emblem where the build has none).</summary>
    internal const string ChestIcon = "icons.crafting.blocks";
    /// <summary>The ledger's reach and range guides: the game's Flame Altar.</summary>
    internal const string ReachIcon = "icons.baseInfo.iconFlameAltar";

    /// <summary>The kit's inspector head, with the caller's cached mod icon or an item's shared icon.</summary>
    internal static float InspectorHead(UiKit k, UiRect info, UiImage? picture, string caption, string heading) =>
        k.InspectorTop(info, picture, caption, heading);

    /// <summary>An item's icon as the game draws it in an inventory, <paramref name="size"/> pixels square at (x, y) screen
    /// pixels; Kiln's emblem where item icons are not drawn here (a build without them, an offline preview), never a blank.</summary>
    internal static void Item(UiKit k, ItemId face, float x, float y, float size)
    {
        if (!face.IsNone && Ui.ItemIconsAvailable)
        {
            k.At(x, y);
            k.Draw.ItemIconTrimmed(face, Math.Max(1, size));
            return;
        }
        Emblem(k, x + size * 0.12f, y + size * 0.12f, size * 0.76f, k.TokenColor(UiToken.Trim, 0.75f));
    }

    /// <summary>Kiln's emblem (a diamond in a diamond), as <see cref="UiKit.IconOr"/> draws it in place of missing art.</summary>
    internal static void Emblem(UiKit k, float x, float y, float size, Color tint)
    {
        float cx = x + size / 2, cy = y + size / 2;
        k.Diamond(cx, cy, size * 0.62f, tint);
        k.Diamond(cx, cy, size * 0.62f - k.U(4), k.TokenColor(UiToken.Panel));
        k.Diamond(cx, cy, size * 0.26f, tint);
    }

    /// <summary>The game's item slot: its dark ground (the slot mask), lit while the pointer is on it, the slot outline and a
    /// hairline edge; a chosen slot keeps a gold outline. The focus outline is <see cref="UiKit.Focus"/>'s.</summary>
    internal static void Slot(UiKit k, float x0, float y0, float x1, float y1, bool hovered, bool chosen = false) =>
        k.ItemSlot(x0, y0, x1, y1, null, chosen, new UiItem { Hovered = hovered });

    /// <summary>A count in a slot's corner on a dark plate: the whole number while it fits, else a short one ("12.4k").</summary>
    internal static void Count(UiKit k, float right, float bottom, float room, long count, UiLayer layer = UiLayer.Window)
    {
        var text = count.ToString("N0", CultureInfo.CurrentCulture);
        const float size = 17;
        var (w, h) = k.Measure(text, GameTextStyle.UiSecondary, size);
        if (w > room)
        {
            text = Short(count);
            (w, h) = k.Measure(text, GameTextStyle.UiSecondary, size);
        }
        CountPlate(k, right, bottom, text, w, h, layer);
    }

    /// <summary>A short word ("Stack", "Split") or number in a slot's corner on the dark plate.</summary>
    internal static void Label(UiKit k, float right, float bottom, string text, UiLayer layer = UiLayer.Window)
    {
        var (w, h) = k.Measure(text, GameTextStyle.UiSecondary, 17);
        CountPlate(k, right, bottom, text, w, h, layer);
    }

    private static void CountPlate(UiKit k, float right, float bottom, string text, float w, float h, UiLayer layer)
    {
        float pad = k.U(4), x0 = right - w - 2 * pad, y0 = bottom - h - k.U(2);
        k.Draw.DrawRect(layer, x0, y0, right, bottom, k.TokenColor(UiToken.PanelDark, 0.86f));
        k.Text(right - pad, y0 + k.U(1), text, GameTextStyle.UiSecondary, 17, UiToken.Ink, TextAlign.Right, layer);
    }

    /// <summary>A count in at most five characters: 9,999 as it is, then thousands, millions and billions.</summary>
    // CountText rolls 999,999 up to 1M and rounds large billions differently. Keep the existing display here:
    // swapping it is not behaviour-identical; Count also keeps the full number whenever the slot has room.
    internal static string Short(long count)
    {
        var c = CultureInfo.CurrentCulture;
        return count switch
        {
            < 10_000 => count.ToString("N0", c),
            < 1_000_000 => (count / 1_000d).ToString(count < 100_000 ? "0.#" : "0", c) + "k",
            < 1_000_000_000 => (count / 1_000_000d).ToString(count < 100_000_000 ? "0.#" : "0", c) + "M",
            _ => (count / 1_000_000_000d).ToString("0.#", c) + "B"
        };
    }

    /// <summary>The width of an action button with <paramref name="label"/> (its "##id" left out), at least
    /// <paramref name="min"/> units: what Kiln's pages give their foot buttons.</summary>
    internal static float ButtonWidth(UiKit k, string label, float min = 0)
    {
        var shown = label.IndexOf("##", StringComparison.Ordinal) is var cut and >= 0 ? label[..cut] : label;
        return Math.Max(k.Measure(shown, GameTextStyle.UiButton).Width + k.U(2 * k.Tokens.Metric(UiMetric.ButtonEdge) + 16), k.U(min));
    }

    /// <summary>Where two foot buttons go, ending at <paramref name="x1"/>: the main one (at least 170 units) left of the other
    /// (at least 140), both giving way in a narrow inspector with the main one keeping its share.</summary>
    internal static (float A0, float A1, float B0, float B1) TwoButtons(UiKit k, float x0, float x1, string main, string other)
    {
        float tw = ButtonWidth(k, main, 170), pw = ButtonWidth(k, other, 140), gap = k.U(12);
        var room = x1 - x0 - gap;
        if (tw + pw > room) (tw, pw) = (room * tw / (tw + pw), room * pw / (tw + pw));
        return (x1 - pw - gap - tw, x1 - pw - gap, x1 - pw, x1);
    }

    /// <summary>A compact secondary button at the right end of a book's foot (Kiln's Refresh), right edge at
    /// <paramref name="right"/>; answers whether it was activated and its left edge in <paramref name="left"/>.</summary>
    internal static bool FootButton(UiKit k, float right, float mid, string label, bool enabled, out float left)
    {
        var bw = ButtonWidth(k, label);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight) * 0.8f);
        left = right - bw;
        k.Draw.PlaceNextWidget(left, mid - bh / 2, right, mid + bh / 2);
        return k.Draw.ActionButton(label, UiButtonKind.Secondary, new UiWidgetOptions { Compact = true, Disabled = !enabled });
    }

    /// <summary>The width a state badge with <paramref name="text"/> takes (<see cref="UiKit.Badge"/>'s numbers).</summary>
    internal static float BadgeWidth(UiKit k, string text) => k.BadgeWidth(text);

    /// <summary>
    /// Starts an inspector's scrolling body between its head (<paramref name="top"/>) and its foot (<paramref
    /// name="bottom"/>), as Kiln's Commands detail: a child region whose text column is (<paramref name="x0"/>,
    /// <paramref name="x1"/>) and a thin rail right of it. Answers the column and where the first line goes (screen pixels,
    /// scrolled). Always end it with <see cref="EndBody"/>.
    /// </summary>
    internal static (float X0, float X1, float Y) BeginBody(UiKit k, string id, float x0, float x1, float top, float bottom)
    {
        k.At(x0, top);
        k.Draw.BeginChild(id, x1 - x0 + k.U(14), Math.Max(k.U(40), bottom - top), UiChildFlags.NavFlattened,
            UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar);
        var c = k.Draw.Cursor;
        return (c.WindowX, c.WindowX + c.WindowWidth - k.U(14), c.WindowY - c.ScrollY);
    }

    /// <summary>Ends <see cref="BeginBody"/>: the body's height (its last line at <paramref name="end"/>) and the rail.</summary>
    internal static void EndBody(UiKit k, float x0, float x1, float end)
    {
        var ui = k.Draw;
        k.At(x0, end);
        ui.Space(1, 1);
        var c = ui.Cursor;
        k.ScrollRail(x1 + k.U(8), c.WindowY + k.U(6), c.WindowY + c.WindowHeight - k.U(6), c.ScrollY, c.ScrollMaxY);
        ui.EndChild();
    }

    /// <summary>An action button across (<paramref name="x0"/>, <paramref name="x1"/>) from <paramref name="y"/>, the
    /// button's own height; answers whether it was activated and its bottom in <paramref name="bottom"/>.</summary>
    internal static bool BodyButton(UiKit k, float x0, float x1, float y, string label, UiButtonKind kind, bool enabled,
        out float bottom, bool defaultFocus = false)
    {
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        k.Draw.PlaceNextWidget(x0, y, x1, y + bh);
        bottom = y + bh;
        return k.Draw.ActionButton(label, kind, new UiWidgetOptions { Disabled = !enabled, DefaultFocus = defaultFocus });
    }
}
