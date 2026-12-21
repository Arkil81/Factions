namespace Factions.Core
{
    /// <summary>
    /// Every shock the engine can name (docs/world-shocks.md, Shock taxonomy). Persisted as its byte
    /// value in <c>shocks.json</c>, so the list is <b>append-only</b>: a value is never renumbered or
    /// reused, and a retired kind keeps its number. <see cref="None"/> is the unset value and is never a
    /// shock.
    ///
    /// <para>A kind declared here does nothing until <see cref="ShockDefinitions"/> carries a row for it:
    /// the engine considers only kinds with a definition.</para>
    /// </summary>
    public enum ShockKind : byte
    {
        None = 0,

        // Economic
        OreStrike = 1,
        OreBust = 2,
        CommodityBoom = 3,
        CommodityGlut = 4,
        CreditCrunch = 5,
        EasyMoney = 6,
        TradeRouteDisruption = 7,
        TechBreakthrough = 8,
        CashWindfall = 9,

        // Political
        DiplomaticIncident = 20,
        Rapprochement = 21,
        IdeologicalMovement = 22,
        AllianceRealignment = 23,
        Succession = 24,
        Unrest = 25,
        Secession = 26,
        FleetWindfall = 27,
        Defector = 28,
        AllianceInTheLap = 29,
        MassMutiny = 30,

        // Natural
        SolarStorm = 40,
        Blight = 41,
        MeteorShower = 42,
        Anomaly = 43,
    }
}
