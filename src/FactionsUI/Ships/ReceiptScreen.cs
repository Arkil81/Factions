using System;
using System.Globalization;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Ships;

/// <summary>
/// What a refuel or rearm delivered, item by item: how much went into the guns or tanks, how much
/// into cargo, at what price, and the total. A message box carried one sentence; a purchase of two
/// magazine types split between guns and hold needs a table.
///
/// <para>Every number is the server's — what actually landed, priced as it was charged. The notes
/// under the table are the server's own words, verbatim, for what the table cannot say: a line the
/// station ran out of, a refund for magazines that did not fit.</para>
/// </summary>
internal sealed class ReceiptScreen : FactionsWindow
{
    private static readonly Vector2 WindowSize = new Vector2(0.66f, 0.58f);
    private const int Columns = 5;

    private readonly string _caption;
    private readonly bool _gas;
    private readonly WireReceiptLine[] _lines;
    private readonly long _balanceAfter;
    private readonly string _notes;
    private readonly WireSupplyTerms _terms;

    private ReceiptScreen(string caption, bool gas, WireReceiptLine[] lines, long balanceAfter, string notes,
                          WireSupplyTerms terms)
        : base(WindowSize)
    {
        _caption = caption;
        _gas = gas;
        _lines = lines ?? new WireReceiptLine[0];
        _balanceAfter = balanceAfter;
        _notes = notes ?? "";
        _terms = terms;
        RecreateControls(constructor: true);
    }

    internal static void Open(string caption, bool gas, WireReceiptLine[] lines, long balanceAfter, string notes,
                              WireSupplyTerms terms)
    {
        try
        {
            MyGuiSandbox.AddScreen(new ReceiptScreen(caption, gas, lines, balanceAfter, notes, terms));
        }
        catch (Exception ex)
        {
            Plugin.Log("receipt open failed: " + ex);
            TerminalShipAssetsComponent.ShowMessage(caption, notes);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.ReceiptScreen";
    }

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption(_caption);

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float width = WindowSize.X - 0.04f;
        float y = topLeft.Y + 0.09f;

        var table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, y),
            Size = new Vector2(width, 0f),
            Name = "DockReceipt",
            ColumnsCount = Columns,
            VisibleRowsCount = Math.Max(3, Math.Min(6, _lines.Length)),
        };
        table.SetCustomColumnWidths(new float[Columns] { 0.34f, 0.15f, 0.12f, 0.17f, 0.22f });
        table.SetColumnName(0, new StringBuilder("Item"));
        table.SetColumnName(1, new StringBuilder(_gas ? "Tanks" : "Magazines"));
        table.SetColumnName(2, new StringBuilder("Cargo"));
        table.SetColumnName(3, new StringBuilder(_gas ? "Per 1,000 L (cr)" : "Each (cr)"));
        table.SetColumnName(4, new StringBuilder("Cost (cr)"));

        long total = 0;
        foreach (WireReceiptLine line in _lines)
        {
            var row = new MyGuiControlTable.Row(line);
            row.AddCell(new MyGuiControlTable.Cell(string.IsNullOrEmpty(line.Name) ? line.Key : line.Name));
            row.AddCell(new MyGuiControlTable.Cell(_gas ? Num(line.Loaded) + " L" : Num(line.Loaded)));
            row.AddCell(new MyGuiControlTable.Cell(_gas ? "" : Num(line.Cargo)));
            row.AddCell(new MyGuiControlTable.Cell(Num(line.UnitPrice)));
            row.AddCell(new MyGuiControlTable.Cell(Num(line.Credits)));
            table.Add(row);
            total += line.Credits;
        }
        Controls.Add(table);
        y += table.Size.Y + 0.015f;

        // Refuel and rearm are paid from the player's own wallet, not the faction account (SVC-22).
        AddLabel(new Vector2(left, y), "Total charged to your wallet: " + Num(total) + " cr", 0.85f);
        y += 0.035f;
        AddLabel(new Vector2(left, y), "Wallet balance now: " + Num(_balanceAfter) + " cr", 0.75f);
        y += 0.035f;
        // Who sold it and what standing took off; absent from a server that predates the terms.
        string seller = CostText.SellerLine(_terms);
        if (seller.Length > 0)
        {
            AddLabel(new Vector2(left, y), seller, 0.75f);
            y += 0.03f;
        }
        string discount = CostText.DiscountLine(_terms, total);
        if (discount.Length > 0)
        {
            AddLabel(new Vector2(left, y), discount, 0.7f);
            y += 0.03f;
        }
        y += 0.005f;

        if (_notes.Length > 0)
        {
            var notes = new MyGuiControlMultilineText(
                new Vector2(left, y), new Vector2(width, Math.Max(0.05f, -topLeft.Y - 0.10f - y)), null, "Blue", 0.75f,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
            {
                OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            };
            notes.Text = new StringBuilder(_notes);
            Controls.Add(notes);
        }

        Controls.Add(new MyGuiControlButton(
            position: new Vector2(left, -topLeft.Y - 0.08f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.14f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            text: new StringBuilder("OK"),
            textScale: 0.7f,
            onButtonClick: b => CloseScreen()));
    }

    private void AddLabel(Vector2 position, string text, float scale)
    {
        Controls.Add(new MyGuiControlLabel(position, null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
    }

    private static string Num(long value)
    {
        return value.ToString("N0", CultureInfo.InvariantCulture);
    }
}
