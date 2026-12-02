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

    /// <summary>The kit's inspector head, with the caller's cached mod icon or an item's shared icon; an item's name in its
    /// rarity's colour (0.8.2, as <see cref="RarityText"/>).</summary>
    internal static float InspectorHead(UiKit k, UiRect info, UiImage? picture, string caption, string heading,
        ItemRarity? rarity = null)
    {
        var title = k.Tokens.TypeOf(GameTextStyle.UiWindowTitle).Color;
        // the caption above the name is gold by token: keep it so if the title shared that token
        if (RarityInk(title, rarity) is not { } ink || title == UiToken.CaptionGold) return k.InspectorTop(info, picture, caption, heading);
        using (k.Draw.TokenOverride(ink)) return k.InspectorTop(info, picture, caption, heading);
    }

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

    /// <summary>The game's rarity colours (its globalColors.rarity, as Kiln's item slots tint them), common to legendary.</summary>
    internal static Color RarityColor(ItemRarity rarity) => rarity switch
    {
        ItemRarity.Uncommon => new Color(0x3c, 0x9b, 0x5a),
        ItemRarity.Rare => new Color(0x78, 0xa1, 0xdb),
        ItemRarity.Epic => new Color(0x9c, 0x84, 0xd9),
        ItemRarity.Legendary => new Color(0xf6, 0xa0, 0x2c),
        _ => new Color(0xa1, 0xae, 0x96)
    };

    private static readonly Dictionary<(UiToken, ItemRarity), UiTokenOverride> RarityInks = [];

    /// <summary>Whether a name takes its rarity's colour: Uncommon and up (a common item keeps the text's own colour, as the
    /// game's lists show the most items).</summary>
    internal static bool Tinted(ItemRarity? rarity) => rarity is { } r && r != ItemRarity.Common && Enum.IsDefined(r);

    // The theme change that draws text of a token in the rarity's colour; none for an untinted rarity. Render thread.
    private static UiTokenOverride? RarityInk(UiToken token, ItemRarity? rarity)
    {
        if (!Tinted(rarity)) return null;
        var r = rarity!.Value;
        if (!RarityInks.TryGetValue((token, r), out var ink))
            RarityInks[(token, r)] = ink = new UiTokenOverride().SetColor(token, RarityColor(r));
        return ink;
    }

    /// <summary><paramref name="text"/> in <paramref name="style"/>, in the rarity's colour from Uncommon up (else the style's
    /// own colour).</summary>
    internal static void RarityText(UiKit k, float x, float y, string text, GameTextStyle style, float size, ItemRarity? rarity,
        UiLayer layer = UiLayer.Window)
    {
        if (RarityInk(k.Tokens.TypeOf(style).Color, rarity) is not { } ink)
        {
            k.Text(x, y, text, style, size, layer: layer);
            return;
        }
        using (k.Draw.TokenOverride(ink)) k.Text(x, y, text, style, size, layer: layer);
    }

    /// <summary>What a wrap was measured with: the text and its style, the width and the most lines, and what sizes the
    /// glyphs: the pixels per UI unit, the player's text scale and the player's UI settings (<see cref="UiTokens.Revision"/>,
    /// which changes with any of them, the font among them). <see cref="UiKit.TextGrow"/> is no key: it is 1 at every text
    /// scale up to 100 %, so 80 % and 100 % would share lines.</summary>
    internal readonly record struct WrapKey(string Text, GameTextStyle Style, float Size, int Width, int Max, float Scale,
        float TextScale, long Revision);

    private static readonly Dictionary<WrapKey, string[]> Wrapped = [];

    /// <summary><paramref name="text"/> in lines at most <paramref name="width"/> pixels wide, broken between words (a word
    /// wider than a line cut with "…"), at most <paramref name="max"/> lines, the last cut with "…" when more would follow.
    /// Kept for the next frames, until the scale or the player's text settings change.</summary>
    internal static string[] Wrap(UiKit k, string text, GameTextStyle style, float size, float width, int max)
    {
        var key = new WrapKey(text, style, size, (int)width, max, k.Scale, k.Tokens.TextScale, k.Tokens.Revision);
        return Wrapped.TryGetValue(key, out var kept) ? kept : Measured(k, key, width);
    }

    // the measures as closures only when the lines are not kept (each frame asks again)
    private static string[] Measured(UiKit k, WrapKey key, float width) =>
        Wrap(key, width, line => k.Measure(line, key.Style, key.Size).Width, line => k.Fit(line, key.Style, key.Size, width));

    /// <summary><see cref="Wrap(UiKit, string, GameTextStyle, float, float, int)"/> with its measures given: the width of a
    /// text in pixels, and a text cut with "…" to the width.</summary>
    internal static string[] Wrap(WrapKey key, float width, Func<string, float> measure, Func<string, string> fit)
    {
        if (Wrapped.TryGetValue(key, out var kept)) return kept;
        if (Wrapped.Count >= 256) Wrapped.Clear();
        var words = key.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var line = "";
        int i = 0;
        for (; i < words.Length; i++)
        {
            var word = measure(words[i]) <= width ? words[i] : fit(words[i]);
            var next = line.Length == 0 ? word : line + " " + word;
            if (line.Length == 0 || measure(next) <= width)
            {
                line = next;
                continue;
            }
            lines.Add(line);
            line = word;
            if (lines.Count == key.Max) break;
        }
        bool more = i < words.Length;
        if (!more && line.Length > 0)
        {
            if (lines.Count < key.Max) lines.Add(line);
            else more = true;
        }
        if (more && lines.Count > 0) lines[^1] = fit(lines[^1] + " …");
        return Wrapped[key] = lines.ToArray();
    }

    /// <summary>The rarity's diamond, <paramref name="size"/> pixels across, centred at (x, y).</summary>
    internal static void RarityMark(UiKit k, float cx, float cy, float size, ItemRarity rarity) =>
        k.Diamond(cx, cy, size, RarityColor(rarity));

    /// <summary>
    /// An item's tip, over everything (0.8.2): its whole name in its rarity's colour, the line under it, rarity and level,
    /// how many, its tags and the start of its description, in a framed box under the pointed cell (<paramref name="x0"/>,
    /// <paramref name="y0"/>)–(<paramref name="x1"/>, <paramref name="y1"/>), over it where there is no room below (beside it
    /// where there is neither), kept inside the window (<paramref name="area"/>).
    /// </summary>
    internal static void ItemTip(UiKit k, ItemTipText tip, float x0, float y0, float x1, float y1, UiRect area)
    {
        float pad = k.U(12), gap = k.U(3), grow = k.TextGrow;
        float width = Math.Min(k.U(380), Math.Max(k.U(160), area.Width - 2 * pad));
        float inner = width - 2 * pad;
        var rows = new List<(string Text, GameTextStyle Style, float Size, UiToken? Ink, bool Rarity, bool Mark)>();
        foreach (var line in Wrap(k, tip.Name, GameTextStyle.UiListName, 22, inner, 3)) rows.Add((line, GameTextStyle.UiListName, 22, null, true, false));
        if (tip.TypeLine is { } type) rows.Add((k.Fit(type, GameTextStyle.UiSecondary, 18, inner), GameTextStyle.UiSecondary, 18, UiToken.Sub, false, false));
        if (tip.Meta is { } meta) rows.Add((k.Fit(meta, GameTextStyle.UiSecondary, 18, inner - k.U(16)), GameTextStyle.UiSecondary, 18, UiToken.Ink, false, tip.Rarity is not null));
        if (tip.Count is { } count) rows.Add((k.Fit(count, GameTextStyle.UiControl, 19, inner), GameTextStyle.UiControl, 19, UiToken.CaptionGold, false, false));
        if (tip.Tags is { } tags) rows.Add((k.Fit(tags, GameTextStyle.UiSecondary, 17, inner), GameTextStyle.UiSecondary, 17, UiToken.Muted, false, false));
        int described = rows.Count;
        if (tip.Description is { } text)
            foreach (var line in Wrap(k, text, GameTextStyle.UiSecondary, 17, inner, 4)) rows.Add((line, GameTextStyle.UiSecondary, 17, UiToken.Sub, false, false));
        float height = 2 * pad + (rows.Count > described ? k.U(6) : 0);
        foreach (var row in rows) height += k.LineHeight(row.Style, row.Size) * grow + gap;

        var (x, y) = TipAt(x0, y0, x1, y1, width, height, area, k.U(4));
        const UiLayer over = UiLayer.Foreground;
        k.Draw.DrawRect(over, x, y, x + width, y + height, k.TokenColor(UiToken.Tooltip));
        k.Draw.DrawRect(over, x, y, x + width, y + height, k.TokenColor(UiToken.TooltipEdge), 0, Math.Max(1, k.U(1)));
        float ty = y + pad;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (i == described) ty += k.U(6);
            float tx = x + pad;
            if (row.Mark && tip.Rarity is { } rarity)
            {
                // a dot on the tip's layer (the kit's diamond draws under it)
                float r = k.U(4), cx = tx + k.U(5), cy = ty + k.LineHeight(row.Style, row.Size) * grow / 2;
                k.Draw.DrawRect(over, cx - r, cy - r, cx + r, cy + r, RarityColor(rarity), r);
                tx += k.U(16);
            }
            if (row.Rarity) RarityText(k, tx, ty, row.Text, row.Style, row.Size, tip.Rarity, over);
            else k.Text(tx, ty, row.Text, row.Style, row.Size, row.Ink, layer: over);
            ty += k.LineHeight(row.Style, row.Size) * grow + gap;
        }
    }

    /// <summary>Where a tip <paramref name="width"/> × <paramref name="height"/> goes for a cell: under it, else over it, else
    /// beside it (right, else left), <paramref name="space"/> from it; never over the cell where there is room, always inside
    /// <paramref name="area"/> (its top left when the tip is larger).</summary>
    internal static (float X, float Y) TipAt(float x0, float y0, float x1, float y1, float width, float height, UiRect area, float space)
    {
        float right = area.X + area.Width, bottom = area.Y + area.Height;
        float x = x0, y = y1 + space;
        if (y + height > bottom)
        {
            y = y0 - space - height;
            if (y < area.Y)
            {
                x = x1 + space + width <= right ? x1 + space : x0 - space - width;
                y = Math.Min(y0, bottom - height);
            }
        }
        return (Math.Max(area.X, Math.Min(x, right - width)), Math.Max(area.Y, y));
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
