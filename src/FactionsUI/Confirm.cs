using System;
using System.Text;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// The one confirmation box every Factions action that spends, deletes or cannot be undone goes
/// through (FAC-573). The words come from <see cref="ConfirmText"/>; this only shows them.
///
/// <para><b>One box at a time, plugin-wide.</b> A second request while one is open is dropped, which
/// is what makes a double click on Queue or Send gift ask once instead of committing twice. The flag
/// is released by the box's callback and, as a backstop, by its <c>Closed</c> event, so a box closed
/// by anything other than its buttons cannot leave every later confirm refused.</para>
///
/// <para>Opens the way vanilla's view-model dialogs do over an MVVM screen (<c>canHideOthers</c> and
/// <c>useOpacity</c> off), which is also right over a <see cref="MyGuiScreenBase"/> window: the window
/// behind keeps drawing.</para>
/// </summary>
internal static class Confirm
{
    private static bool _open;

    /// <summary>True while a confirm is on screen; a held key checks it so it neither re-asks nor
    /// shows a refusal under the box.</summary>
    internal static bool IsOpen { get { return _open; } }

    /// <summary>Asks <paramref name="body"/> under <paramref name="caption"/>; runs
    /// <paramref name="onYes"/> only on the confirming button. <paramref name="yesLabel"/> names the
    /// action ("Send gift", "Remove") so the button says what it does.</summary>
    internal static void Ask(string caption, string body, string yesLabel, Action onYes)
    {
        if (_open || onYes == null) return;
        try
        {
            _open = true;
            float textArea;
            Vector2 size = BoxSize(caption, body, out textArea);
            MyGuiScreenBase box = MyGuiSandbox.CreateMessageBox(
                MyMessageBoxStyleEnum.Info,
                buttonType: MyMessageBoxButtonsType.YES_NO,
                messageText: new StringBuilder(body ?? ""),
                messageCaption: new StringBuilder(caption ?? ""),
                yesButtonText: MyStringId.GetOrCompute(string.IsNullOrEmpty(yesLabel) ? "Confirm" : yesLabel),
                noButtonText: MyStringId.GetOrCompute("Cancel"),
                callback: delegate(MyGuiScreenMessageBox.ResultEnum result)
                {
                    _open = false;
                    if (result != MyGuiScreenMessageBox.ResultEnum.YES) return;
                    try { onYes(); }
                    catch (Exception ex) { Plugin.Log("confirmed action failed (" + caption + "): " + ex); }
                },
                canHideOthers: false,
                size: size,
                useOpacity: false);
            FitText(box, size.Y, textArea);
            box.Closed += (source, isUnloading) => _open = false;
            MyGuiSandbox.AddScreen(box);
        }
        catch (Exception ex)
        {
            _open = false;
            Plugin.Log("confirmation box failed (" + caption + "): " + ex);
        }
    }

    /// <summary>The box's size: SE's own width, and tall enough for the wrapped body. SE's box has one
    /// fixed height and scrolls a longer body behind its buttons. <paramref name="textArea"/> is the
    /// height left for the body between the caption line and the buttons.</summary>
    private static Vector2 BoxSize(string caption, string body, out float textArea)
    {
        MyGuiPaddedTexture frame = MyGuiConstants.TEXTURE_MESSAGEBOX_BACKGROUND_INFO;
        float width = frame.SizeGui.X - 2f * frame.PaddingSizeGui.X;
        // The control SE's box builds, with the same font, scale and scrollbars, so it wraps alike.
        var probe = new MyGuiControlMultilineText(
            size: new Vector2(width, frame.SizeGui.Y), font: "InfoMessageBoxText", textScale: 0.8f,
            textAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            contents: new StringBuilder(body ?? ""));
        float button = MyGuiControlButton.GetVisualStyle(MyGuiControlButtonStyleEnum.Default).NormalTexture.MinSizeGui.Y;
        float reserved = ConfirmText.BoxReserved(frame.PaddingSizeGui.Y, button);
        float height = ConfirmText.BoxHeight(probe.TextSize.Y, reserved, frame.SizeGui.Y);
        textArea = height - 2f * reserved;
        return new Vector2(frame.SizeGui.X, height);
    }

    /// <summary>Keeps the body inside its own area, so one too long for the screen scrolls above the
    /// buttons instead of behind them.</summary>
    private static void FitText(MyGuiScreenBase box, float height, float textArea)
    {
        if (height < ConfirmText.BoxMaxHeight) return;
        foreach (MyGuiControlBase control in box.Controls)
        {
            var text = control as MyGuiControlMultilineText;
            if (text == null) continue;
            text.Size = new Vector2(text.Size.X, textArea);
            return;
        }
    }

    /// <summary>The local player's wallet, or -1 when this client has no copy of the account. SE
    /// replicates account balances to clients, which is what its own terminal displays.</summary>
    internal static long WalletBalance()
    {
        try
        {
            if (MyAPIGateway.Session == null || MyBankingSystem.Static == null) return -1;
            long identity = MyAPIGateway.Session.Player != null ? MyAPIGateway.Session.Player.IdentityId : 0L;
            return AccountBalance(identity);
        }
        catch (Exception ex)
        {
            Plugin.Log("wallet balance read failed: " + ex);
            return -1;
        }
    }

    /// <summary>The faction account of the local player's faction, or -1 when there is none or this
    /// client has no copy of it. It is the account Factions spends a player faction's credits from
    /// and the one K > Factions shows.</summary>
    internal static long TreasuryBalance()
    {
        try
        {
            if (MyAPIGateway.Session == null || MyAPIGateway.Session.Player == null) return -1;
            IMyFaction faction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(MyAPIGateway.Session.Player.IdentityId);
            return faction == null ? -1 : AccountBalance(faction.FactionId);
        }
        catch (Exception ex)
        {
            Plugin.Log("faction account read failed: " + ex);
            return -1;
        }
    }

    private static long AccountBalance(long owner)
    {
        if (owner == 0L || MyBankingSystem.Static == null) return -1;
        MyAccountInfo info;
        return MyBankingSystem.Static.TryGetAccountInfo(owner, out info) ? info.Balance : -1;
    }
}
