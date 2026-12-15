using Kiln;

namespace KilnStorageTerminal;

// Cross-base linking UI on the Chests tab (0.10.0): the Cross-base links row and inspector (home base authorization,
// prepared targets, linked bases with live states and Unlink, Link another base) plus the Link targets picker.
internal sealed partial class TerminalPanel
{
    internal static readonly Guid CrossBaseRow = new("f1a3e000-0000-4000-8000-00000000b45e");

    private BaseLinkRow[] _baseLinks = [];
    private LinkTargetRow[] _linkTargets = [];
    private bool _showLinkTargets;
    private string _linkFilter = "";
    private Guid _chosenLinkTarget;
    private int _baseLinkLimit = LedgerRules.DefaultBaseLinks;
    private BaseAuthState _homeAuth;
    private string _preparedBase = "";

    private void ResetCrossBase()
    {
        _baseLinks = [];
        _linkTargets = [];
        _showLinkTargets = false;
        _linkFilter = "";
        _chosenLinkTarget = Guid.Empty;
        _baseLinkLimit = LedgerRules.DefaultBaseLinks;
        _homeAuth = BaseAuthState.Unknown;
        _preparedBase = "";
    }

    private void CloseLinkTargets()
    {
        if (_showLinkTargets) _focusChestRow = true;
        _showLinkTargets = false;
        _linkTargets = [];
        _chosenLinkTarget = Guid.Empty;
    }

    internal static (string Words, UiTone Tone) BaseLinkStateDisplay(BaseLinkState state) => state switch
    {
        BaseLinkState.Active => ("Active", UiTone.Ok),
        BaseLinkState.NoAccess => ("No access", UiTone.Warn),
        BaseLinkState.BaseMissing => ("Base missing", UiTone.Bad),
        BaseLinkState.AnchorMissing => ("Anchor unavailable", UiTone.Warn),
        BaseLinkState.Disabled => ("Disabled", UiTone.Warn),
        BaseLinkState.SameBase => ("Same base", UiTone.Neutral),
        BaseLinkState.OutOfReach => ("Out of reach", UiTone.Warn),
        _ => ("Unavailable", UiTone.Warn)
    };

    internal static string LinkKindLabel(CrossBaseLinkKind kind) => kind switch
    {
        CrossBaseLinkKind.Ledger => "Flamebound Ledger",
        CrossBaseLinkKind.Relay => "Flame Relay",
        CrossBaseLinkKind.AdjacentBase => "Adjacent relay bridge",
        _ => "Base link"
    };

    internal static string HomeAuthLabel(BaseAuthState auth) => auth switch
    {
        BaseAuthState.KilnManaged => "Kiln base members",
        BaseAuthState.ClaimedByYou => "Ledger access granted",
        BaseAuthState.ClaimedByOther => "Owned by another player",
        BaseAuthState.Unclaimed => "Not yet authorized",
        _ => "Unavailable"
    };

    internal static LinkTargetRow[] FilterLinkTargets(LinkTargetRow[] all, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? all : Array.FindAll(all, row =>
            (row.Name ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            LinkKindLabel(row.Kind).Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    private UiRowContent CrossBaseRowContent()
    {
        string subtitle;
        string? badge = null;
        var tone = UiTone.Neutral;
        if (_baseLinkLimit <= 0)
        {
            subtitle = "Disabled by host";
            badge = "Off";
            tone = UiTone.Warn;
        }
        else if (_baseLinks.Length == 0)
        {
            subtitle = !string.IsNullOrEmpty(_preparedBase)
                ? $"Prepared target · {_preparedBase}"
                : "Same base only · Link another base";
        }
        else
        {
            int active = _baseLinks.Count(l => l.State == BaseLinkState.Active);
            int broken = _baseLinks.Count(l => l.State is not (BaseLinkState.Active or BaseLinkState.SameBase));
            subtitle = $"{active:N0} of {Plural(_baseLinks.Length, "link", "links")} active";
            if (broken > 0)
            {
                badge = $"{broken:N0} blocked";
                tone = _baseLinks.Any(l => l.State == BaseLinkState.BaseMissing) ? UiTone.Bad : UiTone.Warn;
            }
            else
            {
                badge = active == _baseLinks.Length ? "Linked" : "Same base";
                tone = active == _baseLinks.Length ? UiTone.Ok : UiTone.Neutral;
            }
        }
        return new UiRowContent
        {
            Title = "Cross-base links",
            Subtitle = subtitle,
            Badge = badge,
            Tone = tone,
            Icon = UiGameLook.ArtAt(LedgerLook.ReachIcon)?.Image,
            Chevron = true
        };
    }

    private void CrossBaseInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var heading = _baseLinkLimit <= 0 ? "Disabled by host"
            : _baseLinks.Length == 0 ? $"No linked bases (limit {_baseLinkLimit:N0})"
            : $"{_baseLinks.Length:N0} of {_baseLinkLimit:N0} linked";
        var top = LedgerLook.InspectorHead(k, info, LedgerIcon(), "Cross-base links", heading);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        bool actionable = _pending is null && !_stale;
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.crossbase", x0, x1, top, bottom - bh - k.U(16));

        y += k.Paragraph(bx0, y, bx1 - bx0,
            _baseLinkLimit <= 0
                ? "This host has set maxBaseLinks to 0, so ledgers reach only chests in their own Flame Altar base."
                : "Link this ledger to another of your Flame Altar bases via a remote Ledger, a Flame Relay, or an adjacent relay bridge. Every read and move checks your base permissions on the server.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);

        y = k.Divider(bx0, bx1, y, "This base");
        var authTone = _homeAuth switch
        {
            BaseAuthState.KilnManaged or BaseAuthState.ClaimedByYou => UiToken.Ok,
            BaseAuthState.ClaimedByOther => UiToken.Bad,
            _ => UiToken.Warn
        };
        y = k.Pair(bx0, bx1, y, "Ownership", HomeAuthLabel(_homeAuth), authTone);
        if (!string.IsNullOrEmpty(_preparedBase))
            y = k.Pair(bx0, bx1, y, "Prepared link", _preparedBase, UiToken.Info);

        if (_canBind && _baseLinkLimit > 0)
        {
            if (_homeAuth == BaseAuthState.Unclaimed)
            {
                if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(10), "Authorize this base##ledger.authbase",
                        UiButtonKind.Secondary, actionable, out var ab))
                    Send(LedgerAction.AuthorizeBase);
                _ = ui.InfoTip("Only the host or a server admin can authorize a base without Kiln members.");
                y = ab;
            }
            if (_homeAuth is BaseAuthState.KilnManaged or BaseAuthState.ClaimedByYou)
            {
                if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(10), "Prepare this ledger as a target##ledger.preparelink",
                        UiButtonKind.Secondary, actionable, out var pb))
                    Send(LedgerAction.PrepareLink);
                _ = ui.InfoTip("For ten minutes, this ledger appears first when you choose Link another base at the ledger you want to read.");
                y = pb;
            }
        }

        y = k.Divider(bx0, bx1, y + k.U(10), "Linked bases", _baseLinkLimit > 0 ? $"limit {_baseLinkLimit:N0}" : "off");
        if (_baseLinks.Length == 0 && _baseLinkLimit > 0)
        {
            y += k.Paragraph(bx0, y, bx1 - bx0,
                "The host or an admin can use /ledger authorize at an unassigned base and /ledger trust to share access. Then choose Link another base.",
                GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f);
        }
        else
        {
            foreach (var link in _baseLinks)
            {
                var (words, tone) = BaseLinkStateDisplay(link.State);
                var token = tone switch { UiTone.Ok => UiToken.Ok, UiTone.Warn => UiToken.Warn, UiTone.Bad => UiToken.Bad, _ => UiToken.Sub };
                y = k.Pair(bx0, bx1, y, $"{link.Name} ({LinkKindLabel(link.Kind)})", words, token);
                if (_canBind && (_homeAuth is BaseAuthState.KilnManaged or BaseAuthState.ClaimedByYou))
                {
                    using var id = ui.Id($"unlink-{link.Id:N}");
                    if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(4), "Unlink##ledger.unlinkbase",
                            UiButtonKind.DestructivePlain, actionable, out var ub))
                        Send(LedgerAction.UnlinkBase, binding: link.Id);
                    y = ub + k.U(8);
                }
            }
        }

        LedgerLook.EndBody(k, bx0, bx1, y + k.U(6));

        if (!_canBind || _baseLinkLimit <= 0) return;
        bool canAdd = actionable && !BindingsOmitted && _baseLinks.Length < _baseLinkLimit &&
            _homeAuth is BaseAuthState.KilnManaged or BaseAuthState.ClaimedByYou;
        var w = LedgerLook.ButtonWidth(k, "Link another base", 190);
        ui.PlaceNextWidget(x1 - w, bottom - bh, x1, bottom);
        if (ui.ActionButton("Link another base##ledger.scanlinks", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !canAdd }))
            Send(LedgerAction.ScanLinkTargets);
        _ = ui.InfoTip(_baseLinks.Length >= _baseLinkLimit
            ? "This ledger has reached its cross-base link limit."
            : "List your other authorized Flame Altar bases, ledgers and relays that can link here.");
    }

    private void DrawLinkTargetsBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        k.BookHead(book, "Link another base", _linkTargets.Length == 0 ? "None found" :
            _otherPages ? $"{_linkTargets.Length:N0} on this page" : $"{_linkTargets.Length:N0} available");
        ui.PlaceNextWidget(search.X, search.Y, search.X + search.Width, search.Y + search.Height);
        if (ui.SearchField("##ledger.links.search", ref _linkFilter, "Search by base or link type",
                new UiWidgetOptions { NoFindKeys = true })) _chestRows.ScrollToTop();
        var rows = FilterLinkTargets(_linkTargets, _linkFilter);
        int picked = _chosenLinkTarget == Guid.Empty ? 0 : Array.FindIndex(rows, r => r.TargetId == _chosenLinkTarget);
        if (picked < 0) picked = 0;
        _chestRows.Selected = picked;
        k.At(list.X, list.Y);
        if (ui.BeginChild("##ledger.linktargets", list.Width, list.Height, UiChildFlags.NavFlattened,
                UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
        {
            if (rows.Length == 0 && _linkTargets.Length > 0)
            {
                if (k.EmptyState(list, "No matching targets.", "Try another base name or link type.",
                        "Clear search##ledger.clearlinks", new UiWidgetOptions())) _linkFilter = "";
            }
            else if (rows.Length == 0)
            {
                if (k.EmptyState(list, "No other authorized bases found.",
                        "Check /ledger status at both bases. Ask the host for access or place a ledger or relay in the other base.",
                        "Scan again##ledger.rescanlinks.empty", new UiWidgetOptions { Disabled = _pending is not null || !_canBind }))
                    Send(LedgerAction.ScanLinkTargets);
            }
            else if (_chestRows.Begin(ui, "ledger.linktargets", rows.Length, k.Tokens.Metric(UiMetric.LibraryRow)))
            {
                foreach (var i in _chestRows.Visible)
                {
                    if (_focusChestRow && i == _chestRows.Selected && HasTopScreen())
                    {
                        ui.FocusKeyboardHere();
                        _focusChestRow = false;
                    }
                    var t = rows[i];
                    var row = new UiRowContent
                    {
                        Title = t.Name,
                        Subtitle = t.Prepared ? $"Prepared link · {LinkKindLabel(t.Kind)}" : LinkKindLabel(t.Kind),
                        Badge = t.Prepared ? "Ready" : null,
                        Tone = t.Prepared ? UiTone.Ok : UiTone.Neutral,
                        Icon = UiGameLook.ArtAt(LedgerLook.ReachIcon)?.Image,
                        Chevron = true
                    };
                    if (ui.ListRow("##ledger.linktarget" + i, row, new UiWidgetOptions { Selected = i == _chestRows.Selected }))
                        _chestRows.Selected = i;
                }
                _chestRows.End();
            }
        }
        ui.EndChild();
        _chosenLinkTarget = _chestRows.Selected >= 0 && _chestRows.Selected < rows.Length
            ? rows[_chestRows.Selected].TargetId : Guid.Empty;

        var mid = k.BookFoot(foot, $"{_baseLinks.Length:N0} of {_baseLinkLimit:N0} linked");
        if (LedgerLook.FootButton(k, foot.X + foot.Width, mid, "Back##ledger.linktargets.back", _pending is null, out var left))
            CloseLinkTargets();
        if (LedgerLook.FootButton(k, left - k.U(12), mid, _otherPages ? "Next page##ledger.rescanlinks" : "Scan again##ledger.rescanlinks", _pending is null && _canBind, out _))
            Send(LedgerAction.ScanLinkTargets);
    }

    private void LinkTargetsInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        bool idle = _pending is null;
        var target = _chosenLinkTarget == Guid.Empty ? (LinkTargetRow?)null
            : Array.Find(_linkTargets, r => r.TargetId == _chosenLinkTarget);

        if (target is { TargetId: var tid } chosen && tid != Guid.Empty)
        {
            var top = k.InspectorTop(info, LedgerLook.ReachIcon, LinkKindLabel(chosen.Kind), chosen.Name);
            var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.linktarget.info", x0, x1, top, bottom - bh - k.U(16));
            y += k.Paragraph(bx0, y, bx1 - bx0, chosen.Kind switch
            {
                CrossBaseLinkKind.Ledger => "Links this ledger to the Flamebound Ledger in that base, extending reach to its relays and its authorized cross-base links.",
                CrossBaseLinkKind.Relay => "Links this ledger to a Flame Relay in that base, extending reach to relays and chests around it.",
                _ => "Allows physical 12 m Flame Relay hops and chest reach to cross the Flame Altar border into that adjacent base."
            }, GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
            y = k.Divider(bx0, bx1, y, "Link");
            y = k.Pair(bx0, bx1, y, "Base", chosen.Name);
            y = k.Pair(bx0, bx1, y, "Kind", LinkKindLabel(chosen.Kind));
            if (chosen.Prepared) y = k.Pair(bx0, bx1, y, "Pairing", "Prepared target", UiToken.Ok);
            LedgerLook.EndBody(k, bx0, bx1, y + k.U(6));

            var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, "Link base", "Back");
            ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
            if (ui.ActionButton("Link base##ledger.linkbase", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !(idle && _canBind) }))
                Send(LedgerAction.LinkBase, binding: chosen.TargetId);
            ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
            if (ui.ActionButton("Back##ledger.linktarget.back", UiButtonKind.Secondary)) CloseLinkTargets();
            return;
        }

        var head = LedgerLook.InspectorHead(k, info, LedgerIcon(), "Link another base",
            _linkTargets.Length == 0 ? "None available" : Plural(_linkTargets.Length, "target", "targets"));
        var (ox0, ox1, oy) = LedgerLook.BeginBody(k, "##ledger.linktargets.empty", x0, x1, head, bottom - bh - k.U(16));
        oy += k.Paragraph(ox0, oy, ox1 - ox0,
            "You need access at both bases. The host or a server admin can authorize an unassigned base with /ledger authorize and share it with /ledger trust.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f);
        LedgerLook.EndBody(k, ox0, ox1, oy + k.U(6));
        var w = LedgerLook.ButtonWidth(k, "Back", 170);
        ui.PlaceNextWidget(x1 - w, bottom - bh, x1, bottom);
        if (ui.ActionButton("Back##ledger.linktargets.back.info", UiButtonKind.Secondary)) CloseLinkTargets();
    }
}
