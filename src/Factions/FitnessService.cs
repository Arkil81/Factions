using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Factions.Core;
using HarmonyLib;
using NLog;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Components;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Character.Components;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using SpaceEngineers.Game.EntityComponents.GameLogic.Buffs;
using VRage.Game.ModAPI;
using VRage.Network;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Character fitness on this server (docs/character-fitness.md): SE's five survival buffs are set
    /// from active minutes that outlive a death, a death costs a share of them, and a respawn starts
    /// with the food the player died with or a floor. The same record holds the gear the player wears
    /// (<see cref="GearGuard"/>), which takes its share off each hit here.
    ///
    /// <para>The minutes are one ledger for the cluster (<see cref="FitnessLedger"/>), held where the
    /// simulation runs. Every server watches its own players' characters, reports what happens to them
    /// (<see cref="Factions.Wire.RelayKind.FitnessAsk"/> from an agent) and applies the answer.</para>
    ///
    /// <para>SE's own clock on each buff is stopped by a <c>ProgressionTime</c> it never reaches. A level
    /// earned while playing is handed to that clock instead of being set, so SE shows its own level-up
    /// notice; a level that comes back with a new character is set directly, without one.</para>
    /// </summary>
    internal sealed class FitnessService
    {
        private static readonly Logger Log = LogManager.GetLogger("Factions");

        /// <summary>The service of the running session; the popup patch reads it.</summary>
        internal static FitnessService Instance;

        // SE steps a buff every 100 frames; a level handed to its clock must be seen and the clock
        // stopped again before the next step.
        private const int TickFrames = 30;
        private const int StoppedClock = int.MaxValue;
        private const int DueNow = 1;
        private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ForgetAfter = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan WearEvery = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ShieldDownEvery = TimeSpan.FromMinutes(1);
        // After every handler that can zero a hit, so gear wears only for damage that would land.
        private const int GearPriority = 2000;

        private readonly bool _holdsLedger;
        private readonly Func<string> _dataDir;
        private readonly OffThreadFileIo _io;
        private readonly Func<FactionTuning> _tuning;
        private readonly Func<NexusFitnessAsk, bool> _ask;
        private readonly Action<ulong, string> _whisper;
        private readonly Action<string> _record;

        private FitnessLedger _ledger;
        private GearCatalogue _gear = GearCatalogue.Defaults();
        private MyDamageSystem _damage;
        private int _frame;
        private long _nextId;

        private sealed class Tracked
        {
            public ulong Steam;
            public bool Phantom;
            public MyCharacter Character;
            /// <summary>Set when a new character has yet to be answered for.</summary>
            public bool Arriving;
            public double VanillaMinutes;
            public long ArriveId;
            public DateTime ArriveSentUtc;
            /// <summary>Reports that must count once and are not confirmed yet, oldest first: deaths,
            /// gear and training.</summary>
            public readonly List<NexusFitnessAsk> Owed = new List<NexusFitnessAsk>();
            public DateTime OwedSentUtc;
            public readonly GearGuard Guard = new GearGuard();
            public DateTime WearSentUtc;
            public DateTime ShieldDownUtc;
            /// <summary>What to tell the player at the next tick; set while SE applies damage.</summary>
            public string Notice;
            public int Hits;
            public double HitTotal;
            public bool Known;
            public double Minutes;
            public int Level;
            public ActivityClock Clock;
            public bool WasIdle;
            public DateTime SeenUtc;
        }

        private readonly Dictionary<ulong, Tracked> _tracked = new Dictionary<ulong, Tracked>();
        /// <summary>The same players by the entity id of the body they are in.</summary>
        private readonly Dictionary<long, Tracked> _bodies = new Dictionary<long, Tracked>();

        internal GearCatalogue Gear { get { return _gear; } }

        /// <param name="holdsLedger">True on a standalone server and the authority.</param>
        /// <param name="ask">Agent: hands a report to the authority; false when it could not.</param>
        internal FitnessService(bool holdsLedger, Func<string> dataDir, OffThreadFileIo io, Func<FactionTuning> tuning,
                                Func<NexusFitnessAsk, bool> ask, Action<ulong, string> whisper, Action<string> record)
        {
            _holdsLedger = holdsLedger;
            _dataDir = dataDir;
            _io = io;
            _tuning = tuning;
            _ask = ask;
            _whisper = whisper;
            _record = record;
        }

        // ---------------------------------------------------------------- session

        internal void Attach()
        {
            Instance = this;
            LoadGear();
            _damage = MyDamageSystem.Static;
            if (_damage != null) _damage.RegisterBeforeDamageHandler(GearPriority, OnBeforeDamage);
            MyCharacter.OnCharacterDied -= OnDied;
            MyCharacter.OnCharacterDied += OnDied;
            // SE's reduced respawn would start every player at 20% of everything; the food rule here
            // replaces it. Clients take the setting when they join.
            bool wasReduced = MySession.Static.Settings.EnableReducedStatsOnRespawn;
            MySession.Static.Settings.EnableReducedStatsOnRespawn = false;
            Log.Info("Fitness: " + (_holdsLedger ? Ledger().PlayerCount + " player(s) on record" : "reporting to the authority")
                     + "; survival buffs " + (MySurvivalBuffsProgression.BuffsEnabled ? "on" : "off")
                     + "; " + _gear.Gear.Count + " kind(s) of gear"
                     + "; reduced respawn stats " + (wasReduced ? "switched off." : "already off."));
        }

        internal void Detach()
        {
            MyCharacter.OnCharacterDied -= OnDied;
            if (Instance == this) Instance = null;
            _tracked.Clear();
            _bodies.Clear();
        }

        private void LoadGear()
        {
            string path = Path.Combine(_dataDir(), GearCatalogue.FileName);
            try
            {
                if (!File.Exists(path)) return;
                var problems = new List<string>();
                _gear = GearCatalogue.Parse(File.ReadAllText(path), problems);
                foreach (string p in problems) Log.Warn("Fitness: " + path + ": skipped " + p + ".");
            }
            catch (Exception ex) { Log.Warn(ex, "Fitness: " + path + " could not be read; using the default gear."); }
        }

        // ---------------------------------------------------------------- ledger

        private string LedgerPath { get { return Path.Combine(_dataDir(), FitnessLedger.FileName); } }

        private FitnessLedger Ledger()
        {
            if (_ledger != null) return _ledger;
            string path = LedgerPath;
            try
            {
                _ledger = File.Exists(path) ? FitnessLedger.FromJson(File.ReadAllText(path)) : new FitnessLedger();
            }
            catch (Exception ex)
            {
                // The next save would replace the unreadable file, so it is kept beside it.
                string kept = path + ".unreadable";
                try { File.Copy(path, kept, true); } catch (Exception copyEx) { Log.Warn(copyEx, "Fitness: could not keep a copy at " + kept + "."); }
                Log.Error(ex, "Fitness: " + path + " could not be read; every player starts over. Copy kept at " + kept + ".");
                _ledger = new FitnessLedger();
            }
            return _ledger;
        }

        /// <summary>Ledger holder: one report, from this server or an agent's frame.</summary>
        internal NexusFitnessAnswer Answer(NexusFitnessAsk ask)
        {
            bool changed;
            NexusFitnessAnswer answer = FitnessDesk.Answer(ask, Ledger(), FitnessRules.From(_tuning()), _gear, out changed);
            if (changed && !ask.Phantom && _io != null) _io.ReplaceAtomically(LedgerPath, _ledger.ToJson());
            return answer;
        }

        private bool Submit(NexusFitnessAsk ask)
        {
            if (ask.Id == 0) ask.Id = ++_nextId;
            if (_holdsLedger) { OnAnswer(Answer(ask)); return true; }
            return _ask != null && _ask(ask);
        }

        // ---------------------------------------------------------------- frame

        internal void Tick(DateTime now)
        {
            if (++_frame % TickFrames != 0 || MySession.Static == null) return;
            foreach (MyPlayer p in MySession.Static.Players.GetOnlinePlayers())
            {
                if (p == null || p.IsBot || !p.IsRealPlayer || p.Id.SteamId == 0) continue;
                Watch(p.Id.SteamId, p.Character, false, now);
            }
            for (int i = 0; i < BenchPhantoms.Count; i++)
            {
                ulong steam;
                MyCharacter c = BenchPhantoms.CharacterAt(i, out steam);
                Watch(steam, c, true, now);
            }

            List<ulong> gone = null;
            foreach (Tracked t in _tracked.Values)
            {
                Flush(t, now);
                if (now - t.SeenUtc > ForgetAfter && t.Owed.Count == 0) (gone ?? (gone = new List<ulong>())).Add(t.Steam);
            }
            if (gone == null) return;
            foreach (ulong steam in gone)
            {
                if (_tracked[steam].Character != null) _bodies.Remove(_tracked[steam].Character.EntityId);
                _tracked.Remove(steam);
            }
        }

        private Tracked Of(ulong steam, bool phantom, DateTime now)
        {
            Tracked t;
            if (!_tracked.TryGetValue(steam, out t))
            {
                FactionTuning tuning = _tuning();
                t = new Tracked
                {
                    Steam = steam,
                    Phantom = phantom,
                    Clock = new ActivityClock(TimeSpan.FromMinutes(tuning.FitnessIdleMinutes),
                                              TimeSpan.FromMinutes(tuning.FitnessTerminalIdleMinutes)),
                };
                _tracked[steam] = t;
            }
            t.SeenUtc = now;
            return t;
        }

        private void Watch(ulong steam, MyCharacter c, bool phantom, DateTime now)
        {
            Tracked t = Of(steam, phantom, now);
            if (c == null || c.IsDead || c.Closed || c.MarkedForClose) return;
            if (!ReferenceEquals(c, t.Character))
            {
                if (t.Character != null) _bodies.Remove(t.Character.EntityId);
                t.Character = c;
                _bodies[c.EntityId] = t;
                t.VanillaMinutes = StopClocks(c);
                t.Arriving = true;
                t.ArriveId = 0;
                t.ArriveSentUtc = default(DateTime);
                // What this server last heard, until the ledger answers.
                if (t.Known) SetLevels(c, t.Level);
            }
            else if (t.Known && !t.Arriving) SettleLevels(c, t.Level);

            string from;
            bool input, terminal;
            long signature = Signature(c, steam, out input, out terminal, out from);
            t.Clock.Sample(signature, input, terminal, now);
            if (t.Clock.Idle != t.WasIdle)
            {
                t.WasIdle = t.Clock.Idle;
                Record("FITNESS_ACTIVITY steam=" + steam + " state=" + (t.WasIdle ? "idle" : "active") + " from=" + from
                       + " terminal=" + (terminal ? 1 : 0));
            }
        }

        /// <summary>Sends what the ledger holder has not confirmed. A death goes before the arrival after
        /// it, which is what makes the arrival read the food it owes.</summary>
        private void Flush(Tracked t, DateTime now)
        {
            if (t.Notice != null) { Tell(t.Steam, t.Notice); t.Notice = null; }
            if (now - t.WearSentUtc >= WearEvery) SendWear(t, now);
            while (t.Owed.Count > 0)
            {
                if (now - t.OwedSentUtc < RetryAfter) return;
                t.OwedSentUtc = now;
                int left = t.Owed.Count;
                Submit(t.Owed[0]);
                if (t.Owed.Count == left) return;
            }
            if (t.Arriving)
            {
                if (now - t.ArriveSentUtc < RetryAfter) return;
                t.ArriveSentUtc = now;
                var arrive = new NexusFitnessAsk { Op = FitnessOp.Arrive, Steam = t.Steam, Phantom = t.Phantom, Minutes = t.VanillaMinutes, Id = ++_nextId };
                t.ArriveId = arrive.Id;
                Submit(arrive);
                return;
            }
            TimeSpan active;
            if (!t.Clock.TryTake(ReportEvery, out active)) return;
            if (!Submit(new NexusFitnessAsk { Op = FitnessOp.Active, Steam = t.Steam, Phantom = t.Phantom, Minutes = active.TotalMinutes }))
                t.Clock.Return(active);
        }

        private void OnDied(MyCharacter c)
        {
            try
            {
                if (c == null || MySession.Static == null || !Sync.IsServer) return;
                long identity = c.GetPlayerIdentityId();
                bool phantom = BenchPhantoms.IsPhantomIdentity(identity);
                if (!phantom && !FactionsPlugin.IsHumanIdentity(identity)) return;
                ulong steam = phantom ? BenchPhantoms.SteamOf(identity) : MySession.Static.Players.TryGetSteamId(identity);
                if (steam == 0) return;
                DateTime now = DateTime.UtcNow;
                Tracked t = Of(steam, phantom, now);
                MyEntityStat food = c.StatComp != null ? c.StatComp.Food : null;
                Owe(t, new NexusFitnessAsk { Op = FitnessOp.Death, Food = food != null ? food.CurrentRatio : 1.0 });
            }
            catch (Exception ex) { Log.Warn(ex, "Fitness: a death was not counted."); }
        }

        /// <summary>Queues a report that is repeated until the ledger holder confirms it.</summary>
        private static void Owe(Tracked t, NexusFitnessAsk ask)
        {
            ask.Steam = t.Steam;
            ask.Phantom = t.Phantom;
            ask.Token = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
            t.Owed.Add(ask);
            if (t.Owed.Count == 1) t.OwedSentUtc = default(DateTime);
        }

        // ---------------------------------------------------------------- gear

        private void OnBeforeDamage(object target, ref MyDamageInformation info)
        {
            var c = target as MyCharacter;
            if (c == null || info.Amount <= 0f || Instance != this) return;
            try
            {
                Tracked t;
                if (!_bodies.TryGetValue(c.EntityId, out t) || !t.Guard.Any) return;
                GearDamageClass kind = GearDamage.ClassOf(info.Type.String);
                if (kind == GearDamageClass.None) return;
                DateTime now = DateTime.UtcNow;
                MyEntityStat health = c.StatComp != null ? c.StatComp.Health : null;
                GearSpec spent;
                bool shieldDown;
                float before = info.Amount;
                info.Amount = (float)t.Guard.Absorb(kind, before, health != null ? health.Value : 100.0, now, out spent, out shieldDown);
                t.Hits++;
                t.HitTotal += before;
                if (spent != null)
                    t.Notice = "Your " + spent.Name + " is worn out and does nothing now. Repair it at a station: !factions gear repair";
                else if (shieldDown && now - t.ShieldDownUtc > ShieldDownEvery)
                {
                    t.ShieldDownUtc = now;
                    t.Notice = "Your shield is empty. It refills once you stop taking damage.";
                }
            }
            catch { /* a throwing handler must not break SE's damage pipeline */ }
        }

        private void SendWear(Tracked t, DateTime now)
        {
            double armor, shield;
            if (!t.Guard.TakeWear(out armor, out shield)) return;
            t.WearSentUtc = now;
            if (!Submit(new NexusFitnessAsk { Op = FitnessOp.Wear, Steam = t.Steam, Phantom = t.Phantom, Condition = armor, ShieldCondition = shield }))
            {
                t.Guard.ReturnWear(armor, shield);
                return;
            }
            Record("GEAR_WEAR steam=" + t.Steam + " hits=" + t.Hits + " damage=" + F(t.HitTotal) + " armor=" + F(armor) + " shield=" + F(shield)
                   + " armorLeft=" + F(t.Guard.Worn.ArmorCondition) + " shieldLeft=" + F(t.Guard.Worn.ShieldCondition));
            t.Hits = 0;
            t.HitTotal = 0;
        }

        /// <summary>What a player has now, for a sale. Refused while an earlier sale is unconfirmed, so
        /// nothing is priced on a stale record.</summary>
        internal bool TryRead(ulong steam, out double minutes, out WornGear worn, out string refusal)
        {
            minutes = 0;
            worn = null;
            refusal = null;
            Tracked t;
            if (!_tracked.TryGetValue(steam, out t) || !t.Known || t.Owed.Count > 0)
            {
                refusal = "Your fitness record is still loading; try again in a few seconds.";
                return false;
            }
            minutes = t.Minutes;
            worn = t.Guard.Worn.Copy();
            return true;
        }

        /// <summary>Hands a paid or free Fit, Repair or Train to the ledger holder.</summary>
        internal void Order(ulong steam, NexusFitnessAsk ask)
        {
            DateTime now = DateTime.UtcNow;
            Tracked t = Of(steam, BenchPhantoms.IsPhantomSteam(steam), now);
            // Damage taken so far belongs to what was worn when it landed.
            SendWear(t, now);
            Owe(t, ask);
            Flush(t, now);
        }

        /// <summary>Gear from a kit: fitted unless the player wears something else that still works.</summary>
        internal string FitFree(ulong steam, string id)
        {
            GearSpec g = _gear.Find(id);
            if (g == null) { Log.Warn("Fitness: a kit names gear '" + id + "', which is not in the catalogue."); return null; }
            Tracked t;
            bool known = _tracked.TryGetValue(steam, out t) && t.Known;
            bool keeps = known && !t.Guard.Worn.Copy().Fit(g, true);
            Order(steam, new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = g.Id, IfBetter = true });
            if (keeps) return "You keep the " + _gear.Find(g.IsShield ? t.Guard.Worn.Shield : t.Guard.Worn.Armor).Name + " you wear.";
            return "Your suit has new " + g.Name + ".";
        }

        /// <summary>The bridge's <c>factions fitness fit</c>, for a player on this server.</summary>
        internal string Give(ulong steam, string id)
        {
            GearSpec g = _gear.Find(id);
            Tracked t;
            if (g == null) return "fitness: no gear '" + id + "'.";
            if (!_tracked.TryGetValue(steam, out t) || !t.Known) return "fitness: " + steam + " is not on this server.";
            Order(steam, new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = g.Id });
            Log.Info("Fitness: " + steam + " given " + g.Name + ".");
            return "fitness: " + steam + " given " + g.Name + "; " + WornText(t) + ".";
        }

        /// <summary>The bridge's <c>factions fitness set</c>, on the ledger holder.</summary>
        internal string SetMinutes(ulong steam, double minutes)
        {
            if (!_holdsLedger) return "fitness: run this on the authority, which holds the ledger.";
            Tracked t;
            bool here = _tracked.TryGetValue(steam, out t);
            if (!here && Ledger().Find(steam) == null) return "fitness: no record for " + steam + ".";
            NexusFitnessAnswer a = Answer(new NexusFitnessAsk { Op = FitnessOp.Set, Steam = steam, Minutes = minutes, Phantom = here && t.Phantom });
            if (here) Take(t, a);
            Log.Info("Fitness: " + steam + " set to " + F(a.Minutes) + " minutes, level " + a.Level + ".");
            return "fitness: " + steam + " has " + F(a.Minutes) + " minutes, level " + a.Level + ".";
        }

        /// <summary>The ledger holder's answer to one of this server's reports.</summary>
        internal void OnAnswer(NexusFitnessAnswer a)
        {
            Tracked t;
            if (!_tracked.TryGetValue(a.Steam, out t)) return;
            int before = t.Level;
            switch (a.Op)
            {
                case FitnessOp.Death:
                    NexusFitnessAsk died = Confirmed(t, a);
                    if (died == null) return;
                    Record("FITNESS_DEATH steam=" + t.Steam + " food=" + F(died.Food) + " lost=" + F(a.Lost)
                           + " minutes=" + F(a.Minutes) + " level=" + a.Level);
                    Tell(t.Steam, FitnessDesk.DeathNotice(a));
                    return;

                case FitnessOp.Arrive:
                    if (!t.Arriving || t.ArriveId != a.Id) return;
                    t.Arriving = false;
                    Take(t, a);
                    MyCharacter c = t.Character;
                    if (c == null || c.IsDead || c.Closed) return;
                    SetLevels(c, a.Level);
                    if (a.Food.HasValue) SetFood(c, (float)a.Food.Value);
                    Record("FITNESS_ARRIVE steam=" + t.Steam + " minutes=" + F(a.Minutes) + " level=" + a.Level
                           + " owedFood=" + (a.Food.HasValue ? F(a.Food.Value) : "none") + " " + Readback(c));
                    return;

                case FitnessOp.Fit:
                case FitnessOp.Repair:
                case FitnessOp.Train:
                    NexusFitnessAsk done = Confirmed(t, a);
                    if (done == null) return;
                    Record((a.Op == FitnessOp.Fit ? "GEAR_FIT" : a.Op == FitnessOp.Repair ? "GEAR_REPAIR" : "FITNESS_TRAINED")
                           + " steam=" + t.Steam + (done.Gear != null ? " gear=" + done.Gear : "") + " minutes=" + F(a.Minutes) + " level=" + a.Level
                           + " " + WornText(t));
                    return;

                case FitnessOp.Wear:
                    Take(t, a);
                    return;

                case FitnessOp.Active:
                    Take(t, a);
                    if (a.Level > before)
                        Record("FITNESS_LEVEL steam=" + t.Steam + " minutes=" + F(a.Minutes) + " level=" + a.Level);
                    return;
            }
        }

        /// <summary>Takes the answer to the oldest owed report off the queue; null when it answers another.</summary>
        private NexusFitnessAsk Confirmed(Tracked t, NexusFitnessAnswer a)
        {
            if (t.Owed.Count == 0 || t.Owed[0].Id != a.Id) return null;
            NexusFitnessAsk ask = t.Owed[0];
            t.Owed.RemoveAt(0);
            t.OwedSentUtc = default(DateTime);
            Take(t, a);
            return ask;
        }

        private static string WornText(Tracked t)
        {
            WornGear w = t.Guard.Worn;
            return "armor=" + (w.Armor ?? "none") + (w.Armor != null ? ":" + F(w.ArmorCondition) : "")
                 + " shield=" + (w.Shield ?? "none") + (w.Shield != null ? ":" + F(w.ShieldCondition) + ":" + F(t.Guard.Charge(DateTime.UtcNow)) : "");
        }

        private void Take(Tracked t, NexusFitnessAnswer a)
        {
            t.Guard.Take(a.Gear, _gear);
            t.Known = true;
            t.Minutes = a.Minutes;
            t.Level = a.Level;
        }

        // ---------------------------------------------------------------- the character

        private static IEnumerable<MySurvivalBuffBase> Buffs(MyCharacter c)
        {
            foreach (var component in c.Components)
            {
                var buff = component as MySurvivalBuffBase;
                if (buff != null) yield return buff;
            }
        }

        /// <summary>Stops SE's clock on every buff and answers the minutes its levels stand for.</summary>
        private double StopClocks(MyCharacter c)
        {
            double minutes = 0;
            double perLevel = FitnessRules.From(_tuning()).MinutesPerLevel;
            foreach (MySurvivalBuffBase buff in Buffs(c))
            {
                double into = 0;
                if (buff.ProgressionTime > 0 && buff.ProgressionTime != StoppedClock)
                {
                    var saved = buff.Serialize(false) as MyObjectBuilder_SurvivalBuffBase;
                    if (saved != null) into = Math.Min(1.0, Math.Max(0.0, saved.CurrentProgression / buff.ProgressionTime));
                }
                minutes = Math.Max(minutes, (buff.Level + into) * perLevel);
                buff.ProgressionTime = StoppedClock;
            }
            return minutes;
        }

        private static void SetLevels(MyCharacter c, int level)
        {
            if (!MySurvivalBuffsProgression.BuffsEnabled) return;
            foreach (MySurvivalBuffBase buff in Buffs(c))
            {
                buff.ProgressionTime = StoppedClock;
                if (buff.Level != level) buff.Level = level;
            }
        }

        /// <summary>Lets SE's clock raise a buff that is behind, with its own notice, and stops it at
        /// the level.</summary>
        private static void SettleLevels(MyCharacter c, int level)
        {
            if (!MySurvivalBuffsProgression.BuffsEnabled) return;
            foreach (MySurvivalBuffBase buff in Buffs(c))
            {
                int want = Math.Min(level, buff.MaxLevel);
                if (buff.Level < want) { if (buff.ProgressionTime != DueNow) buff.ProgressionTime = DueNow; continue; }
                if (buff.ProgressionTime != StoppedClock) buff.ProgressionTime = StoppedClock;
                if (buff.Level > want) buff.Level = want;
            }
        }

        /// <summary>Lowers food to <paramref name="share"/>. Never raises it: the character starts full,
        /// and anything lower by now is food used since.</summary>
        private static void SetFood(MyCharacter c, float share)
        {
            MyEntityStat food = c.StatComp != null ? c.StatComp.Food : null;
            if (food == null) return;
            float value = share * food.MaxValue;
            if (food.Value > value) food.Value = value;
        }

        private static string Readback(MyCharacter c)
        {
            var sb = new StringBuilder("buffs=");
            sb.Append(string.Join("/", Buffs(c).Select(b => b.Level.ToString()).ToArray()));
            MyCharacterStatComponent stats = c.StatComp;
            if (stats != null && stats.Health != null) sb.Append(" health=").Append(F(stats.Health.Value)).Append('/').Append(F(stats.Health.MaxValue));
            if (stats != null && stats.Food != null) sb.Append(" food=").Append(F(stats.Food.CurrentRatio));
            return sb.ToString();
        }

        // ---------------------------------------------------------------- activity

        /// <summary>A number that changes when the player's client sends different input: head and body
        /// direction, stance, held controls, and the terminal page open and the block behind it.</summary>
        private static long Signature(MyCharacter c, ulong steam, out bool input, out bool terminal, out string from)
        {
            long h = 17;
            input = false;
            var seat = c.Parent as MyShipController;
            if (seat != null)
            {
                from = "seat";
                var controls = (Sandbox.ModAPI.Ingame.IMyShipController)seat;
                input = controls.MoveIndicator != Vector3.Zero || controls.RotationIndicator != Vector2.Zero || controls.RollIndicator != 0f;
                h = Mix(h, seat.EntityId);
            }
            else
            {
                from = "foot";
                input = c.MoveIndicator != Vector3.Zero || c.IsShooting(MyShootActionEnum.PrimaryAction)
                        || c.IsShooting(MyShootActionEnum.SecondaryAction);
                h = Mix(h, (long)Math.Round(c.HeadLocalXAngle));
                h = Mix(h, (long)Math.Round(c.HeadLocalYAngle));
                Vector3D forward = c.WorldMatrix.Forward;
                h = Mix(h, (long)Math.Round(forward.X * 50));
                h = Mix(h, (long)Math.Round(forward.Y * 50));
                h = Mix(h, (long)Math.Round(forward.Z * 50));
                h = Mix(h, (long)c.GetCurrentMovementState());
            }

            terminal = false;
            var server = MyMultiplayer.ReplicationLayer as MyReplicationServer;
            var client = server != null ? server.GetClientData(new Endpoint(steam, 0)) as MyClientState : null;
            if (client != null)
            {
                terminal = client.Context != MyClientState.MyContextKind.None;
                h = Mix(h, (long)client.Context);
                h = Mix(h, client.ContextEntity != null ? client.ContextEntity.EntityId : 0);
            }
            return h;
        }

        private static long Mix(long h, long v) { unchecked { return h * 1000003 + v; } }

        // ---------------------------------------------------------------- what players and operators read

        /// <summary><c>!factions fitness</c>.</summary>
        internal string Describe(ulong steam)
        {
            Tracked t;
            if (!_tracked.TryGetValue(steam, out t) || !t.Known) return "Your fitness has not loaded yet; try again in a few seconds.";
            FactionTuning tuning = _tuning();
            return FitnessDesk.Describe(t.Minutes, t.Level, tuning.FitnessMinutesPerLevel, tuning.FitnessDeathLoss)
                 + "\n" + GearDesk.Describe(t.Guard.Worn, _gear);
        }

        /// <summary>The bridge's <c>factions fitness</c>: every player this server watches.</summary>
        internal string Status()
        {
            var sb = new StringBuilder("fitness: ledger=").Append(_holdsLedger ? Ledger().PlayerCount.ToString() : "authority")
                .Append(" watched=").Append(_tracked.Count);
            foreach (Tracked t in _tracked.Values)
            {
                sb.Append(" | ").Append(t.Steam).Append(t.Phantom ? " phantom" : "").Append(" level=").Append(t.Level)
                  .Append(" minutes=").Append(F(t.Minutes)).Append(t.Clock.Idle ? " idle" : " active")
                  .Append(t.Arriving ? " arriving" : "").Append(t.Owed.Count > 0 ? " unconfirmed=" + t.Owed.Count : "")
                  .Append(' ').Append(WornText(t));
                if (t.Character != null && !t.Character.Closed && !t.Character.IsDead) sb.Append(' ').Append(Readback(t.Character));
            }
            return sb.ToString();
        }

        private void Record(string line) { if (_record != null) _record(line); }

        private void Tell(ulong steam, string line)
        {
            if (string.IsNullOrEmpty(line) || _whisper == null) return;
            try { _whisper(steam, line); }
            catch (Exception ex) { Log.Warn(ex, "Fitness: could not tell " + steam + "."); }
        }

        private static string F(double v) { return v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }
    }

    /// <summary>Withholds SE's "survival buffs lost" notice at a death, which is untrue while fitness
    /// keeps them. Unbound, the notice shows and nothing else changes.</summary>
    [HarmonyPatch(typeof(MySurvivalBuffsProgression), "OnCharacterDead")]
    internal static class BuffsLostNoticePatch
    {
        [HarmonyPrefix]
        private static bool Prefix() { return FitnessService.Instance == null; }
    }
}
