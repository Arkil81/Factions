using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The voiced rows of the template table, and the contradiction rows. Which subject speaks in each
    /// cell is <see cref="NewsVoiceSelector.RoleOf"/>'s answer; a row here for a cell with no speaker
    /// role is never used.
    ///
    /// <para>Voice slots: <c>{speaker}</c> and <c>{rival}</c> are subject tags (the speaking side and
    /// the other side of a two-sided story); <c>{speakers}</c> is a word phrase for a speaker that is
    /// not a subject, never a tag; <c>{since}</c> is how long ago a claim was made. A voiced row names
    /// no faction outside the story's subjects: a bystander's identity travels in the item's source,
    /// not its headline.</para>
    /// </summary>
    public static partial class NewsTemplates
    {
        private static void AddVoicedRows(List<NewsTemplateRow> r)
        {
            // ---- successes, told by the winner ----
            // station-taken: {A} the winner speaks; {holding} names the station from the loser's side.
            Voiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Official, 2,
                "{A} command confirms the capture of {holding}.",
                "{A} officials hail the liberation of {holding}.");
            Voiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Bellicose, 2,
                "{A} boasts of seizing {holding} and warns others to keep their distance.",
                "{A} forces storm {holding}, promising more to come.");
            Voiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Business, 2,
                "{A} secures {holding}, saying it reopens the trade lanes.",
                "{A} takes over {holding} and promises business as usual.");
            Voiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Populist, 2,
                "{A} claims {holding} for its settlers, calling it a homecoming.",
                "{A} hails its settlers' arrival at {holding}.");
            // The same four when the station has a name; {taken} closes the sentence.
            NamedVoiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Official, 2,
                "{A} command confirms the capture of {taken}.",
                "{A} officials hail the liberation of {taken}.");
            NamedVoiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Bellicose, 2,
                "{A} warns others to keep their distance after seizing {taken}.",
                "{A} promises more to come after storming {taken}.");
            NamedVoiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Business, 2,
                "{A} says the trade lanes reopen as it secures {taken}.",
                "{A} promises business as usual after taking over {taken}.");
            NamedVoiced(r, NewsArchetype.StationTaken, 0, NewsVoice.Populist, 2,
                "{A} calls it a homecoming for its settlers as it claims {taken}.",
                "{A} settlers move in as its forces claim {taken}.");

            // faction-fallen: {B} the last to take ground from the fallen {A} speaks.
            Voiced(r, NewsArchetype.FactionFallen, 0, NewsVoice.Official, 2,
                "{B} officials declare the {A} regime finished.",
                "{B} command confirms that {A} has collapsed under its pressure.");
            Voiced(r, NewsArchetype.FactionFallen, 0, NewsVoice.Bellicose, 2,
                "{B} celebrates the end of {A} and warns its neighbours they could be next.",
                "{B} boasts it has broken {A} for good.");
            Voiced(r, NewsArchetype.FactionFallen, 0, NewsVoice.Business, 2,
                "{B} welcomes the end of {A}, promising stability for traders.");
            Voiced(r, NewsArchetype.FactionFallen, 0, NewsVoice.Populist, 2,
                "{B} hails the fall of {A} as a victory for ordinary settlers.");

            // pirates-routed: {A} the victor speaks about routing {B}. A claim: it records that {B}
            // holding a station again contradicts it.
            Voiced(r, NewsArchetype.PiratesRouted, 0, NewsVoice.Official, 2,
                "{A} officials claim to have rid the system of pirate strongholds.",
                "{A} command declares the system clear of {B} pirates.");
            Voiced(r, NewsArchetype.PiratesRouted, 0, NewsVoice.Bellicose, 2,
                "{A} boasts it has crushed {B} for good.",
                "{A} declares the pirates finished and dares {B} to return.");
            Voiced(r, NewsArchetype.PiratesRouted, 0, NewsVoice.Business, 2,
                "{A} declares the trade lanes safe after driving out {B}.");
            Voiced(r, NewsArchetype.PiratesRouted, 0, NewsVoice.Populist, 2,
                "{A} tells its settlers the {B} pirate menace is over.");

            // raid-destroyed: {A} the defender speaks about the {B} raiders.
            Voiced(r, NewsArchetype.RaidDestroyed, 0, NewsVoice.Official, 2,
                "{A} command reports {B}'s raiding party destroyed to the last ship.",
                "{A} officials praise their defenders after a raid by {B} is wiped out.");
            Voiced(r, NewsArchetype.RaidDestroyed, 0, NewsVoice.Bellicose, 2,
                "{A} warns {B} after destroying its raiders to the last ship.");
            Voiced(r, NewsArchetype.RaidDestroyed, 0, NewsVoice.Business, 2,
                "{A} assures traders its lanes are secure after a raid by {B} is destroyed.");
            Voiced(r, NewsArchetype.RaidDestroyed, 0, NewsVoice.Populist, 2,
                "{A} settlers celebrate as a raid by {B} is destroyed.");

            // ---- grievances, told by the wronged side ----
            // truce-broken: {B} the victim speaks about {A} the breaker.
            Voiced(r, NewsArchetype.TruceBroken, 0, NewsVoice.Official, 2,
                "{B} accuses {A} of treachery after an attack in breach of their truce.",
                "{B} officials condemn {A} for breaking their truce.");
            Voiced(r, NewsArchetype.TruceBroken, 0, NewsVoice.Bellicose, 2,
                "{B} vows revenge on {A} for breaking their truce.");
            Voiced(r, NewsArchetype.TruceBroken, 0, NewsVoice.Business, 2,
                "{B} warns that the truce {A} broke endangered every trade lane.");
            Voiced(r, NewsArchetype.TruceBroken, 0, NewsVoice.Populist, 2,
                "{B} settlers denounce the {A} betrayal as their truce collapses.");

            // convoy-plundered: {B} the convoy's owner speaks about {A} the raider.
            Voiced(r, NewsArchetype.ConvoyPlundered, 0, NewsVoice.Official, 2,
                "{B} officials condemn the plunder of a convoy by {A} raiders.");
            Voiced(r, NewsArchetype.ConvoyPlundered, 0, NewsVoice.Bellicose, 2,
                "{B} promises retribution after {A} raiders loot a convoy.");
            Voiced(r, NewsArchetype.ConvoyPlundered, 0, NewsVoice.Business, 2,
                "{B} traders demand protection after {A} raiders loot a convoy.",
                "{B} merchants count their losses after a convoy falls to {A}.");
            Voiced(r, NewsArchetype.ConvoyPlundered, 0, NewsVoice.Populist, 2,
                "{B} blames {A} raiders for empty shelves after a convoy is plundered.");

            // ---- hoard: {A} the hoarder, told by a bystander named only as {speakers} ----
            Trend(r, NewsArchetype.Hoard, 1, NewsVoice.Populist, 1,
                "{speakers} accuse {A} of sitting on the system's money.",
                "Murmurs grow among {speakers} over the swelling {A} treasury.");
            Trend(r, NewsArchetype.Hoard, 2, NewsVoice.Populist, 1,
                "Tensions rise over {speakers} blaming {A} for hoarding money, stagnating the economy.",
                "{speakers} blame {A} for the credit drought.");
            Trend(r, NewsArchetype.Hoard, 3, NewsVoice.Populist, 1,
                "{speakers} call for {A}'s reserves to be seized as the money crisis deepens.",
                "Anger boils over as {speakers} say {A} is strangling the economy.");
            Trend(r, NewsArchetype.Hoard, 1, NewsVoice.Business, 1,
                "{speakers} note {A} reserves drawing credit out of circulation.");
            Trend(r, NewsArchetype.Hoard, 2, NewsVoice.Business, 1,
                "{A} reserves swell as {speakers} complain of a credit drought.");
            Trend(r, NewsArchetype.Hoard, 3, NewsVoice.Business, 1,
                "{speakers} warn of a credit crisis while {A} holds the system's money.");
            Trend(r, NewsArchetype.Hoard, 1, NewsVoice.Bellicose, 1,
                "{speakers} accuse {A} of buying power with hoarded money.");
            Trend(r, NewsArchetype.Hoard, 2, NewsVoice.Bellicose, 1,
                "{speakers} warn that the {A} hoard is a war chest.");
            Trend(r, NewsArchetype.Hoard, 3, NewsVoice.Bellicose, 1,
                "{speakers} call the {A} hoard a threat to every faction.");
            Add(r, NewsArchetype.Hoard, 3, NewsCandidateKind.Ongoing, NewsVoice.Populist, "tightening", 1,
                "{A}'s grip on the system's money tightens, {AgeBand} into the crisis.");
            Add(r, NewsArchetype.Hoard, 3, NewsCandidateKind.Ongoing, NewsVoice.Business, "tightening", 1,
                "{AgeBand} into the crisis, {speakers} see no end to {A}'s hold on the money supply.");

            // ---- border from stage 2: the sides take turns; {speaker} speaks about {rival} ----
            Trend(r, NewsArchetype.Border, 2, NewsVoice.Official, 2,
                "{speaker} accuses {rival} of provocations along the frontier.",
                "{speaker} officials protest {rival} incursions on the border.");
            Trend(r, NewsArchetype.Border, 3, NewsVoice.Official, 2,
                "{speaker} command names {rival} the aggressor as the border war widens.",
                "{speaker} officials say the war with {rival} was forced upon them.");
            Trend(r, NewsArchetype.Border, 2, NewsVoice.Bellicose, 2,
                "{speaker} warns {rival} to pull back from the frontier or face the consequences.");
            Trend(r, NewsArchetype.Border, 3, NewsVoice.Bellicose, 2,
                "{speaker} vows to drive {rival} from the frontier.");
            Trend(r, NewsArchetype.Border, 2, NewsVoice.Business, 2,
                "{speaker} complains that {rival} skirmishes are choking trade on the frontier.");
            Trend(r, NewsArchetype.Border, 3, NewsVoice.Business, 2,
                "{speaker} blames {rival} for a war that has closed the trade lanes.");
            Trend(r, NewsArchetype.Border, 2, NewsVoice.Populist, 2,
                "{speaker} settlers accuse {rival} of harassment along the frontier.");
            Trend(r, NewsArchetype.Border, 3, NewsVoice.Populist, 2,
                "{speaker} calls on its settlers to stand firm against {rival}.");

            // ---- fortunes expanding: {A} tells its own gains ----
            Trend(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, NewsVoice.Official, 1,
                "{A} officials hail a season of expansion.",
                "{A} command reports its holdings growing by the day.");
            Trend(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, NewsVoice.Bellicose, 1,
                "{A} boasts that its banners fly over ever more stations.");
            Trend(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, NewsVoice.Business, 1,
                "{A} touts new markets as its holdings grow.");
            Trend(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, NewsVoice.Populist, 1,
                "{A} welcomes settlers to its growing frontier.");

            // ---- piracy subsiding: {A}, the faction that stopped most raids, claims the credit ----
            Add(r, NewsArchetype.Piracy, 1, NewsCandidateKind.Resolved, NewsVoice.Official, null, 1,
                "{A} command credits its patrols as pirate attacks die down.",
                "{A} officials announce a crackdown that has the pirates in retreat.");
            Add(r, NewsArchetype.Piracy, 1, NewsCandidateKind.Resolved, NewsVoice.Bellicose, null, 1,
                "{A} claims the pirates have learned to fear its guns.");
            Add(r, NewsArchetype.Piracy, 1, NewsCandidateKind.Resolved, NewsVoice.Business, null, 1,
                "{A} declares the lanes safe again as pirate attacks fade.");
            Add(r, NewsArchetype.Piracy, 1, NewsCandidateKind.Resolved, NewsVoice.Populist, null, 1,
                "{A} tells its settlers the pirate raids are over.");

            // ---- trade-ties: the partners take turns; {speaker} speaks about {rival} ----
            Trend(r, NewsArchetype.TradeTies, 1, NewsVoice.Business, 2,
                "{speaker} hails booming trade with {rival}.",
                "{speaker} merchants report record business with {rival}.");
            Trend(r, NewsArchetype.TradeTies, 1, NewsVoice.Official, 2,
                "{speaker} officials praise their growing trade with {rival}.");
            Trend(r, NewsArchetype.TradeTies, 1, NewsVoice.Populist, 2,
                "{speaker} settlers welcome the goods flowing in from {rival}.");

            // ---- insolvent: a bystander, named only as {speakers}, on {A}'s empty treasury ----
            Trend(r, NewsArchetype.Insolvent, 1, NewsVoice.Business, 1,
                "{speakers} warn that {A} can no longer pay its way.",
                "{speakers} write off {A} as its treasury runs dry.");
            Trend(r, NewsArchetype.Insolvent, 1, NewsVoice.Populist, 1,
                "{speakers} mock the empty {A} treasury.");
            Trend(r, NewsArchetype.Insolvent, 1, NewsVoice.Bellicose, 1,
                "{speakers} say a bankrupt {A} is ripe for the taking.");
            Add(r, NewsArchetype.Insolvent, 1, NewsCandidateKind.Ongoing, NewsVoice.Business, NewsMomentum.Stuck, 1,
                "{AgeBand} on, {speakers} see no way out for the bankrupt {A}.");
            Add(r, NewsArchetype.Insolvent, 1, NewsCandidateKind.Ongoing, NewsVoice.Business, NewsMomentum.Deepening, 1,
                "{speakers} warn that {A}'s money troubles are only getting worse.");
            // recovered: {A} tells it.
            Add(r, NewsArchetype.Insolvent, 1, NewsCandidateKind.Resolved, NewsVoice.Official, null, 1,
                "{A} officials declare its finances restored.");
            Add(r, NewsArchetype.Insolvent, 1, NewsCandidateKind.Resolved, NewsVoice.Business, null, 1,
                "{A} announces its treasury is back in the black.");

            // ---- contradictions: the wire reports a claim's reversal ----
            // pirates-routed: {A} made the claim, {B} the pirates who hold a station again.
            Add(r, NewsArchetype.PiratesRouted, 0, NewsCandidateKind.Contradiction, NewsVoice.Wire, null, 2,
                "{B} raiders resurface {since} after {A} declared the system clear.",
                "{B} is back, {since} after {A} claimed the pirates were finished.",
                "So much for the {A} victory: {B} pirates hold a station again, {since} on.");
        }

        private static void Voiced(List<NewsTemplateRow> r, NewsArchetype a, int stage, NewsVoice voice, int arity, params string[] variants)
        {
            Add(r, a, stage, NewsCandidateKind.Event, voice, null, arity, variants);
        }

        private static void Trend(List<NewsTemplateRow> r, NewsArchetype a, int stage, NewsVoice voice, int arity, params string[] variants)
        {
            Add(r, a, stage, NewsCandidateKind.Stage, voice, null, arity, variants);
        }
    }
}
