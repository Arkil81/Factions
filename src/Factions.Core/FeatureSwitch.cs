using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Runtime-only switches, flipped with 'factions feature' and never persisted. Not tuning, and
    /// not a holding pen for finished features: on 2026-10-09 every feature switch was removed with its
    /// off path and its behaviour made unconditional (operator: "flip all the implemented features to ON
    /// and remove their switches"); what each still owes is a row in docs/live-state.md. What remains here
    /// is a diagnostic that changes the thing it measures, so it can never be left on, and new behaviour
    /// that could destabilise the simulation or cause damage, past its first deploy, on at boot until its
    /// ticket closes and the switch goes. Nothing else gets a switch (AGENTS.md rule 8).</summary>
    public static class FeatureSwitch
    {
        /// <summary>FAC-445 diagnostic: SE's stepped physics worlds are stepped one after another and timed, instead of
        /// in one parallel job, so a stalled step names its cluster. Changes the scheduling it measures.</summary>
        public const string PhysicsPerWorld = "physics-per-world";

        /// <summary>A materialised station stands in the asteroids its vanilla spawn group places around it.
        /// On at boot from its second deploy (AGENTS.md rule 8).</summary>
        public const string StationVoxels = "station-voxels";

        /// <summary>A materialised station's tagged containers hold loot drawn from its node's stock, and
        /// vanilla's free container fill stays off it. On at boot from its second deploy (AGENTS.md rule 8).</summary>
        public const string StationLoot = "station-loot";

        /// <summary>Enemy NPC fleets in a faction's space are marked as intruders and, at Intercept, caught by
        /// the faction's Guard at the node (the FleetTrespass class). Off-screen hulls are lost and cargo
        /// taken across the whole world, so it is switched (AGENTS.md rule 8): off on its first deploy (v0.550.0,
        /// switched on by the operator 2026-10-17), on at boot from the next. Also gates route pricing
        /// (TransitRisk).</summary>
        public const string FleetTrespass = "fleet-trespass";

        /// <summary>The prefab performance ceiling judges a prefab by its learned cost (PrefabCostLearner)
        /// once one is established, not by the bench formula alone. It takes hulls out of role pools
        /// mid-session, so it is switched (AGENTS.md rule 8): on at boot since v0.629.2, and the switch
        /// is there to turn it off, back to the formula. Learning and `factions serverperf prefabs` run
        /// either way.</summary>
        public const string LearnedCeiling = "learned-ceiling";

        /// <summary>FAC-530: on a Nexus server, a pilot just sent to another server inside a ship is not
        /// sent again as a loose character; the copy left behind is closed instead (NexusLeftoverPilotGuard).
        /// It closes a player's character, so it is switched (AGENTS.md rule 8): on at boot since v0.629.1,
        /// and the switch is there to turn it off. Off, it only logs the leftovers it would close.</summary>
        public const string NexusLeftoverPilot = "nexus-leftover-pilot";

        /// <summary>A Mine trip may work a deposit another faction owns, paying it an extraction fee
        /// (ForeignMining). It moves NPC ore and credits between factions, so it is switched (AGENTS.md
        /// rule 8): on at boot from its first deploy, on the operator's instruction, and the switch is
        /// there to turn it off. Off, a foreign source is refused at dispatch and a trip already flying
        /// to one extracts nothing.</summary>
        public const string ForeignMining = "foreign-mining";

        /// <summary>NPC factions build against the armed player grids they sense: the player threat
        /// budget in <c>ShipyardManager.CombatPowerFloor</c> (PlayerForceBook, docs/player-base-raids.md
        /// §5). It raises every sensing faction's fleet target, so it is switched (AGENTS.md rule 8):
        /// off on its first deploy (v0.642.0), on at boot since v0.653.0 (operator, 2026-11-29). Off, the force record is
        /// still kept and `factions threat` still answers; nothing is built on it.</summary>
        public const string PlayerThreat = "player-threat";

        /// <summary>NPC factions raid player bases while an owner is there (SiteRaids,
        /// docs/player-base-raids.md §3–§4). It sends fleets at players, so it is switched (AGENTS.md
        /// rule 8): off on its first deploy (v0.646.0), on at boot since v0.651.0. Off, no site raid
        /// is dispatched and `factions sites` still reports what each site would draw.</summary>
        public const string SiteRaids = "site-raids";

        /// <summary>A deposit's owner cuts a foreign Mine trip short to take its slot
        /// (MinePreemption). It rewrites another faction's fleet in flight, so it is switched
        /// (AGENTS.md rule 8): off on its first deploy (v0.696.0), on at boot from v0.697.0. Off, the
        /// owner's walk never goes over the cap and queued cuts are dropped.</summary>
        public const string MinePreemption = "mine-preemption";

        /// <summary>Raiders hunt fleets and attack a node only where they can win
        /// (docs/fleet-doctrine-plan.md, slice 4; <see cref="HuntPolicy"/>). It changes every raider's
        /// offensive behaviour, so it is switched (AGENTS.md rule 8): off on its first deploy (v0.699.0),
        /// on at boot from v0.702.0. Player ships are hunted only with <see cref="PlayerHunts"/> on as well.</summary>
        public const string FleetHunts = "fleet-hunts";

        /// <summary>Raiders also hunt player ships, hail them and offer passage for a toll
        /// (docs/fleet-doctrine-plan.md, slice 4b; <see cref="PlayerHuntGuard"/>). It sends fleets at
        /// players' ships and debits their wallets, so it is switched (AGENTS.md rule 8) apart from
        /// <see cref="FleetHunts"/>, which it also needs: off on its first deploy (v0.702.0), on at boot from
        /// v0.703.0. Off, no player ship is chosen and no ship's hunt facts are
        /// sampled; a hunt already under way runs to its end.</summary>
        public const string PlayerHunts = "player-hunts";

        /// <summary>The income pass charges a holding cost on treasury above each faction's own reserve
        /// (<see cref="Factions.Core.HoldingCost"/>, docs/economy-territory.md Hoarding). It removes money from
        /// circulation, so it is switched (AGENTS.md rule 8): off on its first deploy (v0.714.0), on at boot
        /// from v0.716.1, removed when FAC-631 closes. The player exemption is not this switch; it is
        /// <see cref="FactionTuning.HoldingCostExemptsPlayers"/>.</summary>
        public const string HoldingCost = "holding-cost";

        /// <summary>Other factions' standings toward a faction holding a large share of the world's
        /// money drop (<see cref="Factions.Core.HoardStrain"/>). It moves standings that gate raids and trade, so it is
        /// switched (AGENTS.md rule 8): off on its first deploy (v0.714.0), on at boot from v0.716.1, removed
        /// when FAC-631 closes.</summary>
        public const string HoardStrain = "hoard-strain";

        /// <summary>A player ship docked at a station is made static while the station is not standing, and released
        /// to it when it stands again (<see cref="DockedShipBook"/>). It converts players' ships, so it is switched
        /// (AGENTS.md rule 8): off on its first deploy (v0.784.0), on at boot from v0.784.1. Off, no ship is held;
        /// one already held is still released.</summary>
        public const string HoldDocked = "hold-docked";

        public static readonly string[] Known = { PhysicsPerWorld, StationVoxels, StationLoot, FleetTrespass, LearnedCeiling, NexusLeftoverPilot, ForeignMining, PlayerThreat, SiteRaids, MinePreemption, FleetHunts, PlayerHunts, HoldingCost, HoardStrain, HoldDocked };

        private static readonly Dictionary<string, bool> State =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                { StationVoxels, true },
                { StationLoot, true },
                { FleetTrespass, true },
                { NexusLeftoverPilot, true },
                { LearnedCeiling, true },
                { ForeignMining, true },
                { SiteRaids, true },
                { PlayerThreat, true },
                { MinePreemption, true },
                { FleetHunts, true },
                { PlayerHunts, true },
                { HoldingCost, true },
                { HoardStrain, true },
                { HoldDocked, true },
            };

        public static bool IsOn(string name)
        {
            bool on;
            lock (State) return State.TryGetValue(name, out on) && on;
        }

        /// <summary>False when <paramref name="name"/> is not a known switch.</summary>
        public static bool Set(string name, bool on)
        {
            if (Array.IndexOf(Known, name) < 0) return false;
            lock (State) State[name] = on;
            return true;
        }
    }
}
