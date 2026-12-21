using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>
    /// <c>shocks.json</c>: the shock engine's world-level state, in the shared data directory beside
    /// <c>central_bank_state.json</c> and <c>news.json</c> (docs/world-shocks.md, Persistence). Belongs to
    /// no faction, so it lives in no brain file. Empty collections and default values are omitted.
    ///
    /// <para>A missing or unreadable file loads as <see cref="ShockMode.Dry"/> with an empty window. Not
    /// persisted, by design: the per-kind hazard trace and the beat-to-beat baselines (the previous
    /// owner map, standings and dormant set), which are re-taken on the first step after a load.</para>
    /// </summary>
    public sealed class ShocksDoc
    {
        /// <summary>Schema version of this file. 1 = the first layout.</summary>
        public int Version { get; set; }

        /// <summary><see cref="ShockMode.Dry"/> or <see cref="ShockMode.Armed"/>: whether modifier shocks act.</summary>
        public string Mode { get; set; }

        /// <summary>True once the operator has armed grants.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool GrantsArmed { get; set; }

        /// <summary>True once the operator has armed permanent acts.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool ActsArmed { get; set; }

        /// <summary>Every roll hashes this; taken once on first boot and kept.</summary>
        public int Seed { get; set; }

        /// <summary>The last shock id issued.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long Seq { get; set; }

        /// <summary>World tension, 0 up to one shock's worth.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double Tension { get; set; }

        /// <summary>When an effect class was last armed: the global gap clock's start.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime ArmedUtc { get; set; }

        /// <summary>When the engine first stepped on this world: the start of the recorded window and of
        /// the warm-up.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime StartedUtc { get; set; }

        /// <summary>When the bank's policy last turned to <c>hold</c>; unset while it is doing anything else.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime BankHoldSinceUtc { get; set; }

        /// <summary>The clock the decision tallies were last decayed to.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime TalliesUtc { get; set; }

        /// <summary>Running and brewing shocks; hard cap <see cref="ShockEngine.ActiveHardCap"/>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ShockActiveDoc> Active { get; set; }

        /// <summary>Past shocks, oldest first, a ring of <see cref="FactionTuning.ShockHistoryCap"/>.
        /// Cooldowns and the review read it.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ShockHistoryDoc> History { get; set; }

        /// <summary>One row of indicator values per beat, oldest first, covering
        /// <see cref="FactionTuning.ShockWindowHours"/>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ShockSampleDoc> Samples { get; set; }

        /// <summary>The money-share vector every <see cref="StagnationIndicators.ShareMarkHours"/>,
        /// oldest first, covering the window: what wealth mobility is measured against.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ShockShareMarkDoc> ShareMarks { get; set; }

        /// <summary>Per-faction decision tallies, decayed with time: tag to action-kind name to weight.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, Dictionary<string, double>> Tallies { get; set; }

        /// <summary>Settled trait offsets, the permanent half of a succession: tag to trait key
        /// (<see cref="EffectivePersonality.TraitKey"/>) to offset. Kept when the engine is disarmed.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, Dictionary<string, double>> Settled { get; set; }
    }

    /// <summary>One beat's sample. Stillness values are 0..1 and absent when the indicator could not be
    /// read; the raw counts are what the window sums.</summary>
    public sealed class ShockSampleDoc
    {
        public DateTime Utc { get; set; }

        /// <summary>The stagnation index; absent when no indicator was available.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? S { get; set; }

        /// <summary>The turbulence index.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double T { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Churn { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Conc { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Mobility { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Standing { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Entropy { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Bank { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Price { get; set; }

        /// <summary>Nodes whose owner changed since the previous beat; absent on a beat with no
        /// baseline (the first after a load).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? Changes { get; set; }

        /// <summary>Owned nodes at this beat.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Nodes { get; set; }

        /// <summary>Mean absolute standing change per ordered pair since the previous beat; absent with
        /// no baseline.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? Moved { get; set; }

        /// <summary>Ordered pairs whose standing crossed the hostile line since the previous beat.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Crossings { get; set; }

        /// <summary>Factions that went dormant since the previous beat.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Dormancies { get; set; }

        /// <summary>Factions in the roster at this beat.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Factions { get; set; }
    }

    /// <summary>The money-share vector at one moment.</summary>
    public sealed class ShockShareMarkDoc
    {
        public DateTime Utc { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, double> Shares { get; set; }
    }

    /// <summary>A modifier's scope as persisted.</summary>
    public sealed class ShockScopeDoc
    {
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public ShockScopeKind Kind { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string A { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string B { get; set; }

        public ShockScope ToScope() { return new ShockScope(Kind, A, B); }

        public static ShockScopeDoc From(ShockScope s) { return new ShockScopeDoc { Kind = s.Kind, A = s.A, B = s.B }; }
    }

    /// <summary>A running or brewing shock.</summary>
    public sealed class ShockActiveDoc
    {
        public long Id { get; set; }
        public ShockKind Kind { get; set; }

        /// <summary>The factions it names: the target first, then any other party. Absent for a
        /// world-wide shock.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string[] Subjects { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ShockScopeDoc Scope { get; set; }

        /// <summary>Where it is now; recomputed from the phase times and the clock.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public ShockPhase Phase { get; set; }

        /// <summary>When it was chosen and began brewing.</summary>
        public DateTime BrewUtc { get; set; }
        /// <summary>When its effect begins (the end of the lead).</summary>
        public DateTime OnsetUtc { get; set; }
        /// <summary>When the ramp reaches the plateau.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime PlateauUtc { get; set; }
        /// <summary>When the decay begins; moved earlier by a breaker, a cancel or its end condition.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime DecayUtc { get; set; }
        /// <summary>When it reaches identity and ends.</summary>
        public DateTime EndUtc { get; set; }

        /// <summary>0..1 position in the kind's magnitude range. The peaks in <see cref="Projection"/> are
        /// this position's factors with <see cref="FactionTuning.ShockMagnitudeScale"/> applied.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double Magnitude { get; set; }

        /// <summary>The state read as its in-world cause, <c>key=value</c>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Cause { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double Leverage { get; set; }

        /// <summary>True when the shock was chosen, or runs, in dry mode for its effect class: it sets no
        /// modifier, makes no grant and performs no act.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Dry { get; set; }

        /// <summary>Set when the operator cancelled the shock into its decay: the reason its end records
        /// (<c>cancelled</c>). Absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string EndReason { get; set; }

        /// <summary>Grant ids recorded before each grant is made, so a restart does not make one twice.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Grants { get; set; }

        /// <summary>The windfall breaker's watch on a grant, set at its onset: which of the recipient's shares
        /// were at or under the roster median then (<see cref="ShockEngine.WatchNodes"/>,
        /// <see cref="ShockEngine.WatchMoney"/>). A watched share that passes the median trips the breaker.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Watch { get; set; }

        /// <summary>Act ids recorded before each act is performed, so a restart does not perform one twice.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Acts { get; set; }

        /// <summary>True once the bank has read the mode <see cref="ShockDefinition.EndsWhenBankLeaves"/>
        /// names since onset; the shock resolves only after that.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Engaged { get; set; }

        /// <summary>The projected effect, read off state when it was chosen.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ShockProjectionDoc Projection { get; set; }
    }

    /// <summary>A past shock.</summary>
    public sealed class ShockHistoryDoc
    {
        public long Id { get; set; }
        public ShockKind Kind { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string[] Subjects { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ShockScopeDoc Scope { get; set; }

        /// <summary>Onset (or brewing start, for one that never began).</summary>
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }

        /// <summary><c>expired</c>, <c>resolved</c>, <c>cancelled</c>, <c>breaker</c> or <c>disarmed</c>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Reason { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double Magnitude { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Cause { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Dry { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ShockProjectionDoc Projection { get; set; }
    }

    /// <summary>
    /// A shock's first-order projected effect, read off state at the moment it was chosen
    /// (docs/world-shocks.md, What dry-run computes and records). Nothing downstream is modelled.
    /// </summary>
    public sealed class ShockProjectionDoc
    {
        /// <summary>Each modifier's channel, scope and peak.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<ShockProjectedModifierDoc> Modifiers { get; set; }

        /// <summary>Nodes the effect reaches.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Nodes { get; set; }

        /// <summary>Ore units per hour the effect adds (negative: removes) at those nodes.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double OrePerHour { get; set; }

        /// <summary>Ordered pairs whose standing would cross the hostile line.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Crossings { get; set; }

        /// <summary>Units of reference stock a demand factor adds (negative: removes) across the nodes that
        /// want the item; <see cref="Nodes"/> counts those nodes.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long ReferenceShift { get; set; }

        /// <summary>Credits a bank-reserve factor moves the target money supply by at its peak.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long TargetShift { get; set; }

        /// <summary>Ore units per hour a mine-rate factor adds (negative: removes) from the Mine trips working
        /// deposits in its scope.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double MinePerHour { get; set; }

        /// <summary>Convoys in flight whose current leg touches a transit hazard's zone.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Convoys { get; set; }

        /// <summary>Crop units per hour a farm-yield factor adds (negative: removes) at the farms in its scope,
        /// against their observed output.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double FoodPerHour { get; set; }

        /// <summary>The end condition that moved the shock into its decay early, e.g.
        /// <c>bank_left_contract</c>; absent when none did.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Resolved { get; set; }

        /// <summary>Hulls that would be granted.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Hulls { get; set; }

        /// <summary>Credits that would be granted.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long Credits { get; set; }

        /// <summary>Where the recipient would then rank in what was granted (1 = first); 0 when not a grant.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Rank { get; set; }

        /// <summary>The node a grant lands at, or the node an anomaly is laid on; absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Node { get; set; }

        /// <summary>The trait a succession shifts (<see cref="EffectivePersonality.TraitKey"/>); absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Trait { get; set; }

        /// <summary>The offset on <see cref="Trait"/> at the peak.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double TraitDelta { get; set; }

        /// <summary>Hold per day a hold-decay factor removes at its peak beyond the ordinary decay, summed
        /// over the nodes it reaches (<see cref="Nodes"/>), before reinforce grace and traffic.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double HoldLossPerDay { get; set; }

        /// <summary>Nodes that would secede.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Seceding { get; set; }

        /// <summary>The nodes an act hands over (a secession's, a mutiny's, or a defector's one); absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> ActNodes { get; set; }

        /// <summary>Who an act hands <see cref="ActNodes"/> to: UNKN for a secession, the weaker neighbour
        /// for a defector, the resurgent faction for a mutiny; absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ActTo { get; set; }

        /// <summary>Combat hulls that change sides with a mutiny's stations.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int ActHulls { get; set; }

        /// <summary>Firepower of <see cref="ActHulls"/>.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public double ActDps { get; set; }

        /// <summary>Magazines in those stations' stores that <see cref="ActHulls"/> fire.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long ActMagazines { get; set; }

        /// <summary>The value <see cref="Trait"/> would settle at when a succession's interregnum ends with
        /// acts armed: the base trait plus every settled offset, clamped; absent otherwise.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? SettleValue { get; set; }

        /// <summary>The breaker that would have cut it short, and when; absent when none would have.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Breaker { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime BreakerUtc { get; set; }
    }

    /// <summary>One projected modifier.</summary>
    public sealed class ShockProjectedModifierDoc
    {
        public ShockChannel Channel { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public ShockScopeDoc Scope { get; set; }

        /// <summary>The peak factor (or offset, additive channels), clamped to the channel's band.</summary>
        public double Peak { get; set; }
    }
}
