using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>What a player hunt's guardrails read about one ship (FAC-617 slice 4b,
    /// docs/fleet-doctrine-plan.md "4b Player ships"). The host gathers each fact from SE; every
    /// decision on them is <see cref="PlayerHuntGuard"/>'s.</summary>
    public struct PlayerPreyFacts
    {
        /// <summary>An SE respawn ship (guardrail 1).</summary>
        public bool Respawn;
        /// <summary>The pilot is aboard or within <see cref="FactionTuning.ObservationRadiusKm"/> of the
        /// ship (guardrail 2).</summary>
        public bool PilotNear;
        /// <summary>The ship is inside a safe zone (guardrail 3).</summary>
        public bool InSafeZone;
        /// <summary>SE rates the pilot Enemies of the hunter (guardrail 4: only an Enemies pilot is prey).</summary>
        public bool Enemies;
        /// <summary>Whether <see cref="FirstSeenUtc"/> is known; an unknown pilot is new (guardrail 5).</summary>
        public bool FirstSeenKnown;
        public DateTime FirstSeenUtc;
        /// <summary>The ship's cargo at the item price catalogue, credits (guardrail 6).</summary>
        public long CargoValue;

        /// <summary>The facts a sensed contact carries, with the first-seen time from
        /// <see cref="WorldModel.PlayerFirstSeen"/>.</summary>
        public static PlayerPreyFacts Of(PlayerContact c, WorldModel world)
        {
            var f = new PlayerPreyFacts
            {
                Respawn = c.Respawn,
                PilotNear = c.PilotNear,
                InSafeZone = c.InSafeZone,
                Enemies = c.Hostile,
                CargoValue = c.CargoValue,
            };
            DateTime? first = world != null && world.PlayerFirstSeen != null ? world.PlayerFirstSeen(c.Pilot) : null;
            if (first.HasValue) { f.FirstSeenKnown = true; f.FirstSeenUtc = first.Value; }
            return f;
        }
    }

    /// <summary>
    /// The seven guardrails of a player hunt (FAC-617 slice 4b). A ship is never prey when it is a
    /// respawn ship, its pilot is not aboard or near, it is in a safe zone, the pilot is not SE
    /// Enemies with the hunter, the pilot is within the new-player grace, its cargo is worth less
    /// than <see cref="FactionTuning.HuntPlayerMinCargo"/>, or any hunter hailed the pilot inside
    /// <see cref="FactionTuning.HuntPlayerCooldownHours"/>. Checked at selection, at the hail and
    /// before firing; the first three also on every tracking step, because they are what keeps a
    /// parked or protected ship from being shot.
    /// </summary>
    public static class PlayerHuntGuard
    {
        public const string Respawn = "respawn";
        public const string Absent = "absent";
        public const string SafeZone = "safezone";
        public const string Standing = "standing";
        public const string Grace = "grace";
        public const string Cargo = "cargo";
        public const string Cooldown = "cooldown";

        /// <summary>The first guardrail <paramref name="f"/> fails, in the design's order, or null when
        /// the ship may be hunted. <paramref name="checkCooldown"/> is false before firing: the hail
        /// that is being answered stamped the cooldown itself.</summary>
        public static string Refusal(PlayerPreyFacts f, IList<FactionState> states, long pilot, DateTime nowUtc,
                                     FactionTuning t, bool checkCooldown)
        {
            string continuous = Continuous(f);
            if (continuous != null) return continuous;
            if (!f.Enemies) return Standing;
            if (InGrace(f, nowUtc, t)) return Grace;
            if (t != null && f.CargoValue < t.HuntPlayerMinCargo) return Cargo;
            if (checkCooldown && InCooldown(states, pilot, nowUtc, t)) return Cooldown;
            return null;
        }

        /// <summary>The guardrails a tracking step re-reads every pass: respawn ship, pilot absent, safe
        /// zone. Null when all three pass.</summary>
        public static string Continuous(PlayerPreyFacts f)
        {
            if (f.Respawn) return Respawn;
            if (!f.PilotNear) return Absent;
            if (f.InSafeZone) return SafeZone;
            return null;
        }

        /// <summary>Whether the pilot is inside the new-player grace: first seen less than
        /// <see cref="FactionTuning.HuntPlayerGraceHours"/> ago, or never seen at all.</summary>
        public static bool InGrace(PlayerPreyFacts f, DateTime nowUtc, FactionTuning t)
        {
            if (t == null || t.HuntPlayerGraceHours <= 0) return false;
            if (!f.FirstSeenKnown) return true;
            return (nowUtc - f.FirstSeenUtc).TotalHours < t.HuntPlayerGraceHours;
        }

        /// <summary>The last time any faction's hunters hailed <paramref name="pilot"/>, or null.</summary>
        public static DateTime? LastHailed(IList<FactionState> states, long pilot)
        {
            if (states == null || pilot == 0) return null;
            DateTime? last = null;
            for (int i = 0; i < states.Count; i++)
            {
                DateTime at;
                if (states[i] != null && states[i].HuntPilotStamps.TryGetValue(pilot, out at)
                    && (!last.HasValue || at > last.Value)) last = at;
            }
            return last;
        }

        /// <summary>Whether any hunter hailed <paramref name="pilot"/> inside
        /// <see cref="FactionTuning.HuntPlayerCooldownHours"/>.</summary>
        public static bool InCooldown(IList<FactionState> states, long pilot, DateTime nowUtc, FactionTuning t)
        {
            if (t == null || t.HuntPlayerCooldownHours <= 0) return false;
            DateTime? last = LastHailed(states, pilot);
            return last.HasValue && (nowUtc - last.Value).TotalHours < t.HuntPlayerCooldownHours;
        }

        /// <summary>Stamps a hail of <paramref name="pilot"/> on the hailing faction, dropping its stamps
        /// whose cooldown has lapsed so the persisted map stays small.</summary>
        public static void StampHail(FactionState hunter, long pilot, DateTime nowUtc, FactionTuning t)
        {
            if (hunter == null || pilot == 0) return;
            if (hunter.HuntPilotStamps.Count > 0 && t != null)
            {
                List<long> stale = null;
                foreach (KeyValuePair<long, DateTime> kv in hunter.HuntPilotStamps)
                    if ((nowUtc - kv.Value).TotalHours >= t.HuntPlayerCooldownHours)
                        (stale ?? (stale = new List<long>())).Add(kv.Key);
                if (stale != null) foreach (long k in stale) hunter.HuntPilotStamps.Remove(k);
            }
            hunter.HuntPilotStamps[pilot] = nowUtc;
        }

        /// <summary>The first-seen time a known player carries after load: the stored one, or, for an
        /// entry written before the field existed, <paramref name="bootUtc"/> (the deploy), so every
        /// already-known player starts a fresh grace rather than none.</summary>
        public static DateTime SeedFirstSeen(DateTime storedUtc, DateTime bootUtc)
        {
            return storedUtc == default(DateTime) ? bootUtc : storedUtc;
        }
    }

    /// <summary>One stack of items in a cargo container, as the host reads it.</summary>
    public struct CargoStack
    {
        /// <summary>SE type id, e.g. <c>MyObjectBuilder_Ingot</c>.</summary>
        public string TypeId;
        public string SubtypeId;
        /// <summary>Inventory units (SE's amount), floored.</summary>
        public long Units;
    }

    /// <summary>A player ship's cargo value for a hunt (FAC-617 slice 4b): its cargo containers'
    /// contents at the item price catalogue, with ammunition, reactor fuel, tools and bottles left out
    /// -- what a ship carries to work, not what it carries to sell.</summary>
    public static class PlayerCargo
    {
        /// <summary>Whether a stack is left out of the value: ammunition, hand tools and weapons, gas
        /// bottles, and uranium ingots (reactor fuel).</summary>
        public static bool Excluded(string typeId, string subtypeId)
        {
            if (string.IsNullOrEmpty(typeId)) return false;
            if (typeId.EndsWith("_AmmoMagazine", StringComparison.OrdinalIgnoreCase)) return true;
            if (typeId.EndsWith("_PhysicalGunObject", StringComparison.OrdinalIgnoreCase)) return true;
            if (typeId.EndsWith("_OxygenContainerObject", StringComparison.OrdinalIgnoreCase)) return true;
            if (typeId.EndsWith("_GasContainerObject", StringComparison.OrdinalIgnoreCase)) return true;
            if (typeId.EndsWith("_Ingot", StringComparison.OrdinalIgnoreCase)
                && string.Equals(subtypeId, "Uranium", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The stacks' worth, credits: each priced by its inventory key through
        /// <paramref name="prices"/> (<see cref="ItemCredits.For"/>); an unpriced item adds nothing.</summary>
        public static long Value(IList<CargoStack> stacks, IItemPriceCatalogue prices)
        {
            if (stacks == null || prices == null) return 0;
            long value = 0;
            for (int i = 0; i < stacks.Count; i++)
            {
                CargoStack s = stacks[i];
                if (s.Units <= 0 || Excluded(s.TypeId, s.SubtypeId)) continue;
                string key = InventoryKeyMapper.FromTypeIdAndSubtype(s.TypeId, s.SubtypeId);
                if (key == null) continue;
                long unit = prices.BasePrice(key);
                if (unit <= 0) continue;
                value += ItemCredits.For(key, s.Units, unit);
            }
            return value;
        }
    }

    /// <summary>What the host saw of a player hunt's prey and hunter on one tracking pass.</summary>
    public struct PlayerPreySighting
    {
        /// <summary>The prey ship still exists and its position is known.</summary>
        public bool Found;
        public Vec3 PosKm;
        public PlayerPreyFacts Facts;
        /// <summary>Where the hunter is: its lead grid when materialised, its abstract position otherwise.</summary>
        public Vec3 HunterPosKm;
        public bool HunterMaterialised;
        /// <summary>The pilot hit one of the hunter's hulls since the last pass.</summary>
        public bool PilotFired;
    }

    /// <summary>What a tracking step did, for the host to act on.</summary>
    public enum PlayerHuntOutcome
    {
        None,
        /// <summary>The unmaterialised hunter was re-aimed at the ship.</summary>
        Retargeted,
        /// <summary>The lead hails the pilot: the host sends <see cref="PlayerHunts.HailText"/>.</summary>
        Hailed,
        /// <summary>The offer was refused, voided or ran out: the host releases the turrets and charges
        /// the reputation.</summary>
        Refused,
        /// <summary>The hunt ended without a fight or before one: lost, or refused by a guardrail.</summary>
        Lost,
        /// <summary>The fight ran its course and the hunters went home.</summary>
        Ended,
    }

    /// <summary>
    /// A hunter's pursuit of a player ship (FAC-617 slice 4b, docs/fleet-doctrine-plan.md): tracking,
    /// the pay-for-passage hail, the answer, the fight and its record. The host gathers what SE knows
    /// on its 5 s pilot pass (<see cref="PlayerPreySighting"/>), calls <see cref="Step"/>, and executes
    /// what the outcome asks: the chat line, the turrets, the reputation, the wallet. Every decision
    /// is here.
    ///
    /// <para><b>Phases.</b> Tracking (no hail yet): the unmaterialised hunter is re-aimed by the
    /// position form of the retarget (<see cref="PendingFleetResolver.RetargetHunt"/>); one that does
    /// not close for <see cref="FactionTuning.HuntPlayerOutrunSeconds"/> was outrun. Within
    /// <see cref="FactionTuning.HuntPlayerHailKm"/> the lead hails, once the guardrails pass and no other
    /// hunter's offer to the pilot is open. Offered: the pilot has
    /// <see cref="FactionTuning.HuntTollWindowSeconds"/> to answer; a yes the wallet covers is
    /// <see cref="Pay"/>; a no, a yes it does not cover, silence, or the pilot firing first starts the
    /// fight once the guardrails pass again. Fighting: the hunters fight for
    /// <see cref="FactionTuning.InterceptWindowSeconds"/>, then go home.</para>
    /// </summary>
    public static class PlayerHunts
    {
        public const string LostGone = "gone";
        public const string LostOutran = "outran";
        public const string LostRestart = "restart";
        /// <summary>The hunter's hold ran out with no tracking step to keep it: the host stopped
        /// sighting the prey.</summary>
        public const string LostMissed = "missed";

        public const string RefusedNo = "no";
        public const string RefusedTimeout = "timeout";
        public const string RefusedNoMoney = "nomoney";
        public const string RefusedFired = "fired";

        /// <summary>The <see cref="PendingFleetAction.RetreatReason"/> of a hunter whose fight is over.</summary>
        public const string FoughtRetreat = "fought";

        /// <summary>Reputation a refused toll costs the pilot with the hunter, SE units: one
        /// trespass linger step (<see cref="TrespassLadder.LingerStepReputation"/>), charged through the
        /// same call.</summary>
        public const int RefusalReputation = TrespassLadder.LingerStepReputation;

        private const string PreyPrefix = "player:";

        /// <summary>The name a toll offer goes by among a pilot's open offers, so a reply can pick it
        /// when a claim or conquer offer is open too (<c>yes T1</c>). One toll offer per pilot at a time.</summary>
        public const string OfferReplyId = "T1";

        /// <summary>The <see cref="PendingFleetAction.HuntPreyFleetId"/> a player hunt carries.</summary>
        public static string PreyId(long pilot)
        {
            return PreyPrefix + pilot.ToString(CultureInfo.InvariantCulture);
        }

        public static bool IsPlayerHunt(PendingFleetAction f)
        {
            return f.HuntPreyIdentityId != 0;
        }

        /// <summary>The hail was made and is not yet answered by a fight or a payment.</summary>
        public static bool OfferOpen(PendingFleetAction f)
        {
            return IsPlayerHunt(f) && f.HuntOfferUtc != default(DateTime) && !f.HuntFighting;
        }

        /// <summary>Whether a player hunter's turrets are held: always, except while its fight runs.
        /// Held from dispatch until the offer is refused, and again once the hunt is over by any end
        /// (paid, lost, refused by a guardrail, fought out): vanilla turrets fire on any Enemies grid in
        /// range, so a hunter going home past the ship it let go must be told not to.</summary>
        public static bool HoldsFire(PendingFleetAction f)
        {
            return IsPlayerHunt(f) && !(f.HuntFighting && HuntPolicy.IsLiveHunt(f));
        }

        /// <summary>Whether a live hunt of any faction is after <paramref name="pilot"/>: one hunter per pilot.</summary>
        public static bool Claimed(IList<FactionState> states, long pilot)
        {
            if (states == null || pilot == 0) return false;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = s.PendingFleets[fi];
                    if (f.HuntPreyIdentityId == pilot && HuntPolicy.IsLiveHunt(f)) return true;
                }
            }
            return false;
        }

        /// <summary>Every pilot a live hunt has hailed or is fighting, with the hunter's tag; null when
        /// there is none. A hunt still on its way has not touched its prey and is not listed.</summary>
        public static List<KeyValuePair<long, string>> Engaged(IList<FactionState> states)
        {
            List<KeyValuePair<long, string>> list = null;
            if (states == null) return null;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = s.PendingFleets[fi];
                    if (!IsPlayerHunt(f) || !HuntPolicy.IsLiveHunt(f) || !(OfferOpen(f) || f.HuntFighting)) continue;
                    if (list == null) list = new List<KeyValuePair<long, string>>();
                    list.Add(new KeyValuePair<long, string>(f.HuntPreyIdentityId, s.Tag));
                }
            }
            return list;
        }

        /// <summary>The live hunt holding an open offer to <paramref name="pilot"/>; false when none.
        /// One hail per pilot at a time, whichever faction.</summary>
        public static bool FindOpenOffer(IList<FactionState> states, long pilot, out int si, out int fi)
        {
            si = -1; fi = -1;
            if (states == null || pilot == 0) return false;
            for (int s = 0; s < states.Count; s++)
            {
                if (states[s] == null) continue;
                List<PendingFleetAction> fleets = states[s].PendingFleets;
                for (int f = 0; f < fleets.Count; f++)
                    if (fleets[f].HuntPreyIdentityId == pilot && HuntPolicy.IsLiveHunt(fleets[f]) && OfferOpen(fleets[f]))
                    {
                        si = s; fi = f;
                        return true;
                    }
            }
            return false;
        }

        /// <summary>The hail: <c>heave to. Pay 1,240,000 credits for passage, or we take it.</c> The
        /// host sends it from the hunter's name.</summary>
        public static string HailText(long toll, FactionTuning t)
        {
            var inv = CultureInfo.InvariantCulture;
            double window = t != null ? t.HuntTollWindowSeconds : 60;
            return "Heave to. Pay " + toll.ToString("#,0", inv) + " credits for passage, or we take it. Answer yes or no within "
                   + window.ToString("0", inv) + " s.";
        }

        /// <summary>
        /// One tracking pass of the player hunt at <paramref name="si"/>/<paramref name="fi"/>. Does
        /// nothing for a fleet that is not a live player hunt. See the class summary for the phases.
        /// </summary>
        public static PlayerHuntOutcome Step(IList<FactionState> states, int si, int fi, PlayerPreySighting s,
                                             WorldModel world, FactionTuning t, IList<string> log)
        {
            if (states == null || world == null || t == null || si < 0 || si >= states.Count) return PlayerHuntOutcome.None;
            FactionState st = states[si];
            if (st == null || fi < 0 || fi >= st.PendingFleets.Count) return PlayerHuntOutcome.None;
            PendingFleetAction h = st.PendingFleets[fi];
            if (!IsPlayerHunt(h) || !HuntPolicy.IsLiveHunt(h)) return PlayerHuntOutcome.None;
            DateTime now = world.UtcNow;
            long pilot = h.HuntPreyIdentityId;

            if (!s.Found) return Lose(st, fi, LostGone, world, t, log);
            h.HuntPreyLastPosKm = s.PosKm;
            st.PendingFleets[fi] = h;

            string guard = PlayerHuntGuard.Continuous(s.Facts);
            if (guard != null) return RefuseHunt(st, fi, guard, "track", world, t, log);

            if (h.HuntFighting)
            {
                if (now >= h.HuntFightUntilUtc) return EndFight(st, fi, world, t, log);
                KeepHold(st, fi, h.HuntFightUntilUtc.AddSeconds(KeepAliveSeconds(t)));
                return Follow(st, fi, s, world, t, log);
            }

            if (OfferOpen(h))
            {
                string why = h.HuntRefusal;
                if (why == null && s.PilotFired) why = RefusedFired;
                if (why == null && now >= h.HuntOfferUntilUtc) why = RefusedTimeout;
                if (why == null)
                {
                    KeepHold(st, fi, h.HuntOfferUntilUtc.AddSeconds(KeepAliveSeconds(t)));
                    return PlayerHuntOutcome.None;
                }
                guard = PlayerHuntGuard.Refusal(s.Facts, states, pilot, now, t, false);
                if (guard != null) return RefuseHunt(st, fi, guard, "fire", world, t, log);
                return Fire(st, fi, why, world, t, log);
            }

            // Tracking: hail once close enough, else keep after the ship.
            if (s.HunterPosKm.DistanceTo(s.PosKm) <= Math.Max(0, t.HuntPlayerHailKm))
            {
                int osi, ofi;
                if (FindOpenOffer(states, pilot, out osi, out ofi))
                {
                    KeepHold(st, fi, now.AddSeconds(KeepAliveSeconds(t)));
                    return PlayerHuntOutcome.None;
                }
                guard = PlayerHuntGuard.Refusal(s.Facts, states, pilot, now, t, true);
                if (guard != null) return RefuseHunt(st, fi, guard, "hail", world, t, log);
                return Hail(st, fi, s.Facts.CargoValue, world, t, log);
            }
            return Follow(st, fi, s, world, t, log);
        }

        /// <summary>A pilot's yes the wallet covered: the host has debited it. The toll is booked to
        /// the hunter's treasury through the ledger (<see cref="MoneyCause.Toll"/>, so the wallet mirror
        /// pushes the new balance rather than reverting it), the hunter files a won fight and goes
        /// home (<c>HUNT_TOLL_PAID</c>). False when no open offer is there.</summary>
        public static bool Pay(IList<FactionState> states, int si, int fi, WorldModel world, FactionTuning t,
                               IList<string> log)
        {
            if (states == null || world == null || t == null || si < 0 || si >= states.Count) return false;
            FactionState st = states[si];
            if (st == null || fi < 0 || fi >= st.PendingFleets.Count) return false;
            PendingFleetAction h = st.PendingFleets[fi];
            if (!OfferOpen(h) || !HuntPolicy.IsLiveHunt(h)) return false;
            long toll = Math.Max(0, h.HuntTollAsked);
            world.Earn(st.Tag, toll, MoneyCause.Toll, null, h.HuntPreyTag);
            FileFight(st, h, world, t, true);
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_TOLL_PAID " + st.Tag + " prey=" + h.HuntPreyFleetId
                        + " payer=" + h.HuntPreyIdentityId.ToString(inv)
                        + " amount=" + toll.ToString(inv)
                        + " dealt=" + h.FightDamageDealt.ToString("0", inv)
                        + " hunter=" + h.LogId);
            PendingFleetResolver.BreakOffAttack(st, fi, world, t, PendingFleetResolver.HuntTollRetreat, log);
            return true;
        }

        /// <summary>The pilot said no, or said yes without the money (<see cref="RefusedNo"/>,
        /// <see cref="RefusedNoMoney"/>): recorded for the next tracking step, which checks the
        /// guardrails once more before the turrets are released. False when no open offer is there.</summary>
        public static bool Refuse(IList<FactionState> states, int si, int fi, string why)
        {
            if (states == null || si < 0 || si >= states.Count || states[si] == null) return false;
            FactionState st = states[si];
            if (fi < 0 || fi >= st.PendingFleets.Count) return false;
            PendingFleetAction h = st.PendingFleets[fi];
            if (!OfferOpen(h) || h.HuntRefusal != null) return false;
            h.HuntRefusal = why ?? RefusedNo;
            st.PendingFleets[fi] = h;
            return true;
        }

        /// <summary>After a restart: every player hunt with an offer open breaks off
        /// (<c>HUNT_LOST reason=restart</c>) rather than fight a pilot whose hail it cannot answer. A
        /// hunt still tracking, or already fighting, carries on. Returns how many broke off.</summary>
        public static int AfterRestart(IList<FactionState> states, WorldModel world, FactionTuning t, IList<string> log)
        {
            if (states == null || world == null || t == null) return 0;
            int n = 0;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState st = states[si];
                if (st == null) continue;
                for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                {
                    PendingFleetAction h = st.PendingFleets[fi];
                    if (!HuntPolicy.IsLiveHunt(h) || !OfferOpen(h)) continue;
                    Lose(st, fi, LostRestart, world, t, log);
                    n++;
                }
            }
            return n;
        }

        /// <summary>A player hunter whose hold ran out with no tracking step to keep it alive: the fight
        /// it was in is over (<c>HUNT_ENDED</c>), otherwise the hunt is lost (<c>HUNT_LOST
        /// reason=missed</c>). Called by the resolver before the hold's end advances the fleet.</summary>
        internal static void Expire(FactionState st, int fi, WorldModel world, FactionTuning t, IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            if (h.HuntFighting) EndFight(st, fi, world, t, log);
            else Lose(st, fi, LostMissed, world, t, log);
        }

        // ---- transitions ---------------------------------------------------------------------------

        private static PlayerHuntOutcome Hail(FactionState st, int fi, long cargoValue, WorldModel world,
                                              FactionTuning t, IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            DateTime now = world.UtcNow;
            long toll = HuntToll.Toll(cargoValue, t);
            h.HuntOfferUtc = now;
            h.HuntOfferUntilUtc = now.AddSeconds(Math.Max(0, t.HuntTollWindowSeconds));
            h.HuntTollAsked = toll;
            h.HuntRefusal = null;
            st.PendingFleets[fi] = h;
            KeepHold(st, fi, h.HuntOfferUntilUtc.AddSeconds(KeepAliveSeconds(t)));
            PlayerHuntGuard.StampHail(st, h.HuntPreyIdentityId, now, t);
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_TOLL_OFFERED " + st.Tag + " prey=" + h.HuntPreyFleetId
                        + " grid=" + h.HuntPreyGridId.ToString(inv)
                        + " amount=" + toll.ToString(inv)
                        + " value=" + cargoValue.ToString(inv)
                        + " windowS=" + Math.Max(0, t.HuntTollWindowSeconds).ToString("0", inv)
                        + " hunter=" + h.LogId);
            return PlayerHuntOutcome.Hailed;
        }

        private static PlayerHuntOutcome Fire(FactionState st, int fi, string why, WorldModel world, FactionTuning t,
                                              IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            DateTime now = world.UtcNow;
            h.HuntFighting = true;
            h.HuntFightUntilUtc = now.AddSeconds(Math.Max(0, t.InterceptWindowSeconds));
            h.HuntRefusal = null;
            h.HuntFireReason = why;
            st.PendingFleets[fi] = h;
            KeepHold(st, fi, h.HuntFightUntilUtc.AddSeconds(KeepAliveSeconds(t)));
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_TOLL_REFUSED " + st.Tag + " prey=" + h.HuntPreyFleetId
                        + " grid=" + h.HuntPreyGridId.ToString(inv)
                        + " amount=" + h.HuntTollAsked.ToString(inv)
                        + " reason=" + why
                        + " fightS=" + Math.Max(0, t.InterceptWindowSeconds).ToString("0", inv)
                        + " hunter=" + h.LogId);
            return PlayerHuntOutcome.Refused;
        }

        private static PlayerHuntOutcome EndFight(FactionState st, int fi, WorldModel world, FactionTuning t,
                                                  IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            FileFight(st, h, world, t, h.FightDamageDealt > 0);
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_ENDED " + st.Tag + " prey=" + h.HuntPreyFleetId
                        + " grid=" + h.HuntPreyGridId.ToString(inv)
                        + " dealt=" + h.FightDamageDealt.ToString("0", inv)
                        + " hunter=" + h.LogId);
            PendingFleetResolver.BreakOffAttack(st, fi, world, t, FoughtRetreat, log);
            return PlayerHuntOutcome.Ended;
        }

        /// <summary><c>HUNT_LOST</c> for a reason that is not a guardrail (gone, outran, restart,
        /// missed); a hunt that was fighting files its fight.</summary>
        private static PlayerHuntOutcome Lose(FactionState st, int fi, string reason, WorldModel world, FactionTuning t,
                                              IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            if (h.HuntFighting) FileFight(st, h, world, t, h.FightDamageDealt > 0);
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_LOST " + st.Tag + " prey=" + h.HuntPreyFleetId
                        + " owner=" + (h.HuntPreyTag ?? "-")
                        + " reason=" + reason
                        + " dealt=" + h.FightDamageDealt.ToString("0", inv)
                        + " hunter=" + h.LogId);
            PendingFleetResolver.BreakOffAttack(st, fi, world, t, reason, log);
            return PlayerHuntOutcome.Lost;
        }

        /// <summary><c>HUNT_REFUSED</c> naming the guardrail that ended the hunt, and the stage it was
        /// checked at (<c>track</c>, <c>hail</c>, <c>fire</c>); the hunter goes home unfired.</summary>
        private static PlayerHuntOutcome RefuseHunt(FactionState st, int fi, string guardrail, string stage,
                                                    WorldModel world, FactionTuning t, IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            if (h.HuntFighting) FileFight(st, h, world, t, h.FightDamageDealt > 0);
            var inv = CultureInfo.InvariantCulture;
            if (log != null)
                log.Add("HUNT_REFUSED " + st.Tag + " reason=" + guardrail
                        + " prey=" + h.HuntPreyFleetId
                        + " grid=" + h.HuntPreyGridId.ToString(inv)
                        + " stage=" + stage
                        + " dealt=" + h.FightDamageDealt.ToString("0", inv)
                        + " hunter=" + h.LogId);
            PendingFleetResolver.BreakOffAttack(st, fi, world, t, guardrail, log);
            return PlayerHuntOutcome.Lost;
        }

        /// <summary>Keeps after the ship. Materialised, the grids pursue and the hold is kept open.
        /// Unmaterialised, the closest approach is tracked (outrun after
        /// <see cref="FactionTuning.HuntPlayerOutrunSeconds"/> without closing) and the hunter is re-aimed
        /// once the ship is <see cref="FactionTuning.HuntPlayerRetargetKm"/> from where it is flying.</summary>
        private static PlayerHuntOutcome Follow(FactionState st, int fi, PlayerPreySighting s, WorldModel world,
                                                FactionTuning t, IList<string> log)
        {
            DateTime now = world.UtcNow;
            PendingFleetAction h = st.PendingFleets[fi];
            if (s.HunterMaterialised)
            {
                KeepHold(st, fi, now.AddSeconds(KeepAliveSeconds(t)));
                return PlayerHuntOutcome.None;
            }

            double gap = s.HunterPosKm.DistanceTo(s.PosKm);
            if (h.HuntGapUtc == default(DateTime) || gap < h.HuntGapKm - 1e-3)
            {
                h.HuntGapKm = gap;
                h.HuntGapUtc = now;
                st.PendingFleets[fi] = h;
            }
            else if (t.HuntPlayerOutrunSeconds > 0 && (now - h.HuntGapUtc).TotalSeconds > t.HuntPlayerOutrunSeconds)
                return Lose(st, fi, LostOutran, world, t, log);

            Vec3 meet;
            bool aimed = HuntPlanner.TryMeetPoint(h, out meet);
            if (aimed && meet.DistanceTo(s.PosKm) <= Math.Max(0, t.HuntPlayerRetargetKm))
            {
                KeepHold(st, fi, now.AddSeconds(KeepAliveSeconds(t)));
                return PlayerHuntOutcome.None;
            }
            // Hold at the new point no longer than the margin; the next step keeps it open while the
            // ship is still there to be hailed.
            return PendingFleetResolver.RetargetHunt(st, fi, s.PosKm, default(DateTime), world, t, log)
                ? PlayerHuntOutcome.Retargeted : PlayerHuntOutcome.None;
        }

        /// <summary>Keeps a hunter on its hold at least until <paramref name="untilUtc"/>. A hunter still
        /// flying to the point is left alone: its hold starts when it gets there.</summary>
        private static void KeepHold(FactionState st, int fi, DateTime untilUtc)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            if (h.CurrentStopKind != FleetStopKind.Intercept || h.EstimatedArrivalUtc >= untilUtc) return;
            h.EstimatedArrivalUtc = untilUtc;
            st.PendingFleets[fi] = h;
        }

        /// <summary>How far past the next expected step a hold is kept open: the arrival margin, never
        /// under three 5 s passes.</summary>
        private static double KeepAliveSeconds(FactionTuning t)
        {
            return Math.Max(15.0, t.HuntArrivalMarginSeconds);
        }

        /// <summary>The hunter's copy of a player hunt's fight, under <c>hunt:player:&lt;id&gt;</c> and the
        /// campaign it was flown for. Won when the toll was paid or the hunters' guns did damage
        /// (<see cref="PendingFleetAction.FightDamageDealt"/>, the damage hook's per-attacker count).</summary>
        private static void FileFight(FactionState st, PendingFleetAction h, WorldModel world, FactionTuning t, bool won)
        {
            FightLedger.Append(st, new FightRecord
            {
                Utc = world.UtcNow,
                Kind = h.Kind,
                Attacking = true,
                OpponentTag = h.HuntPreyTag,
                NodeId = null,
                RegionKey = PendingFleetResolver.HuntRegionKey(h.HuntPreyFleetId),
                FocusId = h.HuntFocusId,
                AttackerDps = h.WeaponBands != null ? (long)ShipPool.TotalDps(h.WeaponBands) : 0,
                DefenderDps = 0,
                AttackerRatio = won ? 1.0 : 0.0,
                AttackerHullsLost = 0,
            }, t.FightHistoryCap);
        }
    }
}
