using Factions.Wire;

namespace FactionsUI.Map;

/// <summary>
/// What the map legend says, as tables. SE-free, so the test project compiles it by source include.
///
/// <para><b>The legend reads the same rules the markers are drawn from</b>, never a copy of them:
/// a site's picture comes from <see cref="NodeLabels.Texture"/> called on a sample node, a fleet's
/// silhouette from <see cref="FleetIcons"/>, the hull marks from <see cref="FleetEchelon"/>, and the
/// defence pips from <see cref="DefencePips"/>, which the renderer also calls. A legend that drew its
/// own idea of the markers would be one more thing to drift; the tests pin each table against the
/// rule it explains (FAC-570: MAP-1, HUD-9).</para>
///
/// <para>ASCII only, for the reason <see cref="MapText"/> gives.</para>
/// </summary>
internal static class MapLegend
{
    internal struct Relation
    {
        public byte Value;
        public string Word;
        public Relation(WireRelation value, string word) { Value = (byte)value; Word = word; }
    }

    /// <summary>Colour is the owner, on the map and on the HUD alike.</summary>
    internal static readonly Relation[] Relations =
    {
        new Relation(WireRelation.Own, "yours"),
        new Relation(WireRelation.Friendly, "friendly"),
        new Relation(WireRelation.Neutral, "neutral"),
        new Relation(WireRelation.Enemy, "enemy"),
        new Relation(WireRelation.Unknown, "nobody / unknown"),
    };

    internal struct Stage
    {
        public byte Value;
        public string Word;
        public Stage(WireNodeStage value, string word) { Value = (byte)value; Word = word; }
    }

    /// <summary>The shape around a site's picture: how built up it is.</summary>
    internal static readonly Stage[] Stages =
    {
        new Stage(WireNodeStage.Field, "field"),
        new Stage(WireNodeStage.Outpost, "outpost"),
        new Stage(WireNodeStage.Settlement, "settlement"),
        new Stage(WireNodeStage.Hub, "hub"),
        new Stage(WireNodeStage.Capital, "capital"),
    };

    /// <summary>A node the legend draws its picture for, by asking <see cref="NodeLabels.Texture"/>
    /// exactly as the renderer does.</summary>
    internal struct Site
    {
        public string Ore;
        public ushort Capabilities;
        public bool HasStation;
        public string Word;

        public Site(string ore, NodeLabels.Capability capabilities, bool hasStation, string word)
        {
            Ore = ore;
            Capabilities = (ushort)capabilities;
            HasStation = hasStation;
            Word = word;
        }

        public string Texture { get { return NodeLabels.Texture(Ore, true, Capabilities, HasStation); } }
    }

    /// <summary>The picture in the middle: ore first, then what stands there.</summary>
    internal static readonly Site[] Sites =
    {
        new Site("Iron", NodeLabels.Capability.None, false, "ore"),
        new Site("Platinum", NodeLabels.Capability.None, false, "rare ore"),
        new Site("Ice", NodeLabels.Capability.None, false, "ice"),
        new Site("", NodeLabels.Capability.Shipyard, true, "shipyard / station"),
        new Site("", NodeLabels.Capability.FuelDepot, true, "fuel"),
        new Site("", NodeLabels.Capability.Refinery, true, "industry"),
        new Site("", NodeLabels.Capability.FoodProcessor, true, "food"),
        new Site("", NodeLabels.Capability.Farm, true, "farm"),
        new Site("", NodeLabels.Capability.None, false, "empty"),
    };

    internal struct Mission
    {
        public FleetIcons.Glyph Glyph;
        public string Word;
        public Mission(FleetIcons.Glyph glyph, string word) { Glyph = glyph; Word = word; }
    }

    /// <summary>A fleet's silhouette is its mission family.</summary>
    internal static readonly Mission[] Missions =
    {
        new Mission(FleetIcons.Glyph.Raid, "raid"),
        new Mission(FleetIcons.Glyph.Guard, "guard"),
        new Mission(FleetIcons.Glyph.Patrol, "patrol"),
        new Mission(FleetIcons.Glyph.Trade, "trade"),
        new Mission(FleetIcons.Glyph.Haul, "haul"),
        new Mission(FleetIcons.Glyph.Mine, "mine"),
        new Mission(FleetIcons.Glyph.Generic, "other"),
    };

    internal struct HullBand
    {
        public int Min;
        public string Word;
        public HullBand(int min, string word) { Min = min; Word = word; }
    }

    /// <summary>The marks above a fleet, one entry per step of <see cref="FleetEchelon.For"/>.</summary>
    internal static readonly HullBand[] HullBands =
    {
        new HullBand(1, "1"),
        new HullBand(2, "2"),
        new HullBand(3, "3"),
        new HullBand(4, "4-6"),
        new HullBand(7, "7-11"),
        new HullBand(12, "12-17"),
        new HullBand(18, "18+"),
    };

    internal struct Defence
    {
        public byte Band;
        public string Word;
        public Defence(WireDefenceBand band, string word) { Band = (byte)band; Word = word; }
    }

    /// <summary>The pips above a station. No pips is both "undefended" and "not scanned"; the
    /// selection panel says which.</summary>
    internal static readonly Defence[] Defences =
    {
        new Defence(WireDefenceBand.Light, "light"),
        new Defence(WireDefenceBand.Contested, "contested"),
        new Defence(WireDefenceBand.Fortress, "fortress"),
    };

    /// <summary>Pips over a node marker for its scanned defence: the band less one, none when it
    /// has not been read. The renderer draws exactly this many.</summary>
    internal static int DefencePips(byte band)
    {
        return band == (byte)WireDefenceBand.Unknown ? 0 : band - 1;
    }

    /// <summary>The rings and reticles the map draws, in the order the legend lists them. The colour
    /// for each is the renderer's own constant.</summary>
    internal enum Ring
    {
        UnderAttack,
        Breached,
        DefendersHolding,
        SafeZoneDown,
        KeepOut,
        Selected,
        Planet,
        You,
    }

    internal static string RingWord(Ring ring)
    {
        switch (ring)
        {
            case Ring.UnderAttack: return "pulsing: attack or siege";
            case Ring.Breached: return "pulsing: shield down, raided";
            case Ring.DefendersHolding: return "steady: defenders holding";
            case Ring.SafeZoneDown: return "steady: safe zone off";
            case Ring.KeepOut: return "Expand keep-out (Exclusion)";
            case Ring.Selected: return "selected";
            case Ring.Planet: return "planet or moon";
            default: return "you";
        }
    }

    internal static readonly Ring[] Rings =
    {
        Ring.UnderAttack, Ring.Breached, Ring.DefendersHolding, Ring.SafeZoneDown,
        Ring.KeepOut, Ring.Selected, Ring.Planet, Ring.You,
    };

    internal struct ScannerKind
    {
        public byte Kind;
        public string Word;
        public ScannerKind(byte kind, string word) { Kind = kind; Word = word; }
    }

    /// <summary>The HUD scanner's place markers, by <c>ScannerContactKind</c> ordinal (HUD-9). The
    /// scanner draws simpler pictures than the map, so they need their own row.</summary>
    internal static readonly ScannerKind[] ScannerKinds =
    {
        new ScannerKind(0, "station"),
        new ScannerKind(1, "outpost"),
        new ScannerKind(2, "ore"),
        new ScannerKind(3, "rare ore"),
        new ScannerKind(4, "ice"),
        new ScannerKind(5, "refinery"),
        new ScannerKind(6, "fuel"),
    };

    /// <summary>The HUD lines that have no picture: the grey contact (HUD-7), the Alt gesture
    /// (HUD-9) and what SIG means (HUD-10).</summary>
    internal static readonly string[] ScannerNotes =
    {
        "Shown while seated at a ship's controls, in the map's colours and fleet shapes.",
        "Hold Alt for names and detail. (free) means unclaimed: yours to take.",
        "Grey without (free): not identified yet, or a grid nobody owns.",
        "SIG is how far away you can be detected; 1.0 is a typical ship. Quiet below 0.5, loud from 1.5, "
        + "lit up from 4. Thrust, antennas, weapons and jump drives raise it.",
    };

    /// <summary>Signature bands, either side of the model's 1.0 reference hull. Shared by the HUD
    /// readout's colour and its word, and by the legend's description of both.</summary>
    internal const double SignatureQuietBelow = 0.5;
    internal const double SignatureLoudFrom = 1.5;
    internal const double SignatureLitFrom = 4.0;

    /// <summary>The word beside <c>SIG 1.23</c> on the HUD (HUD-10): the number had no unit, scale or
    /// meaning on screen.</summary>
    internal static string SignatureWord(double signature)
    {
        if (signature < SignatureQuietBelow) return "quiet";
        if (signature < SignatureLoudFrom) return "normal";
        if (signature < SignatureLitFrom) return "loud";
        return "lit up";
    }

    internal const string Title = "Legend   (L to hide)";
    internal const string ColourHeading = "Colour: who owns it";
    internal const string RememberedNote = "faded: remembered, may be stale";
    internal const string StageHeading = "Shape: how built up";
    internal const string OutlineNote = "outline: owner not known yet";
    internal const string BlipNote = "blip: too far to tell";
    internal const string SiteHeading = "Picture: what is there";
    internal const string DefenceHeading = "Dots over a station: defence";
    internal const string DefenceNote = "none: undefended or not scanned (click it)";
    /// <summary>The store mark the renderer draws beside a station whose owner trades with players
    /// (FAC-575, MAP-13). Text rather than art: ASCII draws in any font, and needs no texture.</summary>
    internal const string StoreMark = "$";
    internal const string StoreNote = StoreMark + " beside a station: it trades with players";
    internal const string FleetHeading = "Fleet shape: what it is doing";
    internal const string GridWord = "ship or grid";
    internal const string HullHeading = "Marks over a fleet: ships";
    internal const string RingHeading = "Rings";
    /// <summary>The letters at the ends of a planet's axis, and what they and the map's own
    /// orientation mean (FAC-722).</summary>
    internal const string NorthMark = "N";
    internal const string SouthMark = "S";
    internal const string PoleNote = NorthMark + " and " + SouthMark + " on a planet: its poles. North is up.";
    internal const string ScannerHeading = "HUD scanner";
}
