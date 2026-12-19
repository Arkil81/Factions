using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>Guards an NPC met while they defended the faction it attacked — the owner's own or a pact
    /// partner's — the hulls it saw, by prefab. Filed per meeting (<see cref="Meeting"/>, the attacker's fleet) and
    /// responding faction (<see cref="Partner"/>, the defended faction itself for its own Guards). An entry with no
    /// hulls records an attack on the defended faction's ground that no Guard met: a response of nothing, which is
    /// knowledge, unlike an absence of entries.</summary>
    public struct PartnerGuardSighting
    {
        public DateTime Utc;
        /// <summary>The attacker's fleet that met them: one meeting, however many duel steps it took.</summary>
        public string Meeting;
        /// <summary>The faction whose Guards these were: <see cref="Defended"/> itself, or a pact partner of it.</summary>
        public string Partner;
        /// <summary>The faction whose ground they defended.</summary>
        public string Defended;
        /// <summary>Prefab ids, one per hull met.</summary>
        public List<string> Hulls;
        public float Dps;
        /// <summary>The attacking fleet's DPS at the meeting: what the response answered. 0 when not recorded.</summary>
        public float Against;
        /// <summary>The attack came through this meeting with more than half its strength: what met it could not stop it.</summary>
        public bool Prevailed;
    }

    /// <summary>
    /// An NPC prices the Guards a target's pact partners will send, from what it has met itself (operator,
    /// 2026-12-17: <i>"count allies' guards if seen defending in the last 3 days"</i>). Every FCTM raid on SPRT
    /// from 12-16 met an IGSL, ISBT or STCG Guard the sizing had not priced.
    ///
    /// <para><b>What it knows.</b> Only its own meetings: at a Guard meeting (<c>ResolvePatrolVsRaid</c>,
    /// <c>ResolveTripleEncounter</c>) an NPC attacker files, for each defending fleet's faction that is not the
    /// defended faction and is in a pact with it, the hulls it met (<see cref="FactionState.PartnerGuards"/>). A
    /// partner it never met is not counted however public the pact; another attacker learns nothing from it.</para>
    ///
    /// <para><b>What it prices.</b> <see cref="ExpectedResponse"/>: of the meetings inside
    /// <see cref="FactionTuning.PartnerGuardMemoryHours"/> where partners defended the target's owner, the one
    /// whose partners, still in a pact with the owner, brought the most DPS; those hulls, added to the owner's
    /// own projected response. The strongest single meeting and not a sum over partners, because partners answer
    /// together and sized to the threat (<c>GuardMaxConvoysPerThreat</c>): what came at once is the best evidence
    /// of what comes at once. A partner already standing on the target is priced by the census instead.</para>
    ///
    /// <para><b>The owner's own response, too (FAC-696).</b> The owner's Guards are filed the same way, and an attack
    /// that met none files an empty response, so the raid gate prices the owner's response from what this NPC and
    /// its pact partners have met (<see cref="ExpectedResponse"/>), never from the owner's parked ships. When
    /// nobody it may ask has met the owner inside the window, the response is unknown and the NPC scouts first
    /// (<c>FleetManager</c>'s probe) instead of raiding blind.</para>
    ///
    /// <para>Kept on the attacker's state, persisted, omitted when empty, dropped as it ages out.</para>
    /// <para>Provenance: FAC-694, FAC-696.</para>
    /// </summary>
    /// <summary>A raid gate's belief about a target owner's Guard response (<see cref="PartnerGuardMemory.Estimate"/>).</summary>
    public sealed class ResponseEstimate
    {
        /// <summary>False: nothing met, nothing sensed; the response is unknown, which is not none.</summary>
        public bool Known;
        /// <summary><c>own</c>, <c>ally:&lt;tag&gt;</c> (a pact partner's meeting), <c>sensed</c>, or <c>none</c>.</summary>
        public string Source = "none";
        /// <summary>When the meeting priced happened, or the oldest reading behind a sensed estimate.</summary>
        public DateTime Utc;
        /// <summary>The strongest single meeting's hulls, and their DPS.</summary>
        public readonly List<string> Hulls = new List<string>();
        public double MetDps;
        /// <summary>The largest response met per DPS of a raid the owner answered in full (with at least as much as came).</summary>
        public double Ratio;
        /// <summary>The owner's parked strength within response range as sensed: a floor on its answer.</summary>
        public double SensedDps;
        /// <summary>When the newest sensed reading behind <see cref="SensedDps"/> was taken.</summary>
        public DateTime SensedUtc;
        /// <summary>The owner's and its partners' Guards standing on the target or on their way to it. The census
        /// prices their real hulls, so the expected response is what comes on top of them.</summary>
        public double StandingDps;
        /// <summary>The newest look the attacker or a partner has had at the owner's strength: a meeting, a sensed
        /// reading of a node in response range, or of the target itself. <c>default</c> when none.</summary>
        public DateTime LookUtc;
        /// <summary>The factor on the strongest answer met or sensed that bounds what the owner is expected to field
        /// when nothing it held back from bounds it: <see cref="FactionTuning.RaidResponseMargin"/> plus
        /// <see cref="FactionTuning.RaidResponseMarginPerDay"/> per day of that answer's age. An owner that answered in
        /// kind showed at least that much, never at most.</summary>
        public double Margin = 1.0;
        /// <summary>Every node the attacker believes the owner holds within response range had a fresh reading.</summary>
        public bool SensedComplete;
        /// <summary>A pact partner's Guards are in the meeting priced.</summary>
        public bool PartnersCounted;
        private List<WeaponBand> _metBands;
        private double _metBandsDps;

        /// <summary>A raid size the owner was seen holding back from, in at least
        /// <see cref="FactionTuning.RaidHeldBackMeetings"/> separate meetings (with less than came, or nothing, while
        /// the raid prevailed): 0 when there are fewer. An owner that could not face that much is weaker than it; one
        /// such fight may only mean its Guards were elsewhere that hour.</summary>
        public double HeldBackAt;

        /// <summary>What the owner is expected to be able to field at most: the raid it held back from
        /// (<see cref="HeldBackAt"/>) when it has, else the most it has shown, met or sensed, times
        /// <see cref="Margin"/>. The gate sends the largest squadron it may and commits only if that out-shoots
        /// this.</summary>
        public double CapacityDps
        {
            get
            {
                double floor = Math.Max(MetDps, SensedDps);
                return HeldBackAt > 0 ? Math.Max(floor, HeldBackAt) : floor * Math.Max(1.0, Margin);
            }
        }

        /// <summary>What a squadron of <paramref name="haveDps"/> expects to arrive on top of what already stands at
        /// the target: <see cref="DpsFor"/> less <see cref="StandingDps"/>, so a Guard from the last meeting that
        /// still stands there is counted once, in the census.</summary>
        public double AddedDpsFor(double haveDps)
        {
            return Math.Max(0, DpsFor(haveDps) - StandingDps);
        }

        /// <summary>The response a squadron of <paramref name="haveDps"/> expects: the owner answers in proportion
        /// to what comes (<see cref="Ratio"/>), up to what it is expected to be able to field
        /// (<see cref="CapacityDps"/>), and never less than what was met or sensed. A squadron at least as strong as
        /// one the owner held back from expects no more than the floor. Without the ceiling a ratio of 1 or more
        /// grows as fast as the squadron, so no size is ever enough and an NPC that met one answer stays home for
        /// the whole memory window.</summary>
        public double DpsFor(double haveDps)
        {
            double floor = Math.Max(MetDps, SensedDps);
            if (HeldBackAt > 0 && haveDps >= HeldBackAt) return floor;
            // Below a raid it held back from, an owner with no full answer in memory is expected to answer at least
            // in kind: what it held back from says it is weaker than that, not that it is weaker than less.
            double ratio = HeldBackAt > 0 ? Math.Max(1.0, Ratio) : Ratio;
            double proportional = ratio * Math.Max(0, haveDps);
            if (floor > 0 || HeldBackAt > 0) proportional = Math.Min(proportional, CapacityDps);
            return Math.Max(floor, proportional);
        }

        /// <summary><see cref="DpsFor"/> as bands: the met hulls' bands scaled to it, or one 800 m band when
        /// nothing was met.</summary>
        public List<WeaponBand> BandsFor(double haveDps, IPrefabCatalogue catalogue)
        {
            var bands = new List<WeaponBand>();
            double want = AddedDpsFor(haveDps);
            if (want <= 0) return bands;
            // The met hulls' bands are read once per estimate: the sizing loop asks at every size it tries.
            if (_metBands == null)
            {
                _metBands = new List<WeaponBand>();
                if (catalogue != null)
                    foreach (string h in Hulls) _metBands.AddRange(ShipPool.ConvoyWeaponBands(catalogue, h, 1));
                _metBandsDps = ShipPool.TotalDps(_metBands);
            }
            bands.AddRange(_metBands);
            double met = _metBandsDps;
            if (met <= 0) { bands.Clear(); bands.Add(new WeaponBand { Dps = (float)want, RangeM = 800 }); return bands; }
            double k = want / met;
            if (Math.Abs(k - 1.0) > 1e-9)
                for (int i = 0; i < bands.Count; i++) { WeaponBand b = bands[i]; b.Dps = (float)(b.Dps * k); bands[i] = b; }
            return bands;
        }

        /// <summary>The decision-log tokens: <c> intel=&lt;source&gt; age_h=&lt;hours&gt; resp_dps=&lt;expected&gt; resp_ratio=&lt;r&gt;</c>.</summary>
        public string Describe(DateTime nowUtc, double haveDps)
        {
            var inv = CultureInfo.InvariantCulture;
            string age = Known && Utc != default(DateTime) ? Math.Max(0, (nowUtc - Utc).TotalHours).ToString("0.0", inv) : "na";
            return " intel=" + Source + " age_h=" + age
                   + " resp_dps=" + (Known ? AddedDpsFor(haveDps).ToString("0", inv) : "unknown")
                   + (StandingDps > 0 ? " standing_dps=" + StandingDps.ToString("0", inv) : "")
                   + " resp_ratio=" + Ratio.ToString("0.00", inv)
                   + (Known && (MetDps > 0 || SensedDps > 0 || HeldBackAt > 0) ? " resp_cap=" + CapacityDps.ToString("0", inv) : "")
                   + (HeldBackAt > 0 ? " held_back_at=" + HeldBackAt.ToString("0", inv) : "")
                   + (Known && HeldBackAt <= 0 && Margin > 1.0 ? " resp_margin=" + Margin.ToString("0.00", inv) : "")
                   + " look_h=" + (LookUtc != default(DateTime) ? Math.Max(0, (nowUtc - LookUtc).TotalHours).ToString("0.0", inv) : "na")
                   + (SensedDps > 0 || SensedComplete ? " sensed_dps=" + SensedDps.ToString("0", inv) + (SensedComplete ? "/all" : "/part") : "");
        }
    }

    public static class PartnerGuardMemory
    {
        public const int Cap = 64;

        public static TimeSpan Window(FactionTuning t)
        {
            return t != null && t.PartnerGuardMemoryHours > 0 ? TimeSpan.FromHours(t.PartnerGuardMemoryHours) : TimeSpan.Zero;
        }

        /// <summary>True when <paramref name="partner"/> and <paramref name="defended"/> are in a pact, from
        /// either side's list. Player factions included: a player's allies defend it as an NPC's do.</summary>
        public static bool InPact(FactionState partner, FactionState defended)
        {
            if (partner == null || defended == null || partner.Tag == defended.Tag) return false;
            return partner.PactWith.Contains(defended.Tag) || defended.PactWith.Contains(partner.Tag);
        }

        /// <summary>Files one partner's hulls met by <paramref name="attacker"/>'s fleet
        /// <paramref name="meeting"/>. A second filing for the same meeting and partner keeps the stronger.</summary>
        public static bool Note(FactionState attacker, string meeting, string partnerTag, string defendedTag,
            List<string> hulls, double dps, DateTime nowUtc, FactionTuning t, double against = 0)
        {
            if (attacker == null || attacker.IsPlayerFaction || string.IsNullOrEmpty(partnerTag)
                || string.IsNullOrEmpty(defendedTag) || hulls == null || hulls.Count == 0 || dps <= 0) return false;
            if (partnerTag == attacker.Tag || defendedTag == attacker.Tag) return false;
            if (Window(t) <= TimeSpan.Zero) return false;
            Prune(attacker, nowUtc, t);
            List<PartnerGuardSighting> list = attacker.PartnerGuards;
            for (int i = 0; i < list.Count; i++)
            {
                PartnerGuardSighting s = list[i];
                if (s.Meeting != meeting || s.Partner != partnerTag || s.Defended != defendedTag) continue;
                if (dps <= s.Dps) return false;
                s.Hulls = new List<string>(hulls); s.Dps = (float)dps;
                if (against > 0) s.Against = (float)against;
                list[i] = s;
                return true;
            }
            list.Add(new PartnerGuardSighting
            {
                Utc = nowUtc, Meeting = meeting, Partner = partnerTag, Defended = defendedTag,
                Hulls = new List<string>(hulls), Dps = (float)dps, Against = (float)Math.Max(0, against),
            });
            if (list.Count > Cap) list.RemoveRange(0, list.Count - Cap);
            return true;
        }

        /// <summary>Files that <paramref name="attacker"/>'s fleet <paramref name="meeting"/> reached
        /// <paramref name="defendedTag"/>'s ground and no Guard met it, unless a meeting was already filed for it.</summary>
        public static bool NoteNone(FactionState attacker, string meeting, string defendedTag, DateTime nowUtc, FactionTuning t,
            double against = 0)
        {
            if (attacker == null || attacker.IsPlayerFaction || string.IsNullOrEmpty(defendedTag) || defendedTag == attacker.Tag) return false;
            if (Window(t) <= TimeSpan.Zero) return false;
            Prune(attacker, nowUtc, t);
            foreach (PartnerGuardSighting s in attacker.PartnerGuards)
                if (meeting != null && s.Meeting == meeting && s.Defended == defendedTag) return false;
            attacker.PartnerGuards.Add(new PartnerGuardSighting
            {
                Utc = nowUtc, Meeting = meeting, Partner = defendedTag, Defended = defendedTag, Hulls = new List<string>(), Dps = 0,
                Against = (float)Math.Max(0, against),
            });
            if (attacker.PartnerGuards.Count > Cap) attacker.PartnerGuards.RemoveRange(0, attacker.PartnerGuards.Count - Cap);
            return true;
        }

        /// <summary>Marks every sighting of <paramref name="attacker"/>'s fleet <paramref name="meeting"/> as one it came
        /// through: the attack prevailed over what met it there.</summary>
        public static void MarkPrevailed(FactionState attacker, string meeting)
        {
            if (attacker == null || string.IsNullOrEmpty(meeting)) return;
            for (int i = 0; i < attacker.PartnerGuards.Count; i++)
            {
                PartnerGuardSighting s = attacker.PartnerGuards[i];
                if (s.Meeting != meeting || s.Prevailed) continue;
                s.Prevailed = true;
                attacker.PartnerGuards[i] = s;
            }
        }

        /// <summary>Drops what has aged out. Filed in time order, so it stops at the first one still inside.</summary>
        public static void Prune(FactionState s, DateTime nowUtc, FactionTuning t)
        {
            if (s == null || s.PartnerGuards.Count == 0) return;
            TimeSpan window = Window(t);
            if (window <= TimeSpan.Zero) { s.PartnerGuards.Clear(); return; }
            int n = 0;
            while (n < s.PartnerGuards.Count && nowUtc - s.PartnerGuards[n].Utc >= window) n++;
            if (n > 0) s.PartnerGuards.RemoveRange(0, n);
        }

        /// <summary>The Guards <paramref name="attacker"/> expects at <paramref name="target"/>: the owner's own and its
        /// pact partners' (see the class summary), as prefab ids. Read from <paramref name="attacker"/>'s meetings and
        /// those of its active pact partners, inside the window by their own time; nothing is copied. Of those
        /// meetings on the owner's ground, the strongest, counting a partner only while it is still in a pact with
        /// the owner and a faction only while none of its Guards already stands on the target (the census prices
        /// those). <paramref name="known"/> is false when no such meeting exists: the response is unknown, not
        /// nothing. Empty and unknown for a player attacker or a target with no owner.</summary>
        public static List<string> ExpectedResponse(FactionState attacker, IList<FactionState> states, SpatialNode target,
            DateTime nowUtc, FactionTuning t, out bool known, List<string> partnerTags = null)
        {
            known = false;
            var result = new List<string>();
            if (attacker == null || attacker.IsPlayerFaction || target == null) return result;
            string ownerTag = target.OwnerFactionTag;
            if (string.IsNullOrEmpty(ownerTag) || ownerTag == attacker.Tag) return result;
            FactionState owner = Find(states, ownerTag);
            TimeSpan window = Window(t);
            if (window <= TimeSpan.Zero) return result;
            var sources = new List<FactionState> { attacker };
            if (states != null)
                for (int i = 0; i < states.Count; i++)
                    if (states[i] != null && states[i] != attacker && !states[i].IsPlayerFaction && WarLedger.AreAllies(attacker, states[i]))
                        sources.Add(states[i]);
            FactionState bestSource = null; string bestMeeting = null; double bestDps = -1;
            foreach (FactionState src in sources)
            {
                var byMeeting = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (PartnerGuardSighting s in src.PartnerGuards)
                {
                    if (s.Defended != ownerTag || nowUtc - s.Utc >= window || s.Utc > nowUtc) continue;
                    known = true;
                    double had; byMeeting.TryGetValue(s.Meeting ?? "", out had);
                    double add = Counts(s, owner, states, target) ? s.Dps : 0;
                    byMeeting[s.Meeting ?? ""] = had + add;
                }
                foreach (KeyValuePair<string, double> m in byMeeting)
                    if (m.Value > bestDps) { bestDps = m.Value; bestMeeting = m.Key; bestSource = src; }
            }
            if (bestSource == null || bestDps <= 0) return result;
            foreach (PartnerGuardSighting s in bestSource.PartnerGuards)
            {
                if ((s.Meeting ?? "") != bestMeeting || s.Defended != ownerTag || nowUtc - s.Utc >= window
                    || !Counts(s, owner, states, target)) continue;
                result.AddRange(s.Hulls);
                if (partnerTags != null && s.Partner != ownerTag && !partnerTags.Contains(s.Partner)) partnerTags.Add(s.Partner);
            }
            return result;
        }

        /// <summary><see cref="ExpectedResponse(FactionState, IList{FactionState}, SpatialNode, DateTime, FactionTuning, out bool, List{string})"/>,
        /// unknown read as nothing.</summary>
        public static List<string> ExpectedResponse(FactionState attacker, IList<FactionState> states, SpatialNode target,
            DateTime nowUtc, FactionTuning t, List<string> partnerTags = null)
        {
            bool known;
            return ExpectedResponse(attacker, states, target, nowUtc, t, out known, partnerTags);
        }


        /// <summary>What <paramref name="attacker"/> expects <paramref name="target"/>'s owner to answer a raid with,
        /// from three things it may know (FAC-696), and where each came from:
        ///
        /// <list type="bullet">
        /// <item><b>Met</b>: the strongest response it or an active NPC pact partner met on the owner's ground
        /// inside the window (<see cref="ExpectedResponse(FactionState, IList{FactionState}, SpatialNode, DateTime, FactionTuning, out bool, List{string})"/>).</item>
        /// <item><b>In proportion</b>: the owner's marshal sizes a Guard to beat what it answers, so a response met is
        /// a floor on what it can send. The largest ratio of response to a raid it answered in full is applied to the
        /// squadron being weighed, up to <see cref="ResponseEstimate.CapacityDps"/>: what it has shown, or the raid it
        /// held back from (<see cref="ResponseEstimate.HeldBackAt"/>).</item>
        /// <item><b>Sensed</b>: the parked strength of the owner's other nodes within Guard response range, from
        /// armament-grade readings (<see cref="KnownNode.DefenceDps"/>, less the station's own guns) of it or its
        /// partners, none older than <see cref="FactionTuning.IntelStaleAfterHours"/>. A floor on the owner's answer.</item>
        /// </list>
        ///
        /// None of them: unknown, and the gate sends a probe.</summary>
        public static ResponseEstimate Estimate(FactionState attacker, IList<FactionState> states, SpatialNode target,
            IWorldView world, FactionTuning t)
        {
            var e = new ResponseEstimate();
            if (attacker == null || attacker.IsPlayerFaction || target == null || world == null || t == null) return e;
            string ownerTag = target.OwnerFactionTag;
            if (string.IsNullOrEmpty(ownerTag) || ownerTag == attacker.Tag) return e;
            DateTime now = world.UtcNow;
            FactionState owner = Find(states, ownerTag);
            List<FactionState> sources = Sources(attacker, states);

            TimeSpan window = Window(t);
            FactionState bestSource = null; string bestMeeting = null; double bestDps = -1; DateTime bestUtc = default(DateTime);
            // Keyed by meeting: a partner that shares the fight holds the same meeting, and one fight is one fight.
            var heldBack = new Dictionary<string, double>(StringComparer.Ordinal); double answeredMax = 0;
            DateTime lookUtc = default(DateTime);
            if (window > TimeSpan.Zero)
                foreach (FactionState src in sources)
                {
                    var dpsBy = new Dictionary<string, double>(StringComparer.Ordinal);
                    var allBy = new Dictionary<string, double>(StringComparer.Ordinal);
                    var againstBy = new Dictionary<string, double>(StringComparer.Ordinal);
                    var utcBy = new Dictionary<string, DateTime>(StringComparer.Ordinal);
                    var prevailed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (PartnerGuardSighting s in src.PartnerGuards)
                    {
                        if (s.Defended != ownerTag || now - s.Utc >= window || s.Utc > now) continue;
                        string key = s.Meeting ?? "";
                        double had; dpsBy.TryGetValue(key, out had);
                        if (s.Utc > lookUtc) lookUtc = s.Utc;
                        // Every responder that would answer for the owner now, standing ones too: what stands
                        // on the target is taken off the expected answer (StandingDps), not off what was met.
                        bool counts = Responds(s, owner, states);
                        dpsBy[key] = had + (counts ? s.Dps : 0);
                        // The proportion counts every responder, standing ones too: the marshal answers on
                        // top of whatever already stands.
                        double all; allBy.TryGetValue(key, out all);
                        allBy[key] = all + (s.Partner == ownerTag || InPact(Find(states, s.Partner), owner) ? s.Dps : 0);
                        if (counts && s.Partner != ownerTag) e.PartnersCounted = true;
                        double a; againstBy.TryGetValue(key, out a);
                        if (s.Against > a) againstBy[key] = s.Against;
                        DateTime u; if (!utcBy.TryGetValue(key, out u) || s.Utc > u) utcBy[key] = s.Utc;
                        if (s.Prevailed) prevailed.Add(key);
                    }
                    foreach (KeyValuePair<string, double> m in dpsBy)
                    {
                        e.Known = true;
                        double against; againstBy.TryGetValue(m.Key, out against);
                        // The owner answered this raid with less than came, or with nothing, and the raid came
                        // through: it could not face that much, which bounds what it can field from above. Only an
                        // answer in full says in what proportion it answers.
                        if (against > 0)
                        {
                            if (allBy[m.Key] < against)
                            {
                                if (prevailed.Contains(m.Key))
                                {
                                    double h; heldBack.TryGetValue(m.Key, out h);
                                    if (against > h) heldBack[m.Key] = against;
                                }
                            }
                            else
                            {
                                if (against > answeredMax) answeredMax = against;
                                if (allBy[m.Key] / against > e.Ratio) e.Ratio = allBy[m.Key] / against;
                            }
                        }
                        if (m.Value > bestDps || (m.Value == bestDps && utcBy[m.Key] > bestUtc))
                        {
                            bestDps = m.Value; bestMeeting = m.Key; bestSource = src; bestUtc = utcBy[m.Key];
                        }
                    }
                }
            // Only a raid larger than any the owner did answer in full bounds it: holding back from a smaller one
            // says where its Guards were that day, not what it has.
            // And one such fight is not enough: the owner's Guards may have been elsewhere that hour. The k-th smallest
            // of those bounds it, so k separate fights must agree it held back from that much.
            var above = new List<double>();
            foreach (double h in heldBack.Values) if (h > answeredMax) above.Add(h);
            above.Sort();
            int k = Math.Max(1, t.RaidHeldBackMeetings);
            if (above.Count >= k) e.HeldBackAt = above[k - 1];
            if (bestSource != null)
            {
                e.Source = bestSource == attacker ? "own" : "ally:" + bestSource.Tag;
                e.Utc = bestUtc;
                if (bestDps > 0)
                {
                    e.MetDps = bestDps;
                    foreach (PartnerGuardSighting s in bestSource.PartnerGuards)
                        if ((s.Meeting ?? "") == bestMeeting && s.Defended == ownerTag && now - s.Utc < window
                            && Responds(s, owner, states))
                            e.Hulls.AddRange(s.Hulls);
                }
            }

            DateTime oldest, newest; int read; bool complete;
            double sensed = SensedParked(attacker, sources, ownerTag, target, world, t, out oldest, out newest, out read, out complete);
            if (read > 0)
            {
                e.SensedDps = sensed;
                e.SensedComplete = complete;
                e.SensedUtc = newest;
                if (newest > lookUtc) lookUtc = newest;
                if (!e.Known) { e.Known = true; e.Source = "sensed"; e.Utc = oldest; }
            }
            // A reading of the target itself is a look at the area too.
            var stores = new List<FactionKnowledge>();
            foreach (FactionState s in sources) if (s.Knowledge != null) stores.Add(s.Knowledge);
            if (stores.Count > 0)
            {
                KnownNode here = KnowledgeView.GradeOf(attacker.Tag, stores, target, now, t.DiscoveryHorizon);
                if (here.Defence != DefenceBand.Unknown && here.DefenceUtc > lookUtc && here.DefenceUtc <= now)
                    lookUtc = here.DefenceUtc;
            }
            e.LookUtc = lookUtc;
            e.StandingDps = StandingAt(owner, states, target);
            // The margin grows with the age of the strongest answer the floor rests on.
            DateTime floorUtc = e.MetDps >= e.SensedDps ? e.Utc : oldest;
            double ageDays = floorUtc != default(DateTime) ? Math.Max(0, (now - floorUtc).TotalDays) : 0;
            e.Margin = t.RaidResponseMargin > 0 ? t.RaidResponseMargin + Math.Max(0, t.RaidResponseMarginPerDay) * ageDays : 1.0;
            return e;
        }

        private static List<FactionState> Sources(FactionState attacker, IList<FactionState> states)
        {
            var sources = new List<FactionState> { attacker };
            if (states != null)
                for (int i = 0; i < states.Count; i++)
                    if (states[i] != null && states[i] != attacker && !states[i].IsPlayerFaction && WarLedger.AreAllies(attacker, states[i]))
                        sources.Add(states[i]);
            return sources;
        }

        /// <summary>The parked strength the owner could sail onto <paramref name="target"/> as the attacker's and its
        /// partners' fresh armament readings put it (see <see cref="Estimate"/>), over the nodes it believes the owner
        /// holds within response range; <paramref name="read"/> counts the readings used, <paramref name="oldestUtc"/>
        /// is the oldest, and <paramref name="complete"/> is true when every such node had one.</summary>
        private static double SensedParked(FactionState attacker, List<FactionState> sources, string ownerTag,
            SpatialNode target, IWorldView world, FactionTuning t, out DateTime oldestUtc, out DateTime newestUtc,
            out int read, out bool complete)
        {
            oldestUtc = default(DateTime);
            newestUtc = default(DateTime);
            read = 0;
            complete = false;
            int believed = 0;
            var stores = new List<FactionKnowledge>();
            foreach (FactionState s in sources) if (s.Knowledge != null) stores.Add(s.Knowledge);
            if (stores.Count == 0 || world.Graph == null) return 0;
            TimeSpan stale = IntelGrade.StaleAfter(t);
            double sum = 0;
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                if (n == null || n.Id == target.Id) continue;
                NodeBelief belief;
                if (!KnowledgeGate.TryBelief(world.Graph, attacker.Tag, stores, n, world.UtcNow, t.DiscoveryHorizon,
                                             t.BirthrightRangeKm, out belief)
                    || belief.OwnerTag != ownerTag) continue;
                double transitMins = t.FleetSpeedKmPerMin > 0
                    ? t.TransitTimeMins(LegZoneProfile.FromEndpoints(world.Planets, t, n.Position, target.Position))
                    : 0.0;
                if (t.GuardResponseMaxTransitMinutes > 0 && transitMins > t.GuardResponseMaxTransitMinutes) continue;
                believed++;
                KnownNode grade = KnowledgeView.GradeOf(attacker.Tag, stores, n, world.UtcNow, t.DiscoveryHorizon);
                if (grade.Defence == DefenceBand.Unknown || grade.DefenceUtc == default(DateTime)) continue;
                // Past the staleness window a reading is still what the owner had: it bounds the answer for as long
                // again as a meeting is remembered, with the margin grown by its age (ResponseEstimate.Margin).
                if (stale > TimeSpan.Zero && world.UtcNow - grade.DefenceUtc > stale + Window(t)) continue;
                sum += Math.Max(0, grade.DefenceDps - CombatStrength.OfStation(n, t));
                read++;
                if (oldestUtc == default(DateTime) || grade.DefenceUtc < oldestUtc) oldestUtc = grade.DefenceUtc;
                if (grade.DefenceUtc > newestUtc) newestUtc = grade.DefenceUtc;
            }
            complete = believed > 0 && read == believed;
            return sum;
        }

        /// <summary>The DPS of the Guards <paramref name="owner"/> and its pact partners have standing on
        /// <paramref name="target"/> or on their way to it: what the census already prices.</summary>
        private static double StandingAt(FactionState owner, IList<FactionState> states, SpatialNode target)
        {
            if (owner == null || states == null || target == null) return 0;
            double sum = 0;
            foreach (FactionState r in states)
            {
                if (r == null || (r != owner && !InPact(r, owner))) continue;
                foreach (PendingFleetAction f in r.PendingFleets)
                    if (f.Kind == ActionKind.Guard && !f.Intercepted && f.WeaponBands != null
                        && string.Equals(f.TargetNodeId, target.Id, StringComparison.Ordinal))
                        sum += ShipPool.TotalDps(f.WeaponBands);
            }
            return sum;
        }

        private static bool Counts(PartnerGuardSighting s, FactionState owner, IList<FactionState> states, SpatialNode target)
        {
            if (!Responds(s, owner, states)) return false;
            FactionState responder = Find(states, s.Partner);
            if (responder == null) return true;
            // Already standing on the target or on its way: the census prices its real hulls.
            foreach (PendingFleetAction f in responder.PendingFleets)
                if (f.Kind == ActionKind.Guard && !f.Intercepted && string.Equals(f.TargetNodeId, target.Id, StringComparison.Ordinal))
                    return false;
            return true;
        }

        /// <summary>A met responder that would answer for the owner now: the owner itself, or a partner still in a pact
        /// with it.</summary>
        private static bool Responds(PartnerGuardSighting s, FactionState owner, IList<FactionState> states)
        {
            if (s.Hulls == null || s.Hulls.Count == 0) return false;
            FactionState responder = Find(states, s.Partner);
            if (s.Partner == s.Defended)
            {
                // The owner's own Guards: no pact to check. Without the states, nothing to exclude either.
                if (responder == null) return true;
            }
            else if (responder == null || owner == null || !InPact(responder, owner)) return false;
            return true;
        }

        /// <summary>For the brain file: <c>prefab*count</c>, comma-separated, in first-seen order.</summary>
        public static string FormatHulls(List<string> hulls)
        {
            if (hulls == null || hulls.Count == 0) return null;
            var order = new List<string>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string h in hulls)
            {
                int c;
                if (!counts.TryGetValue(h, out c)) order.Add(h);
                counts[h] = c + 1;
            }
            var sb = new StringBuilder();
            foreach (string h in order)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(h).Append('*').Append(counts[h].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static List<string> ParseHulls(string s)
        {
            var hulls = new List<string>();
            if (string.IsNullOrEmpty(s)) return hulls;
            foreach (string part in s.Split(','))
            {
                int star = part.LastIndexOf('*');
                int n;
                if (star <= 0 || !int.TryParse(part.Substring(star + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) continue;
                string id = part.Substring(0, star);
                for (int i = 0; i < n && i < 1000; i++) hulls.Add(id);
            }
            return hulls;
        }

        private static FactionState Find(IList<FactionState> states, string tag)
        {
            if (states == null || tag == null) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].Tag == tag) return states[i];
            return null;
        }
    }
}
