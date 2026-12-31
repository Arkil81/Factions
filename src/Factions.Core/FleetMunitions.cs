using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>What one group of a hull's weapons fires: the magazine it loads, how much of it the
    /// weapons' own inventories hold, and how fast sustained fire empties it. One slot per
    /// (magazine, range) pair on the hull — weapons sharing both are summed.
    ///
    /// <para><see cref="Dps"/> is the same per-block figure the prefab's
    /// <see cref="WeaponBand"/>s are built from, so a hull's slots sum to its bands' total whenever
    /// every scored weapon resolved a magazine.</para></summary>
    public struct MunitionSlot
    {
        /// <summary>Inventory key of the magazine item — a bare subtype, e.g. <c>NATO_25x184mm</c>.</summary>
        public string MagazineKey;
        public float RangeM;
        public float Dps;
        /// <summary>Magazines emptied per second of sustained fire, reload duty cycle included.</summary>
        public float MagazinesPerSecond;
        /// <summary>Magazines the weapons' own inventories hold when full — the floor of a sortie
        /// load, not the load itself (see <see cref="FleetMunitions.SortieLoad"/>).</summary>
        public int FullLoad;

        /// <summary>The weapon makes this magazine for itself from power or fuel (a weapon
        /// framework's ammo generation), so it is never drawn, hauled or reserved, and never runs
        /// out in a duel. Its rate already caps <see cref="Dps"/> (FAC-478). Absent from the JSON
        /// when false, which is nearly every slot.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool SelfSupplied;

        /// <summary>Weapon blocks this slot sums: one magazine each is the least a load sized to a
        /// known target carries (<see cref="FleetMunitions.TargetLoad"/>). 0 when the catalogue did
        /// not count them (a slot read from an older <c>prefab_catalogue.json</c>); that slot keeps
        /// <see cref="FullLoad"/> as its least. Absent from the JSON when 0.</summary>
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int Guns;
    }

    /// <summary>Values of <see cref="FactionTuning.MunitionDrawMode"/>. Plain integers, like
    /// <see cref="FuelDrawModes"/>, so the field round-trips through <c>tuning.json</c> as the
    /// number the defaults file carries.</summary>
    public static class MunitionDrawModes
    {
        /// <summary>Nothing is drawn and every fleet fights on whatever its hull is modelled to
        /// carry, without limit.</summary>
        public const int Off = 0;
        /// <summary>Every armed fleet draws a full load from its departure node, spends it in the
        /// duel, and returns what is left where its hulls land.</summary>
        public const int Draw = 1;
    }

    /// <summary>
    /// Fleet ammunition: a full load drawn from the departure node at dispatch, spent in the
    /// abstract duel, and returned to node stock wherever the fleet's hulls are credited back.
    ///
    /// <para><b>Only what was drawn counts.</b> A prefab spawns with magazines already aboard;
    /// none of that is credited to the fleet or ever returned to stock. A fleet whose node was
    /// short departs short and fights with what it drew.</para>
    ///
    /// <para><b>Combat kinds have priority.</b> A non-combat fleet draws only the stock above what
    /// the node's parked combat hulls would need for a full load, so an armed convoy dispatched
    /// first cannot empty the node a Guard is about to leave from.</para>
    ///
    /// <para>A fleet with <see cref="PendingFleetAction.MunitionsArmed"/> false — mode off, an
    /// unarmed hull, or one dispatched before this existed — fights on its weapon bands without
    /// limit, exactly as before.</para>
    ///
    /// <para>Provenance: FAC-386.</para>
    /// </summary>
    public static class FleetMunitions
    {
        /// <summary>The hulls the fleet's munitions are counted over: a squadron's members still
        /// standing, otherwise the prefab once per convoy ship. The same reading the duel's
        /// <c>EffectiveBands</c> takes.</summary>
        public static List<string> Hulls(PendingFleetAction fleet)
        {
            var hulls = new List<string>();
            if (fleet.Squadron != null && fleet.Squadron.Count > 0)
            {
                IReadOnlyList<string> standing = fleet.HullsToReturn;
                for (int i = 0; i < standing.Count; i++)
                    if (!string.IsNullOrEmpty(standing[i])) hulls.Add(standing[i]);
                return hulls;
            }
            if (string.IsNullOrEmpty(fleet.ShipPrefabId)) return hulls;
            int count = Math.Max(1, fleet.ConvoySize);
            for (int i = 0; i < count; i++) hulls.Add(fleet.ShipPrefabId);
            return hulls;
        }

        /// <summary>Every slot of every hull in <paramref name="hulls"/>, one entry per hull slot.
        /// Empty when the catalogue carries no munition data.</summary>
        public static List<MunitionSlot> SlotsOf(IPrefabCatalogue catalogue, IList<string> hulls)
        {
            var slots = new List<MunitionSlot>();
            var munitionCatalogue = catalogue as IMunitionPrefabCatalogue;
            if (munitionCatalogue == null || hulls == null) return slots;
            for (int i = 0; i < hulls.Count; i++)
            {
                IReadOnlyList<MunitionSlot> own = munitionCatalogue.MunitionSlots(hulls[i]);
                if (own == null) continue;
                for (int s = 0; s < own.Count; s++)
                    if (!string.IsNullOrEmpty(own[s].MagazineKey) && !own[s].SelfSupplied) slots.Add(own[s]);
            }
            return slots;
        }

        /// <summary>The fire of the hulls' weapons that make their own magazines, as bands that never
        /// run dry. <see cref="SlotsOf"/> leaves these out, so nothing draws or reserves for them;
        /// the duel fights them from here instead, or a hull armed with nothing else would be
        /// scored unarmed.</summary>
        public static List<WeaponBand> SelfSuppliedBands(IPrefabCatalogue catalogue, IList<string> hulls, double scale)
        {
            var bands = new List<WeaponBand>();
            var munitionCatalogue = catalogue as IMunitionPrefabCatalogue;
            if (munitionCatalogue == null || hulls == null) return bands;
            for (int i = 0; i < hulls.Count; i++)
            {
                IReadOnlyList<MunitionSlot> own = munitionCatalogue.MunitionSlots(hulls[i]);
                if (own == null) continue;
                for (int s = 0; s < own.Count; s++)
                    if (own[s].SelfSupplied && own[s].Dps > 0f)
                        bands.Add(new WeaponBand { Dps = (float)(own[s].Dps * scale), RangeM = own[s].RangeM });
            }
            return bands;
        }

        /// <summary>Magazines one slot takes on a sortie: what it is estimated to fire in
        /// <see cref="FactionTuning.MunitionSortieDuels"/> full duels, never less than its weapons'
        /// own inventories hold.
        ///
        /// <para>The estimate is the duel's own arithmetic run forward: magazines per second over
        /// <see cref="FactionTuning.CombatTurnFireSeconds"/> for every turn whose range bracket the
        /// slot reaches. A heavy gun that fires its turret inventory dry in one turn carries what a
        /// fight needs, the way conveyor-fed stock keeps a real one firing. A quick-firing gun whose
        /// inventory already outlasts a duel keeps that.</para></summary>
        public static long SortieLoad(MunitionSlot slot, FactionTuning tuning)
        {
            return SortieLoad(slot, tuning, 1);
        }

        /// <summary>The same, for a sortie that plans <paramref name="fights"/> duels — see
        /// <see cref="FightsPlanned"/>.</summary>
        public static long SortieLoad(MunitionSlot slot, FactionTuning tuning, int fights)
        {
            long floor = slot.FullLoad > 0 ? slot.FullLoad : 0;
            if (tuning == null || slot.MagazinesPerSecond <= 0 || tuning.MunitionSortieDuels <= 0) return floor;
            if (fights < 1) fights = 1;
            double estimate = SortieEstimate(slot, tuning, fights);
            long wanted = estimate > 0 ? (long)Math.Ceiling(estimate - 1e-6) : 0;
            return wanted > floor ? wanted : floor;
        }

        /// <summary>The magazines <paramref name="slot"/> fires sustaining every duel turn its range
        /// reaches, for <paramref name="fights"/> duels: the estimate a sortie load rounds up.</summary>
        private static double SortieEstimate(MunitionSlot slot, FactionTuning tuning, int fights)
        {
            return slot.MagazinesPerSecond * tuning.CombatTurnFireSeconds * TurnsReached(slot, tuning)
                   * tuning.MunitionSortieDuels * fights;
        }

        /// <summary>Duel turns whose range bracket <paramref name="slot"/> reaches.</summary>
        private static int TurnsReached(MunitionSlot slot, FactionTuning tuning)
        {
            int turns = tuning.CombatTurns > 0 ? tuning.CombatTurns : 1;
            double[] brackets = tuning.CombatRangeBracketsM != null && tuning.CombatRangeBracketsM.Length == turns
                ? tuning.CombatRangeBracketsM : null;
            int reached = 0;
            for (int t = 0; t < turns; t++)
            {
                double bracket = brackets != null ? brackets[t] : 0;
                if (bracket <= 0 || slot.RangeM >= bracket) reached++;
            }
            return reached;
        }

        /// <summary>
        /// The share of a full sortie load (0..1) an attack needs for the defence its faction expects
        /// at the target, or 1 — the full load, as before — when it cannot say.
        ///
        /// <para><b>What it expects.</b> Only what the faction knows: for each node it plans to fight
        /// at (its Engage stops, else its target node), the freshest Armament reading of its defence
        /// in the faction's own knowledge, the strongest of them counting
        /// (<see cref="KnowledgeView.GradeOf"/>, <see cref="KnownNode.DefenceDps"/> — the offensive
        /// gate's figure, standing Guards included); for a player site, the site book's
        /// <see cref="PlayerSite.DefenceDps"/>. A defence's capacity in the duel is its DPS, so that
        /// figure is also the damage that destroys it.</para>
        ///
        /// <para><b>The load.</b> <see cref="FactionTuning.MunitionTargetSafety"/> times that, for
        /// every planned fight, at the lowest damage roll
        /// (<c>CombatBaseDamageFraction × (1 − CombatVariance)</c>), as a share of the fire a full
        /// load sustains; <see cref="TargetLoad"/> carries it, never less than one magazine per gun,
        /// so a very low or zero estimate arms every gun once and no more — or, against a player
        /// (<see cref="FightsAPlayer"/>), never less than every gun's full inventory. <paramref name="expectedDps"/>
        /// is 0 or more exactly when the load is to be sized this way, even at a share of 1.</para>
        ///
        /// <para><b>Full load</b> for: a kind that is not an attack (a Guard or Patrol meets whatever
        /// comes), a target the faction has no defence reading for (a hunt flies at a fleet, not a
        /// node), a reading older than <see cref="FactionTuning.IntelStaleAfterHours"/>, an unknown
        /// actor, and the safety set to 0 or less. Station and fleet shields are not in the reading;
        /// the safety factor carries them.</para>
        /// </summary>
        public static double TargetLoadScale(PendingFleetAction fleet, IList<string> hulls, int fights,
                                             WorldModel world, FactionTuning tuning, FactionState actor,
                                             out double expectedDps)
        {
            expectedDps = -1;
            if (world == null || tuning == null || actor == null || tuning.MunitionTargetSafety <= 0) return 1.0;
            if (!IsAttack(fleet.Kind)) return 1.0;
            if (!TryExpectedDefence(fleet, world, tuning, actor, out expectedDps)) { expectedDps = -1; return 1.0; }

            double variance = Math.Max(0, tuning.CombatVariance);
            if (variance >= 1.0 || tuning.CombatBaseDamageFraction <= 0 || tuning.MunitionSortieDuels <= 0) return 1.0;
            if (fights < 1) fights = 1;

            // The fire, in Dps-turns, a full load of the hauled slots sustains.
            double fullFire = 0;
            List<MunitionSlot> slots = SlotsOf(world.PrefabCatalogue, hulls);
            for (int i = 0; i < slots.Count; i++)
                if (slots[i].MagazinesPerSecond > 0 && slots[i].Dps > 0)
                    fullFire += slots[i].Dps * TurnsReached(slots[i], tuning) * tuning.MunitionSortieDuels * fights;
            if (fullFire <= 0) return 1.0;

            double needFire = fights * expectedDps * tuning.MunitionTargetSafety
                              / (tuning.CombatBaseDamageFraction * (1.0 - variance));
            double scale = needFire / fullFire;
            return scale >= 1.0 ? 1.0 : Math.Max(0, scale);
        }

        private static bool IsAttack(ActionKind kind)
        {
            return kind == ActionKind.Raid || kind == ActionKind.Retaliate || kind == ActionKind.Conquer;
        }

        /// <summary>The defence <paramref name="actor"/> knows stands where <paramref name="fleet"/>
        /// fights; false when it holds no live, fresh reading of every such place. The places are the
        /// nodes of its <see cref="FleetStopKind.Engage"/> stops (the strongest reading counts), else
        /// its target node: a raid dispatched onto a staging leg carries no target node until it
        /// departs for the fight.</summary>
        private static bool TryExpectedDefence(PendingFleetAction fleet, WorldModel world, FactionTuning tuning,
                                               FactionState actor, out double dps)
        {
            dps = 0;
            if (!string.IsNullOrEmpty(fleet.TargetSiteId))
            {
                PlayerSite site = SiteRaids.FindSite(actor, fleet.TargetSiteId);
                if (site == null) return false;
                dps = Math.Max(0, site.DefenceDps);
                return true;
            }
            List<string> places = FightPlaces(fleet);
            if (places.Count == 0 || actor.Knowledge == null) return false;
            for (int i = 0; i < places.Count; i++)
            {
                double here;
                if (!TryKnownDefence(places[i], world, tuning, actor, out here)) return false;
                if (here > dps) dps = here;
            }
            return true;
        }

        /// <summary>The nodes <paramref name="fleet"/> plans to fight at: its
        /// <see cref="FleetStopKind.Engage"/> stops, else its target node.</summary>
        private static List<string> FightPlaces(PendingFleetAction fleet)
        {
            var places = new List<string>();
            if (fleet.CurrentStopKind == FleetStopKind.Engage && !string.IsNullOrEmpty(fleet.TargetNodeId))
                places.Add(fleet.TargetNodeId);
            if (fleet.RemainingStops != null)
                for (int i = 0; i < fleet.RemainingStops.Count; i++)
                    if (fleet.RemainingStops[i].Kind == FleetStopKind.Engage && !string.IsNullOrEmpty(fleet.RemainingStops[i].NodeId)
                        && !places.Contains(fleet.RemainingStops[i].NodeId))
                        places.Add(fleet.RemainingStops[i].NodeId);
            if (places.Count == 0 && !string.IsNullOrEmpty(fleet.TargetNodeId)) places.Add(fleet.TargetNodeId);
            return places;
        }

        /// <summary>Whether <paramref name="fleet"/> attacks a player: a player's own base
        /// (<see cref="PendingFleetAction.TargetSiteId"/>), or a node owned by a player faction at any
        /// place it plans to fight (<see cref="FightPlaces"/>). Ownership is the graph's, the owner's
        /// kind the world's player-faction check (<see cref="WorldModel.IsPlayerTag"/>, else the
        /// owner's <see cref="FactionState.IsPlayerFaction"/> in <see cref="WorldModel.TransitStates"/>).
        /// A target-sized load against a player arms every gun in full (<see cref="TargetLoad"/>).</summary>
        public static bool FightsAPlayer(PendingFleetAction fleet, WorldModel world)
        {
            if (!string.IsNullOrEmpty(fleet.TargetSiteId)) return true;
            if (world == null || world.Graph == null) return false;
            List<string> places = FightPlaces(fleet);
            for (int i = 0; i < places.Count; i++)
            {
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(places[i], out node) || node == null) continue;
                string owner = node.OwnerFactionTag;
                if (string.IsNullOrEmpty(owner)) continue;
                if (world.IsPlayerTag(owner)) return true;
                FactionState st = TransitRisk.StateOf(world.TransitStates, owner);
                if (st != null && st.IsPlayerFaction) return true;
            }
            return false;
        }

        private static bool TryKnownDefence(string nodeId, WorldModel world, FactionTuning tuning, FactionState actor,
                                            out double dps)
        {
            dps = 0;
            SpatialNode node;
            if (!world.Graph.Nodes.TryGetValue(nodeId, out node) || node == null) return false;
            if (string.Equals(node.OwnerFactionTag, actor.Tag, StringComparison.Ordinal)) return false;
            KnownNode grade = KnowledgeView.GradeOf(actor.Tag, new[] { actor.Knowledge }, node, world.UtcNow,
                                                    tuning.DiscoveryHorizon);
            if (grade.Defence == DefenceBand.Unknown || grade.DefenceUtc == default(DateTime)) return false;
            TimeSpan stale = IntelGrade.StaleAfter(tuning);
            if (stale > TimeSpan.Zero && world.UtcNow - grade.DefenceUtc > stale) return false;
            dps = Math.Max(0, grade.DefenceDps);
            return true;
        }

        /// <summary>Duels a fleet's own itinerary plans: one per <see cref="FleetStopKind.Engage"/>
        /// dwell it is on or has queued, never fewer than one. A raid besieges its target for
        /// <see cref="FactionTuning.RaidSiegeCycles"/> dwells and fights at each, so it carries that
        /// many duels of fire. A Guard or Patrol plans none and carries one. Read off the stops
        /// rather than off the kind, so an immediate dispatch or a dwell tuned off (neither queues
        /// the dwells) is not loaded for fights it will not have.</summary>
        public static int FightsPlanned(PendingFleetAction fleet)
        {
            int fights = fleet.CurrentStopKind == FleetStopKind.Engage ? 1 : 0;
            if (fleet.RemainingStops != null)
                for (int i = 0; i < fleet.RemainingStops.Count; i++)
                    if (fleet.RemainingStops[i].Kind == FleetStopKind.Engage) fights++;
            return fights > 1 ? fights : 1;
        }

        /// <summary>Magazines a sortie load of <paramref name="hulls"/> takes, per magazine key —
        /// <see cref="SortieLoad"/> summed over every slot, for <paramref name="fights"/> duels.</summary>
        public static Dictionary<string, long> FullLoad(IPrefabCatalogue catalogue, IList<string> hulls, FactionTuning tuning,
                                                        int fights = 1)
        {
            var load = new Dictionary<string, long>(StringComparer.Ordinal);
            List<MunitionSlot> slots = SlotsOf(catalogue, hulls);
            for (int i = 0; i < slots.Count; i++)
            {
                long slotLoad = SortieLoad(slots[i], tuning, fights);
                if (slotLoad <= 0) continue;
                long held;
                load.TryGetValue(slots[i].MagazineKey, out held);
                load[slots[i].MagazineKey] = held + slotLoad;
            }
            return load;
        }

        /// <summary>
        /// The load of an attack sized to a target its faction holds a fresh reading of: per magazine
        /// key, <paramref name="scale"/> (<see cref="TargetLoadScale"/>) of the fire every slot sustains
        /// over <paramref name="fights"/> duels, rounded up once over the whole fleet, never less than
        /// one magazine per gun (<see cref="MunitionSlot.Guns"/>; a slot whose guns were not counted
        /// keeps its inventory, <see cref="MunitionSlot.FullLoad"/>) and never more than
        /// <see cref="FullLoad"/>. With <paramref name="fullGuns"/> — an attack on a player
        /// (<see cref="FightsAPlayer"/>) — the least is every gun's full inventory instead. A
        /// self-supplied slot is never drawn.
        /// </summary>
        public static Dictionary<string, long> TargetLoad(IPrefabCatalogue catalogue, IList<string> hulls, FactionTuning tuning,
                                                          int fights, double scale, bool fullGuns = false)
        {
            Dictionary<string, long> full = FullLoad(catalogue, hulls, tuning, fights);
            if (tuning == null || tuning.MunitionSortieDuels <= 0) return full;
            if (fights < 1) fights = 1;
            if (!(scale <= 1.0)) scale = 1.0;
            if (scale < 0) scale = 0;
            var estimate = new Dictionary<string, double>(StringComparer.Ordinal);
            var least = new Dictionary<string, long>(StringComparer.Ordinal);
            List<MunitionSlot> slots = SlotsOf(catalogue, hulls);
            for (int i = 0; i < slots.Count; i++)
            {
                MunitionSlot slot = slots[i];
                if (!full.ContainsKey(slot.MagazineKey)) continue;
                double e;
                estimate.TryGetValue(slot.MagazineKey, out e);
                if (slot.MagazinesPerSecond > 0) e += SortieEstimate(slot, tuning, fights) * scale;
                estimate[slot.MagazineKey] = e;
                long l;
                least.TryGetValue(slot.MagazineKey, out l);
                least[slot.MagazineKey] = l + (slot.Guns > 0 && !fullGuns ? slot.Guns : Math.Max(0, slot.FullLoad));
            }
            var load = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> cap in full)
            {
                double e;
                estimate.TryGetValue(cap.Key, out e);
                long l;
                least.TryGetValue(cap.Key, out l);
                long wanted = e > 0 ? (long)Math.Ceiling(e - 1e-6) : 0;
                if (wanted < l) wanted = l;
                load[cap.Key] = wanted < cap.Value ? wanted : cap.Value;
            }
            return load;
        }

        /// <summary>What the combat hulls parked at <paramref name="node"/> would draw between them
        /// for one duel each, plus one load for the node's own station
        /// (<see cref="StationMunitions.FullLoad"/>) — the stock a non-combat departure leaves alone,
        /// and what the standing reserve asks the node to hold. A raid's further siege duels are not
        /// held in reserve; its departure asks for them through <see cref="PostShortfall"/>.
        /// <paramref name="perHullCache"/>, when given, memoises each prefab's load across calls.</summary>
        public static Dictionary<string, long> CombatReserve(SpatialNode node, IPrefabCatalogue catalogue,
                                                             FactionTuning tuning,
                                                             Dictionary<string, Dictionary<string, long>> perHullCache = null)
        {
            var reserve = new Dictionary<string, long>(StringComparer.Ordinal);
            if (node == null || catalogue == null) return reserve;
            foreach (KeyValuePair<string, long> need in StationMunitions.FullLoad(node, catalogue, tuning, perHullCache))
                reserve[need.Key] = need.Value;
            if (node.ShipStock.Count == 0) return reserve;
            foreach (KeyValuePair<string, int> parked in node.ShipStock)
            {
                if (parked.Value <= 0 || !ShipPool.IsCombatSuitable(catalogue, parked.Key)) continue;
                Dictionary<string, long> perHull;
                if (perHullCache == null || !perHullCache.TryGetValue(parked.Key, out perHull))
                {
                    perHull = FullLoad(catalogue, new[] { parked.Key }, tuning);
                    if (perHullCache != null) perHullCache[parked.Key] = perHull;
                }
                foreach (KeyValuePair<string, long> need in perHull)
                {
                    long held;
                    reserve.TryGetValue(need.Key, out held);
                    reserve[need.Key] = held + need.Value * parked.Value;
                }
            }
            return reserve;
        }

        /// <summary>Arms a fleet about to depart: draws a full load for its hulls out of its origin
        /// node's stock, sets <see cref="PendingFleetAction.Munitions"/> to what it got, and writes
        /// <c>MUNITIONS_SHORT</c> when the node could not supply it all. Changes nothing for mode
        /// off or a fleet with no armed hull. A fleet already armed is left alone, so a site that
        /// passes the same fleet twice cannot draw twice.
        ///
        /// <para>Only a node the fleet's own faction owns is drawn from. Anywhere else the fleet
        /// departs armed with nothing, which is what an ally's or a lost node can offer it.</para></summary>
        public static void Arm(ref PendingFleetAction fleet, WorldModel world, FactionTuning tuning, IList<string> log,
                               FactionState actor = null)
        {
            Arm(ref fleet, world, tuning, log != null ? (Action<string>)log.Add : null, actor);
        }

        /// <summary>The same, for a site that writes its log through a callback. An attack's load is
        /// sized to the defence <paramref name="actor"/> — the fleet's own faction, looked up in
        /// <see cref="WorldModel.TransitStates"/> when not given — expects at its target
        /// (<see cref="TargetLoadScale"/>, <see cref="TargetLoad"/>); every other fleet takes a full
        /// load.</summary>
        public static void Arm(ref PendingFleetAction fleet, WorldModel world, FactionTuning tuning, Action<string> log,
                               FactionState actor = null)
        {
            if (world == null || tuning == null || tuning.MunitionDrawMode < MunitionDrawModes.Draw) return;
            if (fleet.MunitionsArmed) return;

            List<string> hulls = Hulls(fleet);
            int fights = FightsPlanned(fleet);
            if (actor == null || !string.Equals(actor.Tag, fleet.ActorTag, StringComparison.Ordinal))
                actor = TransitRisk.StateOf(world.TransitStates, fleet.ActorTag);
            double expectedDps;
            double scale = TargetLoadScale(fleet, hulls, fights, world, tuning, actor, out expectedDps);
            bool fullGuns = expectedDps >= 0 && FightsAPlayer(fleet, world);
            Dictionary<string, long> need = expectedDps >= 0
                ? TargetLoad(world.PrefabCatalogue, hulls, tuning, fights, scale, fullGuns)
                : FullLoad(world.PrefabCatalogue, hulls, tuning, fights);
            if (need.Count == 0) return;

            SpatialNode node = null;
            if (!string.IsNullOrEmpty(fleet.OriginNodeId)) world.Graph.Nodes.TryGetValue(fleet.OriginNodeId, out node);
            bool owned = node != null && string.Equals(node.OwnerFactionTag, fleet.ActorTag, StringComparison.Ordinal);
            bool combat = FactionsLoadActuator.IsCombat(fleet.Kind);
            Dictionary<string, long> reserve = owned && !combat
                ? CombatReserve(node, world.PrefabCatalogue, tuning)
                : null;

            var loaded = new Dictionary<string, long>(StringComparer.Ordinal);
            long needTotal = 0, drawnTotal = 0;
            StringBuilder shortKeys = null;
            foreach (KeyValuePair<string, long> want in need)
            {
                long drawn = 0;
                if (owned)
                {
                    long have;
                    node.Inventory.TryGetValue(want.Key, out have);
                    long held = 0;
                    if (reserve != null) reserve.TryGetValue(want.Key, out held);
                    long available = have - held;
                    drawn = available <= 0 ? 0 : Math.Min(available, want.Value);
                    if (drawn > 0) world.AddNodeInventory(node.Id, want.Key, -drawn);
                }
                loaded[want.Key] = drawn;
                needTotal += want.Value;
                drawnTotal += drawn;
                if (drawn < want.Value)
                {
                    if (shortKeys == null) shortKeys = new StringBuilder();
                    else shortKeys.Append(',');
                    shortKeys.Append(want.Key).Append('=')
                             .Append(drawn.ToString(CultureInfo.InvariantCulture)).Append('/')
                             .Append(want.Value.ToString(CultureInfo.InvariantCulture));
                }
            }

            fleet.Munitions = loaded;
            fleet.MunitionsArmed = true;
            RosterLog.Rounds(world, fleet, drawnTotal);

            int demanded = 0;
            if (shortKeys != null && combat && owned)
                demanded = PostShortfall(world, tuning, fleet.ActorTag, node.Id, need, loaded);

            if (log == null) return;
            // An attack's load (sized to the defence it expects, or every gun full at a player) is
            // judged against the full sortie, so the full total rides on its line.
            string sized = expectedDps >= 0 ? ExpectedSuffix(expectedDps, fullGuns) + FullSuffix(world.PrefabCatalogue, hulls, tuning, fights, fleet)
                                            : "";
            // A combat fleet flying short is the event an operator needs to see; a convoy short of
            // rounds is routine whenever combat holds the stock, and stays behind the debug toggle.
            if (shortKeys != null && (combat || DebugTraces.Munitions))
                log("MUNITIONS_SHORT " + (fleet.LogId ?? "?") + " " + (fleet.ActorTag ?? "?")
                        + " kind=" + fleet.Kind
                        + " node=" + (fleet.OriginNodeId ?? "?")
                        + (owned ? "" : " node_not_owned")
                        + " loaded=" + drawnTotal.ToString(CultureInfo.InvariantCulture)
                        + "/" + needTotal.ToString(CultureInfo.InvariantCulture)
                        + " short=" + shortKeys
                        + (demanded > 0 ? " demanded=" + demanded.ToString(CultureInfo.InvariantCulture) : "")
                        + sized);
            // An attack's load is written once per departure whether or not it was short; every other
            // full draw stays behind the debug toggle.
            else if (expectedDps >= 0 || DebugTraces.Munitions)
                log("MUNITIONS_DRAWN " + (fleet.LogId ?? "?") + " " + (fleet.ActorTag ?? "?")
                        + " kind=" + fleet.Kind + " node=" + (fleet.OriginNodeId ?? "?")
                        + " loaded=" + drawnTotal.ToString(CultureInfo.InvariantCulture)
                        + "/" + needTotal.ToString(CultureInfo.InvariantCulture)
                        + sized);
        }

        /// <summary><c> full=</c> the rounds a full sortie for these hulls would carry, and <c> target=</c> the
        /// attacked faction: what a sized load is read against.</summary>
        private static string FullSuffix(IPrefabCatalogue catalogue, List<string> hulls, FactionTuning tuning, int fights,
                                         PendingFleetAction fleet)
        {
            long full = 0;
            foreach (KeyValuePair<string, long> kv in FullLoad(catalogue, hulls, tuning, fights)) full += kv.Value;
            return " full=" + full.ToString(CultureInfo.InvariantCulture) + " target=" + (fleet.TargetTag ?? "?");
        }

        /// <summary><c> expected_dps=</c> the defence a target-sized load was sized against, and
        /// <c> full_guns</c> when it attacks a player and so arms every gun in full; empty for a full
        /// load.</summary>
        private static string ExpectedSuffix(double expectedDps, bool fullGuns)
        {
            if (expectedDps < 0) return "";
            return " expected_dps=" + expectedDps.ToString("0", CultureInfo.InvariantCulture) + (fullGuns ? " full_guns" : "");
        }

        /// <summary>Asks for the magazines a combat departure from <paramref name="nodeId"/> went
        /// without, so the haul path moves them to where fleets actually leave from. Returns how
        /// many keys it asked for. Consumption alone cannot raise this: it is booked for rounds
        /// fired, and a node whose fleets leave empty fires nothing. Rows as
        /// <see cref="ShortfallDemand.Post"/>, with the full load as the gross quantity.</summary>
        public static int PostShortfall(WorldModel world, FactionTuning tuning, string factionTag, string nodeId,
                                        IDictionary<string, long> fullLoad, IDictionary<string, long> loaded)
        {
            if (world == null || world.Demand == null || tuning == null || string.IsNullOrEmpty(nodeId)) return 0;
            if (tuning.MunitionShortfallDemandMinutes <= 0) return 0;
            DateTime expires = world.UtcNow.AddMinutes(tuning.MunitionShortfallDemandMinutes);

            int posted = 0;
            foreach (KeyValuePair<string, long> want in fullLoad)
            {
                long got;
                loaded.TryGetValue(want.Key, out got);
                if (ShortfallDemand.Post(world.Demand, factionTag, nodeId, want.Key, want.Value, want.Value - got, expires))
                    posted++;
            }
            return posted;
        }

        /// <summary>Posts one founded node's standing ammunition reserve and returns how many keys it
        /// asked for: <see cref="FactionTuning.MunitionReserveLoads"/> full loads for the combat
        /// hulls parked there and the node's own station, less what the node holds. The departure shortfall
        /// (<see cref="PostShortfall"/>) only reacts after a fleet has already flown short; this
        /// keeps stock at the node before the next one leaves.
        ///
        /// <para>Rows as <see cref="PostShortfall"/>'s: a <c>Need:</c> for the gap and a gross
        /// <c>Item:</c> for the target, class <see cref="DemandClass.Fuel"/>, the same shape
        /// <see cref="FuelReserve.PostForNode"/> posts. An <c>Item:</c> row already asking for the
        /// target is left as its poster wrote it. A node holding its target asks for nothing.</para></summary>
        public static int PostReserveForNode(string factionTag, SpatialNode node, IPrefabCatalogue catalogue,
                                             IProductionExecutionContext ctx, FactionTuning tuning, DateTime expiresUtc,
                                             IDictionary<string, DemandEntry> itemRowsByNodeKind,
                                             Dictionary<string, Dictionary<string, long>> perHullCache)
        {
            if (node == null || ctx == null || tuning == null || catalogue == null) return 0;
            if (tuning.MunitionDrawMode < MunitionDrawModes.Draw || tuning.MunitionReserveLoads <= 0) return 0;
            if (node.StableStationId == 0) return 0;   // not founded: nothing departs from it

            Dictionary<string, long> perLoad = CombatReserve(node, catalogue, tuning, perHullCache);
            int posted = 0;
            foreach (KeyValuePair<string, long> load in perLoad)
            {
                long target = (long)Math.Ceiling(load.Value * tuning.MunitionReserveLoads);
                if (target <= 0) continue;
                long have = ctx.GetNodeInventory(node.Id, load.Key);
                long gap = target - have;
                if (gap <= 0) continue;

                ctx.PostDemand(DemandEntry.ForNeed(factionTag, load.Key, node.Id, expiresUtc, gap, DemandClass.Fuel));
                string itemKind = DemandRegister.ItemKind(load.Key);
                DemandEntry prior;
                bool covered = itemRowsByNodeKind != null
                               && itemRowsByNodeKind.TryGetValue(node.Id + "|" + itemKind, out prior)
                               && prior.Quantity >= target;
                if (!covered)
                    ctx.PostDemand(new DemandEntry
                    {
                        FactionTag = factionTag,
                        Kind       = itemKind,
                        NodeId     = node.Id,
                        ExpiresUtc = expiresUtc,
                        Quantity   = target,
                        Class      = DemandClass.Fuel,
                    });
                posted++;
            }
            return posted;
        }

        /// <summary>Credits the munitions aboard <paramref name="hullsCredited"/> of the fleet's
        /// <see cref="PendingFleetAction.HullCount"/> hulls to <paramref name="node"/> — the share
        /// the landed hulls carry; the rest was lost with the hulls that did not come back. Empties
        /// the fleet's record so a second credit path reaching the same fleet returns nothing.
        /// Returns the magazines credited.</summary>
        public static long Credit(ref PendingFleetAction fleet, SpatialNode node, int hullsCredited,
                                  WorldModel world, IList<string> log)
        {
            if (!fleet.MunitionsArmed || fleet.Munitions == null || fleet.Munitions.Count == 0) return 0;
            int total = fleet.HullCount;
            long credited = 0, aboard = 0;
            if (node != null && world != null && hullsCredited > 0 && total > 0)
            {
                double share = hullsCredited >= total ? 1.0 : (double)hullsCredited / total;
                foreach (KeyValuePair<string, long> held in fleet.Munitions)
                {
                    if (held.Value <= 0) continue;
                    aboard += held.Value;
                    long back = share >= 1.0 ? held.Value : (long)Math.Floor(held.Value * share);
                    if (back <= 0) continue;
                    world.AddNodeInventory(node.Id, held.Key, back);
                    credited += back;
                }
            }
            else
            {
                foreach (KeyValuePair<string, long> held in fleet.Munitions)
                    if (held.Value > 0) aboard += held.Value;
            }

            RosterLog.Rounds(world, fleet, -credited);
            if (DebugTraces.Munitions && log != null && aboard > 0)
                log.Add("MUNITIONS_RETURNED " + (fleet.LogId ?? "?") + " " + (fleet.ActorTag ?? "?")
                        + " node=" + (node != null ? node.Id : "none")
                        + " hulls=" + hullsCredited.ToString(CultureInfo.InvariantCulture)
                        + "/" + total.ToString(CultureInfo.InvariantCulture)
                        + " returned=" + credited.ToString(CultureInfo.InvariantCulture)
                        + "/" + aboard.ToString(CultureInfo.InvariantCulture));

            fleet.Munitions.Clear();
            return credited;
        }

        /// <summary>True for a fleet armed from node stock that holds no magazine at all — it fires
        /// nothing. False for a fleet that was never armed, which fires its bands without limit.</summary>
        public static bool IsEmpty(PendingFleetAction fleet)
        {
            if (!fleet.MunitionsArmed || fleet.Munitions == null) return false;
            foreach (KeyValuePair<string, long> held in fleet.Munitions)
                if (held.Value > 0) return false;
            return true;
        }

        /// <summary>Sets a materialised fleet's munitions to what its grids were read to hold,
        /// never above what it had — a live hull cannot hand back rounds it was not given.
        /// A key the read did not find is spent. Returns the magazines the read accounted as
        /// spent.</summary>
        public static long ApplyObserved(ref PendingFleetAction fleet, IDictionary<string, long> observed,
                                         WorldModel world = null)
        {
            if (!fleet.MunitionsArmed || fleet.Munitions == null || fleet.Munitions.Count == 0) return 0;
            long spent = 0;
            var keys = new List<string>(fleet.Munitions.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                long had = fleet.Munitions[keys[i]];
                long seen = 0;
                if (observed != null) observed.TryGetValue(keys[i], out seen);
                long now = seen < 0 ? 0 : Math.Min(had, seen);
                spent += had - now;
                fleet.Munitions[keys[i]] = now;
                CreditSpent(world, fleet, keys[i], had - now);
            }
            return spent;
        }

        /// <summary>Books magazines a fleet fired as consumption at its home node — the node that
        /// supplied them and will be asked to again. Volume-weighted like every other consumption
        /// credit.</summary>
        internal static void CreditSpent(WorldModel world, PendingFleetAction fleet, string key, long spent)
        {
            if (world == null || spent <= 0 || string.IsNullOrEmpty(key)) return;
            string homeId = fleet.ReturnNodeId ?? fleet.OriginNodeId;
            if (string.IsNullOrEmpty(homeId)) return;
            double litres = world.ItemVolumes != null ? world.ItemVolumes.VolumeLitersPerUnit(key) : 0;
            world.AddPendingDemandHistoryCredit(homeId, key, litres > 0 ? spent * litres : spent);
        }
    }

    /// <summary>One side of a duel whose fleets fire only what they carry.
    ///
    /// <para>Each turn is <see cref="FactionTuning.CombatTurnFireSeconds"/> of sustained fire. A
    /// slot in range asks for its magazines for that span; when its fleet holds less of that
    /// magazine than every in-range slot sharing it asks for, each gets the same fraction and fires
    /// at that fraction of its Dps. What a side fires beyond its fleets — a station's own weapons,
    /// a fleet that was never armed — fires without limit.</para>
    ///
    /// <para>A turn need not fire every gun in full: <see cref="Fire(double,double)"/> fires a share
    /// of the volley and spends that share, and <see cref="ShareToFinish"/> is the share the duel
    /// asks for — what finishes the other side at the lowest damage roll, after the free fire.</para>
    ///
    /// <para>Nothing is written to a fleet until <see cref="Commit"/>, so the duel can run to its
    /// end on local counts.</para></summary>
    public sealed class DuelMunitions
    {
        private sealed class Member
        {
            public int Si;
            public int Fi;
            public double Scale;
            public List<MunitionSlot> Slots;
            public Dictionary<string, double> Remaining;
            public Dictionary<string, long> Start;
        }

        private readonly List<Member> _members = new List<Member>();
        private readonly List<WeaponBand> _unlimited = new List<WeaponBand>();
        private readonly double _fireSeconds;
        private readonly Dictionary<string, double> _needScratch = new Dictionary<string, double>(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _fractionScratch = new Dictionary<string, double>(StringComparer.Ordinal);

        private DuelMunitions(double fireSeconds)
        {
            _fireSeconds = fireSeconds;
        }

        /// <summary>The side made of <paramref name="fleets"/>, each fleet's never-armed bands
        /// taken from <paramref name="bandsOf"/>, plus <paramref name="unlimitedBands"/>.
        /// <paramref name="scale"/> multiplies every armed slot's Dps and consumption alike — a
        /// weakened fleet has fewer guns, not emptier ones.
        ///
        /// <para>Null when no fleet on the side is armed, or the mode is off: the caller then fights
        /// on its bands exactly as it did before munitions existed.</para></summary>
        public static DuelMunitions ForSide(IList<FactionState> states, IList<(int si, int fi)> fleets,
                                            Func<PendingFleetAction, List<WeaponBand>> bandsOf,
                                            List<WeaponBand> unlimitedBands, double scale,
                                            WorldModel world, FactionTuning tuning)
        {
            if (states == null || fleets == null || world == null || tuning == null) return null;
            if (tuning.MunitionDrawMode < MunitionDrawModes.Draw) return null;

            var side = new DuelMunitions(tuning.CombatTurnFireSeconds > 0 ? tuning.CombatTurnFireSeconds : 0);
            for (int i = 0; i < fleets.Count; i++)
            {
                PendingFleetAction fleet = states[fleets[i].si].PendingFleets[fleets[i].fi];
                if (!fleet.MunitionsArmed || fleet.Munitions == null)
                {
                    List<WeaponBand> own = bandsOf != null ? bandsOf(fleet) : fleet.WeaponBands;
                    if (own != null) side._unlimited.AddRange(own);
                    continue;
                }
                var member = new Member
                {
                    Si = fleets[i].si,
                    Fi = fleets[i].fi,
                    Scale = scale,
                    Slots = FleetMunitions.SlotsOf(world.PrefabCatalogue, FleetMunitions.Hulls(fleet)),
                    Remaining = new Dictionary<string, double>(StringComparer.Ordinal),
                    Start = new Dictionary<string, long>(StringComparer.Ordinal),
                };
                foreach (KeyValuePair<string, long> held in fleet.Munitions)
                {
                    member.Start[held.Key] = held.Value;
                    member.Remaining[held.Key] = held.Value;
                }
                side._members.Add(member);
                side._unlimited.AddRange(FleetMunitions.SelfSuppliedBands(world.PrefabCatalogue, FleetMunitions.Hulls(fleet), scale));
            }
            if (side._members.Count == 0) return null;
            if (unlimitedBands != null) side._unlimited.AddRange(unlimitedBands);
            return side;
        }

        /// <summary>The bands this side can fire from what its magazines hold now: every unlimited
        /// band, and each armed slot at the share of a turn's fire its magazine type still covers
        /// (every slot of that type firing, as at point blank). A slot whose magazines are spent is
        /// gone. Nothing is spent.</summary>
        public List<WeaponBand> LoadedBands()
        {
            var bands = new List<WeaponBand>(_unlimited);
            for (int m = 0; m < _members.Count; m++)
            {
                Member member = _members[m];
                _needScratch.Clear();
                for (int s = 0; s < member.Slots.Count; s++)
                {
                    MunitionSlot slot = member.Slots[s];
                    double need;
                    _needScratch.TryGetValue(slot.MagazineKey, out need);
                    _needScratch[slot.MagazineKey] = need + slot.MagazinesPerSecond * _fireSeconds * member.Scale;
                }
                for (int s = 0; s < member.Slots.Count; s++)
                {
                    MunitionSlot slot = member.Slots[s];
                    double have, need;
                    member.Remaining.TryGetValue(slot.MagazineKey, out have);
                    _needScratch.TryGetValue(slot.MagazineKey, out need);
                    double fraction = have <= 0 ? 0 : need <= 0 ? 1 : Math.Min(1.0, have / need);
                    if (fraction <= 0) continue;
                    bands.Add(new WeaponBand { Dps = (float)(slot.Dps * member.Scale * fraction), RangeM = (float)slot.RangeM });
                }
            }
            return bands;
        }

        /// <summary>The Dps this side lands in one turn fought at <paramref name="bracketM"/>, and
        /// the magazines that turn spends: every gun in range firing in full.</summary>
        public double Fire(double bracketM)
        {
            return Fire(bracketM, 1.0);
        }

        /// <summary>The Dps of this side's fire that spends no magazine at <paramref name="bracketM"/>:
        /// a station's own weapons, a fleet that was never armed, a weapon that makes its own
        /// ammunition. Nothing is spent.</summary>
        public double FreeDps(double bracketM)
        {
            return CombatStrength.InRangeDps(_unlimited, bracketM);
        }

        /// <summary>The Dps this side's armed slots in range of <paramref name="bracketM"/> would land
        /// firing in full from what they hold now. Nothing is spent.</summary>
        public double ArmedDps(double bracketM)
        {
            return FireArmed(bracketM, 1.0, false);
        }

        /// <summary>One turn at <paramref name="bracketM"/> with the armed slots firing
        /// <paramref name="share"/> (0..1) of the volley they could fire: every in-range slot at that
        /// share of what it would fire in full, spending the same share of the magazines a full
        /// volley would. Free fire (<see cref="FreeDps"/>) always fires in full. At a share of 1 this
        /// is <see cref="Fire(double)"/>.</summary>
        public double Fire(double bracketM, double share)
        {
            return FreeDps(bracketM) + FireArmed(bracketM, share, true);
        }

        /// <summary>The share of an armed volley that finishes a target of <paramref name="toKill"/>
        /// (its remaining capacity plus shield) this turn even at the lowest damage roll, after
        /// <paramref name="freeDps"/> of fire that costs no magazine has counted: 0 when free fire
        /// alone finishes it, 1 when the whole volley is needed or cannot guarantee it. Damage is
        /// <c>Dps × CombatBaseDamageFraction × jitter</c> with jitter no lower than
        /// <c>1 − CombatVariance</c>, so a share sized for that floor kills on every roll a full
        /// volley would have killed on, and the duel's outcome is the full volley's.</summary>
        public static double ShareToFinish(double freeDps, double armedDps, double toKill, FactionTuning tuning)
        {
            if (armedDps <= 0 || tuning == null) return 1.0;
            double variance = Math.Max(0, tuning.CombatVariance);
            if (variance >= 1.0 || tuning.CombatBaseDamageFraction <= 0) return 1.0;
            if (toKill <= 0) return 0.0;
            double needDps = toKill / (tuning.CombatBaseDamageFraction * (1.0 - variance)) * FinishMargin;
            double fromArmed = needDps - Math.Max(0, freeDps);
            if (fromArmed <= 0) return 0.0;
            double share = fromArmed / armedDps;
            return share >= 1.0 ? 1.0 : share;
        }

        /// <summary>Headroom on <see cref="ShareToFinish"/> against floating-point rounding: a target
        /// left at 1e-12 capacity is a target left alive.</summary>
        private const double FinishMargin = 1.000001;

        private double FireArmed(double bracketM, double share, bool spend)
        {
            if (share <= 0) return 0;
            if (share > 1) share = 1;
            double dps = 0;
            for (int m = 0; m < _members.Count; m++)
            {
                Member member = _members[m];
                _needScratch.Clear();
                _fractionScratch.Clear();
                for (int s = 0; s < member.Slots.Count; s++)
                {
                    MunitionSlot slot = member.Slots[s];
                    if (!InRange(slot, bracketM)) continue;
                    double need;
                    _needScratch.TryGetValue(slot.MagazineKey, out need);
                    _needScratch[slot.MagazineKey] = need + slot.MagazinesPerSecond * _fireSeconds * member.Scale;
                }
                foreach (KeyValuePair<string, double> need in _needScratch)
                {
                    double have;
                    member.Remaining.TryGetValue(need.Key, out have);
                    double fraction;
                    if (have <= 0) fraction = 0;
                    else if (need.Value <= 0) fraction = 1;
                    else fraction = Math.Min(1.0, have / need.Value);
                    _fractionScratch[need.Key] = fraction;
                    if (spend && need.Value > 0)
                        member.Remaining[need.Key] = Math.Max(0, have - need.Value * fraction * share);
                }
                for (int s = 0; s < member.Slots.Count; s++)
                {
                    MunitionSlot slot = member.Slots[s];
                    if (!InRange(slot, bracketM)) continue;
                    double fraction;
                    _fractionScratch.TryGetValue(slot.MagazineKey, out fraction);
                    dps += slot.Dps * member.Scale * fraction * share;
                }
            }
            return dps;
        }

        /// <summary>Writes each armed fleet's remaining magazines back — a magazine opened in the
        /// fight is spent — and credits what was spent to the fleet's home node's consumption
        /// history. Returns the magazines spent across the side.</summary>
        public long Commit(IList<FactionState> states, WorldModel world, IList<string> log)
        {
            long spentTotal = 0;
            for (int m = 0; m < _members.Count; m++)
            {
                Member member = _members[m];
                PendingFleetAction fleet = states[member.Si].PendingFleets[member.Fi];
                if (fleet.Munitions == null) continue;

                long spentFleet = 0;
                foreach (KeyValuePair<string, long> start in member.Start)
                {
                    double remaining;
                    member.Remaining.TryGetValue(start.Key, out remaining);
                    long left = (long)Math.Floor(remaining + 1e-6);
                    if (left > start.Value) left = start.Value;
                    long spent = start.Value - left;
                    fleet.Munitions[start.Key] = left;
                    if (spent <= 0) continue;
                    spentFleet += spent;
                    FleetMunitions.CreditSpent(world, fleet, start.Key, spent);
                }
                spentTotal += spentFleet;
                if (DebugTraces.Munitions && log != null)
                    log.Add("MUNITIONS_SPENT " + (fleet.LogId ?? "?") + " " + (fleet.ActorTag ?? "?")
                            + " spent=" + spentFleet.ToString(CultureInfo.InvariantCulture)
                            + " left=" + Sum(fleet.Munitions).ToString(CultureInfo.InvariantCulture));
            }
            return spentTotal;
        }

        private static bool InRange(MunitionSlot slot, double bracketM)
        {
            return bracketM <= 0 || slot.RangeM >= bracketM;
        }

        private static long Sum(Dictionary<string, long> munitions)
        {
            long total = 0;
            foreach (KeyValuePair<string, long> held in munitions) if (held.Value > 0) total += held.Value;
            return total;
        }
    }
}
