using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The world-shock rows of the template table (docs/world-shocks.md, Reporting through the news
    /// desk). Each row's stage is the <see cref="ShockKind"/>'s byte value and its arity is
    /// <see cref="ShockStories.Arity"/>, so the rows and the candidates <see cref="ShockStories"/> makes
    /// agree by construction.
    ///
    /// <para>Slot conventions per kind: <c>{A}</c> the target (the recipient of a windfall, the faction a
    /// harm hits); a pair's <c>{B}</c> the other party; a realignment's <c>{B}</c> the neighbour it warms
    /// to and <c>{C}</c> the one it sours on; a defection's <c>{A}</c> the faction losing ground and
    /// <c>{B}</c> the one gaining it; <c>{commodity}</c> a commodity's name in words. No row carries a
    /// figure, a node or a place beyond a faction's own space.</para>
    ///
    /// <para>A warning is a forecast and is worded as one. An onset states what has begun. An end holds
    /// whatever ended the shock (it ran its course, a breaker cut it, the operator cancelled it), so it
    /// states the return to normal and not its cause. A called-off warning says the feared or hoped-for
    /// event did not come. A fleet windfall is an event, never a strength.</para>
    /// </summary>
    public static partial class NewsTemplates
    {
        private static void AddShockRows(List<NewsTemplateRow> r)
        {
            // ---- economic ----
            Shock(r, ShockKind.OreStrike,
                new[] { "Prospectors in {A} space report promising signs of new seams.",
                        "Survey crews hint at rich ground in {A} space." },
                new[] { "Miners report rich new seams in {A} space.",
                        "{A} miners strike rich new seams.",
                        "Ore strike: {A} space turns up rich new deposits." },
                new[] { "Ore output in {A} space settles as the new seams thin.",
                        "The {A} ore boom winds down." },
                new[] { "The promised seams in {A} space come to nothing.",
                        "Hopes of new seams in {A} space fade." });
            Shock(r, ShockKind.OreBust,
                new[] { "Miners in {A} space warn that their seams are running thin.",
                        "Assayers report falling ore grades across {A} space." },
                new[] { "Seams fail across {A} space as ore output falls.",
                        "{A} mines falter as the seams run thin.",
                        "Ore output slumps in {A} space." },
                new[] { "Ore output in {A} space recovers.",
                        "{A} mines return to form." },
                new[] { "Fears for the {A} mines prove unfounded.",
                        "The seams in {A} space hold after all." });
            Shock(r, ShockKind.CommodityBoom,
                new[] { "Traders expect demand for {commodity} to climb.",
                        "Buyers are quietly stockpiling {commodity}." },
                new[] { "Demand for {commodity} soars across the system.",
                        "Stations bid for {commodity} as demand soars." },
                new[] { "Demand for {commodity} returns to normal.",
                        "The rush for {commodity} subsides." },
                new[] { "The expected rush for {commodity} fails to come.",
                        "Demand for {commodity} stays flat after all." });
            Shock(r, ShockKind.CommodityGlut,
                new[] { "Traders warn that {commodity} is piling up in the warehouses.",
                        "Brokers expect {commodity} to flood the market." },
                new[] { "Glut: stations want far less {commodity} than they hold.",
                        "Demand for {commodity} collapses as the market is flooded." },
                new[] { "The {commodity} glut clears.",
                        "Markets absorb the surplus {commodity}." },
                new[] { "The feared {commodity} glut does not come.",
                        "Warehouses clear their {commodity} before any glut sets in." });
            Shock(r, ShockKind.CreditCrunch,
                new[] { "Bankers warn that credit is about to tighten.",
                        "Lenders grow nervous as the central bank weighs its reserves." },
                new[] { "Credit tightens as the central bank shores up its reserves.",
                        "Credit squeeze: the central bank holds on to its reserves." },
                new[] { "The credit squeeze eases.",
                        "Credit flows again as the squeeze lifts." },
                new[] { "The feared credit squeeze does not come.",
                        "Bankers relax as the threat of tighter credit passes." });
            Shock(r, ShockKind.EasyMoney,
                new[] { "The central bank is said to be ready to loosen credit.",
                        "Bankers hint at cheaper money ahead." },
                new[] { "Easy money: the central bank loosens its reserves.",
                        "The central bank opens the taps as credit loosens." },
                new[] { "The spell of easy money ends.",
                        "Credit returns to its usual terms." },
                new[] { "Hopes of easy money fade.",
                        "The central bank keeps its reserves as they were." });
            Shock(r, ShockKind.TradeRouteDisruption,
                new[] { "Pilots report trouble brewing on the trade lanes.",
                        "Convoy masters warn of danger gathering along the lanes." },
                new[] { "Trouble on the lanes puts convoys at risk.",
                        "The trade lanes turn dangerous, and convoy masters raise their rates." },
                new[] { "The trade lanes calm down.",
                        "Convoys run easier as the trouble on the lanes subsides." },
                new[] { "The feared trouble on the lanes does not come.",
                        "The lanes stay quiet after all." });
            Shock(r, ShockKind.TechBreakthrough,
                new[] { "{A} engineers are said to be close to a breakthrough.",
                        "Rumours spread of new extraction methods in {A} workshops." },
                new[] { "{A} engineers unveil new extraction methods.",
                        "Breakthrough in {A} workshops lifts mining output." },
                new[] { "Rivals catch up with the new {A} extraction methods.",
                        "The {A} edge in extraction fades." },
                new[] { "The rumoured {A} breakthrough does not come.",
                        "{A} workshops fail to deliver the promised breakthrough." });
            Shock(r, ShockKind.CashWindfall,
                new[] { "Word spreads of fresh funds bound for {A}.",
                        "{A} is said to be expecting an inflow of credit." },
                new[] { "{A} receives a windfall of credit.",
                        "Fresh money pours into the {A} treasury." },
                new[] { "Talk of the {A} windfall fades.",
                        "The {A} windfall slips from the headlines." },
                new[] { "The rumoured funds for {A} never arrive.",
                        "No windfall for {A} after all." });

            // ---- political ----
            Shock(r, ShockKind.DiplomaticIncident,
                new[] { "Relations between {A} and {B} grow strained.",
                        "Diplomats warn of friction between {A} and {B}." },
                new[] { "Diplomatic incident sours relations between {A} and {B}.",
                        "{A} and {B} trade insults after a diplomatic incident." },
                new[] { "Tempers cool between {A} and {B}.",
                        "The row between {A} and {B} blows over." },
                new[] { "The friction between {A} and {B} eases before it boils over.",
                        "{A} and {B} step back from a diplomatic row." });
            Shock(r, ShockKind.Rapprochement,
                new[] { "Envoys from {A} and {B} are said to be talking.",
                        "Back channels open between {A} and {B}." },
                new[] { "{A} and {B} move to mend relations.",
                        "Thaw between {A} and {B} as envoys strike a warmer tone." },
                new[] { "The thaw between {A} and {B} runs its course.",
                        "Relations between {A} and {B} settle back to the usual." },
                new[] { "Talks between {A} and {B} come to nothing.",
                        "The hoped-for thaw between {A} and {B} does not come." });
            Shock(r, ShockKind.IdeologicalMovement,
                new[] { "Agitators rally opinion against {A}.",
                        "Talk of a movement against {A} spreads across the system." },
                new[] { "Opinion across the system turns against {A}.",
                        "Movement against {A} sweeps the system." },
                new[] { "The movement against {A} loses steam.",
                        "Opinion of {A} softens as the movement fades." },
                new[] { "The movement against {A} fizzles before it starts.",
                        "Agitation against {A} dies down." });
            Shock(r, ShockKind.AllianceRealignment,
                new[] { "{A} diplomats are said to be rethinking ties with {B} and {C}.",
                        "Observers expect {A} to warm to {B} and cool on {C}." },
                new[] { "{A} warms to {B} and cools on {C}.",
                        "{A} realigns, courting {B} at the expense of {C}." },
                new[] { "The shift in {A} ties with {B} and {C} settles.",
                        "{A} relations with {B} and {C} drift back to the usual." },
                new[] { "{A} keeps its course between {B} and {C}.",
                        "No realignment after all: {A} stays where it stood with {B} and {C}." });
            Shock(r, ShockKind.Succession,
                null,
                new[] { "Succession crisis grips {A}.",
                        "{A} leadership changes hands amid uncertainty." },
                new[] { "The new {A} leadership settles in.",
                        "{A} emerges from its succession." },
                null);
            Shock(r, ShockKind.Unrest,
                new[] { "Discontent simmers on the outskirts of {A} space.",
                        "Reports of unrest trickle in from the outlying {A} stations." },
                new[] { "Unrest spreads through the outlying {A} stations.",
                        "Restless crews strain the {A} hold on its backwater." },
                new[] { "Calm returns to the outlying {A} stations.",
                        "The unrest on the {A} frontier dies down." },
                new[] { "The discontent on the outskirts of {A} space dies down.",
                        "The feared unrest in {A} space does not come." });
            Shock(r, ShockKind.Secession,
                null,
                new[] { "Outlying stations break away from {A}.",
                        "{A} loses outposts to an independence movement." },
                new[] { "Calm returns to {A} after the breakaway.",
                        "The dust settles on the breakaway from {A}." },
                null);
            Shock(r, ShockKind.FleetWindfall,
                new[] { "Shipyard rumours tie unknown hulls to {A}.",
                        "Unmarked hulls are said to be heading for {A}." },
                new[] { "{A} is flying hulls nobody has seen before.",
                        "New hulls appear in {A} colours, origin unknown." },
                new[] { "Talk of the new {A} hulls dies down.",
                        "The mystery of the new {A} hulls fades from the headlines." },
                new[] { "The rumoured hulls for {A} never appear.",
                        "No new hulls for {A} after all." });
            Shock(r, ShockKind.Defector,
                null,
                new[] { "{A} suffers a defection to {B}.",
                        "Defection: ground held by {A} goes over to {B}." },
                new[] { "The stir over the defection from {A} to {B} dies down.",
                        "{A} and {B} settle after the defection." },
                null);
            Shock(r, ShockKind.AllianceInTheLap,
                new[] { "{A} envoys are reported in talks with distant {B}.",
                        "Unexpected overtures pass between {A} and {B}." },
                new[] { "{A} finds an unexpected friend in {B}.",
                        "Distant {B} extends a hand to {A}." },
                new[] { "The courtship between {A} and {B} runs its course.",
                        "The warmth between {A} and {B} cools to the usual." },
                new[] { "The overtures between {A} and {B} come to nothing.",
                        "No friendship between {A} and {B} after all." });

            Shock(r, ShockKind.MassMutiny,
                new[] { "Garrisons across {A} space are said to be refusing orders.",
                        "Talk of mutiny spreads through the {A} garrisons." },
                new[] { "Mass mutiny: {A} garrisons turn pirate and take their stations with them.",
                        "{A} loses stations and warships as its garrisons mutiny." },
                new[] { "The wave of mutinies in {A} space is over.",
                        "Order returns to the garrisons {A} has left." },
                new[] { "The {A} garrisons stay loyal after all.",
                        "The feared mutiny in {A} space does not come." });

            // ---- natural ----
            Shock(r, ShockKind.SolarStorm,
                new[] { "Observatories warn of rising solar activity.",
                        "Astronomers track growing unrest on the star's surface." },
                new[] { "Solar storm sweeps the system.",
                        "Solar flares batter the system; miners and pilots take cover." },
                new[] { "The solar storm passes.",
                        "Solar activity subsides." },
                new[] { "The solar activity subsides without a storm.",
                        "The feared solar storm does not come." });
            Shock(r, ShockKind.Blight,
                new[] { "Farmers report a creeping disease in the fields.",
                        "Agronomists warn of blight spreading through the farms." },
                new[] { "Blight strikes the farms.",
                        "Crops wither as blight spreads." },
                new[] { "The blight burns itself out.",
                        "The farms recover from the blight." },
                new[] { "The feared blight does not come.",
                        "The fields stay healthy after all." });
            Shock(r, ShockKind.MeteorShower,
                new[] { "Observatories warn of a debris stream crossing the system.",
                        "Astronomers predict a heavy meteor season." },
                new[] { "Meteor showers rake the system.",
                        "Meteor storm sends miners and pilots for cover." },
                new[] { "The meteor showers pass.",
                        "Skies clear as the meteor showers end." },
                new[] { "The debris stream passes the system by.",
                        "The feared meteor showers do not come." });
            Shock(r, ShockKind.Anomaly,
                new[] { "Survey drones pick up strange readings near {A} space.",
                        "Scanners near {A} space register an unexplained signal." },
                new[] { "Prospectors find a rich anomaly near {A} space.",
                        "Unclaimed ground of rare richness appears near {A} space." },
                new[] { "The anomaly near {A} space fades.",
                        "The rich anomaly near {A} space is played out." },
                new[] { "The strange readings near {A} space fade.",
                        "The signal near {A} space turns out to be nothing." });

            // ---- voiced onsets: a windfall told by its recipient, a harm by the faction it hits ----
            ShockVoiced(r, ShockKind.OreStrike, NewsVoice.Official,
                "{A} officials hail rich new seams in their space.");
            ShockVoiced(r, ShockKind.OreStrike, NewsVoice.Business,
                "{A} promises a flood of ore from its new seams.");
            ShockVoiced(r, ShockKind.TechBreakthrough, NewsVoice.Official,
                "{A} officials unveil a breakthrough in extraction.");
            ShockVoiced(r, ShockKind.TechBreakthrough, NewsVoice.Business,
                "{A} touts new methods that lift its mining output.");
            ShockVoiced(r, ShockKind.CashWindfall, NewsVoice.Official,
                "{A} officials welcome a windfall for their treasury.");
            ShockVoiced(r, ShockKind.FleetWindfall, NewsVoice.Official,
                "{A} command confirms new hulls have joined its fleet.");
            ShockVoiced(r, ShockKind.FleetWindfall, NewsVoice.Bellicose,
                "{A} parades new hulls and dares its rivals to test them.");
            ShockVoiced(r, ShockKind.Anomaly, NewsVoice.Official,
                "{A} officials report a rich anomaly near their space.");
            ShockVoiced(r, ShockKind.Anomaly, NewsVoice.Business,
                "{A} prospectors eye a rich anomaly near their space.");

            ShockVoiced(r, ShockKind.OreBust, NewsVoice.Official,
                "{A} officials insist the failing seams are a passing setback.");
            ShockVoiced(r, ShockKind.OreBust, NewsVoice.Business,
                "{A} warns traders of lean times as its seams fail.");
            ShockVoiced(r, ShockKind.IdeologicalMovement, NewsVoice.Official,
                "{A} officials dismiss the movement against them as agitation.");
            ShockVoiced(r, ShockKind.IdeologicalMovement, NewsVoice.Populist,
                "{A} accuses outside agitators of turning opinion against it.");
            ShockVoiced(r, ShockKind.Unrest, NewsVoice.Official,
                "{A} officials promise order on their outlying stations.");
            ShockVoiced(r, ShockKind.Unrest, NewsVoice.Bellicose,
                "{A} vows to crush the unrest on its outlying stations.");
            ShockVoiced(r, ShockKind.Secession, NewsVoice.Official,
                "{A} officials denounce the breakaway of their outposts.");
            ShockVoiced(r, ShockKind.Secession, NewsVoice.Bellicose,
                "{A} vows to bring its breakaway outposts back.");
            ShockVoiced(r, ShockKind.MassMutiny, NewsVoice.Official,
                "{A} officials promise trials for the mutinous garrisons.");
            ShockVoiced(r, ShockKind.MassMutiny, NewsVoice.Bellicose,
                "{A} vows to hunt down every mutinous garrison.");
        }

        /// <summary>The wire rows of one kind: warning (event), onset (event), end (resolved) and the
        /// warning called off (contradiction). A null set adds no row: an unannounced kind has no warning
        /// and nothing to call off.</summary>
        private static void Shock(List<NewsTemplateRow> r, ShockKind kind, string[] warning, string[] onset,
                                  string[] end, string[] calledOff)
        {
            int stage = (byte)kind;
            int arity = ShockStories.Arity(kind);
            if (warning != null) Add(r, NewsArchetype.ShockWarning, stage, NewsCandidateKind.Event, NewsVoice.Wire, null, arity, warning);
            if (onset != null) Add(r, NewsArchetype.ShockBegins, stage, NewsCandidateKind.Event, NewsVoice.Wire, null, arity, onset);
            if (end != null) Add(r, NewsArchetype.ShockEnds, stage, NewsCandidateKind.Resolved, NewsVoice.Wire, null, arity, end);
            if (calledOff != null) Add(r, NewsArchetype.ShockWarning, stage, NewsCandidateKind.Contradiction, NewsVoice.Wire, null, arity, calledOff);
        }

        private static void ShockVoiced(List<NewsTemplateRow> r, ShockKind kind, NewsVoice voice, params string[] variants)
        {
            Add(r, NewsArchetype.ShockBegins, (byte)kind, NewsCandidateKind.Event, voice, null, ShockStories.Arity(kind), variants);
        }
    }
}
