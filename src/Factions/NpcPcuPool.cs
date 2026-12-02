using System;
using System.Threading;
using HarmonyLib;
using NLog;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// Takes SE's NPC PCU pool out of the way of one synchronous call, without changing what the pool
    /// has recorded as built.
    ///
    /// <para>SE charges every block an NPC identity authors to <c>NPCBlockLimits.Pirate</c>
    /// (<c>MyIdentity.BlockLimits</c> answers that for an NPC before it reads the world's limits mode,
    /// so limits mode NONE does not turn it off). Factions' stations and fleets are NPC-authored, so on
    /// a busy shard the pool's remaining PCU goes negative (Main read −32,342 against a 25,000 limit,
    /// 2026-11-29). Vanilla contract generation then refuses Salvage, GridHauling, PvEBounty and Repair
    /// with <c>Fail_Common</c> wherever it compares a prefab's PCU against that remaining figure. Some
    /// of those checks read the field inline, through a property too small to patch, so the remaining
    /// figure itself is raised for the call and the same amount taken back after it.</para>
    ///
    /// <para><b>Built PCU is untouched and concurrent charges survive.</b> Only <c>m_PCU</c> (remaining)
    /// moves, and both moves are <c>Interlocked.Add</c> of the same constant, so a block placed or
    /// removed on another thread during the call is still counted when the lease ends. A nested lease
    /// is a no-op, which keeps the raised figure far from <c>int.MaxValue</c>.</para>
    ///
    /// Provenance: FAC-550.
    /// </summary>
    internal static class NpcPcuPool
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        /// <summary>Added to the remaining figure for the lease: larger than any prefab's PCU and any
        /// overdraw a shard can reach, and small enough that a pool near its limit stays inside an int.</summary>
        internal const int Headroom = 1000000000;

        private static AccessTools.FieldRef<MyBlockLimits, int> s_remaining;
        private static bool s_resolved;
        private static int s_depth;

        /// <summary>One lease. <see cref="Limits"/> is null when nothing was raised.</summary>
        internal struct Lease
        {
            internal MyBlockLimits Limits;
            internal int Amount;
        }

        /// <summary>Raises the NPC pool's remaining PCU by <see cref="Headroom"/>. Pair every call with
        /// <see cref="Lower"/> in a <c>finally</c>.</summary>
        internal static Lease Raise()
        {
            var lease = new Lease();
            if (s_depth++ > 0) return lease;
            AccessTools.FieldRef<MyBlockLimits, int> remaining = Remaining();
            MyBlockLimits limits = MySession.Static?.NPCBlockLimits?.Pirate;
            if (remaining == null || limits == null) return lease;
            Interlocked.Add(ref remaining(limits), Headroom);
            lease.Limits = limits;
            lease.Amount = Headroom;
            return lease;
        }

        /// <summary>Takes back what <paramref name="lease"/> added.</summary>
        internal static void Lower(Lease lease)
        {
            if (s_depth > 0) s_depth--;
            if (lease.Limits == null || lease.Amount == 0) return;
            AccessTools.FieldRef<MyBlockLimits, int> remaining = Remaining();
            if (remaining == null) return;
            Interlocked.Add(ref remaining(lease.Limits), -lease.Amount);
        }

        /// <summary>The NPC pool's remaining PCU, or null when there is no session.</summary>
        internal static int? RemainingNow()
        {
            MyBlockLimits limits = MySession.Static?.NPCBlockLimits?.Pirate;
            return limits == null ? (int?)null : limits.PCU;
        }

        private static AccessTools.FieldRef<MyBlockLimits, int> Remaining()
        {
            if (s_resolved) return s_remaining;
            s_resolved = true;
            try { s_remaining = AccessTools.FieldRefAccess<MyBlockLimits, int>("m_PCU"); }
            catch (Exception ex) { s_remaining = null; Log.Warn(ex, "MyBlockLimits.m_PCU not found; Factions contracts stay behind the NPC PCU pool."); }
            return s_remaining;
        }
    }
}
