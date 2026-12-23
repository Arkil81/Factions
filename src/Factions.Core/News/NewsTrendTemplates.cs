using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The trend, long-running and standing rows of the template table, the <c>bank-policy</c> rows, and
    /// the repeated <c>station-taken</c> row. Momentum classes are relative to the subjects in slot order
    /// (<see cref="NewsMomentum"/>); a resolution's stage is the stage it left.
    /// </summary>
    public static partial class NewsTemplates
    {
        private static void BuildTrends(List<NewsTemplateRow> r)
        {
            const NewsVoice W = NewsVoice.Wire;
            const NewsCandidateKind Stage = NewsCandidateKind.Stage;
            const NewsCandidateKind Resolved = NewsCandidateKind.Resolved;
            const NewsCandidateKind Ongoing = NewsCandidateKind.Ongoing;
            const NewsCandidateKind Tide = NewsCandidateKind.Tide;

            // station-taken, several merged while queued: {A} winner, {B} loser, {count} a word.
            r.Add(new NewsTemplateRow
            {
                Archetype = NewsArchetype.StationTaken, Stage = 0, Kind = NewsCandidateKind.Event, Voice = W,
                Arity = 2, Repeated = true,
                Variants = new[]
                {
                    "{A} seizes {count} stations from {B}.",
                    "{count} {B} stations fall to {A} in quick succession.",
                    "{A} forces take {count} stations from {B}.",
                },
            });
            // The same when every one of them has a name: {stations} lists them.
            r.Add(new NewsTemplateRow
            {
                Archetype = NewsArchetype.StationTaken, Stage = 0, Kind = NewsCandidateKind.Event, Voice = W,
                Arity = 2, Repeated = true, Named = true,
                Variants = new[]
                {
                    "{A} seizes {count} stations from {B}: {stations}.",
                    "{A} forces take {count} stations from {B}: {stations}.",
                },
            });

            // ---- hoard: {A} the hoarder, {shareWord} the stage's word ----
            Add(r, NewsArchetype.Hoard, 1, Stage, W, null, 1,
                "{A} now holds {shareWord} of the system's money.",
                "Observers note {A}'s growing hold on the system's money.",
                "{A} reserves swell to {shareWord} of the money in circulation.");
            Add(r, NewsArchetype.Hoard, 2, Stage, W, null, 1,
                "{A} now holds {shareWord} of the system's money.",
                "Rivals grumble as {A} sits on {shareWord} of the system's money.",
                "Resentment grows over {A}'s hoarded reserves.");
            Add(r, NewsArchetype.Hoard, 3, Stage, W, null, 1,
                "Credit crisis: {A} holds {shareWord} of the system's money.",
                "Money runs dry across the system as {A} hoards {shareWord} of it.",
                "{A} now sits on {shareWord} of the system's money, and trade is starving.");
            Add(r, NewsArchetype.Hoard, 1, Stage, W, NewsMomentum.Eased, 1,
                "Resentment over {A}'s reserves fades as its share slips to {shareWord}.",
                "{A}'s hoard shrinks back to {shareWord} of the system's money.");
            Add(r, NewsArchetype.Hoard, 2, Stage, W, NewsMomentum.Eased, 1,
                "The money crisis eases, though {A} still holds {shareWord}.",
                "{A} releases some of its hoard but keeps {shareWord} of the system's money.");
            Stages(r, NewsArchetype.Hoard, Resolved, null, 1, new[] { 1, 2, 3 },
                "{A}'s hold on the system's money loosens.",
                "Money flows again as {A}'s reserves shrink.");
            Stages(r, NewsArchetype.Hoard, Ongoing, NewsMomentum.Tightening, 1, new[] { 1, 2, 3 },
                "{A}'s grip on the system's money tightens, {AgeBand} into the hoarding.",
                "{A} keeps drawing in money: it now holds {shareWord} of it.");
            Stages(r, NewsArchetype.Hoard, Ongoing, NewsMomentum.Holding, 1, new[] { 1, 2, 3 },
                "{AgeBand} on, {A} still holds {shareWord} of the system's money.",
                "{A}'s reserves hold steady at {shareWord} of the system's money.");
            Stages(r, NewsArchetype.Hoard, Ongoing, NewsMomentum.Easing, 1, new[] { 1, 2, 3 },
                "{A}'s grip on the system's money eases, though it still holds {shareWord}.",
                "{A} lets some money back into circulation, {AgeBand} into the hoarding.");
            Stages(r, NewsArchetype.Hoard, Tide, NewsMomentum.Tightening, 1, new[] { 1, 2, 3 },
                "{A} reverses course and draws money in again.",
                "After {AgeBand} of easing, {A}'s reserves are climbing once more.");
            Stages(r, NewsArchetype.Hoard, Tide, NewsMomentum.Easing, 1, new[] { 1, 2, 3 },
                "After {AgeBand}, {A}'s hold on the system's money finally begins to ease.",
                "The tide turns: {A}'s reserves start to shrink.");

            // ---- border: {A} and {B} in tag order ----
            Add(r, NewsArchetype.Border, 1, Stage, W, null, 2,
                "Border disputes between {A} and {B}.",
                "Tension builds along the {A}-{B} frontier.",
                "{A} and {B} trade accusations over contested space.");
            Add(r, NewsArchetype.Border, 2, Stage, W, null, 2,
                "Skirmishes flare between {A} and {B}.",
                "Shots exchanged as the {A}-{B} border dispute turns violent.",
                "{A} and {B} clash along their contested border.");
            Add(r, NewsArchetype.Border, 3, Stage, W, null, 2,
                "Open war breaks out between {A} and {B}.",
                "The {A}-{B} border dispute has become a war.",
                "{A} and {B} are at war.");
            Add(r, NewsArchetype.Border, 1, Stage, W, NewsMomentum.Eased, 2,
                "Fighting stops along the {A}-{B} border, though the dispute remains.",
                "The {A}-{B} clashes end; the border stays contested.");
            Add(r, NewsArchetype.Border, 2, Stage, W, NewsMomentum.Eased, 2,
                "The {A}-{B} war dies down to border skirmishes.",
                "Open war between {A} and {B} gives way to sporadic clashes.");
            Add(r, NewsArchetype.Border, 1, Resolved, W, null, 2,
                "The border dispute between {A} and {B} cools.",
                "Tension eases along the {A}-{B} frontier.");
            Add(r, NewsArchetype.Border, 2, Resolved, W, null, 2,
                "Fighting dies down along the {A}-{B} border.",
                "The skirmishing between {A} and {B} has stopped.");
            Add(r, NewsArchetype.Border, 3, Resolved, W, null, 2,
                "The guns fall silent between {A} and {B}.",
                "The war between {A} and {B} is over.");
            Add(r, NewsArchetype.Border, 2, Ongoing, W, NewsMomentum.AGaining, 2,
                "Clashes continue on the {A}-{B} border, with {A} {adverb} gaining ground.",
                "{AgeBand} into the skirmishing, {A} edges ahead of {B}.");
            Add(r, NewsArchetype.Border, 2, Ongoing, W, NewsMomentum.BGaining, 2,
                "Clashes continue on the {A}-{B} border, with {B} {adverb} gaining ground.",
                "{AgeBand} into the skirmishing, {B} edges ahead of {A}.");
            Add(r, NewsArchetype.Border, 2, Ongoing, W, NewsMomentum.Stalemate, 2,
                "The {A}-{B} border stays tense, {AgeBand} into the skirmishing.",
                "Neither {A} nor {B} gives ground in their border clashes.");
            Add(r, NewsArchetype.Border, 3, Ongoing, W, NewsMomentum.AGaining, 2,
                "War still rages between {B} and {A}, with {A} {adverb} gaining more ground.",
                "{AgeBand} into the war, {A} {adverb} pushes {B} back.");
            Add(r, NewsArchetype.Border, 3, Ongoing, W, NewsMomentum.BGaining, 2,
                "War still rages between {A} and {B}, with {B} {adverb} gaining more ground.",
                "{AgeBand} into the war, {B} {adverb} pushes {A} back.");
            Add(r, NewsArchetype.Border, 3, Ongoing, W, NewsMomentum.Stalemate, 2,
                "{AgeBand} on, neither {A} nor {B} can break the deadlock.",
                "The war between {A} and {B} grinds on, neither side gaining ground.");
            Stages(r, NewsArchetype.Border, Tide, NewsMomentum.AGaining, 2, new[] { 2, 3 },
                "{A} claws back ground from {B} after {AgeBand} of retreat.",
                "The tide turns: {A} now presses {B}.");
            Stages(r, NewsArchetype.Border, Tide, NewsMomentum.BGaining, 2, new[] { 2, 3 },
                "{B} claws back ground from {A} after {AgeBand} of retreat.",
                "The tide turns: {B} now presses {A}.");

            // ---- war-weary: {A} and {B} in tag order ----
            Add(r, NewsArchetype.WarWeary, 1, Stage, W, null, 2,
                "War-weariness grows between {A} and {B}.",
                "Neither {A} nor {B} shows much appetite for more fighting.");
            Add(r, NewsArchetype.WarWeary, 2, Stage, W, null, 2,
                "{A} and {B} are exhausted by their war.",
                "Exhaustion sets in as the {A}-{B} war drags on.");
            Add(r, NewsArchetype.WarWeary, 1, Stage, W, NewsMomentum.Eased, 2,
                "{A} and {B} recover some strength, though the war still weighs on them.",
                "The exhaustion between {A} and {B} eases a little.");
            Stages(r, NewsArchetype.WarWeary, Resolved, null, 2, new[] { 1, 2 },
                "The strain of war lifts between {A} and {B}.",
                "{A} and {B} recover from their war.");
            Stages(r, NewsArchetype.WarWeary, Ongoing, NewsMomentum.ATiring, 2, new[] { 1, 2 },
                "{A} tires of its war with {B}.",
                "{AgeBand} on, the war with {B} weighs ever heavier on {A}.");
            Stages(r, NewsArchetype.WarWeary, Ongoing, NewsMomentum.BTiring, 2, new[] { 1, 2 },
                "{B} tires of its war with {A}.",
                "{AgeBand} on, the war with {A} weighs ever heavier on {B}.");
            Stages(r, NewsArchetype.WarWeary, Ongoing, NewsMomentum.BothExhausted, 2, new[] { 1, 2 },
                "{AgeBand} on, both {A} and {B} are spent.",
                "Neither {A} nor {B} can afford their war much longer.");
            Stages(r, NewsArchetype.WarWeary, Tide, NewsMomentum.ATiring, 2, new[] { 1, 2 },
                "The strain of the war shifts to {A}.",
                "After {AgeBand}, it is {A} that is tiring of the war with {B}.");
            Stages(r, NewsArchetype.WarWeary, Tide, NewsMomentum.BTiring, 2, new[] { 1, 2 },
                "The strain of the war shifts to {B}.",
                "After {AgeBand}, it is {B} that is tiring of the war with {A}.");

            // ---- standing: {A} and {B} in tag order; 1 hostile, 2 friendly ----
            Add(r, NewsArchetype.Standing, 1, Stage, W, null, 2,
                "Relations sour between {A} and {B}.",
                "{A} and {B} grow openly hostile.");
            Add(r, NewsArchetype.Standing, 2, Stage, W, null, 2,
                "{A} and {B} draw closer.",
                "Warming ties between {A} and {B}.");
            Add(r, NewsArchetype.Standing, 1, Resolved, W, null, 2,
                "Relations thaw between {A} and {B}.",
                "{A} and {B} ease their hostility.");
            Add(r, NewsArchetype.Standing, 2, Resolved, W, null, 2,
                "Ties cool between {A} and {B}.",
                "The friendship between {A} and {B} fades.");

            // ---- piracy: the whole system; a resolution may credit {A}, the faction that stopped most raids ----
            Add(r, NewsArchetype.Piracy, 1, Stage, W, null, 0,
                "Pirate attacks are on the rise across the system.",
                "Raiders grow bolder as pirate attacks multiply.",
                "The trade lanes grow dangerous as pirates strike again and again.");
            Add(r, NewsArchetype.Piracy, 1, Resolved, W, null, 0,
                "Pirate attacks subside.",
                "The pirate menace fades as the raids die down.");
            Add(r, NewsArchetype.Piracy, 1, Resolved, W, null, 1,
                "Pirate attacks subside, with {A} leading the defence.",
                "The raids die down after {A} turns the pirates back.");
            Add(r, NewsArchetype.Piracy, 1, Ongoing, W, NewsMomentum.Worsening, 0,
                "{AgeBand} on, pirate attacks are still growing.",
                "The pirate menace worsens, {AgeBand} into the raiding.");
            Add(r, NewsArchetype.Piracy, 1, Ongoing, W, NewsMomentum.Steady, 0,
                "{AgeBand} on, pirates still prey on the trade lanes.",
                "Pirate raids continue unabated.");
            Add(r, NewsArchetype.Piracy, 1, Ongoing, W, NewsMomentum.Abating, 0,
                "Pirate attacks are easing, though raiders still prowl the lanes.",
                "{AgeBand} into the raiding, the pirates are striking less often.");
            Add(r, NewsArchetype.Piracy, 1, Tide, W, NewsMomentum.Worsening, 0,
                "Pirate raids pick up again after {AgeBand} of decline.",
                "The lull is over: pirate attacks are rising once more.");
            Add(r, NewsArchetype.Piracy, 1, Tide, W, NewsMomentum.Abating, 0,
                "The tide turns against the pirates as their raids begin to fall.",
                "After {AgeBand}, pirate attacks are finally falling.");

            // ---- fortunes: {A}; 1 expanding, 2 in retreat ----
            Add(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, Stage, W, null, 1,
                "{A} is expanding fast.",
                "{A}'s holdings grow by the day.",
                "{A} extends its reach across the system.");
            Add(r, NewsArchetype.Fortunes, FortunesStoryDetector.Retreat, Stage, W, null, 1,
                "{A} is in retreat.",
                "{A} loses ground across the system.",
                "{A}'s holdings are shrinking fast.");
            Add(r, NewsArchetype.Fortunes, FortunesStoryDetector.Expanding, Resolved, W, null, 1,
                "{A}'s expansion slows.",
                "{A} pauses after a run of gains.");
            Add(r, NewsArchetype.Fortunes, FortunesStoryDetector.Retreat, Resolved, W, null, 1,
                "{A} steadies after its losses.",
                "{A}'s retreat comes to a halt.");

            // ---- trade-ties: {A} and {B} in tag order ----
            Add(r, NewsArchetype.TradeTies, 1, Stage, W, null, 2,
                "Trade booms between {A} and {B}.",
                "Convoys crowd the lanes between {A} and {B}.",
                "{A} and {B} do brisk business.");
            Add(r, NewsArchetype.TradeTies, 1, Resolved, W, null, 2,
                "Trade between {A} and {B} slows.",
                "The {A}-{B} trade boom fades.");

            // ---- insolvent: {A} ----
            Add(r, NewsArchetype.Insolvent, 1, Stage, W, null, 1,
                "{A} is in financial trouble.",
                "{A}'s treasury has run dry.",
                "{A} can no longer pay its way.");
            Add(r, NewsArchetype.Insolvent, 1, Resolved, W, null, 1,
                "{A} recovers from its money troubles.",
                "{A}'s finances are back on their feet.");
            Add(r, NewsArchetype.Insolvent, 1, Ongoing, W, NewsMomentum.Deepening, 1,
                "{A}'s money troubles deepen, {AgeBand} into the crisis.",
                "{A} sinks further into money trouble.");
            Add(r, NewsArchetype.Insolvent, 1, Ongoing, W, NewsMomentum.Stuck, 1,
                "{AgeBand} on, {A}'s treasury is still empty.",
                "{A} remains mired in money trouble.");
            Add(r, NewsArchetype.Insolvent, 1, Ongoing, W, NewsMomentum.Recovering, 1,
                "{A} is {adverb} climbing out of its money troubles.",
                "{AgeBand} into the crisis, {A}'s finances begin to mend.");
            Add(r, NewsArchetype.Insolvent, 1, Tide, W, NewsMomentum.Recovering, 1,
                "{A} turns a corner after {AgeBand} of money trouble.",
                "The tide turns: {A}'s finances are improving.");
            Add(r, NewsArchetype.Insolvent, 1, Tide, W, NewsMomentum.Deepening, 1,
                "{A}'s recovery stalls and its money troubles return.",
                "After {AgeBand} of mending, {A}'s finances slide again.");

            // ---- bank-policy: no subject; 1 expand, 2 hold, 3 contract ----
            Add(r, NewsArchetype.BankPolicy, BankPolicyStoryDetector.Expand, NewsCandidateKind.Event, W, null, 0,
                "The central bank opens the taps, expanding the money supply.",
                "Credit loosens as the central bank moves to expand the money supply.");
            Add(r, NewsArchetype.BankPolicy, BankPolicyStoryDetector.Hold, NewsCandidateKind.Event, W, null, 0,
                "The central bank holds the money supply steady.",
                "The central bank pauses, neither adding money nor draining it.");
            Add(r, NewsArchetype.BankPolicy, BankPolicyStoryDetector.Contract, NewsCandidateKind.Event, W, null, 0,
                "The central bank tightens, draining money from circulation.",
                "Credit tightens as the central bank pulls money out of circulation.");

            // ---- rankings, for the quiet floor ----
            const NewsCandidateKind Standing = NewsCandidateKind.Standing;
            Add(r, NewsArchetype.Ranking, RankingStoryDetector.Landholder, Standing, W, null, 1,
                "{A} stands as {rank}.",
                "No faction holds more stations than {A}.");
            Add(r, NewsArchetype.Ranking, RankingStoryDetector.Wealthiest, Standing, W, null, 1,
                "{A} is counted {rank}.",
                "No treasury in the system runs deeper than {A}'s.");
            Add(r, NewsArchetype.Ranking, RankingStoryDetector.Rivals, Standing, W, null, 2,
                "{A} and {B} are the system's bitterest rivals.",
                "There is little love lost between {A} and {B}.");
            Add(r, NewsArchetype.Ranking, RankingStoryDetector.Partners, Standing, W, null, 2,
                "{A} and {B} are the system's closest partners.",
                "{A} and {B} stand together.");
            Add(r, NewsArchetype.Ranking, RankingStoryDetector.Bank, Standing, W, null, 0,
                "The central bank is {policy}.",
                "Policy watch: the central bank is {policy}.");
        }

        /// <summary>One row per stage in <paramref name="stages"/>, all with the same variants.</summary>
        private static void Stages(List<NewsTemplateRow> r, NewsArchetype a, NewsCandidateKind kind, string momentum,
                                   int arity, int[] stages, params string[] variants)
        {
            for (int i = 0; i < stages.Length; i++) Add(r, a, stages[i], kind, NewsVoice.Wire, momentum, arity, variants);
        }
    }
}
