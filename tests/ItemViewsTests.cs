using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.8.2: the Items tab's views (Tiles, Icons, List), each player's choice kept in the client config, the picked item kept
// in view on a switch; tips and an inspector closer to the game's (name in its rarity's colour, type line, rarity and
// level, tags, description) from a 4-byte look the host sends with each row.
public sealed class ItemViewsTests
{
    private static readonly ItemId Sword = new(0x61), Wood = new(0x62), Ring = new(0x63);

    private static SlotId At(int index) => SlotId.Of(new(800u + (uint)index / 8), index % 8);

    private static InventorySlot Stack(int index, ItemId item, int count, ItemRarity? rarity = null) =>
        new(At(index), item, count, default, 0, rarity, InventoryCategory.Generic, 0, false, false, false, 0);

    private static InventorySlot Piece(int index, ItemId item, int level, ItemRarity? rarity) =>
        Stack(index, item, 1, rarity) with { Level = level, IsGear = true, ItemEntity = new(5000u + (uint)index) };

    private static ItemInfo Info(ItemId item, ItemCategory category, ItemRarity rarity = ItemRarity.Common, bool gear = false) =>
        new(item, $"item_{item.Value}", $"Item {item.Value}", gear ? 1 : 100, category, rarity, gear, 0, 0, 0, 0, Guid.Empty);

    private static ItemInfo? Catalog(ItemId item) =>
        item == Sword ? Info(Sword, ItemCategory.Weapons, ItemRarity.Common, gear: true)
        : item == Wood ? Info(Wood, ItemCategory.Materials)
        : item == Ring ? Info(Ring, ItemCategory.Equipment, ItemRarity.Uncommon, gear: true)
        : null;

    // ---- the grids ----

    [Theory]
    [InlineData(900f, 1f)]
    [InlineData(1500f, 1.5f)]
    [InlineData(300f, 1f)]   // narrower than one tile: one column, as wide as the book
    public void EachViewHasItsGrid(float width, float u)
    {
        float name = 26 * u, count = 22 * u;
        var tiles = TerminalPanel.StockGridOf(LedgerItemsView.Tiles, width, u, name, count);
        var icons = TerminalPanel.StockGridOf(LedgerItemsView.Icons, width, u, name, count);
        var list = TerminalPanel.StockGridOf(LedgerItemsView.List, width, u, name, count);

        // tiles as 0.8.0 drew them: at least 270 units wide (or the whole width), two lines and the well's room tall
        Assert.Equal(TerminalPanel.Grid.Of(width, 270 * u, Math.Max(20 * u + name + count, 74 * u), 8 * u, square: false), tiles);
        // icons: the game's square slots, at most 64 units, more of them in a row than tiles
        Assert.Equal(icons.CellW, icons.CellH);
        Assert.InRange(icons.CellW, 1, 64 * u);
        Assert.True(icons.Columns > tiles.Columns);
        // list: rows at least 360 units wide (or the whole width), one line tall, shorter than a tile
        Assert.True(list.CellW >= Math.Min(360 * u, width) - 1);
        Assert.Equal(Math.Max(44 * u, name + 14 * u), list.CellH);
        Assert.True(list.CellH < tiles.CellH);
        Assert.True(list.Columns <= tiles.Columns);
        foreach (var g in new[] { tiles, icons, list })
            Assert.True(g.Columns * g.CellW + (g.Columns - 1) * g.Gap <= width + .01f);
    }

    [Fact]
    public void AListRowGrowsWithTheText()
    {
        // a large game text scale: the row is the taller line and its margin
        Assert.Equal(60 + 14, TerminalPanel.StockGridOf(LedgerItemsView.List, 900, 1, 60, 40).CellH);
        Assert.Equal(44, TerminalPanel.StockGridOf(LedgerItemsView.List, 900, 1, 20, 18).CellH);
    }

    [Theory]
    [InlineData(0)]  // tiles
    [InlineData(1)]  // icons
    [InlineData(2)]  // list
    public void AStoredItemsIconSitsInsideItsCell(int which)
    {
        var view = (LedgerItemsView)which;
        const float x = 40, y = 300, u = 1.25f;
        var g = TerminalPanel.StockGridOf(view, 900, u, 26 * u, 22 * u);
        var icon = TerminalPanel.StockIcon(view, x, y, g, u);
        Assert.InRange(icon.Left, x, x + g.CellW);
        Assert.InRange(icon.Right, icon.Left + 1, x + g.CellW);
        Assert.InRange(icon.Top, y, y + g.CellH);
        Assert.InRange(icon.Bottom, icon.Top + 1, y + g.CellH);
        Assert.Equal(icon.Right - icon.Left, icon.Bottom - icon.Top, 3);
        switch (view)
        {
            case LedgerItemsView.Icons:
                Assert.Equal(new TerminalInventoryDrag.Area(x, y, x + g.CellW, y + g.CellH), icon);
                break;
            case LedgerItemsView.List:
                // a small slot at the row's left, centred on it
                Assert.Equal(x + 6 * u, icon.Left);
                Assert.Equal(icon.Top - y, y + g.CellH - icon.Bottom, 3);
                break;
            default:
                Assert.Equal(TerminalPanel.StockWell(x, y, g.CellH, 9 * u, 3 * u, 58 * u), icon);
                break;
        }
    }

    [Fact]
    public void ThePickersNamesAreTheViewsInOrder()
    {
        Assert.Equal(Enum.GetNames<LedgerItemsView>(), TerminalPanel.ViewNames);
        Assert.Equal(LedgerItemsView.Tiles, new LedgerClientSettings().ItemsView);
    }

    [Fact]
    public void APanelSwitchesViewsAndKeepsItsHints()
    {
        // never started (no tick, no screen), so nothing to dispose
        var panel = new TerminalPanel(_ => true, _ => true, _ => true, () => true, () => { });
        var keys = TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: false, steps: false);
        var pad = TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: true, steps: false);
        Assert.Equal(LedgerItemsView.Tiles, panel.ItemsView);
        foreach (var view in new[] { LedgerItemsView.Icons, LedgerItemsView.List, LedgerItemsView.Tiles })
        {
            panel.SetItemsView(view);
            Assert.Equal(view, panel.ItemsView);
            // the hint bar and the book's foot say the same in every view
            Assert.Same(keys, TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: false, steps: false));
            Assert.Same(pad, TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: true, steps: false));
        }
        panel.SetItemsView((LedgerItemsView)7);
        Assert.Equal(LedgerItemsView.Tiles, panel.ItemsView);
    }

    // ---- each player's choice ----

    [Fact]
    public void TheChosenViewIsKeptInTheClientConfig()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        kiln.As(mod, () =>
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client, "view-test");
            using (var views = new LedgerViewSettings(settings, post => post()))
            {
                Assert.Equal(LedgerItemsView.Tiles, views.ItemsView);
                views.SetItemsView(LedgerItemsView.List);
                Assert.Equal(LedgerItemsView.List, views.ItemsView);
            }
            Assert.Equal(LedgerItemsView.List, settings.Value.ItemsView);
            var file = File.ReadAllText(settings.FilePath);
            Assert.True(Regex.IsMatch(file, "\"itemsView\"\\s*:\\s*\"List\""), file);
            Assert.True(settings.Value.ShowParticles);

            using var reopened = new LedgerViewSettings(settings, post => post());
            Assert.Equal(LedgerItemsView.List, reopened.ItemsView);
            // a change from elsewhere (a file edit Kiln reloads) applies too
            Assert.True(settings.TrySet(nameof(LedgerClientSettings.ItemsView), LedgerItemsView.Icons, out _));
            Assert.Equal(LedgerItemsView.Icons, reopened.ItemsView);
        });
    }

    [Fact]
    public void AChoiceOnItsWayToTheFileIsNotTakenBack()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        kiln.As(mod, () =>
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client, "view-wait-test");
            var waiting = new Queue<Action>();
            using var views = new LedgerViewSettings(settings, waiting.Enqueue);
            views.SetItemsView(LedgerItemsView.Icons);
            Assert.Equal(LedgerItemsView.Icons, views.ItemsView);
            // another entry saved before the choice is written: the view stays as chosen
            Assert.True(settings.TrySet(nameof(LedgerClientSettings.ShowParticles), false, out _));
            Assert.Equal(LedgerItemsView.Icons, views.ItemsView);
            Assert.Equal(LedgerItemsView.Tiles, settings.Value.ItemsView);
            while (waiting.TryDequeue(out var save)) save();
            Assert.Equal(LedgerItemsView.Icons, settings.Value.ItemsView);
            Assert.Equal(LedgerItemsView.Icons, views.ItemsView);
            // the same view again writes nothing
            views.SetItemsView(LedgerItemsView.Icons);
            Assert.Empty(waiting);
        });
    }

    // Sol's review of 0.8.2: a settings change raised on the tick thread (a particle toggle) could put the old view back
    // between the player's pick and its save, and the save's own change was then ignored: the screen showed Tiles while the
    // file said Icons. Here the render thread picks a view just as the tick thread raises a change, over and over; after
    // the saves the screen and the file agree every time.
    [Fact]
    public void AViewPickedWhileAnotherSettingChangesEndsTheSameOnScreenAndInTheFile()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        kiln.As(mod, () =>
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client, "view-race-test");
            var saves = new ConcurrentQueue<Action>();
            int changing = 0;
            // added before the view settings' handler, so raised just before it: the render thread goes then
            settings.Changed += _ => Volatile.Write(ref changing, 1);
            using var views = new LedgerViewSettings(settings, saves.Enqueue);
            LedgerItemsView[] picks = [LedgerItemsView.Icons, LedgerItemsView.List, LedgerItemsView.Tiles];
            const int Rounds = 3000;
            var wait = TimeSpan.FromSeconds(10);
            using var start = new Barrier(2);
            using var picked = new Barrier(2);
            var render = new Thread(() =>
            {
                var random = new Random(7);
                for (int round = 0; round < Rounds; round++)
                {
                    if (!start.SignalAndWait(wait)) return;
                    while (Volatile.Read(ref changing) == 0) Thread.SpinWait(1);
                    Thread.SpinWait(random.Next(0, 48));
                    views.SetItemsView(picks[round % picks.Length]);
                    if (!picked.SignalAndWait(wait)) return;
                }
            }) { IsBackground = true, Name = "render" };
            render.Start();

            int apart = 0, refused = 0;
            bool particles = true;
            for (int round = 0; round < Rounds; round++)
            {
                Volatile.Write(ref changing, 0);
                if (!start.SignalAndWait(wait)) break;
                particles = !particles;
                if (!settings.TrySet(nameof(LedgerClientSettings.ShowParticles), particles, out _))
                {
                    refused++;
                    Volatile.Write(ref changing, 1);
                }
                if (!picked.SignalAndWait(wait)) break;
                while (saves.TryDequeue(out var save)) save();
                if (views.ItemsView != settings.Value.ItemsView) apart++;
            }
            Assert.True(render.Join(wait));
            Assert.Equal(0, refused);
            Assert.Equal(0, apart);
            Assert.Equal(picks[(Rounds - 1) % picks.Length], settings.Value.ItemsView);
        });
    }

    [Fact]
    public void AnUnknownViewShowsTiles()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        kiln.As(mod, () =>
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client, "view-unknown-test");
            settings.Value.ItemsView = (LedgerItemsView)9;  // a newer version's view
            using var views = new LedgerViewSettings(settings, post => post());
            Assert.Equal(LedgerItemsView.Tiles, views.ItemsView);
            views.SetItemsView((LedgerItemsView)5);
            Assert.Equal(LedgerItemsView.Tiles, views.ItemsView);
        });
    }

    // ---- a switch keeps the picked item, else the first in view ----

    private static ulong Key(int index) => 1000UL + (ulong)index;

    // tiles: three columns, 82 pixels a row; icons: thirteen, 68 a row
    private const int Count = 60;
    private const float TilePitch = 82, IconPitch = 68, IconCell = 60;

    private static TerminalGridScroll ScrolledTiles(float scroll)
    {
        var scrollState = new TerminalGridScroll();
        Assert.Null(scrollState.ScrollTarget(Count, 3, TilePitch, Key, scroll, 400, 74));
        scrollState.Remember(Count, 3, TilePitch, scroll, Key);
        return scrollState;
    }

    [Fact]
    public void WithoutAPickTheFirstItemInViewStaysFirst()
    {
        // tiles scrolled a quarter into row 4: item 12 is the first in view
        var scroll = ScrolledTiles(4.25f * TilePitch);
        scroll.Reveal(null);
        var target = scroll.ScrollTarget(Count, 13, IconPitch, Key, 4.25f * TilePitch, 300, IconCell);
        // icons put item 12 on row 0, the same quarter of it above the view's top
        Assert.Equal(.25f * IconPitch, target!.Value, 3);
    }

    [Fact]
    public void APickedItemBelowTheViewIsScrolledUpToItsBottom()
    {
        var scroll = ScrolledTiles(0);
        scroll.Reveal(Key(50));
        // icons: item 50 on row 3 (204..264), a view 150 tall at the top: its bottom at the view's bottom
        var target = scroll.ScrollTarget(Count, 13, IconPitch, Key, 0, 150, IconCell);
        Assert.Equal(3 * IconPitch + IconCell - 150, target!.Value, 3);
        // asked for once
        Assert.Null(scroll.ScrollTarget(Count, 13, IconPitch, Key, target.Value, 150, IconCell));
    }

    [Fact]
    public void APickedItemAboveTheViewIsScrolledDownToItsTop()
    {
        var scroll = ScrolledTiles(15 * TilePitch);
        scroll.Reveal(Key(14));
        // the first in view (45) would be row 3 of the icons; the pick, item 14, is row 1: its top at the view's top
        Assert.Equal(1 * IconPitch, scroll.ScrollTarget(Count, 13, IconPitch, Key, 15 * TilePitch, 100, IconCell)!.Value, 3);
    }

    [Fact]
    public void APickedItemInViewKeepsTheFirstItemsPlace()
    {
        var scroll = ScrolledTiles(4 * TilePitch);
        scroll.Reveal(Key(13));
        // item 12 first (row 0), as without a pick; item 13 starts row 1, in view
        Assert.Equal(0, scroll.ScrollTarget(Count, 13, IconPitch, Key, 4 * TilePitch, 300, IconCell)!.Value, 3);

        // the same grid (no switch): nothing moves when the pick is in view
        var still = ScrolledTiles(2 * TilePitch);
        still.Reveal(Key(7));
        Assert.Null(still.ScrollTarget(Count, 3, TilePitch, Key, 2 * TilePitch, 400, 74));
    }

    [Fact]
    public void APickNoLongerListedChangesNothing()
    {
        var scroll = ScrolledTiles(4.25f * TilePitch);
        scroll.Reveal(Key(999));
        Assert.Equal(.25f * IconPitch, scroll.ScrollTarget(Count, 13, IconPitch, Key, 4.25f * TilePitch, 300, IconCell)!.Value, 3);
    }

    [Fact]
    public void APickTallerThanTheViewShowsItsTop()
    {
        var scroll = new TerminalGridScroll();
        scroll.Reveal(Key(5));
        // one column of 200-pixel cells in a 120-pixel view
        Assert.Equal(5 * 208, scroll.ScrollTarget(Count, 1, 208, Key, 0, 120, 200)!.Value, 3);
    }

    // ---- the look ----

    [Fact]
    public void ALooksPartsAreZeroWhenUnknown()
    {
        Assert.Equal(ItemLook.None, default);
        Assert.Null(ItemLook.None.CategoryOf);
        Assert.Null(ItemLook.None.RarityOf);
        Assert.False(ItemLook.None.HasLevel);

        var customization = ItemLook.Of(ItemCategory.Customization, ItemRarity.Common);
        Assert.NotEqual(ItemLook.None, customization);
        Assert.Equal(ItemCategory.Customization, customization.CategoryOf);
        Assert.Equal(ItemRarity.Common, customization.RarityOf);

        var sword = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Legendary, 12, 12);
        Assert.Equal((ItemCategory.Weapons, ItemRarity.Legendary, (byte)12, (byte)12),
            (sword.CategoryOf, sword.RarityOf, sword.LevelMin, sword.LevelMax));
        // a category this version does not know is not named
        Assert.Null(ItemLook.Of((ItemCategory)14, null).CategoryOf);
        Assert.Null(ItemLook.Of(null, (ItemRarity)9).RarityOf);
    }

    [Theory]
    [InlineData(0, 12, 12, 12)]
    [InlineData(12, 0, 12, 12)]
    [InlineData(12, 5, 5, 12)]
    [InlineData(-4, 300, 255, 255)]
    [InlineData(0, 0, 0, 0)]
    public void LevelsAreARange(int min, int max, int lo, int hi)
    {
        var look = ItemLook.Of(ItemCategory.Weapons, null, min, max);
        Assert.Equal((byte)lo, look.LevelMin);
        Assert.Equal((byte)hi, look.LevelMax);
    }

    [Fact]
    public void AStoredItemsLookIsOverItsStacks()
    {
        var a = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Uncommon, 12, 12);
        var b = ItemLook.Of(null, ItemRarity.Epic, 5, 5);
        var both = a.With(b);
        Assert.Equal(ItemCategory.Weapons, both.CategoryOf);
        Assert.Equal(ItemRarity.Epic, both.RarityOf);
        Assert.Equal(((byte)5, (byte)12), (both.LevelMin, both.LevelMax));
        Assert.Equal(both, b.With(a));
        Assert.Equal(a, a.With(ItemLook.None));
        Assert.Equal(a, ItemLook.None.With(a));
        // a stack without a level (a material) keeps the gear's range
        var material = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Common);
        Assert.Equal(a, a.With(material));
        Assert.Equal(a, material.With(a));
    }

    [Fact]
    public void ASlotsLookComesFromItsSlotAndTheRegistry()
    {
        // gear: the slot's own rarity and level over its type's
        Assert.Equal(ItemLook.Of(ItemCategory.Weapons, ItemRarity.Rare, 12, 12), ItemLook.Of(Piece(0, Sword, 12, ItemRarity.Rare), Catalog));
        // no rarity in the slot: its type's
        Assert.Equal(ItemLook.Of(ItemCategory.Equipment, ItemRarity.Uncommon, 3, 3), ItemLook.Of(Piece(1, Ring, 3, null), Catalog));
        // a stack has no level, even with one in the slot
        Assert.Equal(ItemLook.Of(ItemCategory.Materials, ItemRarity.Common),
            ItemLook.Of(Stack(2, Wood, 40) with { Level = 3 }, Catalog));
        // no registry (a joined player's game): what the slot says
        Assert.Equal(ItemLook.Of(null, ItemRarity.Rare, 12, 12), ItemLook.Of(Piece(0, Sword, 12, ItemRarity.Rare), _ => null));
        // an empty slot and a ghost at count 0
        Assert.Equal(ItemLook.None, ItemLook.Of(Stack(3, default, 0), Catalog));
        Assert.Equal(ItemLook.None, ItemLook.Of(Stack(3, Wood, 0), Catalog));
    }

    [Fact]
    public void TheStockGathersEachItemsLook()
    {
        var counts = new Dictionary<ItemId, long>();
        var singles = new HashSet<ItemId>();
        var looks = new Dictionary<ItemId, ItemLook>();
        LedgerCirculation.AddStacks(counts, [
            Piece(0, Sword, 12, ItemRarity.Uncommon), Piece(1, Sword, 5, ItemRarity.Epic), Stack(2, Wood, 40), Stack(3, Wood, 60),
            Stack(4, Ring, 0)
        ], singles, looks, Catalog);
        Assert.Equal(2, counts[Sword]);
        Assert.Equal(100, counts[Wood]);
        Assert.Equal(ItemLook.Of(ItemCategory.Weapons, ItemRarity.Epic, 5, 12), looks[Sword]);
        Assert.Equal(ItemLook.Of(ItemCategory.Materials, ItemRarity.Common), looks[Wood]);
        Assert.False(looks.ContainsKey(Ring));
        // without looks asked for, as before
        var plain = new Dictionary<ItemId, long>();
        LedgerCirculation.AddStacks(plain, [Stack(2, Wood, 40)], catalog: _ => throw new InvalidOperationException("not read"));
        Assert.Equal(40, plain[Wood]);
    }

    // ---- the look on the wire ----

    private static ItemLook Wire(ItemLook look)
    {
        var w = new NetWriter();
        look.Encode(w);
        Assert.Equal(ItemLook.Bytes, w.Length);
        var r = new NetReader(w.WrittenSpan);
        return ItemLook.Decode(ref r);
    }

    [Fact]
    public void ALookSurvivesTheWireAndABadOneIsRefused()
    {
        foreach (var look in new[] { ItemLook.None, ItemLook.Of(ItemCategory.ColorPalette, ItemRarity.Legendary, 1, 255),
                     ItemLook.Of((ItemCategory)200, null) })
            Assert.Equal(look, Wire(look));
        foreach (var bad in new[] { new ItemLook(1, 6), new ItemLook(1, 1, 9, 3), new ItemLook(1, 1, 0, 3), new ItemLook(1, 1, 3, 0) })
            Assert.Throws<NetFormatException>(() => Wire(bad));
    }

    [Fact]
    public void StockChestAndBackpackRowsCarryTheirLooks()
    {
        var swordLook = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Epic, 5, 12);
        var woodLook = ItemLook.Of(ItemCategory.Materials, ItemRarity.Common);
        var chest = ChestView.Of(Guid.NewGuid(), [Piece(0, Sword, 12, ItemRarity.Rare), Stack(1, Wood, 40)], catalog: Catalog);
        var sent = StockSnapshot.FromStock(3, new Dictionary<ItemId, long> { [Sword] = 2, [Wood] = 100, [Ring] = 1 },
            StockSnapshot.MaxBytes, [], true, StockStatus.Ready, chest: chest,
            looks: new Dictionary<ItemId, ItemLook> { [Sword] = swordLook, [Wood] = woodLook });
        var w = new NetWriter();
        sent.Encode(w);
        while (w.Length % 4 != 0) w.Byte(0);
        var r = new NetReader(w.WrittenSpan);
        var got = StockSnapshot.Decode(ref r);
        Assert.Equal(swordLook, got.Rows.Single(row => row.Item == Sword).Look);
        Assert.Equal(woodLook, got.Rows.Single(row => row.Item == Wood).Look);
        Assert.Equal(ItemLook.None, got.Rows.Single(row => row.Item == Ring).Look);
        Assert.Equal([ItemLook.Of(ItemCategory.Weapons, ItemRarity.Rare, 12, 12), woodLook], got.Chest!.Rows.Select(row => row.Look));

        var bag = new BackpackSnapshot(4, true, [
            BackpackRow.Of(Piece(0, Ring, 7, ItemRarity.Uncommon), catalog: Catalog), BackpackRow.Of(Stack(1, default, 0)),
            BackpackRow.Of(Stack(2, Wood, 12), catalog: Catalog)
        ]);
        var assembler = new BackpackAssembler();
        BackpackSnapshot? whole = null;
        foreach (var part in bag.Split(1024))
        {
            var bw = new NetWriter();
            part.Encode(bw);
            while (bw.Length % 4 != 0) bw.Byte(0);
            var br = new NetReader(bw.WrittenSpan);
            whole = assembler.Accept(BackpackSnapshot.Decode(ref br)) ?? whole;
        }
        Assert.Equal([ItemLook.Of(ItemCategory.Equipment, ItemRarity.Uncommon, 7, 7), ItemLook.None, woodLook],
            whole!.Rows.Select(row => row.Look));
    }

    // ---- the words ----

    [Fact]
    public void TheMetaLineSaysRarityAndLevel()
    {
        Assert.Equal("Epic · Level 12", ItemDetails.Meta(ItemLook.Of(ItemCategory.Weapons, ItemRarity.Epic, 12, 12)));
        Assert.Equal("Up to Epic · Levels 5–12", ItemDetails.Meta(ItemLook.Of(ItemCategory.Weapons, ItemRarity.Epic, 5, 12), several: true));
        Assert.Equal("Up to Rare · Level 7", ItemDetails.Meta(ItemLook.Of(null, ItemRarity.Rare, 7, 7), several: true));
        // stacks with no level are all one rarity: no "up to"
        Assert.Equal("Common", ItemDetails.Meta(ItemLook.Of(ItemCategory.Materials, ItemRarity.Common), several: true));
        Assert.Equal("Level 3", ItemDetails.Meta(ItemLook.Of(null, null, 3, 3)));
        Assert.Null(ItemDetails.Meta(ItemLook.None));
    }

    [Fact]
    public void TheTypeLineIsTheGamesCaptionElseTheCategory()
    {
        var sword = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Rare, 12, 12);
        Assert.Equal("Two-Handed Sword", ItemDetails.TypeLine("  Two-Handed Sword ", sword));
        Assert.Equal("Weapon", ItemDetails.TypeLine(null, sword));
        Assert.Equal("Weapon", ItemDetails.TypeLine(" ", sword));
        Assert.Null(ItemDetails.TypeLine(null, ItemLook.None));
        Assert.All(Enum.GetValues<ItemCategory>(), category => Assert.NotNull(ItemDetails.CategoryWord(category)));
        Assert.All(Enum.GetValues<ItemRarity>(), rarity => Assert.DoesNotContain("Unknown", ItemDetails.RarityWord(rarity)));
    }

    [Fact]
    public void TagsAddTheCategoryAndTheGamesStates()
    {
        var sword = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Rare, 12, 12);
        Assert.Equal("Weapon", ItemDetails.Tags("Two-Handed Sword", sword));
        Assert.Null(ItemDetails.Tags(null, sword));                // the category is already the type line
        Assert.Null(ItemDetails.Tags("weapon", sword));            // the caption says it
        Assert.Equal("Weapon · Equipped", ItemDetails.Tags("Two-Handed Sword", sword, equipped: true));
        Assert.Equal("Equipped · Broken", ItemDetails.Tags(null, sword, equipped: true, broken: true));
    }

    [Fact]
    public void CountLinesSayHowManyAndWhere()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("1,234 in the ledger", ItemDetails.CountLine(1234, false, "in the ledger"));
            Assert.Equal("1 in this slot", ItemDetails.CountLine(1, false, "in this slot"));
            Assert.Equal("3 in the ledger", ItemDetails.CountLine(3, true, "in the ledger"));
            Assert.Null(ItemDetails.CountLine(1, true, "in this slot"));
            Assert.Null(ItemDetails.CountLine(0, false, "in the ledger"));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void GameTextsLoseTheirMarkupAndTipsCutLongDescriptions()
    {
        Assert.Equal("Sharp blade, heavy swing", ItemDetails.Plain("<color=#ffcc00>Sharp</color>  <b>blade</b>,\nheavy swing"));
        Assert.Null(ItemDetails.Plain("<b></b>  "));
        Assert.Null(ItemDetails.Plain(null));
        Assert.Equal("a < b", ItemDetails.Plain("a < b"));

        Assert.Equal("Short text.", ItemDetails.Cut(" Short\n text. "));
        Assert.Null(ItemDetails.Cut("   "));
        var text = string.Join(' ', Enumerable.Repeat("word", 80));
        var cut = ItemDetails.Cut(text)!;
        Assert.EndsWith("word…", cut);
        Assert.InRange(cut.Length, ItemDetails.TipDescription / 2, ItemDetails.TipDescription);
        var unbroken = new string('x', 400);
        Assert.Equal(ItemDetails.TipDescription, ItemDetails.Cut(unbroken)!.Length);
    }

    [Fact]
    public void ATipHasNoRawIds()
    {
        var look = ItemLook.Of(ItemCategory.Weapons, ItemRarity.Epic, 5, 12);
        var tip = ItemDetails.Tip("Flamebound Sword", look, "Two-Handed Sword", "A blade that remembers the forge.",
            "2 in the ledger", several: true);
        Assert.Equal(new ItemTipText("Flamebound Sword", ItemRarity.Epic, "Two-Handed Sword", "Up to Epic · Levels 5–12",
            "2 in the ledger", "Weapon", "A blade that remembers the forge."), tip);
        var bare = ItemDetails.Tip("Wood Log", ItemLook.None, null, null, null);
        Assert.Equal(new ItemTipText("Wood Log", null, null, null, null, null, null), bare);
    }

    [Fact]
    public void NamesTakeTheirRaritysColourFromUncommonUp()
    {
        Assert.False(LedgerLook.Tinted(null));
        Assert.False(LedgerLook.Tinted(ItemRarity.Common));
        Assert.False(LedgerLook.Tinted((ItemRarity)9));
        Assert.All(new[] { ItemRarity.Uncommon, ItemRarity.Rare, ItemRarity.Epic, ItemRarity.Legendary },
            rarity => Assert.True(LedgerLook.Tinted(rarity)));
        Assert.Equal(5, Enum.GetValues<ItemRarity>().Select(LedgerLook.RarityColor).Distinct().Count());
    }

    [Theory]
    [InlineData(100, 100, 300, 200, 100, 164)]   // under the cell
    [InlineData(100, 650, 300, 200, 100, 446)]   // no room under it: over it
    [InlineData(900, 100, 300, 200, 700, 164)]   // at the window's right: moved in
    [InlineData(100, 300, 300, 700, 164, 100)]   // room neither under nor over: beside it, on the right
    [InlineData(800, 300, 300, 700, 496, 100)]   // ... on the left at the window's right
    [InlineData(500, 300, 1200, 900, 0, 0)]      // larger than the window: its top left
    public void ATipGoesUnderOverOrBesideItsCell(float x0, float y0, float width, float height, float x, float y)
    {
        var area = new UiRect(0, 0, 1000, 800);
        var at = LedgerLook.TipAt(x0, y0, x0 + 60, y0 + 60, width, height, area, 4);
        Assert.Equal((x, y), at);
        if (width <= area.Width && height <= area.Height)
        {
            Assert.InRange(at.X, area.X, area.X + area.Width - width);
            Assert.InRange(at.Y, area.Y, area.Y + area.Height - height);
        }
    }

    // ---- a tip's lines ----

    // Sol's review of 0.8.2: wrapped lines were kept by UiKit.TextGrow, which is 1 at every text scale up to 100 %, so lines
    // wrapped at 80 % drew at 100 % and ran out of the tip. They are kept by the scale, the text scale and the settings'
    // revision now. Characters 8 pixels wide at 80 %, 10 at 100 %, 13 with a wider font; lines at most 140 pixels.
    [Fact]
    public void WrappedLinesAreMeasuredAgainWhenTheTextSizeChanges()
    {
        const string Text = "wrapa wrapb wrapc wrapd wrape wrapf";
        const float Width = 140;
        static Func<string, float> Chars(float pixels) => line => line.Length * pixels;
        var at80 = new LedgerLook.WrapKey(Text, GameTextStyle.UiSecondary, 17, (int)Width, 4, Scale: 1, TextScale: 0.8f, Revision: 1);
        var at100 = at80 with { TextScale = 1f, Revision = 2 };
        var wider = at100 with { Revision = 3 };

        var small = LedgerLook.Wrap(at80, Width, Chars(8), line => line);
        Assert.Equal(["wrapa wrapb wrapc", "wrapd wrape wrapf"], small);
        Assert.Same(small, LedgerLook.Wrap(at80, Width, _ => throw new InvalidOperationException("kept"), line => line));
        // what 0.8.2 drew at 100 %: the 80 % lines, too wide for the tip
        Assert.Contains(small, line => line.Length * 10f > Width);

        var large = LedgerLook.Wrap(at100, Width, Chars(10), line => line);
        Assert.Equal(["wrapa wrapb", "wrapc wrapd", "wrape wrapf"], large);
        Assert.All(large, line => Assert.InRange(line.Length * 10f, 0, Width));

        // the same text scale with another font (a settings change): measured again too
        var widest = LedgerLook.Wrap(wider, Width, Chars(13), line => line);
        Assert.Equal(["wrapa", "wrapb", "wrapc", "wrapd …"], widest);
        Assert.All(widest, line => Assert.InRange(line.Length * 13f, 0, Width));

        // a bigger UI (the scale) is another key as well
        Assert.NotEqual(at100, at100 with { Scale = 1.5f });
        Assert.NotEqual(at80, at80 with { TextScale = 1f });
    }

    // ---- the game's texts and item view ----

    [Fact]
    public void TextsNotReadYetAreAskedAgainLater()
    {
        int captions = 0, descriptions = 0;
        string? caption = null;
        var texts = new LedgerItemTexts(_ => { captions++; return caption; },
            _ => { descriptions++; return "<i>Burns well.</i>"; }, () => "en-us");
        Assert.Equal((null, "Burns well."), texts.Of(Wood, 0));
        Assert.Equal((null, "Burns well."), texts.Of(Wood, LedgerItemTexts.RetryMs - 1));
        Assert.Equal((1, 1), (captions, descriptions));
        caption = "Material";
        Assert.Equal(("Material", "Burns well."), texts.Of(Wood, LedgerItemTexts.RetryMs));
        // the description it had is kept, not read again
        Assert.Equal((2, 1), (captions, descriptions));
        Assert.Equal(("Material", "Burns well."), texts.Of(Wood, 100 * LedgerItemTexts.RetryMs));
        Assert.Equal((2, 1), (captions, descriptions));
        Assert.Equal((null, null), texts.Of(default, 0));
        texts.Clear();
        texts.Of(Wood, 0);
        Assert.Equal((3, 2), (captions, descriptions));
    }

    [Fact]
    public void TextsKilnCannotGiveAreNone()
    {
        var texts = new LedgerItemTexts(_ => throw new KilnUnavailableException("items.text", "no tables", null),
            _ => throw new InvalidOperationException(), () => throw new KilnUnavailableException("content.text", "no tables", null));
        Assert.Equal((null, null), texts.Of(Wood, 0));
    }

    // Sol's review of 0.8.2: the texts were kept by item only, so a player who looked at an item in English, switched the
    // game to German and opened the ledger again still read the English caption and description.
    [Fact]
    public void TextsAreReadAgainInTheGamesNewLanguage()
    {
        string? language = "en-us";
        int reads = 0;
        var captions = new Dictionary<string, string> { ["en-us"] = "Material", ["de-de"] = "Werkstoff" };
        var descriptions = new Dictionary<string, string> { ["en-us"] = "Burns well.", ["de-de"] = "Brennt gut." };
        var texts = new LedgerItemTexts(_ => { reads++; return language is null ? null : captions[language]; },
            _ => language is null ? null : descriptions[language], () => language);

        Assert.Equal(("Material", "Burns well."), texts.Of(Wood, 0));
        Assert.Equal(("Material", "Burns well."), texts.Of(Wood, 10 * LedgerItemTexts.RetryMs));
        Assert.Equal(1, reads);

        language = "de-de";
        Assert.Equal(("Werkstoff", "Brennt gut."), texts.Of(Wood, 10 * LedgerItemTexts.RetryMs + 1));
        Assert.Equal(2, reads);
        Assert.Equal(("Werkstoff", "Brennt gut."), texts.Of(Wood, 20 * LedgerItemTexts.RetryMs));
        Assert.Equal(2, reads);

        // texts gone (the game's tables not read) and back: read again, not the German kept from before
        language = null;
        Assert.Equal((null, null), texts.Of(Wood, 20 * LedgerItemTexts.RetryMs + 1));
        language = "en-us";
        Assert.Equal(("Material", "Burns well."), texts.Of(Wood, 20 * LedgerItemTexts.RetryMs + 2));
        Assert.Equal(4, reads);
    }

    [Fact]
    public void TheGamesItemViewKeepsItsLinesButNotTheName()
    {
        var lines = LedgerGameView.Of(["Flamebound Sword", "<b>Damage</b> 120", "Damage 120", null, " ", "Stamina cost 18",
            "flamebound sword", "Damage 120"], "Flamebound Sword");
        Assert.Equal(["Damage 120", "Stamina cost 18", "Damage 120"], lines);
        Assert.Equal(14, LedgerGameView.Of(Enumerable.Range(0, 40).Select(i => $"Line {i}"), "x").Length);
    }
}
