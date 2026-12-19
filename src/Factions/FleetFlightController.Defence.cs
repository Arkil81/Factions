using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.Entities;
using Sandbox.Game.EntityComponents;
using Sandbox.Game.GameSystems;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Fire from hulls this controller does not turn. Two kinds: the lead of a squadron defending
    /// itself outside a hold fight (<see cref="SelfDefence"/>), and an escort the controller could not
    /// take (<see cref="Escort"/> refused it) whose anchor is fighting. Either fires its nose-aligned
    /// guns when the target is in their cone and focuses its turrets on it, while whatever flies it
    /// goes on flying it. A defending lead's read is also its escorts' fight: they leave formation for
    /// it, leashed to the lead wherever it goes. A defending lead told to turn is taken under control
    /// and flies an ordinary <see cref="Fight"/> round the point where it turned.
    /// </summary>
    internal sealed partial class FleetFlightController
    {
        /// <summary>A hull not asked about for this long stops firing: its fleet has gone, or its ask
        /// has gone stale on an agent.</summary>
        private static readonly TimeSpan FireOnlyExpiry = TimeSpan.FromSeconds(1);

        private sealed class FireOnlyHull
        {
            /// <summary>Carries the grid, its nose block and its aim. Never in
            /// <see cref="_controlled"/>, so nothing here commands thrust or gyros.</summary>
            public FlightState Hull;
            public CombatState Combat;
            public DateTime AskedUtc;
            public DateTime NextAimUtc;
        }

        private sealed class DefenceState
        {
            public readonly FireOnlyHull Lead = new FireOnlyHull();
            /// <summary>The lead has turned and flies a <see cref="Fight"/> round <see cref="HomeWorld"/>.</summary>
            public bool Turned;
            /// <summary>It was taken off its autopilot to do it, and is owed a new one.</summary>
            public bool TookOver;
            public Vector3D HomeWorld;
            public DateTime NoTurnUntilUtc;
        }

        private readonly Dictionary<long, DefenceState> _defence = new Dictionary<long, DefenceState>();
        private readonly Dictionary<long, FireOnlyHull> _looseEscorts = new Dictionary<long, FireOnlyHull>();
        private readonly List<long> _fireOnlyGone = new List<long>();

        /// <summary>Defends the squadron led by <paramref name="leadId"/>. Called every frame for as
        /// long as it is under fire; <see cref="StopDefending"/> ends it. With <paramref name="turns"/>
        /// the lead leaves its course to fight a target that is not a station. Returns true while the
        /// lead is turned and fighting. After a false, <see cref="TakeDefenceHandback"/> says whether
        /// the lead is owed a fresh autopilot.</summary>
        public bool Defend(long leadId, IReadOnlyList<WeaponBand> ownBands, string fleetLabel, TargetScope scope,
                           TacticOrder? tacticOverride, TacticOrder? learned, bool turns)
        {
            DateTime nowUtc = DateTime.UtcNow;
            DefenceState d;
            if (!_defence.TryGetValue(leadId, out d))
            {
                FlightState hull = FireOnlyState(leadId);
                if (hull == null) return false;
                d = new DefenceState();
                d.Lead.Hull = hull;
                d.Lead.Combat = new CombatState { AimedFire = true, FireOnly = true };
                _defence[leadId] = d;
            }
            MyCubeGrid grid = d.Lead.Hull.Grid;
            if (grid.Closed || grid.MarkedForClose) return false;

            d.Lead.AskedUtc = nowUtc;
            if (d.Turned)
            {
                if (Fight(leadId, d.HomeWorld, ownBands, fleetLabel, true, scope, tacticOverride, learned)) return true;
                d.Turned = false;
                d.NoTurnUntilUtc = nowUtc.AddSeconds(SelfDefence.TurnCooldownSeconds);
                StopFighting(leadId);
                return false;
            }

            CombatState c = d.Lead.Combat;
            c.FleetLabel = fleetLabel;
            c.OwnBands = ownBands;
            c.Scope = scope;
            c.Override = tacticOverride;
            c.Learned = learned;
            // The anchor moves with the lead, so its escorts' leash does too.
            c.AnchorWorld = grid.PositionComp.WorldVolume.Center;
            if (nowUtc >= c.NextReadUtc)
            {
                c.NextReadUtc = nowUtc + CombatReadInterval;
                ReadFight(d.Lead.Hull, c, nowUtc);
            }

            if (!turns || !c.Active || !TargetLive(c) || c.Target.IsStatic || nowUtc < d.NoTurnUntilUtc) return false;
            bool took;
            if (!HoldForDefence(leadId, grid, nowUtc, out took)) return false;
            d.Turned = true;
            d.TookOver |= took;
            d.HomeWorld = c.AnchorWorld;
            EndAim(d.Lead.Hull, "turned");
            if (DebugTactics)
                Log.Info("DEFENCE_TURN eid=" + leadId + " target=" + c.TargetId + " tookOver=" + (took ? "yes" : "no"));
            return Fight(leadId, d.HomeWorld, ownBands, fleetLabel, true, scope, tacticOverride, learned);
        }

        /// <summary>Ends a squadron's defence. True when the lead was taken off its autopilot for it
        /// and the caller must wire it a new one.</summary>
        public bool StopDefending(long leadId)
        {
            DefenceState d;
            if (!_defence.TryGetValue(leadId, out d)) return false;
            _defence.Remove(leadId);
            EndAim(d.Lead.Hull, "defence_over");
            if (d.Turned) StopFighting(leadId);
            return d.TookOver;
        }

        /// <summary>True once when a lead that was taken off its autopilot to fight has stopped
        /// fighting: the caller wires it a new one.</summary>
        public bool TakeDefenceHandback(long leadId)
        {
            DefenceState d;
            if (!_defence.TryGetValue(leadId, out d) || d.Turned || !d.TookOver) return false;
            d.TookOver = false;
            return true;
        }

        /// <summary>An escort this controller does not fly fires at its anchor's target while the
        /// anchor fights or defends. Called every frame while it is refused.</summary>
        public void FireLoose(long entityId, long anchorId)
        {
            CombatState lead = CombatOf(anchorId);
            FireOnlyHull loose;
            bool had = _looseEscorts.TryGetValue(entityId, out loose);
            if (lead == null || !lead.AimedFire)
            {
                if (had) DropLoose(entityId, "fight_over");
                return;
            }
            if (!had)
            {
                FlightState hull = FireOnlyState(entityId);
                if (hull == null) return;
                loose = new FireOnlyHull { Hull = hull };
                _looseEscorts[entityId] = loose;
            }
            loose.Combat = lead;
            loose.AskedUtc = DateTime.UtcNow;
        }

        private void DropLoose(long entityId, string reason)
        {
            FireOnlyHull loose;
            if (!_looseEscorts.TryGetValue(entityId, out loose)) return;
            _looseEscorts.Remove(entityId);
            EndAim(loose.Hull, reason);
        }

        /// <summary>The fight a squadron's escorts join: the anchor's own while it flies one, else its
        /// defence; null while neither has a live target.</summary>
        private CombatState CombatOf(long anchorId)
        {
            FlightState st;
            if (_controlled.TryGetValue(anchorId, out st) && st.Combat != null && st.Combat.Active && TargetLive(st.Combat))
                return st.Combat;
            DefenceState d;
            if (_defence.TryGetValue(anchorId, out d) && !d.Turned && d.Lead.Combat.Active && TargetLive(d.Lead.Combat))
                return d.Lead.Combat;
            return null;
        }

        private FlightState FireOnlyState(long entityId)
        {
            MyCubeGrid grid;
            if (!MyEntities.TryGetEntityById(entityId, out grid, false) || grid == null || grid.Closed || grid.MarkedForClose)
                return null;
            return new FlightState
            {
                EntityId = entityId,
                Grid = grid,
                Kind = ManoeuvreKind.FormUp,
                Reference = NoseBlock(grid, FindAutopilot(grid)),
            };
        }

        /// <summary>Puts a lead under this controller for a <see cref="Fight"/>, on the gates an
        /// approach is taken on. False while it launches, breaks away or obeys a commander, and when
        /// it could not brake or hold itself up. <paramref name="took"/> when it was on its
        /// autopilot.</summary>
        private bool HoldForDefence(long leadId, MyCubeGrid grid, DateTime nowUtc, out bool took)
        {
            took = false;
            if (_wing.ContainsKey(leadId)) return false;
            FlightState st;
            if (_controlled.TryGetValue(leadId, out st))
                return st.Kind != ManoeuvreKind.Launch && !st.IsEscort && !st.LeaveFromWorld.HasValue;

            if (grid.Physics == null || _approachRetry.Refuses(leadId, nowUtc)) return false;
            MyEntityThrustComponent thrust = grid.Components.Get<MyEntityThrustComponent>();
            if (thrust == null) return false;
            double decel = EstimateDecelMs2(grid, thrust, grid.Physics.LinearVelocity);
            if (FlightManoeuvre.AbortsOnLostBraking(ManoeuvreKind.ApproachAndStop, PlanningDecelMs2(leadId, decel))) return false;
            double liftNow, liftHeld;
            if (ApproachCannotHoldAltitude(grid, thrust, ManoeuvreKind.ApproachAndStop, out liftNow, out liftHeld))
            {
                _approachRetry.Arm(leadId, nowUtc);
                return false;
            }
            MyGridGyroSystem gyros = grid.GridSystems != null ? grid.GridSystems.GyroSystem : null;
            TakeOver(leadId, grid, thrust, gyros, grid.PositionComp.GetPosition(), ManoeuvreKind.ApproachAndStop);
            took = true;
            return true;
        }

        /// <summary>Per tick: the triggers of every hull that fires without being turned.</summary>
        private void TickFireOnly()
        {
            if (_defence.Count == 0 && _looseEscorts.Count == 0) return;
            DateTime nowUtc = DateTime.UtcNow;

            _fireOnlyGone.Clear();
            foreach (KeyValuePair<long, DefenceState> kv in _defence)
                if (!FireOnlyTick(kv.Value.Lead, !kv.Value.Turned, false, nowUtc)) _fireOnlyGone.Add(kv.Key);
            for (int i = 0; i < _fireOnlyGone.Count; i++)
                if (StopDefending(_fireOnlyGone[i])) Release(_fireOnlyGone[i]);

            _fireOnlyGone.Clear();
            foreach (KeyValuePair<long, FireOnlyHull> kv in _looseEscorts)
                if (!FireOnlyTick(kv.Value, true, true, nowUtc)) _fireOnlyGone.Add(kv.Key);
            for (int i = 0; i < _fireOnlyGone.Count; i++) DropLoose(_fireOnlyGone[i], "fight_over");
        }

        /// <summary>One hull's triggers. <paramref name="reads"/> when the once-a-second aim read is
        /// this hull's to make (a defending lead's is made by its tactical read). False when the hull
        /// is gone or no longer asked about.</summary>
        private bool FireOnlyTick(FireOnlyHull h, bool fires, bool reads, DateTime nowUtc)
        {
            MyCubeGrid grid = h.Hull.Grid;
            if (grid == null || grid.Closed || grid.MarkedForClose || nowUtc - h.AskedUtc > FireOnlyExpiry) return false;
            if (!fires) return true;
            CombatState c = h.Combat != null && h.Combat.Active && TargetLive(h.Combat) ? h.Combat : null;
            try
            {
                if (reads && c != null && nowUtc >= h.NextAimUtc)
                {
                    h.NextAimUtc = nowUtc + CombatReadInterval;
                    ReadAim(h.Hull, c, nowUtc);
                }
                var unused = new FlightCommand();
                AimTick(h.Hull, c, h.Hull.Kind, grid.Physics != null ? grid.Physics.LinearVelocity : Vector3.Zero, ref unused,
                        false, nowUtc);
            }
            catch (Exception ex)
            {
                Log.Warn("FleetFlightController: defence fire failed for eid=" + h.Hull.EntityId + ": " + ex.Message);
                return false;
            }
            return true;
        }

        /// <summary>Stops every gun a defence switched on. For the controller's shutdown.</summary>
        private void EndAllFireOnly()
        {
            foreach (DefenceState d in _defence.Values) EndAim(d.Lead.Hull, "released");
            foreach (FireOnlyHull h in _looseEscorts.Values) EndAim(h.Hull, "released");
            _defence.Clear();
            _looseEscorts.Clear();
        }
    }
}
