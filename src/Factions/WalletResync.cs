using System;
using System.Collections.Generic;
using System.Reflection;
using Factions.Core;
using HarmonyLib;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.Multiplayer;
using Torch.Managers.PatchManager;
using VRage.Network;

namespace Factions
{
    /// <summary>
    /// Re-sends every recently changed SE account to the clients each time the server registers a
    /// client for events (FAC-608), so a player arriving from another shard holds the server's
    /// balances before the next change reaches them.
    ///
    /// <para>SE's client applies <c>ChangeBalanceBroadcastToClients</c> as a delta and reads a null
    /// account when it refuses one: an account it does not hold, or a debit its copy cannot cover.
    /// SeamlessClient keeps the client's banking state across a shard switch, so a change broadcast
    /// while the player was between shards leaves the copy behind, and the next debit the copy cannot
    /// cover crashes the client. The accounts that change here are almost all faction wallets kept
    /// equal to the sim treasury by <see cref="LedgerMirror"/>, thousands of changes an hour.</para>
    ///
    /// <para>For each account changed within <see cref="Window"/>: <c>CreateAccount_Clients</c>, which a
    /// client that holds the account ignores, then <c>ChangeBalanceBroadcastToClients(id, 0, balance)</c>,
    /// a zero delta the client always applies and then resets to the server's balance. Both are
    /// broadcast: SE sends a <c>[Broadcast]</c> event to every client whatever target is named, and a
    /// client already in step applies the zero delta and changes nothing. Raised from a suffix on
    /// <c>MyReplicationServer.AddClient</c>, the moment the new client starts receiving events, so every
    /// later change is ordered after them.</para>
    ///
    /// <para>Registered with Torch's patch manager rather than Harmony, like
    /// <see cref="FactionWalletTransferPatch"/>: a Harmony detour on a method another plugin patches
    /// through Torch is silently dropped.</para>
    /// </summary>
    internal static class WalletResync
    {
        private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>Longer than any shard switch: the client is gone from one shard and not yet on the next
        /// for seconds, and a stalled link has held a player for a minute before the switch.</summary>
        internal static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

        private static readonly WalletResyncBook Book = new WalletResyncBook(Window);
        private static readonly List<long> Scratch = new List<long>();
        private static MyBankingSystem _hooked;
        private static bool _registered;

        /// <summary>Registers the suffix with Torch, which commits it when the server starts. Never
        /// throws: Torch does not catch a plugin's Init.</summary>
        internal static void TryPatch(PatchManager patches)
        {
            try
            {
                MethodInfo target = AccessTools.Method(typeof(MyReplicationServer), "AddClient",
                    new[] { typeof(Endpoint), typeof(MyClientStateBase) });
                MethodInfo suffix = typeof(WalletResync).GetMethod("Suffix", BindingFlags.NonPublic | BindingFlags.Static);
                if (patches == null || target == null || suffix == null)
                {
                    Log.Error("Wallet resync: not registered ("
                              + (patches == null ? "no Torch patch manager" : target == null
                                  ? "MyReplicationServer.AddClient did not resolve" : "suffix missing")
                              + "). A player arriving from another shard keeps the balances it left with, and a "
                              + "debit it cannot cover crashes its client.");
                    return;
                }
                patches.AcquireContext().GetPattern(target).Suffixes.Add(suffix);
                _registered = true;
                Log.Info("Wallet resync: registered with Torch's patch manager.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Wallet resync: registration failed; a player arriving from another shard keeps "
                              + "the balances it left with.");
            }
        }

        /// <summary>Per frame on the server: follows SE's banking system, which is replaced with each
        /// session, and records each account whose balance changes.</summary>
        internal static void EnsureHooked()
        {
            MyBankingSystem bank = MyBankingSystem.Static;
            if (!_registered || bank == null || ReferenceEquals(bank, _hooked) || !Sync.IsServer) return;
            if (_hooked != null) _hooked.OnAccountBalanceChanged -= OnChanged;
            bank.OnAccountBalanceChanged += OnChanged;
            _hooked = bank;
        }

        private static void OnChanged(MyAccountInfo before, MyAccountInfo after)
        {
            Book.Record(after.OwnerIdentifier, DateTime.UtcNow);
        }

        /// <summary>Caught whole: a throw here would surface inside SE's client registration.</summary>
        private static void Suffix(Endpoint endpoint)
        {
            try
            {
                Resync(endpoint);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Wallet resync for a joining client failed; it keeps the balances it arrived with.");
            }
        }

        private static void Resync(Endpoint endpoint)
        {
            MyBankingSystem bank = MyBankingSystem.Static;
            if (bank == null || !ReferenceEquals(bank, _hooked) || !Sync.IsServer || MyMultiplayer.Static == null) return;
            Book.Recent(DateTime.UtcNow, Scratch);
            int sent = 0;
            foreach (long owner in Scratch)
            {
                MyAccountInfo info;
                if (!bank.TryGetAccountInfo(owner, out info)) continue;
                MyMultiplayer.RaiseStaticEvent(x => MyBankingSystem.CreateAccount_Clients, owner, info.Balance);
                MyMultiplayer.RaiseStaticEvent(x => MyBankingSystem.ChangeBalanceBroadcastToClients, owner, 0L, info.Balance);
                sent++;
            }
            if (DebugTraces.NetQueue)
                Log.Info("WALLET_RESYNC steam=" + endpoint.Id.Value + " accounts=" + sent + " window="
                         + (int)Window.TotalMinutes + "m");
        }
    }
}
