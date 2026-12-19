using System;
using System.Collections.Generic;
using Factions.Wire;

namespace FactionsUI.Fleet;

// SE-free on purpose: the test project compiles this file and RosterText directly
// (tests/Factions.Core.Tests), so what the Fleet window counts can be checked without a game.

/// <summary>
/// What the Fleet window counts over one rosters snapshot: ships per roster, design and state, how
/// full each roster is, and what it adds up to. One pass over the ships, once per snapshot
/// (<see cref="Compute"/>); a snapshot may carry thousands.
///
/// <para>Ships for sale in the Store (<c>Listed</c>) are left out of every count except
/// <see cref="Ships"/>.</para>
/// </summary>
internal sealed class FleetFigures
{
    /// <summary>Ships parked, flying and in repair, with where the parked ones are.</summary>
    internal sealed class Tally
    {
        internal int Parked;
        internal int Flying;
        internal int InRepair;
        /// <summary>Parked ships by node id.</summary>
        internal readonly Dictionary<string, int> Places = new Dictionary<string, int>(StringComparer.Ordinal);

        internal int Total { get { return Parked + Flying + InRepair; } }
    }

    private static readonly Tally Nothing = new Tally();

    private readonly Dictionary<string, Dictionary<string, Tally>> _byRoster =
        new Dictionary<string, Dictionary<string, Tally>>(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _inRosters = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _placeNames = new Dictionary<string, string>(StringComparer.Ordinal);
    private readonly Dictionary<string, RosterFigures> _rosters = new Dictionary<string, RosterFigures>(StringComparer.Ordinal);

    /// <summary>Every ship in the snapshot, and those in no roster.</summary>
    internal int Ships { get; private set; }
    internal int Unassigned { get; private set; }

    internal static FleetFigures Compute(WireRosters s)
    {
        var f = new FleetFigures();
        WireHull[] hulls = s.Hulls ?? new WireHull[0];
        f.Ships = hulls.Length;
        foreach (WireHull h in hulls)
        {
            if (h.State == "Listed") continue;
            string roster = h.RosterId ?? "";
            string design = h.PrefabId ?? "";
            if (roster.Length == 0) f.Unassigned++;
            else
            {
                f._inRosters.TryGetValue(design, out int n);
                f._inRosters[design] = n + 1;
            }
            if (!f._byRoster.TryGetValue(roster, out Dictionary<string, Tally> designs))
                f._byRoster[roster] = designs = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
            if (!designs.TryGetValue(design, out Tally t)) designs[design] = t = new Tally();
            if (h.State == "Away") t.Flying++;
            else if (h.State == "Repair") t.InRepair++;
            else
            {
                t.Parked++;
                string where = h.Where ?? "";
                t.Places.TryGetValue(where, out int there);
                t.Places[where] = there + 1;
                if (!string.IsNullOrEmpty(h.WhereLabel)) f._placeNames[where] = h.WhereLabel;
            }
        }

        var stats = new Dictionary<string, WireRosterDesign>(StringComparer.OrdinalIgnoreCase);
        foreach (WireRosterDesign d in s.DesignInfo ?? new WireRosterDesign[0])
            if (!string.IsNullOrEmpty(d.PrefabId)) stats[d.PrefabId] = d;
        foreach (WireRoster r in s.Rosters ?? new WireRoster[0])
            if (!string.IsNullOrEmpty(r.Id)) f._rosters[r.Id] = RosterFigures.Compute(r, f, stats);
        return f;
    }

    /// <summary>The figures of one roster, or null when the snapshot has no such roster.</summary>
    internal RosterFigures For(string rosterId)
    {
        return rosterId != null && _rosters.TryGetValue(rosterId, out RosterFigures r) ? r : null;
    }

    /// <summary>Ships of a design that a roster holds.</summary>
    internal int InRosters(string prefabId)
    {
        return prefabId != null && _inRosters.TryGetValue(prefabId, out int n) ? n : 0;
    }

    /// <summary>Ships of a design in no roster.</summary>
    internal int Free(string prefabId)
    {
        return Of("", prefabId).Total;
    }

    /// <summary>The ships of one design in one roster; an empty roster id is the ships in none.</summary>
    internal Tally Of(string rosterId, string prefabId)
    {
        return _byRoster.TryGetValue(rosterId ?? "", out Dictionary<string, Tally> designs)
               && designs.TryGetValue(prefabId ?? "", out Tally t) ? t : Nothing;
    }

    internal string PlaceName(string nodeId)
    {
        return UiText.Place(_placeNames.TryGetValue(nodeId ?? "", out string name) ? name : null, nodeId);
    }
}

/// <summary>One roster's numbers: a line per design, and the roster's own totals.</summary>
internal sealed class RosterFigures
{
    /// <summary>One design in the roster. While a design is being replaced the roster has a row for the
    /// old one (<see cref="Retiring"/>), which wants nothing, and one for the new, which wants the slot's
    /// full number; a new design that also has a slot of its own has one row for both.</summary>
    internal sealed class Design
    {
        internal string PrefabId;
        internal int PerSquadron;
        internal long Wanted;
        internal long Held;
        internal long Short;
        internal int Flying;
        internal int InRepair;
        /// <summary>The server's warning about the design at the roster's deposits, or empty.</summary>
        internal string FitText;
        internal bool HasStats;
        internal WireBuildPrefab Stats;
        internal string Label;
        internal bool Own;
        /// <summary>This design is being replaced.</summary>
        internal bool Retiring;
        /// <summary>The running replacements this row is the old design of, or the new one.</summary>
        internal readonly List<WireRosterSwap> Swaps = new List<WireRosterSwap>();

        internal long Parked { get { return Math.Max(0, Held - Flying - InRepair); } }
        internal bool CannotLaunch { get { return HasStats && !Stats.CanFlyFromHere; } }
    }

    internal readonly List<Design> Designs = new List<Design>();

    /// <summary>A Keep for any work roster: its counts are over the faction's ships in no roster.</summary>
    internal bool Keep;
    /// <summary>At least one of its designs is being replaced.</summary>
    internal bool Replacing;
    internal int Squadrons;
    /// <summary>Squadrons the roster holds every ship of: the lowest, over its designs, of ships held
    /// divided by ships per squadron.</summary>
    internal int CompleteSquadrons;
    internal long Wanted;
    /// <summary>Places that have a ship. In a slot whose design is being replaced that is every place
    /// but the empty ones: old, new, in the yard or on the way to it.</summary>
    internal long Held;
    /// <summary>Summed per design, so a design held in excess does not hide another's shortfall.</summary>
    internal long Short;
    /// <summary>Component units to build the shortfall, over the designs the server sent a bill for.</summary>
    internal long ShortUnits;

    /// <summary>True when the roster names a station, so parked ships divide into home and elsewhere.</summary>
    internal bool HasStation;
    internal int ParkedHome;
    internal int ParkedElsewhere;
    internal int Flying;
    internal int InRepair;
    /// <summary>Where the ships in <see cref="ParkedElsewhere"/> are, most ships first.</summary>
    internal readonly List<KeyValuePair<string, int>> Elsewhere = new List<KeyValuePair<string, int>>();

    /// <summary>False when the server sent no stats for a design, so the sums below miss it.</summary>
    internal bool StatsComplete = true;
    internal double DamageNow;
    internal double DamageFull;
    internal long CargoNow;
    internal long CargoFull;

    internal static RosterFigures Compute(WireRoster r, FleetFigures fleet, Dictionary<string, WireRosterDesign> stats)
    {
        var f = new RosterFigures { Keep = RosterTasks.IsKeep(r.Duty), Squadrons = Math.Max(0, r.Squadrons) };
        RosterText.StationText(r, out string stationId);
        f.HasStation = !string.IsNullOrEmpty(stationId);

        long complete = f.Squadrons;
        bool any = false;
        foreach (WireRosterSlot slot in r.Slots ?? new WireRosterSlot[0])
        {
            int per = Math.Max(0, slot.Count);
            long wanted = (long)per * f.Squadrons, have = Math.Max(0, slot.Have), held;
            Design own = f.Row(slot.PrefabId);
            own.FitText = slot.FitText ?? "";
            own.Held += have;
            WireRosterSwap? swap = SwapText.Of(r, slot.PrefabId);
            if (!swap.HasValue)
            {
                held = have;
                own.PerSquadron += per;
                own.Wanted += wanted;
                own.Short += Math.Max(0, wanted - have);
            }
            else
            {
                // The slot still names the old design: the new one is what its places are wanted as, and
                // only an empty place has to be built.
                long vacant = Math.Max(0, swap.Value.Vacant);
                held = Math.Max(0, wanted - vacant);
                own.Retiring = true;
                own.Swaps.Add(swap.Value);
                Design next = f.Row(swap.Value.To);
                next.PerSquadron += per;
                next.Wanted += wanted;
                next.Held += Math.Max(0, swap.Value.Converted);
                next.Short += vacant;
                next.Swaps.Add(swap.Value);
                f.Replacing = true;
            }
            f.Wanted += wanted;
            f.Held += held;
            if (per <= 0) continue;
            any = true;
            complete = Math.Min(complete, held / per);
        }
        f.CompleteSquadrons = any ? (int)complete : 0;

        string pool = f.Keep ? "" : r.Id;
        var places = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Design d in f.Designs)
        {
            f.Short += d.Short;
            if (stats.TryGetValue(d.PrefabId, out WireRosterDesign info)) Describe(d, info);
            if (d.HasStats)
            {
                f.ShortUnits += d.Short * d.Stats.BomUnits;
                f.DamageNow += d.Held * d.Stats.Dps;
                f.DamageFull += d.Wanted * d.Stats.Dps;
                f.CargoNow += d.Held * d.Stats.CargoLiters;
                f.CargoFull += d.Wanted * d.Stats.CargoLiters;
            }
            else if (d.Held > 0 || d.Wanted > 0) f.StatsComplete = false;

            FleetFigures.Tally ships = fleet.Of(pool, d.PrefabId);
            d.Flying = ships.Flying;
            d.InRepair = ships.InRepair;
            f.Flying += ships.Flying;
            f.InRepair += ships.InRepair;
            foreach (KeyValuePair<string, int> place in ships.Places)
            {
                if (f.HasStation && string.Equals(place.Key, stationId, StringComparison.Ordinal))
                {
                    f.ParkedHome += place.Value;
                    continue;
                }
                f.ParkedElsewhere += place.Value;
                places.TryGetValue(place.Key, out int n);
                places[place.Key] = n + place.Value;
            }
        }

        foreach (KeyValuePair<string, int> place in places)
            f.Elsewhere.Add(new KeyValuePair<string, int>(fleet.PlaceName(place.Key), place.Value));
        f.Elsewhere.Sort((a, b) => a.Value != b.Value
            ? b.Value.CompareTo(a.Value)
            : string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
        return f;
    }

    /// <summary>The row of a design, added at the end when it has none yet.</summary>
    private Design Row(string prefabId)
    {
        prefabId = prefabId ?? "";
        foreach (Design d in Designs)
            if (string.Equals(d.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) return d;
        var added = new Design { PrefabId = prefabId, FitText = "" };
        Designs.Add(added);
        return added;
    }

    private static void Describe(Design d, WireRosterDesign info)
    {
        d.Label = info.Label;
        d.Own = info.Own;
        d.HasStats = info.HasStats;
        d.Stats = info.Stats;
    }
}
