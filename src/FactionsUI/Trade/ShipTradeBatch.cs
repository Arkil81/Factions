using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Localization;
using Sandbox.Game.Screens.ViewModels;
using Sandbox.Graphics.GUI;
using VRage;
using VRage.Utils;

namespace FactionsUI.Trade;

/// <summary>
/// Drives one "Ship inventory" transaction: the per-entity chunks <see cref="ShipInventory"/>
/// planned, sent to the server one at a time.
///
/// Sequential, not fanned out, for a hard reason: <c>MyStoreBlock</c> holds exactly ONE pending
/// result callback per direction, so a second request raised before the first replies overwrites
/// the delegate and the first answer lands nowhere. Each chunk therefore waits for its own reply
/// and the next goes out from that callback.
///
/// The player sees one transaction, not a burst: intermediate replies are swallowed, and only the
/// aggregate — total units moved, or the first failure — is handed to vanilla's own result handler,
/// which owns the error box, the store refresh and the balance update.
///
/// <para><b>Except when it stopped part-way, or timed out.</b> Vanilla's box has room for the failure
/// only, so a batch that traded some chunks and was then refused reported the refusal and dropped the
/// count, and a lost reply read "the store list was not up to date". Those two outcomes get the
/// plugin's own box ("Sold 40 of 100. The rest was refused: ..."), and vanilla's handler is still run,
/// as a success, for its refresh and balance update (FAC-571, audit STO-5 and STO-6).</para>
/// </summary>
internal sealed class ShipTradeBatch
{
    /// <summary>A reply that never arrives would leave the batch — and the Buy/Sell button —
    /// waiting forever. The server drops a request it refuses without replying at all, so this is
    /// the only backstop.</summary>
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(15);

    private static readonly MethodInfo CreateBuyRequestMethod =
        AccessTools.Method(typeof(MyStoreBlock), "CreateBuyRequest");
    private static readonly MethodInfo OnSellResultMethod =
        AccessTools.Method(typeof(MyStoreBlockViewModel), "OnSellResult");
    private static readonly MethodInfo OnBuyResultMethod =
        AccessTools.Method(typeof(MyStoreBlockViewModel), "OnBuyResult");

    private readonly MyStoreBlockViewModel _viewModel;
    private readonly MyStoreBlock _block;
    private readonly bool _selling;
    private readonly long _storeItemId;
    private readonly double _economyTick;
    private readonly List<ShipInventory.Chunk> _chunks;

    private int _sent;
    private int _moved;
    private readonly int _requested;
    private bool _finished;
    private DateTime _awaitingSinceUtc;

    private ShipTradeBatch(MyStoreBlockViewModel viewModel, MyStoreBlock block, bool selling,
        long storeItemId, double economyTick, List<ShipInventory.Chunk> chunks)
    {
        _viewModel = viewModel;
        _block = block;
        _selling = selling;
        _storeItemId = storeItemId;
        _economyTick = economyTick;
        _chunks = chunks;
        for (int i = 0; i < chunks.Count; i++) _requested += chunks[i].Amount;
    }

    /// <summary>Starts the transaction. False means nothing was sent and the caller should let
    /// vanilla run its single-target request instead — including when one of the non-public members
    /// this leans on has moved in an SE update, which is the one failure a player would otherwise
    /// experience as a dead button.</summary>
    public static bool Start(MyStoreBlockViewModel viewModel, MyStoreBlock block, bool selling,
        long storeItemId, double economyTick, List<ShipInventory.Chunk> chunks)
    {
        if (viewModel == null || block == null || chunks == null || chunks.Count == 0) return false;

        if (OnSellResultMethod == null || OnBuyResultMethod == null
            || (!selling && CreateBuyRequestMethod == null))
        {
            Plugin.Log("ship-inventory disabled: SE's store block no longer exposes the members it "
                       + "needs (CreateBuyRequest/OnSellResult/OnBuyResult)");
            return false;
        }

        var batch = new ShipTradeBatch(viewModel, block, selling, storeItemId, economyTick, chunks);
        ShipInventory.Batch = batch;

        // Both flags belong to the transaction, not to one request: without this the button stays
        // live between chunks and a second click would start a competing batch.
        if (selling) viewModel.IsSellEnabled = false;
        else viewModel.IsBuyEnabled = false;

        try
        {
            batch.SendNext();
        }
        catch (Exception ex)
        {
            // Nothing is in flight, so the batch must not be left holding the screen's only slot.
            batch._finished = true;
            ShipInventory.Batch = null;
            if (selling) viewModel.IsSellEnabled = true;
            else viewModel.IsBuyEnabled = true;
            Plugin.Log("ship-inventory first request failed: " + ex);
            return false;
        }
        return true;
    }

    /// <summary>Drops a batch whose screen has gone: a reply still in flight then lands on a dead
    /// view model rather than driving a refresh of a window nobody is looking at.</summary>
    public void Abandon()
    {
        _finished = true;
    }

    /// <summary>Called once per frame from the store screen's own update.</summary>
    public void Tick()
    {
        if (_finished) return;
        if (DateTime.UtcNow - _awaitingSinceUtc < ReplyTimeout) return;

        Plugin.Log("ship-inventory " + (_selling ? "sell" : "buy") + " timed out after "
                   + _moved + " unit(s); the server did not answer chunk " + _sent
                   + " of " + _chunks.Count);
        Finish(MyStoreSellItemResults.ItemsTimeout, MyStoreBuyItemResults.ItemsTimeout);
    }

    private void SendNext()
    {
        if (_sent >= _chunks.Count)
        {
            Finish(MyStoreSellItemResults.Success, MyStoreBuyItemResults.Success);
            return;
        }

        ShipInventory.Chunk chunk = _chunks[_sent++];
        _awaitingSinceUtc = DateTime.UtcNow;

        if (_selling)
        {
            _block.CreateSellItemRequest(_storeItemId, chunk.Amount, chunk.EntityId, _economyTick,
                OnSellChunk);
        }
        else
        {
            // internal on MyStoreBlock — the sell twin is public, this one is not.
            CreateBuyRequestMethod.Invoke(_block, new object[]
            {
                _storeItemId, chunk.Amount, chunk.EntityId, _economyTick,
                (Action<MyStoreBuyItemResult>)OnBuyChunk,
            });
        }
    }

    private void OnSellChunk(MyStoreSellItemResult result)
    {
        if (_finished) return;
        if (result == null || result.Result != MyStoreSellItemResults.Success)
        {
            Finish(result != null ? result.Result : MyStoreSellItemResults.ItemNotFound,
                MyStoreBuyItemResults.ItemNotFound);
            return;
        }
        _moved += result.Amount;
        SendNext();
    }

    private void OnBuyChunk(MyStoreBuyItemResult result)
    {
        if (_finished) return;
        if (result == null || result.Result != MyStoreBuyItemResults.Success)
        {
            Finish(MyStoreSellItemResults.ItemNotFound,
                result != null ? result.Result : MyStoreBuyItemResults.ItemNotFound);
            return;
        }
        _moved += result.Amount;
        SendNext();
    }

    /// <summary>Ends the batch and reports it once, through the vanilla handler for this direction
    /// so the error text, the store refresh and the balance update are all SE's own. Only the
    /// parameter matching this batch's own direction is read; the other is inert.</summary>
    private void Finish(MyStoreSellItemResults sellResult, MyStoreBuyItemResults buyResult)
    {
        if (_finished) return;
        _finished = true;
        if (ReferenceEquals(ShipInventory.Batch, this)) ShipInventory.Batch = null;

        // A backstop, not the mechanism. The live path is SE's own per-item change event, which
        // StoreShipInventoryPatch unblocks; this rebuild runs at result time, which is *before* the
        // removals replicate back, so on its own it would read the hold as still full. It is here
        // for the case where an event is missed entirely.
        try
        {
            ShipInventory.RefreshVolume();
            if (_viewModel.InventoryTargetViewModel != null)
                _viewModel.InventoryTargetViewModel.UpdateInventoryContent();
        }
        catch (Exception ex)
        {
            Plugin.Log("ship-inventory listing refresh failed: " + ex);
        }

        bool timedOut = _selling
            ? sellResult == MyStoreSellItemResults.ItemsTimeout
            : buyResult == MyStoreBuyItemResults.ItemsTimeout;
        bool failed = _selling
            ? sellResult != MyStoreSellItemResults.Success
            : buyResult != MyStoreBuyItemResults.Success;
        if (failed && (_moved > 0 || timedOut))
        {
            // Success for the refresh and the balance, with no vanilla box; the plugin's box says
            // what moved and why the rest did not.
            Report(_viewModel, _selling, _storeItemId, _moved,
                MyStoreSellItemResults.Success, MyStoreBuyItemResults.Success);
            string body = timedOut
                ? PartialText.ShipTradeTimeout(_selling, _moved, _requested, (int)ReplyTimeout.TotalSeconds)
                : PartialText.ShipTrade(_selling, _moved, _requested,
                    VanillaReason(_selling, _selling ? sellResult.ToString() : buyResult.ToString()));
            ShowBox(timedOut ? "STORE DID NOT ANSWER" : (_selling ? "SOLD PART" : "BOUGHT PART"), body);
            return;
        }

        Report(_viewModel, _selling, _storeItemId, _moved, sellResult, buyResult);
    }

    /// <summary>Vanilla's own text for a store result, so the reason reads exactly as SE would have
    /// put it. Its ids are named by result under a per-direction prefix, and the two directions share
    /// result names with different meanings (NotEnoughMoney is the store's purse on a sale, the
    /// player's on a purchase), so each direction tries only its own. Null when none resolves (an SE
    /// update renamed them); the box then gives the count without a reason.</summary>
    private static string VanillaReason(bool selling, string result)
    {
        // Two sale results (ItemNotFound, ItemsTimeout) borrow the buy side's text in vanilla too.
        string[] prefixes = selling
            ? new[] { "StoreSell_Error_Text_", "StoreBuy_Error_Text_" }
            : new[] { "StoreBuy_Error_Text_", "StoreBuy_Error_" };
        try
        {
            for (int i = 0; i < prefixes.Length; i++)
            {
                FieldInfo field = typeof(MySpaceTexts).GetField(prefixes[i] + result,
                    BindingFlags.Public | BindingFlags.Static);
                if (field == null || field.FieldType != typeof(MyStringId)) continue;
                string text = MyTexts.GetString((MyStringId)field.GetValue(null));
                if (!string.IsNullOrEmpty(text)) return text;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log("ship-inventory reason lookup failed: " + ex);
        }
        return null;
    }

    private static void ShowBox(string caption, string body)
    {
        try
        {
            MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(
                MyMessageBoxStyleEnum.Error,
                buttonType: MyMessageBoxButtonsType.OK,
                messageText: new StringBuilder(body),
                messageCaption: new StringBuilder(caption),
                // As vanilla's own store boxes open over the MVVM store screen.
                canHideOthers: false,
                useOpacity: false));
        }
        catch (Exception ex)
        {
            Plugin.Log("ship-inventory result box failed: " + ex);
        }
    }

    /// <summary>Hands one outcome to the vanilla result handler for this direction, which owns the
    /// error box, the store refresh and the balance update. Also the way a plan that never got off
    /// the ground — not enough on board, no room in the hold — is reported, so a refusal reads
    /// exactly like SE's own.</summary>
    public static void Report(MyStoreBlockViewModel viewModel, bool selling, long storeItemId,
        int amount, MyStoreSellItemResults sellResult, MyStoreBuyItemResults buyResult)
    {
        try
        {
            if (selling)
            {
                OnSellResultMethod.Invoke(viewModel, new object[]
                {
                    new MyStoreSellItemResult
                    {
                        Result = sellResult, ItemId = storeItemId, Amount = amount,
                    },
                });
            }
            else
            {
                OnBuyResultMethod.Invoke(viewModel, new object[]
                {
                    new MyStoreBuyItemResult
                    {
                        Result = buyResult, ItemId = storeItemId, Amount = amount,
                    },
                });
            }
        }
        catch (Exception ex)
        {
            // Reporting failing must not also leave the button dead.
            if (selling) viewModel.IsSellEnabled = true;
            else viewModel.IsBuyEnabled = true;
            Plugin.Log("ship-inventory result reporting failed: " + ex);
        }
    }
}
