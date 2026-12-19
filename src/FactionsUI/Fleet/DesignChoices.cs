using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Wire;
using FactionsUI.Settings;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace FactionsUI.Fleet;

/// <summary>
/// The designs a player picks from when making up a roster (<see cref="RosterEditScreen"/>) or replacing
/// a design in one (<see cref="RosterSwapScreen"/>): their order, what the filter matches, the stars, and
/// the cells both tables start with, so the two lists read alike.
///
/// <para>Starred designs head the list, then the faction's own, then those already in the roster being
/// edited. The rest are hidden until the player asks for all. Stars are this player's, kept in the
/// client's settings.</para>
/// </summary>
internal static class DesignChoices
{
    internal struct Choice
    {
        internal string PrefabId;
        internal string Name;
        internal bool Own;
        internal bool Starred;
        internal int Built;
        internal int Free;
        /// <summary>How many each squadron of the roster being edited takes.</summary>
        internal int Per;
        internal bool HasStats;
        internal WireBuildPrefab Stats;

        /// <summary>Listed without Show all.</summary>
        internal bool Short { get { return Starred || Own || Per > 0; } }
    }

    internal static readonly string[] LeadTitles = { "*", "Design", "Built (free)" };

    /// <summary>The designs the faction's yards can build, in list order. A design
    /// <paramref name="inRoster"/> counts is listed even when no yard can build it now.</summary>
    internal static List<Choice> Collect(WireRosters s, IList<KeyValuePair<string, int>> inRoster)
    {
        var built = new Dictionary<string, int>(StringComparer.Ordinal);
        var free = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (WireHull h in s.Hulls ?? new WireHull[0])
        {
            if (h.State == "Listed") continue;
            Bump(built, h.PrefabId);
            if (string.IsNullOrEmpty(h.RosterId)) Bump(free, h.PrefabId);
        }

        var per = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, int> slot in inRoster) per[slot.Key] = slot.Value;

        var rows = new List<Choice>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Take(WireRosterDesign d)
        {
            if (string.IsNullOrEmpty(d.PrefabId) || (d.ReferenceOnly && !per.ContainsKey(d.PrefabId)) || !seen.Add(d.PrefabId)) return;
            built.TryGetValue(d.PrefabId, out int b);
            free.TryGetValue(d.PrefabId, out int f);
            per.TryGetValue(d.PrefabId, out int p);
            rows.Add(new Choice
            {
                PrefabId = d.PrefabId,
                Name = UiText.Design(d.Label, d.PrefabId),
                Own = d.Own,
                Starred = IsStarred(d.PrefabId),
                Built = b,
                Free = f,
                Per = p,
                HasStats = d.HasStats,
                Stats = d.Stats,
            });
        }
        if (s.DesignInfo != null && s.DesignInfo.Length > 0)
            foreach (WireRosterDesign d in s.DesignInfo) Take(d);
        else if (s.Designs != null)
            foreach (string id in s.Designs) Take(new WireRosterDesign { PrefabId = id });
        foreach (KeyValuePair<string, int> slot in inRoster) Take(new WireRosterDesign { PrefabId = slot.Key });

        rows.Sort((a, b) =>
        {
            int rank = Rank(a).CompareTo(Rank(b));
            return rank != 0 ? rank : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return rows;
    }

    private static int Rank(Choice c)
    {
        return c.Starred ? 0 : c.Own ? 1 : c.Per > 0 ? 2 : 3;
    }

    private static void Bump(Dictionary<string, int> counts, string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        counts.TryGetValue(key, out int n);
        counts[key] = n + 1;
    }

    /// <summary>A design's name or id, and its roles, size or thrust once the server has sent them.</summary>
    internal static bool Matches(Choice c, string filter)
    {
        if (filter.Length == 0) return true;
        if (RosterText.Contains(c.Name, filter) || RosterText.Contains(c.PrefabId, filter)) return true;
        if (!c.HasStats) return false;
        if (RosterText.Contains(c.Stats.GridSize, filter) || RosterText.Contains(HullStatCells.Thrust(c.Stats), filter)) return true;
        if (c.Stats.Roles != null)
            foreach (string role in c.Stats.Roles)
                if (RosterText.Contains(role, filter) || RosterText.Contains(UiText.Role(role), filter)) return true;
        return false;
    }

    /// <summary>The star, name and built cells, under <see cref="LeadTitles"/>.</summary>
    internal static void AddLead(MyGuiControlTable.Row row, Choice c)
    {
        row.AddCell(new MyGuiControlTable.Cell(c.Starred ? "*" : "", c.Starred ? "*" : "", c.Starred ? "Starred" : null));
        row.AddCell(NameCell(c.PrefabId, c.Name, c.Own, c.HasStats && !c.Stats.CanFlyFromHere));
        row.AddCell(new MyGuiControlTable.Cell(
            c.Built.ToString(CultureInfo.InvariantCulture) + " (" + c.Free.ToString(CultureInfo.InvariantCulture) + ")",
            (double)c.Built,
            c.Built + " of this design built and yours; " + c.Free
            + " of them in no roster, which a roster that needs this design takes first."));
    }

    /// <summary>A design's name, with its id and what limits it in the tooltip.</summary>
    internal static MyGuiControlTable.Cell NameCell(string prefabId, string name, bool own, bool cannotLaunch)
    {
        return new MyGuiControlTable.Cell(name, name,
            (own ? "Your faction's design. " : "")
            + (cannotLaunch ? "None of your shipyards can launch this design. " : "")
            + "Design id " + prefabId,
            cannotLaunch ? Palette.HullCannotLeave : (Color?)null);
    }

    internal static bool IsStarred(string prefabId)
    {
        return prefabId != null && Config.Current.FavouriteDesigns.Contains(prefabId);
    }

    internal static void ToggleStar(string prefabId)
    {
        if (prefabId == null) return;
        List<string> stars = Config.Current.FavouriteDesigns;
        if (!stars.Remove(prefabId)) stars.Add(prefabId);
        try { ConfigStorage.Save(Config.Current); }
        catch (Exception ex) { Plugin.Log("favourite designs save failed: " + ex.Message); }
    }
}
