using System;
using System.Reflection;
using Factions.Core;
using HarmonyLib;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.World;
using Torch.Managers.PatchManager;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>
    /// Captures a member's Deposit or Withdraw on the vanilla faction terminal into the faction's sim
    /// ledger (FAC-186), so the two numbers stay equal in the one direction
    /// <see cref="LedgerMirror"/> cannot see.
    ///
    /// <para>The mirror pushes the ledger into the SE wallet. Vanilla's own transfer moves the wallet
    /// underneath it: <c>MyBankingSystem.RequestDeposit_Server</c> and <c>RequestWithdraw_Server</c>
    /// both settle through the private <c>Transfer_Internal</c>, between a member's personal account
    /// and the faction's. Without this, a 50,000-credit deposit would raise the wallet, the mirror's
    /// next push would take it straight back to the ledger's figure, and the member's money would be
    /// gone with nothing to show for it.</para>
    ///
    /// <para>Ordering makes this safe rather than double-counted: SE has already moved the wallet by
    /// the time the postfix runs, and crediting the ledger by the same amount leaves the mirror
    /// computing a zero delta on its next pass. The two accounts converge instead of chasing.</para>
    ///
    /// <para>A withdrawal is booked through <see cref="WorldModel.BookMemberWithdrawal"/>, not as a
    /// spend: the money stays with the faction's own people, where the central bank's grant rule reads
    /// it back through <see cref="IMemberWealth"/>, and it must not read as burn.</para>
    ///
    /// <para><c>Transfer_Internal</c> rather than the two RPC entry points: it is the only place that
    /// reports whether the transfer actually happened (SE validates online-ness, faction membership,
    /// and sufficient funds inside it, returning false on each), and it carries both identifiers and
    /// the amount. The <c>MyAccount</c> out-parameters are deliberately not declared — the patch
    /// binds by name, and that type is not public to this assembly.</para>
    ///
    /// <para><b>Registered with Torch's <see cref="PatchManager"/>, not Harmony</b> (FAC-579). NGPlugin's
    /// <c>EconSync</c> patches this same method through Torch, and Torch rebuilds a method it patches
    /// from the original IL plus its own registrations and writes its jump over the entry, so a Harmony
    /// detour here was silently dropped on every Nexus shard: withdrawals were paid twice and deposits
    /// lost. Registered with Torch, both suffixes are applied in one method (the reason
    /// <see cref="EntityCostPatches"/> gives for the same choice).</para>
    ///
    /// <para><b>Only <c>validate: true</c> is booked.</b> SE's two faction-terminal RPCs are the only
    /// callers that pass true. <c>validate: false</c> comes from <c>Transfer_Server</c> (a player-to-player
    /// trade, which no faction end) and from <c>EconSync.ProcessBalanceTransfer</c>, which replays
    /// another shard's transfer here. That shard already booked the replayed transfer: on an agent it
    /// is relayed to the authority through <see cref="AgentSink"/>, and on the authority it is booked
    /// directly. Booking the replay as well would count every cross-shard transfer twice.</para>
    /// </summary>
    internal static class FactionWalletTransferPatch
    {
        private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>A Nexus agent's route: it has no ledger, so the transfer goes to the authority's.
        /// Set by the plugin there, null elsewhere. Takes the debited and credited faction tags (null
        /// for a person), the amount, and the person end's identity (zero when neither end is one),
        /// which the authority books in that person's money book.</summary>
        internal static Action<string, string, long, long> AgentSink;

        /// <summary>Registers the suffix with Torch, which commits it when the server starts. Never
        /// throws: Torch does not catch a plugin's Init.</summary>
        internal static void TryPatch(PatchManager patches)
        {
            try
            {
                MethodInfo target = AccessTools.Method(typeof(MyBankingSystem), "Transfer_Internal");
                MethodInfo suffix = typeof(FactionWalletTransferPatch).GetMethod(
                    "Suffix", BindingFlags.NonPublic | BindingFlags.Static);
                if (patches == null || target == null || suffix == null)
                {
                    Log.Error("Faction wallet transfers: not registered ("
                              + (patches == null ? "no Torch patch manager" : target == null
                                  ? "MyBankingSystem.Transfer_Internal did not resolve" : "suffix missing")
                              + "). A member's Deposit or Withdraw on the faction terminal will not reach the "
                              + "sim ledger, and the treasury mirror will undo it on its next push.");
                    return;
                }
                patches.AcquireContext().GetPattern(target).Suffixes.Add(suffix);
                Log.Info("Faction wallet transfers: ledger capture registered with Torch's patch manager.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Faction wallet transfers: registration failed; terminal Deposit and Withdraw "
                              + "will not reach the sim ledger.");
            }
        }

        /// <summary>Both ends are checked independently: a transfer between two factions is one
        /// debit and one credit, and neither side may be assumed to be a person. Caught whole: a throw
        /// here would surface inside SE's banking for every transfer on the server.</summary>
        private static void Suffix(long fromIdentifier, long toIdentifier, long amount, bool validate, bool __result)
        {
            if (!__result || !validate || amount <= 0) return;
            try
            {
                Book(fromIdentifier, toIdentifier, amount);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Faction wallet transfer of " + amount + " was not booked.");
            }
        }

        private static void Book(long fromIdentifier, long toIdentifier, long amount)
        {
            WorldModel world = FactionsPlugin.Instance?.Runtime?.World;
            if (world == null)
            {
                // Every faction end goes: which factions the authority tracks is its question.
                Action<string, string, long, long> sink = AgentSink;
                if (sink == null) return;
                string fromAny = AnyFactionTag(fromIdentifier), toAny = AnyFactionTag(toIdentifier);
                long person = fromAny != null && toAny == null ? toIdentifier
                            : toAny != null && fromAny == null ? fromIdentifier : 0L;
                sink(fromAny, toAny, amount, person);
                return;
            }

            string from = TagFor(fromIdentifier);
            if (from != null)
            {
                world.BookMemberWithdrawal(from, amount);
                Log.Info("Faction ledger debited " + amount + " for " + from + " (terminal withdrawal)");
            }

            string to = TagFor(toIdentifier);
            if (to != null)
            {
                world.Earn(to, amount, MoneyCause.MemberDeposit);
                Log.Info("Faction ledger credited " + amount + " for " + to + " (terminal deposit)");
            }

            // The person's end, when one end is a person: a deposit leaves their wallet, a
            // withdrawal arrives in it.
            if (from != null && AnyFactionTag(toIdentifier) == null)
                PlayerMoney.Record(toIdentifier, MoneyCause.MemberWithdrawal, amount, null, from);
            if (to != null && AnyFactionTag(fromIdentifier) == null)
                PlayerMoney.Record(fromIdentifier, MoneyCause.MemberDeposit, -amount, null, to);
        }

        /// <summary>The Factions tag behind an SE account identifier, or null when it belongs to a
        /// person or to a faction this plugin does not track. SE keys players and factions into one
        /// account dictionary by a plain identifier, so the faction lookup is what separates them.</summary>
        private static string AnyFactionTag(long identifier)
        {
            if (identifier == 0L || MySession.Static == null || MySession.Static.Factions == null) return null;
            IMyFaction faction = MySession.Static.Factions.TryGetFactionById(identifier);
            return faction != null ? faction.Tag : null;
        }

        private static string TagFor(long identifier)
        {
            if (identifier == 0L || MySession.Static == null || MySession.Static.Factions == null) return null;
            IMyFaction faction = MySession.Static.Factions.TryGetFactionById(identifier);
            if (faction == null) return null;
            return FactionsPlugin.Instance?.Runtime?.FindFaction(faction.Tag) != null ? faction.Tag : null;
        }
    }
}
