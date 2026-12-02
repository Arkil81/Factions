using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>One armed mobile player grid, as a <see cref="PlayerForce"/> remembers it.</summary>
    public sealed class ForceGrid
    {
        public long GridEntityId;
        public double Dps;
        public DateTime LastSensedUtc;
    }

    /// <summary>
    /// The firepower one owner has shown a faction in ships: every armed mobile grid of that owner
    /// the faction sensed inside <see cref="FactionTuning.PlayerForceWindowHours"/>, each counted once
    /// by entity id (docs/player-base-raids.md §5). Static grids are <see cref="PlayerSite"/>s, not
    /// force. A grid sensed again with no guns leaves the record.
    /// </summary>
    public sealed class PlayerForce
    {
        public string OwnerKey;
        public DateTime FirstSensedUtc;
        public DateTime LastSensedUtc;
        public readonly List<ForceGrid> Grids = new List<ForceGrid>();

        public double Dps
        {
            get { double d = 0; for (int i = 0; i < Grids.Count; i++) d += Grids[i].Dps; return d; }
        }

        internal ForceGrid FindGrid(long gridEntityId)
        {
            for (int i = 0; i < Grids.Count; i++)
                if (Grids[i].GridEntityId == gridEntityId) return Grids[i];
            return null;
        }
    }

    /// <summary>Folds a faction's sensed player contacts into its <see cref="FactionState.PlayerForces"/>,
    /// and answers the player threat the shipyard builds against (<see cref="WantedDps"/>).</summary>
    public static class PlayerForceBook
    {
        /// <summary>Updates <paramref name="forces"/> from this sweep's <paramref name="sensed"/>
        /// contacts, then expires and caps. Mobile contacts with an owner only; an unarmed one is
        /// evaluated, and removes its grid if the record held it armed.</summary>
        public static void Observe(List<PlayerForce> forces, IList<PlayerContact> sensed, FactionTuning tuning,
                                   DateTime nowUtc)
        {
            if (forces == null || tuning == null) return;
            if (sensed != null)
                for (int i = 0; i < sensed.Count; i++)
                {
                    PlayerContact c = sensed[i];
                    if (c.IsStatic || c.GridEntityId == 0) continue;
                    string owner = c.OwnerKey;
                    if (owner == null) continue;
                    Place(forces, c, owner, nowUtc);
                }
            Expire(forces, tuning, nowUtc);
            Cap(forces, tuning);
        }

        private static void Place(List<PlayerForce> forces, PlayerContact c, string owner, DateTime nowUtc)
        {
            PlayerForce home = null;
            for (int f = 0; f < forces.Count; f++)
            {
                ForceGrid held = forces[f].FindGrid(c.GridEntityId);
                if (held == null) continue;
                // A grid that changed owner, or lost its guns, leaves the record it was in.
                if (forces[f].OwnerKey != owner || c.Dps <= 0) forces[f].Grids.Remove(held);
                else home = forces[f];
                break;
            }
            if (c.Dps <= 0) return;

            if (home == null)
                for (int f = 0; f < forces.Count && home == null; f++)
                    if (forces[f].OwnerKey == owner) home = forces[f];
            if (home == null)
            {
                home = new PlayerForce { OwnerKey = owner, FirstSensedUtc = nowUtc };
                forces.Add(home);
            }

            ForceGrid grid = home.FindGrid(c.GridEntityId);
            if (grid == null)
            {
                grid = new ForceGrid { GridEntityId = c.GridEntityId };
                home.Grids.Add(grid);
            }
            grid.Dps = c.Dps;
            grid.LastSensedUtc = nowUtc;
            home.LastSensedUtc = nowUtc;
        }

        private static void Expire(List<PlayerForce> forces, FactionTuning tuning, DateTime nowUtc)
        {
            double windowHours = tuning.PlayerForceWindowHours;
            int gridCap = Math.Max(1, tuning.PlayerForceGridCap);
            for (int f = forces.Count - 1; f >= 0; f--)
            {
                PlayerForce force = forces[f];
                if (windowHours > 0)
                    force.Grids.RemoveAll(g => (nowUtc - g.LastSensedUtc).TotalHours > windowHours);
                if (force.Grids.Count > gridCap)
                {
                    force.Grids.Sort(StrongestGridFirst);
                    force.Grids.RemoveRange(gridCap, force.Grids.Count - gridCap);
                }
                if (force.Grids.Count == 0) forces.RemoveAt(f);
            }
        }

        private static void Cap(List<PlayerForce> forces, FactionTuning tuning)
        {
            int cap = Math.Max(0, tuning.PlayerForceCap);
            if (forces.Count <= cap) return;
            forces.Sort(MostRecentForceFirst);
            forces.RemoveRange(cap, forces.Count - cap);
        }

        /// <summary>The player threat: the strongest single opponent this faction remembers, a
        /// site's <see cref="PlayerSite.DefenceDps"/> or an owner's <see cref="PlayerForce.Dps"/>,
        /// times <see cref="FactionTuning.RaidOverwhelmMargin"/>. The strongest, not the sum: one
        /// squadron meets one opponent. 0 when nothing armed is remembered. <paramref name="source"/>
        /// names it, <c>site:&lt;id&gt;</c> or <c>force:&lt;owner&gt;</c>; null with 0.
        ///
        /// <para>Every remembered site counts. A site exists only because this faction's own sensors
        /// found it, and the node raid path has no distance cutoff either
        /// (<see cref="FactionTuning.RaidDistanceHalfValueKm"/> discounts a raid's score, not its
        /// reach).</para></summary>
        public static long WantedDps(FactionState st, FactionTuning tuning, out string source)
        {
            source = null;
            if (st == null || tuning == null) return 0;
            double strongest = 0;
            for (int i = 0; i < st.PlayerSites.Count; i++)
            {
                double d = st.PlayerSites[i].DefenceDps;
                if (d > strongest) { strongest = d; source = "site:" + st.PlayerSites[i].SiteId; }
            }
            for (int i = 0; i < st.PlayerForces.Count; i++)
            {
                double d = st.PlayerForces[i].Dps;
                if (d > strongest) { strongest = d; source = "force:" + st.PlayerForces[i].OwnerKey; }
            }
            if (strongest <= 0) { source = null; return 0; }
            return (long)Math.Ceiling(strongest * Math.Max(1.0, tuning.RaidOverwhelmMargin));
        }

        /// <summary>The <c>factions threat [tag]</c> reply: each NPC faction's player threat, what set it,
        /// and the forces it remembers, strongest first. <paramref name="tag"/> null or empty lists every
        /// faction that remembers anything armed.</summary>
        public static string Describe(IList<FactionState> states, string tag, FactionTuning tuning, bool switchOn,
                                      DateTime nowUtc)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            var body = new StringBuilder();
            int factions = 0, forces = 0;
            if (states != null)
                foreach (FactionState st in states)
                {
                    if (st == null) continue;
                    if (!string.IsNullOrEmpty(tag) && !string.Equals(st.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
                    string source;
                    long wanted = WantedDps(st, tuning, out source);
                    if (wanted <= 0 && st.PlayerForces.Count == 0) continue;
                    factions++;
                    body.Append("\n  ").Append(st.Tag).Append(" wantedDps=").Append(wanted.ToString(inv))
                        .Append(" source=").Append(source ?? "-")
                        .Append(" sites=").Append(st.PlayerSites.Count)
                        .Append(" forces=").Append(st.PlayerForces.Count);
                    var list = new List<PlayerForce>(st.PlayerForces);
                    list.Sort(StrongestForceFirst);
                    foreach (PlayerForce f in list)
                    {
                        forces++;
                        body.Append("\n    force owner=").Append(f.OwnerKey)
                            .Append(" grids=").Append(f.Grids.Count)
                            .Append(" dps=").Append(f.Dps.ToString("0", inv))
                            .Append(" seenAgoMin=").Append(Math.Max(0, (nowUtc - f.LastSensedUtc).TotalMinutes).ToString("0", inv))
                            .Append(" firstUtc=").Append(f.FirstSensedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", inv));
                    }
                }
            var sb = new StringBuilder();
            sb.Append("threat: switch=").Append(switchOn ? "on" : "off")
              .Append(" factions=").Append(factions).Append(" forces=").Append(forces)
              .Append(" windowH=").Append(tuning != null ? tuning.PlayerForceWindowHours.ToString("0.#", inv) : "-");
            if (!string.IsNullOrEmpty(tag)) sb.Append(" tag=").Append(tag);
            if (factions == 0) sb.Append(" (no faction remembers an armed player grid)");
            sb.Append(body);
            return sb.ToString();
        }

        private static int StrongestGridFirst(ForceGrid a, ForceGrid b)
        {
            int c = b.Dps.CompareTo(a.Dps);
            return c != 0 ? c : a.GridEntityId.CompareTo(b.GridEntityId);
        }

        private static int MostRecentForceFirst(PlayerForce a, PlayerForce b)
        {
            int c = b.LastSensedUtc.CompareTo(a.LastSensedUtc);
            return c != 0 ? c : string.CompareOrdinal(a.OwnerKey, b.OwnerKey);
        }

        private static int StrongestForceFirst(PlayerForce a, PlayerForce b)
        {
            int c = b.Dps.CompareTo(a.Dps);
            return c != 0 ? c : string.CompareOrdinal(a.OwnerKey, b.OwnerKey);
        }
    }
}
