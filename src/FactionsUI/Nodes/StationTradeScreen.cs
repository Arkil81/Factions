using System;
using System.Globalization;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Nodes;

/// <summary>
/// Whether Factions trades on this faction's behalf, and the faction-wide budget that pays for it.
///
/// <para><b>Why this exists.</b> An NPC faction's brain ranks trade partners every cycle and its
/// manager flies convoys off that ranking; a player faction's brain is switched off by design, so
/// before this a player faction could neither fly out to buy what it was short of nor sell what it
/// had spare. Worse, it was invisible: the same gate that stopped its own convoys also stopped it
/// publishing what it lacked, so no neighbour could offer either. Measured live on 2026-09-09, where
/// a player faction carried ninety unmet demands across twenty-seven items while every NPC faction
/// around it traded normally.</para>
///
/// <para><b>Two switches, not one.</b> Selling moves goods the faction already has; buying spends
/// its treasury and tells every neighbour what it is short of. A player willing to do the first is
/// not thereby willing to do the second.</para>
///
/// <para>A window of its own for the reason <see cref="StationHoldScreen"/> is one, and it reads
/// <see cref="NodeDetailComponent"/>'s snapshot rather than taking a watch of its own — the station
/// window behind it owns that lifecycle.</para>
///
/// <para><b>The partner count and the hull row are the point of this window, not decoration.</b>
/// Both failures they report are otherwise silent: a faction that ranks no partner dispatches
/// nothing and logs nothing, and a buy pass with no cargo hull returns without a counter. A window
/// showing only the two switches would say "on" over a feature doing nothing at all.</para>
/// </summary>
internal sealed class StationTradeScreen : FactionsWindow
{
    /// <summary><see cref="NodeDetailScreen"/>'s size, which it opens over.</summary>
    private static readonly Vector2 WindowSize = FullSize;
    /// <summary>The policy text's height; the controls start below it.</summary>
    private const float DetailHeight = 0.36f;

    internal static StationTradeScreen Instance { get; private set; }

    private readonly string _nodeId;

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();
    private MyGuiControlMultilineText _detail;
    private MyGuiControlCheckbox _buyBox;
    private MyGuiControlCheckbox _sellBox;
    private MyGuiControlLabel _buyLabel;
    private MyGuiControlLabel _sellLabel;
    private MyGuiControlButton _incomeUp;
    private MyGuiControlButton _incomeDown;
    private MyGuiControlButton _treasuryUp;
    private MyGuiControlButton _treasuryDown;
    private MyGuiControlButton _budgetDefault;
    private MyGuiControlLabel _refiningLabel;
    private MyGuiControlLabel _assemblyLabel;
    private MyGuiControlLabel _cutthroatLabel;
    private MyGuiControlButton _refiningDown;
    private MyGuiControlButton _refiningUp;
    private MyGuiControlButton _assemblyDown;
    private MyGuiControlButton _assemblyUp;
    private MyGuiControlButton _marginDefault;
    private MyGuiControlLabel _foreignBanLabel;
    private MyGuiControlCheckbox _foreignBanBox;
    private MyGuiControlLabel _feeLimitLabel;
    private MyGuiControlButton _feeLimitDown;
    private MyGuiControlButton _feeLimitUp;
    private MyGuiControlButton _feeLimitOff;

    private int _drawnRevision = -1;

    /// <summary>True while <see cref="Refresh"/> is writing the boxes from the snapshot.
    ///
    /// <para>Assigning <c>IsChecked</c> may raise <c>IsCheckedChanged</c>, and this screen writes
    /// both boxes on every revision — so without this guard a refresh would send the command that
    /// caused it, every time the snapshot moved. Written defensively rather than because the setter
    /// was confirmed to fire: it is correct either way, and the failure it prevents is a per-frame
    /// command loop against the server.</para></summary>
    private bool _syncing;

    private StationTradeScreen(string nodeId)
        : base(WindowSize)
    {
        _nodeId = nodeId;
        RecreateControls(constructor: true);
    }

    internal static void Open(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        try
        {
            StationTradeScreen existing = Instance;
            if (existing != null)
            {
                if (string.Equals(existing._nodeId, nodeId, StringComparison.Ordinal)) return;
                existing.CloseScreen();
            }
            MyGuiSandbox.AddScreen(new StationTradeScreen(nodeId));
        }
        catch (Exception ex)
        {
            Plugin.Log("trade window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.StationTradeScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
    }

    public override void OnRemoved()
    {
        // Guarded on still being the current window, for the reason NodeDetailScreen records.
        if (Instance == this) Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Trade for this faction");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;
        Vector2 buttonSize = new Vector2(0.16f, 0.04f);
        float gap = 0.17f;

        _heading = new MyGuiControlLabel(
            new Vector2(left, top), null, "", null, 0.9f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        _detail = new MyGuiControlMultilineText(
            new Vector2(left, top + 0.05f), new Vector2(ContentWidth, DetailHeight), null, "Blue", 0.8f,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
        };
        Controls.Add(_detail);

        // Tickboxes rather than flipping buttons: these are two independent on/off states, and a
        // button reading "Stop buying" states the current setting only by implication -- with two
        // side by side that is easy to misread.
        float row = top + 0.07f + DetailHeight;
        _buyLabel = AddLabel(new Vector2(left, row + 0.004f), "Buy what we are short of");
        _buyBox = AddCheckbox(new Vector2(left + 0.30f, row),
            "Send your own trade fleets out to acquire what your stations are short of, and let "
            + "neighbouring factions see that shortage so they can supply it. Spends the faction "
            + "treasury.", OnBuyChanged);

        _sellLabel = AddLabel(new Vector2(left + 0.42f, row + 0.004f), "Sell what we have spare");
        _sellBox = AddCheckbox(new Vector2(left + 0.72f, row),
            "Send surplus out to a faction that has asked for it. Earns credits and costs you the "
            + "goods.", OnSellChanged);

        row += 0.05f;
        _incomeUp = AddActionButton(new Vector2(left, row), buttonSize, "Income +5%",
            "Raise the share of recent income trade may spend per window.", OnIncomeUpClicked);
        _incomeDown = AddActionButton(new Vector2(left + gap, row), buttonSize, "Income -5%",
            "Lower it.", OnIncomeDownClicked);
        _treasuryUp = AddActionButton(new Vector2(left + gap * 2, row), buttonSize, "Treasury +1%",
            "Raise the share of spendable treasury surplus trade may draw on per window.",
            OnTreasuryUpClicked);
        _treasuryDown = AddActionButton(new Vector2(left + gap * 3, row), buttonSize, "Treasury -1%",
            "Lower it.", OnTreasuryDownClicked);

        row += 0.05f;
        _budgetDefault = AddActionButton(new Vector2(left, row), buttonSize, "Use world default",
            "Clear your own budget settings and follow the world's. This is also the only way back "
            + "to a default finer than one percent.", OnBudgetDefaultClicked);

        // What the faction charges when its nodes sell processed goods, on top of base value.
        Vector2 small = new Vector2(0.09f, 0.04f);
        row += 0.06f;
        _refiningLabel = AddLabel(new Vector2(left, row + 0.008f), "Refining");
        _refiningDown = AddActionButton(new Vector2(left + 0.21f, row), small, "-5%",
            "Charge less on top of base value for ingots your nodes sell.", OnRefiningDownClicked);
        _refiningUp = AddActionButton(new Vector2(left + 0.31f, row), small, "+5%",
            "Charge more for ingots.", OnRefiningUpClicked);
        _assemblyLabel = AddLabel(new Vector2(left + 0.42f, row + 0.008f), "Assembly");
        _assemblyDown = AddActionButton(new Vector2(left + 0.63f, row), small, "-5%",
            "Charge less on top of base value for components and other goods your nodes sell.",
            OnAssemblyDownClicked);
        _assemblyUp = AddActionButton(new Vector2(left + 0.73f, row), small, "+5%",
            "Charge more for components and other goods.", OnAssemblyUpClicked);

        row += 0.05f;
        _marginDefault = AddActionButton(new Vector2(left, row), buttonSize, "Default margins",
            "Clear both margins and charge the world's default.", OnMarginDefaultClicked);
        _cutthroatLabel = AddLabel(new Vector2(left + 0.18f, row + 0.008f), "");

        // The miners' rules for other factions' deposits.
        row += 0.06f;
        _foreignBanLabel = AddLabel(new Vector2(left, row + 0.004f), "Only mine our own deposits");
        _foreignBanBox = AddCheckbox(new Vector2(left + 0.30f, row),
            "Keep your miners off other factions' deposits, even ice for a station short of fuel.",
            OnForeignBanChanged);
        _feeLimitLabel = AddLabel(new Vector2(left + 0.42f, row + 0.008f), "Fee limit");
        _feeLimitDown = AddActionButton(new Vector2(left + 0.58f, row), new Vector2(0.07f, 0.04f), "-0.1",
            "Pay a lower mining fee at most, as a share of what the ore is worth where it is delivered.",
            OnFeeLimitDownClicked);
        _feeLimitUp = AddActionButton(new Vector2(left + 0.66f, row), new Vector2(0.07f, 0.04f), "+0.1",
            "Allow a higher mining fee.", OnFeeLimitUpClicked);
        _feeLimitOff = AddActionButton(new Vector2(left + 0.74f, row), new Vector2(0.09f, 0.04f), "No limit",
            "Pay whatever fee the deposit's owner asks.", OnFeeLimitOffClicked);

        _status = NewStatusLabel(left);
        Controls.Add(_status);

        _drawnRevision = -1;
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, 0.8f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    /// <summary>A tickbox. The handler is attached AFTER
    /// construction and every later write goes through <see cref="_syncing"/>, so neither the
    /// initial value nor a refresh can be mistaken for a click.</summary>
    private MyGuiControlCheckbox AddCheckbox(Vector2 position, string tooltip, Action<MyGuiControlCheckbox> onChanged)
    {
        var box = new MyGuiControlCheckbox(
            position: position,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip)
        {
            Enabled = false,
        };
        box.IsCheckedChanged = onChanged;
        Controls.Add(box);
        return box;
    }

    /// <summary>Named arguments, copied from <see cref="StationHoldScreen"/>'s: this constructor's
    /// positional order is not the one it reads like, and getting it wrong compiles as four
    /// unrelated conversion errors rather than anything that names the real mistake.</summary>
    private MyGuiControlButton AddActionButton(
        Vector2 position, Vector2 size, string text, string tooltip, Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: position,
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: size,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip,
            text: new StringBuilder(text),
            textScale: 0.7f,
            onButtonClick: onClick)
        {
            Enabled = false,
        };
        Controls.Add(button);
        return button;
    }

    // ---- Drawing ------------------------------------------------------------------------------

    public override bool Draw()
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null)
        {
            // Re-asserted every frame for the reason the develop screen records: the window behind
            // may be closed first, and this screen never took a watch of its own.
            component.Watch(_nodeId);
            if (component.Revision != _drawnRevision) Refresh(component);
            WriteStatus(component);
        }
        return base.Draw();
    }

    /// <summary>The server's reply to the last click, for as long as it is fresh, then the
    /// snapshot's age. Before FAC-571 (audit STN-4) this label was created and never written, so
    /// every refusal from this window was invisible in it. The tooltip carries the whole reply and
    /// the ones before it: "Use world default" alone sends three.</summary>
    private void WriteStatus(NodeDetailComponent component)
    {
        if (_status == null) return;
        DateTime now = DateTime.UtcNow;
        string idle = "";
        if (component.HasSnapshot && string.Equals(component.Detail.Id, _nodeId, StringComparison.Ordinal))
            idle = "updated " + Factions.Wire.UiText.Ago((int)Math.Max(0, (now - component.LastSnapshotUtc).TotalSeconds));
        string text = _line.Pick(now, component.LastCommandMessage, component.LastCommandUtc,
            NodeDetailComponent.CommandMessageSeconds, null, idle);
        _statusWriter.Write(_status, text, WindowSize.X - 0.04f, component.Replies);
    }

    private void Refresh(NodeDetailComponent component)
    {
        _drawnRevision = component.Revision;
        WireNodeDetail detail = component.Detail;

        if (!detail.Exists || !string.Equals(detail.Id, _nodeId, StringComparison.Ordinal))
        {
            _heading.Text = PlaceNames.Of(_nodeId);
            _detail.Text = new StringBuilder(NodeDetailComponent.WaitingText(component, _nodeId));
            SetChecked(false, false);
            SetEnabled(false);
            return;
        }

        // The switch is faction-wide; the node is only where the window was opened from.
        _heading.Text = "Faction-wide, opened from " + UiText.Place(detail.DisplayName, detail.Id);

        var sb = new StringBuilder();
        if (!detail.Owned)
        {
            sb.AppendLine("This node is not yours, so there is no trade policy to set here.");
            _detail.Text = sb;
            SetChecked(false, false);
            SetEnabled(false);
            return;
        }

        bool anyOn = detail.TradeBuyOptIn || detail.TradeSellOptIn;

        // The boxes below carry the on/off state now, so this says what each one MEANS rather than
        // repeating whether it is set.
        sb.AppendLine(detail.TradeBuyOptIn
            ? "Buying is on: your trade fleets go out for what you are short of, and neighbours can see"
              + " the shortage and offer to supply it."
            : "Buying is off: nothing is fetched, and no other faction can tell what you lack.");
        sb.AppendLine(detail.TradeSellOptIn
            ? "Selling is on: surplus goes out to factions that have asked for it."
            : "Selling is off: your surplus stays where it is.");
        sb.AppendLine();

        if (anyOn)
        {
            // The two silent failures. Reported before the budget, because neither is fixed by
            // money and both make everything below irrelevant.
            if (detail.TradePartners == 0)
            {
                sb.AppendLine("NO TRADE PARTNERS - nothing will be sent either way.");
                sb.AppendLine("  A faction can be a partner when you are not hostile to it, have not");
                sb.AppendLine("  embargoed it, and one of its nodes is near enough to your own.");
            }
            else
            {
                sb.AppendLine(detail.TradePartners + " faction(s) you can trade with.");
            }

            if (!detail.TradeHasHull)
                sb.AppendLine("NO TRADE SHIP - buying sends nothing without one. In the Fleet window, keep a trade ship with a Keep for any work roster.");

            sb.AppendLine("Trade fleets out: " + detail.TradeInFlight + " of " + detail.TradeMaxFleets + " allowed.");
            sb.AppendLine("Shortages other factions can see and supply: " + detail.TradeUnserved
                          + (detail.TradeBuyOptIn ? "" : "  (buying is off)"));
            sb.AppendLine();
        }

        sb.AppendLine("Faction budget per window - what sending trade fleets may spend:");
        sb.AppendLine("  income   " + Percent(detail.TradeBudgetIncomeFraction)
                      + Marker(detail.TradeBudgetOverrideMask, 1));
        sb.AppendLine("  treasury " + Percent(detail.TradeBudgetTreasuryFraction)
                      + Marker(detail.TradeBudgetOverrideMask, 2));
        sb.AppendLine("  floor    " + UiText.Credits(detail.TradeBudgetFloor)
                      + Marker(detail.TradeBudgetOverrideMask, 4));
        sb.AppendLine(CostText.BudgetWindowLine(detail.BudgetWindowSeconds));
        sb.AppendLine(CostText.TreasuryLine(detail.Treasury));
        sb.AppendLine();
        sb.AppendLine("This bounds what you spend SENDING trade fleets. The goods themselves are paid "
                      + "for at the stop. Your treasury is the hard limit whatever the budget says. "
                      + "The floor is set with !factions station tradebudget floor <credits>.");
        bool hasMargins = detail.MarginDefault > 0;
        if (hasMargins)
        {
            sb.AppendLine();
            sb.AppendLine("Margins - what your nodes charge on top of base value when they sell: refining on "
                          + "ingots, assembly on components and other goods. Charged to trade convoys, to "
                          + "factions that pick goods up from you, and on your store prices. Ore and gas carry none.");
            sb.AppendLine("Other factions' deposits - a fee limit of 1.0 means your miners never pay more than "
                          + "the ore is worth where they deliver it. Ice for a station short of fuel ignores the limit.");
        }
        _detail.Text = sb;

        SetChecked(detail.TradeBuyOptIn, detail.TradeSellOptIn);
        SetEnabled(true);
        RefreshMargins(detail, hasMargins);
    }

    /// <summary>The margin and foreign-deposit rows. Hidden against a server that predates them,
    /// which sends a zero default.</summary>
    private void RefreshMargins(WireNodeDetail detail, bool shown)
    {
        foreach (MyGuiControlBase c in new MyGuiControlBase[]
                 {
                     _refiningLabel, _assemblyLabel, _cutthroatLabel, _refiningDown, _refiningUp, _assemblyDown,
                     _assemblyUp, _marginDefault, _foreignBanLabel, _foreignBanBox, _feeLimitLabel, _feeLimitDown,
                     _feeLimitUp, _feeLimitOff,
                 })
            if (c != null) c.Visible = shown;
        if (!shown) return;

        _refiningLabel.Text = "Refining " + Whole(detail.RefiningMargin) + ((detail.MarginOverrideMask & 1) != 0 ? "" : " (default)");
        _assemblyLabel.Text = "Assembly " + Whole(detail.AssemblyMargin) + ((detail.MarginOverrideMask & 2) != 0 ? "" : " (default)");
        bool cutthroat = detail.RefiningMargin > detail.CutthroatMarginThreshold
                         || detail.AssemblyMargin > detail.CutthroatMarginThreshold;
        _cutthroatLabel.Text = cutthroat
            ? "Above " + Whole(detail.CutthroatMarginThreshold) + ": every sale lowers the buyer's standing toward you."
            : "Above " + Whole(detail.CutthroatMarginThreshold) + ", buyers' standing toward you drops.";
        _feeLimitLabel.Text = detail.ForeignFeeLimit > 0
            ? "Fee limit " + detail.ForeignFeeLimit.ToString("0.0#", CultureInfo.InvariantCulture)
            : "Fee limit: none";

        _syncing = true;
        try { _foreignBanBox.IsChecked = detail.ForeignDepositsBanned; }
        finally { _syncing = false; }
        _feeLimitDown.Enabled = !detail.ForeignDepositsBanned && (detail.ForeignFeeLimit <= 0 || detail.ForeignFeeLimit > 0.1001);
        _feeLimitUp.Enabled = !detail.ForeignDepositsBanned;
        _feeLimitOff.Enabled = !detail.ForeignDepositsBanned && detail.ForeignFeeLimit > 0;
    }

    private static string Whole(double fraction)
    {
        return ((int)Math.Round(fraction * 100.0)).ToString(CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>Writes both boxes from the snapshot without either write reading as a click.</summary>
    private void SetChecked(bool buy, bool sell)
    {
        _syncing = true;
        try
        {
            if (_buyBox != null) _buyBox.IsChecked = buy;
            if (_sellBox != null) _sellBox.IsChecked = sell;
        }
        finally { _syncing = false; }
    }

    private void SetEnabled(bool owned)
    {
        if (_buyBox != null) _buyBox.Enabled = owned;
        if (_sellBox != null) _sellBox.Enabled = owned;
        if (_incomeUp != null) _incomeUp.Enabled = owned;
        if (_incomeDown != null) _incomeDown.Enabled = owned;
        if (_treasuryUp != null) _treasuryUp.Enabled = owned;
        if (_treasuryDown != null) _treasuryDown.Enabled = owned;
        if (_budgetDefault != null) _budgetDefault.Enabled = owned;
        foreach (MyGuiControlBase c in new MyGuiControlBase[]
                 {
                     _refiningDown, _refiningUp, _assemblyDown, _assemblyUp, _marginDefault, _foreignBanBox,
                     _feeLimitDown, _feeLimitUp, _feeLimitOff,
                 })
            if (c != null) c.Enabled = owned;
        if (!owned) RefreshMargins(new WireNodeDetail(), false);
    }

    private static string Percent(double fraction)
    {
        return (fraction * 100.0).ToString("0.###", CultureInfo.InvariantCulture) + "%";
    }

    private static string Marker(byte mask, int bit)
    {
        return (mask & bit) != 0 ? "   (yours)" : "   (world default)";
    }

    // ---- Actions ------------------------------------------------------------------------------

    /// <summary>Sends the state the BOX now shows, not a flip of what the snapshot said. The wire
    /// verb carries the direction and the wanted value, so a stale snapshot re-asserts what the
    /// player ticked instead of inverting the other direction.
    ///
    /// <para>Ignored while <see cref="_syncing"/>: that write came from the server, not the
    /// player.</para></summary>
    private void OnBuyChanged(MyGuiControlCheckbox box)
    {
        if (_syncing || box == null) return;
        Send(WireNodeCommand.TradeToggle, "buy", box.IsChecked ? 1 : 0);
    }

    private void OnSellChanged(MyGuiControlCheckbox box)
    {
        if (_syncing || box == null) return;
        Send(WireNodeCommand.TradeToggle, "sell", box.IsChecked ? 1 : 0);
    }

    private void OnIncomeUpClicked(MyGuiControlButton button) { NudgeBudget("income", 5); }
    private void OnIncomeDownClicked(MyGuiControlButton button) { NudgeBudget("income", -5); }
    private void OnTreasuryUpClicked(MyGuiControlButton button) { NudgeBudget("treasury", 1); }
    private void OnTreasuryDownClicked(MyGuiControlButton button) { NudgeBudget("treasury", -1); }

    /// <summary>Nudges one budget knob by whole percent, off the value the snapshot is showing.
    /// Clamped at zero here as well as on the server: a negative share is not a thing, and -1 is the
    /// wire's own "clear this knob" sentinel, so it must never be reached by arithmetic.</summary>
    private void NudgeBudget(string knob, int deltaPercent)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null) return;
        double current = string.Equals(knob, "income", StringComparison.Ordinal)
            ? component.Detail.TradeBudgetIncomeFraction
            : component.Detail.TradeBudgetTreasuryFraction;
        int percent = (int)Math.Round(current * 100.0) + deltaPercent;
        if (percent < 0) percent = 0;
        Send(WireNodeCommand.TradeBudget, knob, percent);
    }

    private void OnBudgetDefaultClicked(MyGuiControlButton button)
    {
        // -1 is the wire's clear sentinel; three sends because the knobs are independent.
        Send(WireNodeCommand.TradeBudget, "income", -1);
        Send(WireNodeCommand.TradeBudget, "treasury", -1);
        Send(WireNodeCommand.TradeBudget, "floor", -1);
    }

    private void OnRefiningDownClicked(MyGuiControlButton button) { NudgeMargin("refining", -5); }
    private void OnRefiningUpClicked(MyGuiControlButton button) { NudgeMargin("refining", 5); }
    private void OnAssemblyDownClicked(MyGuiControlButton button) { NudgeMargin("assembly", -5); }
    private void OnAssemblyUpClicked(MyGuiControlButton button) { NudgeMargin("assembly", 5); }

    /// <summary>Nudges one margin by whole percent off the value shown, held to 0..100: -1 is the
    /// wire's "use the default" sentinel and must not be reached by arithmetic.</summary>
    private void NudgeMargin(string stage, int deltaPercent)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null) return;
        double current = string.Equals(stage, "refining", StringComparison.Ordinal)
            ? component.Detail.RefiningMargin
            : component.Detail.AssemblyMargin;
        int percent = (int)Math.Round(current * 100.0) + deltaPercent;
        if (percent < 0) percent = 0;
        if (percent > 100) percent = 100;
        Send(WireNodeCommand.Margin, stage, percent);
    }

    private void OnMarginDefaultClicked(MyGuiControlButton button)
    {
        Send(WireNodeCommand.Margin, "refining", -1);
        Send(WireNodeCommand.Margin, "assembly", -1);
    }

    private void OnForeignBanChanged(MyGuiControlCheckbox box)
    {
        if (_syncing || box == null) return;
        Send(WireNodeCommand.ForeignMining, "ban", box.IsChecked ? 1 : 0);
    }

    private void OnFeeLimitDownClicked(MyGuiControlButton button) { NudgeFeeLimit(-10); }
    private void OnFeeLimitUpClicked(MyGuiControlButton button) { NudgeFeeLimit(10); }
    private void OnFeeLimitOffClicked(MyGuiControlButton button) { Send(WireNodeCommand.ForeignMining, "limit", -1); }

    /// <summary>Nudges the fee limit in tenths. From no limit, either button starts at 1.0, which
    /// is "never pay more than the ore is worth"; the floor is 0.1.</summary>
    private void NudgeFeeLimit(int deltaHundredths)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null) return;
        double current = component.Detail.ForeignFeeLimit;
        int hundredths = current > 0 ? (int)Math.Round(current * 100.0) + deltaHundredths : 100;
        if (hundredths < 10) hundredths = 10;
        Send(WireNodeCommand.ForeignMining, "limit", hundredths);
    }

    private void Send(WireNodeCommand command, string target, int value)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null) return;
        component.SendCommand(command, target, value);
    }
}
