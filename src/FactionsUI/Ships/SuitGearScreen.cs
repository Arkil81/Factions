using System;
using System.Text;
using Factions.Wire;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Ships;

/// <summary>
/// Client side of suit gear at a Services Terminal: asks for the station's list, opens
/// <see cref="SuitGearScreen"/> with it, and sends the confirmed sale with the shown price as its ceiling.
/// Every price, effect and refusal is the server's own.
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class SuitGearComponent : MySessionComponentBase
{
    internal static SuitGearComponent Instance { get; private set; }

    internal const string ListKind = "suit gear list";
    private const string BuyKind = "suit gear order";
    private readonly PendingReplies _pending = new PendingReplies();

    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.SuitGear);
        }
    }

    internal bool Waiting => _pending.Any;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.SuitGearReply, OnReply);
    }

    protected override void UnloadData()
    {
        Instance = null;
    }

    public override void UpdateAfterSimulation()
    {
        if (!_pending.Any) return;
        var expired = _pending.TakeExpired(DateTime.UtcNow, PendingReplies.Timeout);
        if (expired == null) return;
        ShipAssetButtons.RefreshCurrent();
        foreach (string kind in expired) TerminalShipAssetsComponent.ShowMessage("NO ANSWER", PendingReplies.NoAnswer(kind));
    }

    private static long Terminal => TerminalShipAssetsComponent.Instance == null ? 0 : TerminalShipAssetsComponent.Instance.TerminalEntityId;

    internal void RequestList()
    {
        Send(ListKind, "", 0);
    }

    internal void RequestBuy(string id, long maxCredits)
    {
        Send(BuyKind, id, maxCredits);
    }

    private void Send(string kind, string id, long maxCredits)
    {
        long terminal = Terminal;
        if (!Available || terminal == 0 || _pending.Any) return;
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, FactionsWire.WriteSuitGearRequest(terminal, id, maxCredits), true);
        }
        catch (Exception ex)
        {
            Plugin.Log("suit gear request failed: " + ex);
            return;
        }
        _pending.Begin(kind, DateTime.UtcNow);
        ShipAssetButtons.RefreshCurrent();
    }

    private void OnReply(byte[] data)
    {
        WireSuitGearReply reply;
        if (!FactionsWire.TryReadSuitGearReply(data, out reply))
        {
            Plugin.Log("SUIT_GEAR_REPLY unreadable");
            return;
        }
        bool list = _pending.IsPending(ListKind);
        _pending.End(ListKind);
        _pending.End(BuyKind);
        ShipAssetButtons.RefreshCurrent();
        // An answer for a terminal the player has left opens no window; what a sale did is still said.
        if (list && reply.TerminalEntityId != Terminal) return;
        if (reply.Ok && reply.Rows.Length > 0) SuitGearScreen.Open(reply);
        else TerminalShipAssetsComponent.ShowMessage(reply.Ok ? "SUIT GEAR" : "SUIT GEAR REFUSED", reply.Message);
    }
}

/// <summary>What this station fits on the player's suit: one row per thing, with its price or why it is not
/// for sale, and a button that buys the selected one after a confirmation.</summary>
internal sealed class SuitGearScreen : FactionsWindow
{
    private static readonly Vector2 WindowSize = new Vector2(0.8f, 0.6f);

    private readonly WireSuitGearReply _reply;
    private MyGuiControlTable _table;
    private MyGuiControlLabel _effect;
    private MyGuiControlLabel _note;
    private MyGuiControlButton _buy;

    private SuitGearScreen(WireSuitGearReply reply) : base(WindowSize)
    {
        _reply = reply;
        RecreateControls(constructor: true);
    }

    internal static void Open(WireSuitGearReply reply)
    {
        try { MyGuiSandbox.AddScreen(new SuitGearScreen(reply)); }
        catch (Exception ex) { Plugin.Log("suit gear window open failed: " + ex); }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.SuitGearScreen";
    }

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("SUIT GEAR");
        float left = ContentLeft;
        float y = -WindowSize.Y * 0.5f + ContentTop;

        foreach (string line in (_reply.Worn ?? "").Split('\n'))
        {
            Label(new Vector2(left, y), line);
            y += 0.03f;
        }
        Label(new Vector2(left, y), "Sold by " + _reply.Station + ". Your wallet: " + UiText.Credits(_reply.Balance) + ".");
        y += 0.045f;

        _table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, y),
            Size = new Vector2(ContentWidth, 0f),
            Name = "SuitGear",
            ColumnsCount = 2,
            VisibleRowsCount = Math.Max(5, Math.Min(8, _reply.Rows.Length)),
        };
        _table.SetColumnName(0, new StringBuilder("Service"));
        _table.SetColumnName(1, new StringBuilder("Price"));
        foreach (WireSuitGearRow item in _reply.Rows)
        {
            var row = new MyGuiControlTable.Row(item);
            row.AddCell(new MyGuiControlTable.Cell(item.Name));
            row.AddCell(new MyGuiControlTable.Cell(item.Credits > 0 ? UiText.Credits(item.Credits) : "Not for sale"));
            _table.Add(row);
        }
        _table.ItemSelected += (table, args) => Refresh();
        Controls.Add(_table);
        FitColumns(_table);
        y += _table.Size.Y + 0.015f;

        _effect = Label(new Vector2(left, y), "");
        _note = Label(new Vector2(left, y + 0.03f), "");

        float buttons = WindowSize.Y * 0.5f - 0.08f;
        _buy = Button(new Vector2(left, buttons), "Buy", OnBuy);
        Button(new Vector2(left + 0.15f, buttons), "Close", b => CloseScreen());
        _table.SelectedRowIndex = 0;
        Refresh();
    }

    private bool TrySelected(out WireSuitGearRow item)
    {
        MyGuiControlTable.Row row = _table.SelectedRow;
        bool any = row != null && row.UserData is WireSuitGearRow;
        item = any ? (WireSuitGearRow)row.UserData : default;
        return any;
    }

    private void Refresh()
    {
        WireSuitGearRow item;
        bool any = TrySelected(out item);
        _effect.Text = any ? item.Effect + "." : "";
        bool poor = any && item.Credits > _reply.Balance;
        _note.Text = !any ? "" : poor ? CostText.WalletLine(item.Credits, _reply.Balance) : item.Note ?? "";
        _buy.Enabled = any && item.Credits > 0 && !poor;
    }

    private void OnBuy(MyGuiControlButton button)
    {
        WireSuitGearRow item;
        if (!TrySelected(out item) || item.Credits <= 0) return;
        Confirm.Ask("SUIT GEAR", item.Name + ": " + item.Effect + ".\n\n" + CostText.WalletLine(item.Credits, _reply.Balance),
            "Buy " + UiText.Credits(item.Credits), () =>
            {
                SuitGearComponent component = SuitGearComponent.Instance;
                if (component != null) component.RequestBuy(item.Id, item.Credits);
                CloseScreen();
            });
    }

    private MyGuiControlLabel Label(Vector2 position, string text)
    {
        var label = new MyGuiControlLabel(position, null, text, null, LabelScale, LabelFont,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private MyGuiControlButton Button(Vector2 position, string text, Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: position,
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.14f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            text: new StringBuilder(text),
            textScale: 0.7f,
            onButtonClick: onClick);
        Controls.Add(button);
        return button;
    }
}
