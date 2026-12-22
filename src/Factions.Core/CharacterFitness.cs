using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>
    /// The fitness rules (docs/character-fitness.md): a player's survival buffs follow active minutes
    /// that outlive a death, each death takes a share of them, and food returns at the higher of what
    /// the player died with and a floor.
    /// </summary>
    public sealed class FitnessRules
    {
        /// <summary>SE's survival buffs run from level 0 to this.</summary>
        public const int MaxLevel = 5;

        public readonly double MinutesPerLevel;
        public readonly double DeathLoss;
        public readonly double FoodFloor;

        public FitnessRules(double minutesPerLevel, double deathLoss, double foodFloor)
        {
            MinutesPerLevel = minutesPerLevel > 0 ? minutesPerLevel : 45.0;
            DeathLoss = Clamp01(deathLoss);
            FoodFloor = Clamp01(foodFloor);
        }

        public static FitnessRules From(FactionTuning t)
        {
            return new FitnessRules(t.FitnessMinutesPerLevel, t.FitnessDeathLoss, t.RespawnFoodFloor);
        }

        public double MaxMinutes { get { return MinutesPerLevel * MaxLevel; } }

        public int LevelOf(double minutes)
        {
            // The epsilon keeps a sum of reported fractions that lands a hair under a level on it.
            int level = (int)Math.Floor(minutes / MinutesPerLevel + 1e-6);
            return level < 0 ? 0 : level > MaxLevel ? MaxLevel : level;
        }

        public double ClampMinutes(double minutes)
        {
            return double.IsNaN(minutes) || minutes < 0 ? 0 : minutes > MaxMinutes ? MaxMinutes : minutes;
        }

        private static double Clamp01(double v) { return double.IsNaN(v) || v < 0 ? 0 : v > 1 ? 1 : v; }
    }

    /// <summary>One player's fitness.</summary>
    public sealed class FitnessRecord
    {
        /// <summary>Active minutes held, 0 to <see cref="FitnessRules.MaxMinutes"/>.</summary>
        public double Minutes;
        /// <summary>Food share the next character starts with; null when no respawn is owed.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? OwedFood;
        /// <summary>What they wear; null for nothing.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public WornGear Gear;
        /// <summary>Tokens of the last reports that must count once, so a repeated one changes nothing.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<long> Counted;

        private const int CountedCap = 16;

        /// <summary>False when the report behind <paramref name="token"/> has already counted. 0 is a
        /// report that is never repeated.</summary>
        internal bool Count(long token)
        {
            if (token == 0) return true;
            if (Counted == null) Counted = new List<long>();
            if (Counted.Contains(token)) return false;
            Counted.Add(token);
            if (Counted.Count > CountedCap) Counted.RemoveAt(0);
            return true;
        }

        /// <summary>Never saved: a bench phantom's record.</summary>
        [JsonIgnore]
        public bool Transient;
    }

    /// <summary>
    /// Every player's fitness, keyed by Steam id so one ledger serves every server of a cluster. Held
    /// by the simulation authority alone (or a standalone server) and saved to
    /// <c>character_fitness.json</c> in the data directory; an agent reports to the authority instead.
    /// </summary>
    public sealed class FitnessLedger
    {
        public const string FileName = "character_fitness.json";

        private readonly Dictionary<ulong, FitnessRecord> _records = new Dictionary<ulong, FitnessRecord>();

        public int PlayerCount { get { return _records.Count; } }

        public FitnessRecord Find(ulong steam)
        {
            FitnessRecord r;
            return _records.TryGetValue(steam, out r) ? r : null;
        }

        internal FitnessRecord GetOrAdd(ulong steam, double startMinutes, bool transient)
        {
            FitnessRecord r;
            if (_records.TryGetValue(steam, out r)) return r;
            r = new FitnessRecord { Minutes = startMinutes, Transient = transient };
            _records[steam] = r;
            return r;
        }

        private sealed class Doc
        {
            public Dictionary<string, FitnessRecord> Players { get; set; }
        }

        private static JsonSerializerSettings Settings()
        {
            return new JsonSerializerSettings { DateTimeZoneHandling = DateTimeZoneHandling.Utc };
        }

        public string ToJson()
        {
            var doc = new Doc { Players = new Dictionary<string, FitnessRecord>() };
            foreach (KeyValuePair<ulong, FitnessRecord> p in _records)
                if (!p.Value.Transient) doc.Players[p.Key.ToString(CultureInfo.InvariantCulture)] = p.Value;
            return JsonConvert.SerializeObject(doc, Formatting.Indented, Settings());
        }

        public static FitnessLedger FromJson(string json)
        {
            var ledger = new FitnessLedger();
            Doc doc = JsonConvert.DeserializeObject<Doc>(json, Settings());
            if (doc == null || doc.Players == null) return ledger;
            foreach (KeyValuePair<string, FitnessRecord> p in doc.Players)
            {
                ulong steam;
                if (p.Value == null || !ulong.TryParse(p.Key, NumberStyles.None, CultureInfo.InvariantCulture, out steam)) continue;
                ledger._records[steam] = p.Value;
            }
            return ledger;
        }
    }

    public enum FitnessOp
    {
        /// <summary>The player has gained a living character: what is their level, and is food owed.</summary>
        Arrive = 0,
        /// <summary>The player was active for some minutes.</summary>
        Active = 1,
        /// <summary>The player's character died.</summary>
        Death = 2,
        /// <summary>Gear was fitted, bought or from a kit.</summary>
        Fit = 3,
        /// <summary>Gear was repaired.</summary>
        Repair = 4,
        /// <summary>Gear took damage.</summary>
        Wear = 5,
        /// <summary>Training was bought.</summary>
        Train = 6,
        /// <summary>An operator set the minutes.</summary>
        Set = 7,
    }

    /// <summary>What a server tells the holder of the fitness ledger about one player.</summary>
    public sealed class NexusFitnessAsk
    {
        public const int CurrentVersion = 1;
        public int Version = CurrentVersion;
        /// <summary>The agent's number for the ask, echoed in the answer.</summary>
        public long Id;
        public FitnessOp Op;
        public ulong Steam;
        /// <summary>A bench phantom, whose record is not saved.</summary>
        public bool Phantom;
        /// <summary>Arrive: the minutes the character's own SE buffs stand for, taken over when the
        /// player has no record yet. Active and Train: the minutes to add. Set: the minutes to have.</summary>
        public double Minutes;
        /// <summary>Death: the food share the player died with.</summary>
        public double Food;
        /// <summary>Names a report that is repeated until answered, so it counts once.</summary>
        public long Token;
        /// <summary>Fit and Repair: the gear's id.</summary>
        public string Gear;
        /// <summary>Fit: keep a different piece that still works.</summary>
        public bool IfBetter;
        /// <summary>Repair: condition given back. Wear: condition the armor lost.</summary>
        public double Condition;
        /// <summary>Wear: condition the shield lost.</summary>
        public double ShieldCondition;

        public byte[] Encode() { return NexusHandsCodec.Encode(this, NexusHandsCodec.Lean); }

        public static bool TryDecode(byte[] payload, out NexusFitnessAsk ask)
        {
            ask = NexusHandsCodec.Decode<NexusFitnessAsk>(payload, NexusHandsCodec.Lean);
            if (ask == null || ask.Version != CurrentVersion) { ask = null; return false; }
            return true;
        }
    }

    /// <summary>The ledger holder's answer to a <see cref="NexusFitnessAsk"/>.</summary>
    public sealed class NexusFitnessAnswer
    {
        public const int CurrentVersion = 1;
        public int Version = CurrentVersion;
        public long Id;
        public FitnessOp Op;
        public ulong Steam;
        public double Minutes;
        public int Level;
        public double MinutesPerLevel;
        /// <summary>Death: the minutes it cost.</summary>
        public double Lost;
        /// <summary>Arrive: the food share to start with; null leaves food alone.</summary>
        public double? Food;
        /// <summary>What the player wears; null for nothing.</summary>
        public WornGear Gear;

        public byte[] Encode() { return NexusHandsCodec.Encode(this, NexusHandsCodec.Lean); }

        public static bool TryDecode(byte[] payload, out NexusFitnessAnswer answer)
        {
            answer = NexusHandsCodec.Decode<NexusFitnessAnswer>(payload, NexusHandsCodec.Lean);
            if (answer == null || answer.Version != CurrentVersion) { answer = null; return false; }
            return true;
        }
    }

    /// <summary>The ledger holder's side of the fitness rules, one place for a standalone server and
    /// the authority.</summary>
    public static class FitnessDesk
    {
        /// <summary>The most active minutes one report may add, so a corrupt frame cannot fill the
        /// bar. Reports go out about once a minute.</summary>
        public const double MaxReportMinutes = 10.0;

        /// <summary><paramref name="changed"/> says whether the ledger needs saving.</summary>
        public static NexusFitnessAnswer Answer(NexusFitnessAsk ask, FitnessLedger ledger, FitnessRules rules,
                                                GearCatalogue catalogue, out bool changed)
        {
            changed = false;
            var answer = new NexusFitnessAnswer { Id = ask.Id, Op = ask.Op, Steam = ask.Steam, MinutesPerLevel = rules.MinutesPerLevel };
            bool isNew = ledger.Find(ask.Steam) == null;
            double start = ask.Op == FitnessOp.Arrive ? rules.ClampMinutes(ask.Minutes) : 0;
            FitnessRecord r = ledger.GetOrAdd(ask.Steam, start, ask.Phantom);
            changed = isNew;

            switch (ask.Op)
            {
                case FitnessOp.Arrive:
                    if (r.OwedFood.HasValue)
                    {
                        answer.Food = r.OwedFood;
                        r.OwedFood = null;
                        changed = true;
                    }
                    break;

                case FitnessOp.Active:
                    if (ask.Minutes > 0)
                    {
                        double before = r.Minutes;
                        r.Minutes = rules.ClampMinutes(before + Math.Min(ask.Minutes, MaxReportMinutes));
                        changed |= r.Minutes != before;
                    }
                    break;

                case FitnessOp.Death:
                    if (!r.Count(ask.Token)) break;
                    answer.Lost = r.Minutes * rules.DeathLoss;
                    r.Minutes = rules.ClampMinutes(r.Minutes - answer.Lost);
                    // Dying again before the last respawn's food was set: the body still carried SE's
                    // full bar, so what was owed is the truer reading.
                    double food = r.OwedFood.HasValue ? Math.Min(r.OwedFood.Value, ask.Food) : ask.Food;
                    r.OwedFood = double.IsNaN(food) ? rules.FoodFloor : Math.Min(1.0, Math.Max(rules.FoodFloor, food));
                    changed = true;
                    break;

                case FitnessOp.Fit:
                case FitnessOp.Repair:
                    GearSpec g = catalogue.Find(ask.Gear);
                    if (g == null || !r.Count(ask.Token)) break;
                    if (r.Gear == null) r.Gear = new WornGear();
                    if (ask.Op == FitnessOp.Fit) r.Gear.Fit(g, ask.IfBetter);
                    else r.Gear.Repair(g, ask.Condition);
                    if (r.Gear.Empty) r.Gear = null;
                    changed = true;
                    break;

                case FitnessOp.Wear:
                    if (r.Gear == null) break;
                    r.Gear.Wear(ask.Condition, ask.ShieldCondition);
                    changed = true;
                    break;

                case FitnessOp.Train:
                    if (!r.Count(ask.Token)) break;
                    r.Minutes = rules.ClampMinutes(r.Minutes + Math.Max(0, ask.Minutes));
                    changed = true;
                    break;

                case FitnessOp.Set:
                    r.Minutes = rules.ClampMinutes(ask.Minutes);
                    changed = true;
                    break;
            }
            answer.Gear = r.Gear != null ? r.Gear.Copy() : null;
            answer.Minutes = r.Minutes;
            answer.Level = rules.LevelOf(r.Minutes);
            return answer;
        }

        /// <summary>What a player reads about their fitness.</summary>
        public static string Describe(double minutes, int level, double minutesPerLevel, double deathLoss)
        {
            double max = minutesPerLevel * FitnessRules.MaxLevel;
            string said = "Fitness level " + level + " of " + FitnessRules.MaxLevel + ": "
                        + Whole(minutes) + " of " + Whole(max) + " active minutes";
            if (level < FitnessRules.MaxLevel)
                said += ", " + Whole(Math.Ceiling((level + 1) * minutesPerLevel - minutes)) + " to the next level";
            return said + ". Each death costs " + Whole(deathLoss * 100) + "% of your minutes.";
        }

        /// <summary>What a player reads after a death; null when it cost less than a minute.</summary>
        public static string DeathNotice(NexusFitnessAnswer a)
        {
            if (a.Lost < 1.0) return null;
            return "Dying cost you " + Whole(a.Lost) + " min of fitness. You keep " + Whole(a.Minutes)
                 + " min, level " + a.Level + " of " + FitnessRules.MaxLevel + ".";
        }

        private static string Whole(double v)
        {
            return Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Decides whether a player is active from samples of what their client sends: any change in the
    /// sample is input. After a while without one they are idle; with a terminal page open the wait
    /// is longer, because work inside a page sends nothing the server can sample.
    /// </summary>
    public sealed class ActivityClock
    {
        private readonly TimeSpan _idleAfter;
        private readonly TimeSpan _terminalIdleAfter;
        private long _last;
        private bool _any;
        private DateTime _inputUtc;
        private DateTime _sampledUtc;

        /// <summary>The longest gap between two samples that counts in full; a stalled server or a
        /// reconnect adds no more than this.</summary>
        public static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(5);

        public ActivityClock(TimeSpan idleAfter, TimeSpan terminalIdleAfter)
        {
            _idleAfter = idleAfter;
            _terminalIdleAfter = terminalIdleAfter < idleAfter ? idleAfter : terminalIdleAfter;
        }

        public bool Idle { get; private set; }

        /// <summary>Active time not yet taken.</summary>
        public TimeSpan Pending { get; private set; }

        public void Sample(long signature, bool input, bool terminalOpen, DateTime now)
        {
            if (!_any || input || signature != _last) _inputUtc = now;
            TimeSpan step = _any ? now - _sampledUtc : TimeSpan.Zero;
            _any = true;
            _last = signature;
            _sampledUtc = now;
            Idle = now - _inputUtc > (terminalOpen ? _terminalIdleAfter : _idleAfter);
            if (Idle || step <= TimeSpan.Zero) return;
            Pending += step > MaxStep ? MaxStep : step;
        }

        /// <summary>Takes the pending time once it reaches <paramref name="least"/>.</summary>
        public bool TryTake(TimeSpan least, out TimeSpan taken)
        {
            taken = TimeSpan.Zero;
            if (Pending < least || Pending <= TimeSpan.Zero) return false;
            taken = Pending;
            Pending = TimeSpan.Zero;
            return true;
        }

        /// <summary>Puts time back that could not be reported.</summary>
        public void Return(TimeSpan time) { Pending += time; }
    }
}
