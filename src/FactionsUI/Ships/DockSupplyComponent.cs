using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Ships;

/// <summary>
/// Client side of Refuel and Rearm at a Services Terminal: sends the requests the three injected
/// buttons and the rearm dialog make, and turns each reply into a dialog.
///
/// <para><b>Refuel is quote, confirm, commit.</b> The first request moves nothing and answers what
/// a fill would deliver and cost; the player confirms that sentence, and the commit carries the
/// quoted total as a ceiling the server will not charge past. So the number the player agrees to is
/// the most they can pay, even if the station's price moves in between.</para>
///
/// <para><b>Nothing is decided here.</b> Which terminal, which ship, which station and at what
/// price are all resolved again by the server on every request; the terminal entity id is borrowed
/// from <see cref="TerminalShipAssetsComponent"/>, which captures it for every Services Terminal
/// screen whatever the server grants.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class DockSupplyComponent : MySessionComponentBase
{
    internal static DockSupplyComponent Instance { get; private set; }

    /// <summary>The ship a pending refuel quote is about, so the confirmed commit names the same
    /// one even if the selection moved while the dialog was up.</summary>
    private long _refuelGrid;

    /// <summary>Requests awaiting their dialog. Each answer is a dialog and nothing else, so a click
    /// used to show nothing until it came and nothing at all if it never did (FAC-571, audit SVC-17):
    /// the clicked button now reads "Asking" while its request is out, and a lost reply is said.</summary>
    private readonly PendingReplies _pending = new PendingReplies();

    internal const string RefuelH2Kind = "hydrogen refuel quote";
    internal const string RefuelO2Kind = "oxygen refuel quote";
    private const string RefuelCommitKind = "refuel";
    internal const string RearmSurveyKind = "rearm survey";
    private const string RearmKind = "rearm";

    /// <summary>True while a request of <paramref name="kind"/> has had no answer.</summary>
    internal bool IsPending(string kind)
    {
        return _pending.IsPending(kind);
    }

    public override void UpdateAfterSimulation()
    {
        if (!_pending.Any) return;
        List<string> expired = _pending.TakeExpired(DateTime.UtcNow, PendingReplies.Timeout);
        if (expired == null) return;
        ShipAssetButtons.RefreshCurrent();
        for (int i = 0; i < expired.Count; i++)
            TerminalShipAssetsComponent.ShowMessage("NO ANSWER", PendingReplies.NoAnswer(expired[i]));
    }

    private void Begin(string kind)
    {
        _pending.Begin(kind, DateTime.UtcNow);
        ShipAssetButtons.RefreshCurrent();
    }

    private void End(string kind)
    {
        _pending.End(kind);
        ShipAssetButtons.RefreshCurrent();
    }

    private static string QuoteKind(WireDockGas gas)
    {
        return gas == WireDockGas.Oxygen ? RefuelO2Kind : RefuelH2Kind;
    }

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.DockRefuelResult, OnRefuelResult);
        UplinkComponent.RegisterHandler(WireMessageKind.RearmSurvey, OnRearmSurvey);
        UplinkComponent.RegisterHandler(WireMessageKind.RearmResult, OnRearmResult);
    }

    protected override void UnloadData()
    {
        Instance = null;
    }

    /// <summary>True when the server granted refuel and rearm to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.DockSupply);
        }
    }

    private static long TerminalEntityId
    {
        get
        {
            TerminalShipAssetsComponent terminal = TerminalShipAssetsComponent.Instance;
            return terminal == null ? 0 : terminal.TerminalEntityId;
        }
    }

    // ---- Requests -----------------------------------------------------------------------------

    internal void RequestRefuelQuote(long gridEntityId, WireDockGas gas)
    {
        long terminal = TerminalEntityId;
        if (!Available || terminal == 0 || gridEntityId == 0) return;
        _refuelGrid = gridEntityId;
        if (Send(FactionsWire.WriteDockRefuelRequest(terminal, gridEntityId, gas, false, 0), "refuel quote request"))
            Begin(QuoteKind(gas));
    }

    private void RequestRefuelCommit(long gridEntityId, WireDockGas gas, long maxCredits)
    {
        long terminal = TerminalEntityId;
        if (!Available || terminal == 0 || gridEntityId == 0) return;
        if (Send(FactionsWire.WriteDockRefuelRequest(terminal, gridEntityId, gas, true, maxCredits), "refuel request"))
            Begin(RefuelCommitKind);
    }

    internal void RequestRearmSurvey(long gridEntityId)
    {
        long terminal = TerminalEntityId;
        if (!Available || terminal == 0 || gridEntityId == 0) return;
        if (Send(FactionsWire.WriteRearmSurveyRequest(terminal, gridEntityId), "rearm survey request"))
            Begin(RearmSurveyKind);
    }

    internal void RequestRearm(long gridEntityId, long maxCredits, WireRearmPick[] picks, WireRearmReserve[] reserves)
    {
        long terminal = TerminalEntityId;
        if (!Available || terminal == 0 || gridEntityId == 0) return;
        if (Send(FactionsWire.WriteRearmRequest(terminal, gridEntityId, maxCredits, picks, reserves), "rearm request"))
            Begin(RearmKind);
    }

    private static bool Send(byte[] payload, string what)
    {
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, payload, true);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log(what + " failed: " + ex);
            return false;
        }
    }

    // ---- Replies ------------------------------------------------------------------------------

    private void OnRefuelResult(byte[] data)
    {
        WireDockGas gas;
        bool ok, quote;
        long litres, credits, balanceAfter;
        string message;
        WireReceiptLine[] receipt;
        WireSupplyTerms terms;
        if (!FactionsWire.TryReadDockRefuelResult(data, out gas, out ok, out quote, out litres, out credits,
                out message, out balanceAfter, out receipt, out terms))
        {
            Plugin.Log("DOCK_REFUEL_RESULT unreadable");
            return;
        }
        // A refusal carries quote=false whether it answered a quote or a commit, so both end; only
        // one of them is ever out.
        End(QuoteKind(gas));
        End(RefuelCommitKind);

        string caption = gas == WireDockGas.Oxygen ? "REFUEL O2" : "REFUEL H2";
        if (!ok)
        {
            TerminalShipAssetsComponent.ShowMessage(caption + " REFUSED", message);
            return;
        }
        if (!quote)
        {
            if (receipt != null && receipt.Length > 0) ReceiptScreen.Open(caption, true, receipt, balanceAfter, message, terms);
            else TerminalShipAssetsComponent.ShowMessage(caption, message);
            return;
        }

        // A quote: the player confirms the server's own sentence, and the commit carries its total.
        // The wallet sentence and the seller's terms follow it, so the cost, who pays it and what is
        // left are on the dialog before Buy (SVC-16); a server without the terms leaves them out.
        long grid = _refuelGrid;
        var body = new System.Text.StringBuilder(message ?? "");
        body.Append("\n\n").Append(CostText.WalletLine(credits, terms.Balance));
        string seller = CostText.SellerLine(terms);
        if (seller.Length > 0) body.Append(' ').Append(seller);
        string discount = CostText.DiscountLine(terms, credits);
        if (discount.Length > 0) body.Append(' ').Append(discount);
        TerminalShipAssetsComponent.ConfirmYesNo(caption, body.ToString(),
            () => RequestRefuelCommit(grid, gas, credits),
            "Buy " + credits.ToString("N0", CultureInfo.InvariantCulture) + " cr");
    }

    private void OnRearmSurvey(byte[] data)
    {
        long terminal, grid, balance;
        bool ok;
        string message;
        double cargoFree;
        WireRearmMagazine[] magazines;
        WireRearmGroup[] groups;
        if (!FactionsWire.TryReadRearmSurvey(data, out terminal, out grid, out ok, out message, out balance,
                out cargoFree, out magazines, out groups))
        {
            Plugin.Log("REARM_SURVEY unreadable");
            return;
        }
        End(RearmSurveyKind);
        // An answer for a terminal the player has walked away from is dropped, not drawn.
        if (terminal != TerminalEntityId) return;
        if (!ok)
        {
            TerminalShipAssetsComponent.ShowMessage("REARM", message);
            return;
        }
        RearmScreen.Open(grid, balance, cargoFree, magazines, groups);
    }

    private void OnRearmResult(byte[] data)
    {
        bool ok;
        string message;
        long balanceAfter;
        WireReceiptLine[] receipt;
        WireSupplyTerms terms;
        if (!FactionsWire.TryReadRearmResult(data, out ok, out message, out balanceAfter, out receipt, out terms))
        {
            Plugin.Log("REARM_RESULT unreadable");
            return;
        }
        End(RearmKind);
        if (ok && receipt != null && receipt.Length > 0)
            ReceiptScreen.Open("REARM", false, receipt, balanceAfter, message, terms);
        else
            TerminalShipAssetsComponent.ShowMessage(ok ? "REARM" : "REARM REFUSED", message);
    }
}
