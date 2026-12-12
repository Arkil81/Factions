using System;
using Factions.Core;
using HarmonyLib;
using NLog;
using Sandbox.Definitions;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>
    /// Gates vanilla's per-station contract pass: skipped for unspawned Factions-managed stations, and
    /// run for a player faction's Factions station as if that faction were an NPC one.
    ///
    /// <para>The existing <c>FactionContractStrategy.CanBeGenerated</c> spawn gate only covers the
    /// four wrapped strategy types (Acquisition/Hauling/Repair/PvEBounty); Bounty, Search, Salvage,
    /// and GridHauling stay raw vanilla, whose <c>CanBeGenerated</c> has no spawn check. Their
    /// nonzero chances make <c>CreateContractsForStation</c>'s retry loop call their vanilla
    /// <c>GenerateContract</c> up to CONTRACT_CREATION_TRIES_MAX times per station — profiled live
    /// (2026-08-09, EconomyTickProfiler) at 18.0s of a 19.2s economy tick across 1,970 stations,
    /// i.e. the periodic whole-server freeze.</para>
    ///
    /// <para>Gating those types' <c>CanBeGenerated</c> instead would NOT work: with every weight
    /// zero the roulette's <c>list[i] &gt;= NextFloat()*0</c> check degenerates to <c>0 &gt;= 0</c>,
    /// true for every type on every retry — vanilla would then call every strategy's
    /// <c>GenerateContract</c> unconditionally, which is worse. (The unwrapped types' nonzero
    /// weights are the only reason the wrapped types' zero weights currently suppress calls at
    /// all.) Skipping the whole method for unreachable stations is the only clean cut, and it is
    /// exactly what the CanBeGenerated fix intended: no physical grid means no terminal where any
    /// contract could ever be seen. <c>RefreshBoardOnSpawn</c> re-populates a board the moment its
    /// station materializes (StationEntityId is nonzero by then, so this prefix passes it).</para>
    ///
    /// <para><b>Since FAC-550 every type is wrapped</b>, so for an unspawned Factions station every
    /// <c>CanBeGenerated</c> answers false and every weight is zero: the degenerate case above. This
    /// prefix is what keeps that case from ever reaching the roulette, so it must stay.</para>
    ///
    /// <para><b>Player-held stations (FAC-660).</b> Vanilla returns at once for a faction typed
    /// <c>None</c> or <c>PlayerMade</c>, and sizes and mixes the board from the faction's
    /// <c>MyFactionTypeDefinition</c>, which a player faction does not have. SE never gives a player
    /// faction a station record: one in a <c>PlayerMade</c> faction's <c>Stations</c> was moved there
    /// by <c>StationFounder.TransferStation</c>, so it is a Factions node's station. A player's own
    /// grid with a contract block has no station record and never reaches this method. For a live
    /// one, the prefix sets the faction's type to <see cref="FactionTuning.PlayerNodeContractFactionType"/>
    /// and the finalizer puts the original back, so the change lasts exactly one board refill on the
    /// game thread and the faction is <c>PlayerMade</c> to everything else.</para>
    /// </summary>
    [HarmonyPatch(typeof(MySessionComponentContractSystem), "CreateContractsForStation")]
    internal static class ContractGenerationGatePatch
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        /// <summary>The faction's own type, held while a board refill runs under the lent one.</summary>
        internal sealed class LentType
        {
            public MyFactionTypes Type;
            public string TypeString;
        }

        private static string s_resolvedFor;
        private static string s_definedName;
        private static bool s_warned;

        [HarmonyPrefix]
        private static bool Prefix(MyFaction faction, IMyFactionStation station, out LentType __state)
        {
            __state = null;
            if (faction == null || station == null) return true;
            // A live grid, not merely a remembered id: a station whose grid was despawned keeps
            // StationEntityId on some paths, and refilling its board does nothing a player can see.
            bool live = EconomyTickSlicer.IsLive(station);
            if (live && faction.FactionType == MyFactionTypes.PlayerMade)
            {
                string type = LendableType();
                if (type == null) return true;
                __state = new LentType { Type = faction.FactionType, TypeString = faction.FactionTypeString };
                MyFactionTypes parsed;
                faction.FactionType = Enum.TryParse(type, false, out parsed) ? parsed : MyFactionTypes.Custom;
                faction.FactionTypeString = type;
                if (DebugTraces.Contracts)
                    Log.Info("Contract board refill for player-held station " + station.Id + " [" + faction.Tag
                        + "] generated as " + type + ".");
                return true;
            }
            if (SimulationGate.Deferred) return true;
            if (live) return true;
            return !FactionContractStrategy.IsRegistered(faction.Tag);
        }

        [HarmonyFinalizer]
        private static void Finalizer(MyFaction faction, LentType __state)
        {
            if (__state == null || faction == null) return;
            faction.FactionType = __state.Type;
            faction.FactionTypeString = __state.TypeString;
        }

        /// <summary>The configured type as a loaded <c>MyFactionTypeDefinition</c> names it (SE looks
        /// it up by exact subtype); null when it is empty, unusable or not loaded.</summary>
        private static string LendableType()
        {
            FactionTuning tuning = FactionsPlugin.Instance != null ? FactionsPlugin.Instance.Tuning : null;
            string configured = tuning != null ? tuning.PlayerNodeContractFactionType : PlayerNodeContractPolicy.DefaultFactionType;
            if (MyDefinitionManager.Static == null) return null;
            if (!string.Equals(configured, s_resolvedFor, StringComparison.Ordinal))
            {
                s_resolvedFor = configured;
                s_definedName = DefinedName(PlayerNodeContractPolicy.Resolve(configured));
                s_warned = false;
            }
            if (s_definedName == null && !s_warned && PlayerNodeContractPolicy.Resolve(configured) != null)
            {
                s_warned = true;
                Log.Warn("Player-held station boards stay empty: no faction type definition named '" + configured
                    + "' is loaded (PlayerNodeContractFactionType).");
            }
            return s_definedName;
        }

        private static string DefinedName(string wanted)
        {
            if (wanted == null) return null;
            foreach (MyFactionTypeDefinition def in MyDefinitionManager.Static.GetAllDefinitions<MyFactionTypeDefinition>())
            {
                string name = def.Id.SubtypeName;
                if (string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase)) return name;
            }
            return null;
        }
    }
}
