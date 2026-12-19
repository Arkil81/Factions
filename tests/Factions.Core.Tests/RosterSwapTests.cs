using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Replacing a design in a roster by refitting its ships (<see cref="RosterSwap"/>,
    /// docs/roster-design-swap.md). Ids follow the case it was asked for with: a Guard roster of 200 Wakizashi
    /// and 40 Nagamaki at its own station, changed to the unrelated design Wakizashi-A.</summary>
    public class RosterSwapTests
    {
        private const string A = "Wakizashi", B = "Wakizashi-A", Other = "Nagamaki";
        private static readonly DateTime T0 = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);

        private sealed class Catalogue : IPrefabCatalogue, IPrefabVersionCatalogue, IOwnedPrefabCatalogue
        {
            /// <summary>Designs that are versions of another, by id.</summary>
            public readonly Dictionary<string, KeyValuePair<string, int>> Versions = new Dictionary<string, KeyValuePair<string, int>>();
            /// <summary>Designs with mass and no thrust: they can leave or reach nowhere with gravity.</summary>
            public readonly HashSet<string> Grounded = new HashSet<string>();
            public readonly Dictionary<string, string> Owners = new Dictionary<string, string>();
            public readonly HashSet<string> Unarmed = new HashSet<string>();
            public string FamilyOf(string id) { return Versions.TryGetValue(id, out var v) ? v.Key : id; }
            public int VersionOf(string id) { return Versions.TryGetValue(id, out var v) ? v.Value : 1; }
            public string LatestFor(string id, string tag)
            {
                string best = id;
                foreach (var kv in Versions)
                    if (kv.Value.Key == FamilyOf(id) && kv.Value.Value > VersionOf(best)) best = kv.Key;
                return best;
            }
            public string OwnerFactionTag(string id) { return Owners.TryGetValue(id, out string o) ? o : ""; }
            public long CargoLiters(string id) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string id) { return new Dictionary<string, long>(); }
            public long Cost(string id) { return 0; }
            public string FactionHint(string id) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string id)
            {
                return Unarmed.Contains(id) ? new WeaponBand[0] : new[] { new WeaponBand { Dps = 900, RangeM = 800 } };
            }
            public string GridSize(string id) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string hint)
            {
                return role == "Raid" ? new List<string> { A, B, Other, "Tanto" }.Where(x => !Unarmed.Contains(x)).ToList() : new List<string>();
            }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string id)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string id) { return Grounded.Contains(id) ? 50000 : 0; }
            public double DrillYieldScore(string id) { return 0; }
        }

        private sealed class Recipes : IRecipeRegistry
        {
            public readonly Dictionary<string, Dictionary<string, long>> Boms = new Dictionary<string, Dictionary<string, long>>
            {
                { A, new Dictionary<string, long> { { "Steel", 100 }, { "Gun", 10 }, { "Motor", 5 } } },
                { B, new Dictionary<string, long> { { "Steel", 120 }, { "Gun", 4 }, { "Thruster", 8 } } },
                { Other, new Dictionary<string, long> { { "Steel", 300 } } },
                { "Tanto", new Dictionary<string, long> { { "Steel", 50 } } },
            };
            public IEnumerable<ConversionRecipe> GetRecipesFor(string type, string id)
            {
                if (type != "Prefab" || !Boms.TryGetValue(id, out var bom)) yield break;
                yield return new ConversionRecipe
                {
                    BlueprintId = id,
                    Inputs = bom.Select(kv => new RecipeItem { TypeId = "MyObjectBuilder_Component", SubTypeId = kv.Key, Amount = kv.Value }).ToArray(),
                    Outputs = new RecipeItem[0],
                };
            }
            public IEnumerable<ConversionRecipe> AllRecipes { get { yield break; } }
            public int Count { get { return Boms.Count; } }
        }

        private sealed class Case
        {
            public WorldModel World;
            public SpatialNode Home, Depot;
            public FactionState St;
            public FleetRoster R;
            public Catalogue Cat = new Catalogue();
            public Recipes Rec = new Recipes();
            public readonly List<string> Log = new List<string>();

            /// <summary>One whole shipyard pass.</summary>
            public void Pass(int times = 1)
            {
                for (int i = 0; i < times; i++) new ShipyardManager().Tick(new List<FactionState> { St }, World, World.Tuning, Log);
            }

            public void Refresh() { HullRegistry.Refresh(St, World, World.Tuning, Log); }

            public RosterCommands.Result Run(string command)
            {
                RosterCommands.Result r = RosterCommands.Run(St, World, World.Tuning, command.Split(' '), 0);
                if (r.Log != null) Log.AddRange(r.Log);
                return r;
            }

            public void Ok(string command)
            {
                RosterCommands.Result r = Run(command);
                Assert.True(r.Ok, r.Text);
            }

            public int Members(string prefab, FleetRoster r = null)
            {
                return St.Hulls.Count(h => h.RosterId == (r ?? R).Id && h.PrefabId == prefab);
            }

            public RosterSwapReading Reading()
            {
                RosterSwapReading x = Assert.Single(RosterSwap.Evaluate(St, World, World.Tuning, R));
                Assert.Equal(x.Wanted, x.Converted + x.WaitingParts + x.Working + x.InTransit + x.Waiting + x.Busy + x.Vacant);
                return x;
            }

            /// <summary>Everything the faction owns in components: in stock, and in every hull and refit.</summary>
            public Dictionary<string, long> Wealth()
            {
                var total = new SortedDictionary<string, long>();
                Action<string, long> add = (k, n) => { total.TryGetValue(k, out long have); total[k] = have + n; };
                Action<string> hull = id => { if (Rec.Boms.TryGetValue(id, out var bom)) foreach (var kv in bom) add("Comp:" + kv.Key, kv.Value); };
                foreach (SpatialNode n in World.Graph.OwnedBy("F"))
                {
                    foreach (var kv in n.Inventory) add(kv.Key, kv.Value);
                    foreach (var kv in n.ShipStock) for (int i = 0; i < kv.Value; i++) hull(kv.Key);
                    foreach (DamagedHull dh in n.DamagedHulls) { hull(dh.PrefabId); foreach (var kv in dh.Collected) add(kv.Key, kv.Value); }
                }
                return total.Where(kv => kv.Value != 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            }

            public void Supply(SpatialNode n, int ships)
            {
                n.Inventory["Comp:Steel"] = 20 * ships;
                n.Inventory["Comp:Thruster"] = 8 * ships;
            }

            public void Work() { World.UtcNow = World.UtcNow.AddDays(2); }
        }

        /// <summary>HOME has a shipyard and the roster's ships; DEPOT, 40 km off, has none.</summary>
        private static Case Make(int a = 200, int other = 40, string duty = RosterDuty.Guard, int squadrons = 1, bool yard = true)
        {
            var c = new Case();
            c.World = TestSupport.World();
            c.World.UtcNow = T0;
            c.World.PrefabCatalogue = c.Cat;
            c.World.Recipes = c.Rec;
            c.Home = Node(c.World, "HOME", 0, yard);
            c.Home.DisplayName = "Kestrel";
            c.Depot = Node(c.World, "DEPOT", 40, false);
            c.Depot.DisplayName = "Heron";
            c.St = new FactionState { Tag = "F", IsPlayerFaction = true, MilitaryPosture = 0.5 };
            c.R = new FleetRoster
            {
                Id = "R-005", Name = "First Guard", Duty = duty, Squadrons = squadrons,
                HomeNodeId = "HOME", TargetNodeId = duty == RosterDuty.Raid ? null : "HOME", Priority = 3,
            };
            c.R.Slots.Add(new FleetRosterSlot { PrefabId = A, Count = a });
            if (other > 0) c.R.Slots.Add(new FleetRosterSlot { PrefabId = Other, Count = other });
            c.St.Rosters.Add(c.R);
            if (a > 0) c.Home.ShipStock[A] = a * squadrons;
            if (other > 0) c.Home.ShipStock[Other] = other * squadrons;
            c.Refresh();
            return c;
        }

        private static SpatialNode Node(WorldModel w, string id, double x, bool yard)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = "F";
            n.HoldStrength = 1.0;
            n.StableStationId = 1;
            if (yard) n.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            return n;
        }


        // ---- a large Guard roster ------------------------------------------------------------------

        [Fact]
        public void TwoHundredShips_AreRefittedATenAtATime_AndNothingIsBuiltOrReleased()
        {
            Case c = Make();
            Hull pick = c.St.Hulls.Where(h => h.PrefabId == A).ElementAt(17);
            pick.Name = "Iron Vigil";
            string named = pick.Id;
            List<string> before = c.St.Hulls.Select(h => h.Id).OrderBy(x => x).ToList();
            c.Supply(c.Home, 200);

            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=10 confirm");
            for (int pass = 0; pass < 100 && RosterSwap.AnySwap(c.R); pass++)
            {
                c.Pass();
                Assert.Empty(c.Home.BuildQueue);
                Assert.True(c.Home.DamagedHulls.Count <= 10);
                Assert.Equal(200, c.Members(A) + c.Members(B));
                Assert.Equal(40, c.Members(Other));
                // Every ship not in the yard is still the roster's to fly.
                c.Refresh();
                int held = c.Home.RosterHeld.Values.Sum();
                Assert.Equal(240 - c.Home.DamagedHulls.Count, held);
                c.Work();
            }

            Assert.False(RosterSwap.AnySwap(c.R));
            Assert.Equal(new[] { B + ":200", Other + ":40" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count));
            Assert.Equal(200, c.Members(B));
            Assert.Equal(before, c.St.Hulls.Select(h => h.Id).OrderBy(x => x).ToList());
            Hull vigil = c.St.Hulls.Single(h => h.Id == named);
            Assert.Equal("Iron Vigil|" + B + "|R-005", vigil.Name + "|" + vigil.PrefabId + "|" + vigil.RosterId);
            Assert.Equal("R-005|First Guard|Guard|1|HOME|HOME|3", c.R.Id + "|" + c.R.Name + "|" + c.R.Duty + "|" + c.R.Squadrons
                + "|" + c.R.HomeNodeId + "|" + c.R.TargetNodeId + "|" + c.R.Priority);
            Assert.Equal(200 * 6L, c.Home.Inventory["Comp:Gun"]);
            Assert.Equal(200 * 5L, c.Home.Inventory["Comp:Motor"]);
            Assert.Contains(c.Log, l => l == "F ROSTER_SWAP_DONE roster=R-005 from=Wakizashi to=Wakizashi-A count=200");
        }

        /// <summary>The control for the test above: naming the new design in the composition releases the old
        /// ships and orders the whole count anew, which is what a swap exists to avoid.</summary>
        [Fact]
        public void NamingTheNewDesignInTheComposition_ReleasesTheOldShips()
        {
            Case c = Make(a: 5, other: 0);
            c.Ok("set R-005 slots=Wakizashi-A:5");
            c.Pass();
            Assert.Equal(0, c.Members(A));
            Assert.Contains(c.Home.BuildQueue, e => e.PrefabId == B);
        }

        [Fact]
        public void TheFleetPlan_ReadsTheShipsTheRosterHas_AndTheNewDesignForTheRest()
        {
            Case c = Make(a: 10, other: 4);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=3 confirm");
            Assert.Same(c.St.Rosters[0], c.R);
            FleetRoster seen = Assert.Single(RosterSwap.Effective(c.St, c.St.Rosters));
            Assert.Equal(new[] { A + ":10", Other + ":4" }, seen.Slots.Select(s => s.PrefabId + ":" + s.Count));

            foreach (Hull lost in c.St.Hulls.Where(h => h.PrefabId == A).Take(2).ToList()) c.St.Hulls.Remove(lost);
            seen = Assert.Single(RosterSwap.Effective(c.St, c.St.Rosters));
            Assert.Equal(new[] { A + ":8", B + ":2", Other + ":4" }, seen.Slots.Select(s => s.PrefabId + ":" + s.Count));

            // A list with no swap in it is handed back as it is.
            c.Ok("swap R-005 Wakizashi cancel");
            Assert.Same(c.St.Rosters, RosterSwap.Effective(c.St, c.St.Rosters));
        }

        // ---- vacancies, other slots, other rosters ------------------------------------------------------

        [Fact]
        public void AShipLostDuringTheSwap_IsReplacedByTheNewDesign()
        {
            Case c = Make(a: 6, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Home.ShipStock[A] = 5;
            c.Pass();
            Assert.Equal(1, c.Reading().Vacant);
            Assert.Equal(new[] { B }, c.Home.BuildQueue.Select(e => e.PrefabId).ToArray());

            // A free ship of the new design takes the place instead of a build.
            Case d = Make(a: 6, other: 0);
            d.Home.ShipStock[B] = 1;
            d.Refresh();
            Assert.Equal(0, d.Members(B));
            d.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            d.Home.ShipStock[A] = 5;
            d.Pass();
            Assert.Equal(1, d.Members(B));
            Assert.Empty(d.Home.BuildQueue);
        }

        [Fact]
        public void AFreeShipOfEitherDesign_AndOtherRosters_AreLeftAlone()
        {
            Case c = Make(a: 4, other: 0);
            var second = new FleetRoster { Id = "R-006", Duty = RosterDuty.Standby, Squadrons = 1, HomeNodeId = "HOME", Priority = 1 };
            second.Slots.Add(new FleetRosterSlot { PrefabId = A, Count = 3 });
            c.St.Rosters.Add(second);
            c.Home.ShipStock[A] = 4 + 3 + 2;
            c.Home.ShipStock[B] = 1;
            c.Refresh();
            c.Supply(c.Home, 20);

            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=4 confirm");
            for (int i = 0; i < 6; i++) { c.Pass(); c.Work(); }

            Assert.False(RosterSwap.AnySwap(c.R));
            Assert.Equal(4, c.Members(B));
            Assert.Equal(3, c.Members(A, second));
            Assert.Equal(A, Assert.Single(second.Slots).PrefabId);
            Assert.Equal(2, c.St.Hulls.Count(h => h.RosterId == null && h.PrefabId == A));
            Assert.Equal(1, c.St.Hulls.Count(h => h.RosterId == null && h.PrefabId == B));
            Assert.Empty(c.Home.BuildQueue);
        }

        [Fact]
        public void ASlotThatAlreadyNamesTheNewDesign_KeepsItsShips_AndTakesTheOthersOnAtTheEnd()
        {
            Case c = Make(a: 4, other: 0);
            c.R.Slots.Add(new FleetRosterSlot { PrefabId = B, Count = 3, Concurrent = 2 });
            c.Home.ShipStock[B] = 3;
            c.Refresh();
            c.Supply(c.Home, 4);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass(); c.Work(); c.Pass(2);

            RosterSwapReading x = c.Reading();
            Assert.Equal(2, x.Converted);
            Dictionary<string, int> have = RosterCommands.HaveByDesign(c.St, c.R);
            Assert.Equal(2, RosterSwap.Have(c.St, c.R, c.R.Slots[0], have));
            Assert.Equal(3, RosterSwap.Have(c.St, c.R, c.R.Slots[1], have));

            for (int i = 0; i < 4; i++) { c.Work(); c.Pass(); }
            FleetRosterSlot only = Assert.Single(c.R.Slots);
            Assert.Equal(B + "|7|2", only.PrefabId + "|" + only.Count + "|" + only.Concurrent);
            Assert.Equal(7, c.Members(B));
            Assert.Empty(c.Home.BuildQueue);
        }

        [Fact]
        public void AShipOfTheNewDesignPlacedByHand_TakesTheOldestDesignsPlace()
        {
            Case c = Make(a: 3, other: 0);
            c.Home.ShipStock[B] = 1;
            c.Refresh();
            string b = c.St.Hulls.Single(h => h.PrefabId == B).Id;
            Assert.False(c.Run("assign R-005 " + b).Ok);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Ok("assign R-005 " + b);
            c.Refresh();
            Assert.Equal(2, c.Members(A));
            Assert.Equal(1, c.Members(B));
            Assert.Equal(1, c.Reading().Converted);
            Assert.Equal(1, c.St.Hulls.Count(h => h.RosterId == null && h.PrefabId == A));
        }

        [Fact]
        public void AShipInRepair_IsRepairedFirst_AndOneInFlightIsWaitedFor()
        {
            Case c = Make(a: 2, other: 0);
            c.Home.ShipStock.Remove(A);
            c.Home.DamagedHulls.Add(new DamagedHull { PrefabId = A, Integrity = 0.5, QueuedUtc = T0 });
            c.Home.DamagedHulls[0].Bill["Comp:Steel"] = 50;
            c.St.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, FleetId = "F1", OriginNodeId = "HOME", TargetNodeId = "DEPOT", ShipPrefabId = A, ConvoySize = 1,
                RosterId = "R-005", DepartedUtc = T0, EstimatedArrivalUtc = T0.AddDays(90),
            });
            c.Refresh();
            Assert.Equal(2, c.Members(A));
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            Assert.Equal(2, c.Members(A));
            RosterSwapReading x = c.Reading();
            Assert.Equal("2|0|ships_busy", x.Busy + "|" + x.Waiting + "|" + x.HoldCode);
            Assert.Null(Assert.Single(c.Home.DamagedHulls).RefitTo);
            Assert.DoesNotContain(c.Log, l => l.Contains("ROSTER_SWAP_HELD"));

            c.Home.Inventory["Comp:Steel"] = 50;
            c.Pass(); c.Work(); c.Pass(2);
            Assert.Equal(B, Assert.Single(c.Home.DamagedHulls).RefitTo);
        }

        // ---- stations -----------------------------------------------------------------------------

        [Fact]
        public void WithNoShipyardAnywhere_TheSwapIsAccepted_SaysWhy_AndStartsWhenOneIsBuilt()
        {
            Case c = Make(a: 5, other: 2, yard: false);
            RosterSwapQuote q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A, B);
            Assert.True(q.Ok);
            Assert.Equal("no_shipyard|None of your stations has a shipyard.", q.HoldCode + "|" + q.HoldText);
            Assert.Null(q.Yard);
            RosterCommands.Result r = c.Run("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            Assert.True(r.Ok);
            Assert.Contains("None of your stations has a shipyard.", r.Text);

            c.Pass(2);
            Assert.Equal(5, c.Members(A));
            Assert.Equal(5, c.Reading().Waiting);
            Assert.Equal(1, c.Log.Count(l => l == "F ROSTER_SWAP_HELD roster=R-005 from=Wakizashi to=Wakizashi-A reason=no_shipyard"));
            // Still one squadron as composed.
            Assert.Equal(7, RosterDispatch.Draw(c.St, c.World, c.R, out _, out _).Count);

            Case d = Make(a: 5, other: 2, yard: false);
            d.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            d.Pass();
            d.Home.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            d.Pass();
            Assert.Equal(2, d.Home.DamagedHulls.Count);
            Assert.Contains(d.Log, l => l.EndsWith("ROSTER_SWAP_HELD roster=R-005 from=Wakizashi to=Wakizashi-A reason=none"));
        }

        [Fact]
        public void EveryHold_NamesItsStation()
        {
            Case c = Make(a: 2, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Home.ShipyardPaused = true;
            RosterSwapReading x = c.Reading();
            Assert.Equal("shipyard_paused|The shipyard at Kestrel is paused.", x.HoldCode + "|" + x.HoldText);
            c.Depot.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            c.Depot.ShipyardPaused = true;
            Assert.Equal("The shipyards at Heron and Kestrel are paused.", c.Reading().HoldText);
            c.Home.ShipyardPaused = false;
            Assert.Equal("", c.Reading().HoldCode);

            c.World.PrefabBanned = id => id == B;
            Assert.Equal("banned|Wakizashi-A is banned on this server.", c.Reading().HoldCode + "|" + c.Reading().HoldText);
            c.World.PrefabBanned = null;
            c.World.PrefabOverCeiling = id => id == B;
            Assert.Equal("over_ceiling", c.Reading().HoldCode);
            c.World.PrefabOverCeiling = null;
            Dictionary<string, long> bom = c.Rec.Boms[B];
            c.Rec.Boms.Remove(B);
            Assert.Equal("no_recipe", c.Reading().HoldCode);
            c.Rec.Boms[B] = bom;
            c.Cat.Owners[B] = "X";
            Assert.Equal("design_unavailable", c.Reading().HoldCode);
            c.Cat.Owners.Clear();

            c.Cat.Grounded.Add(B);
            x = c.Reading();
            Assert.Equal("cannot_leave_shipyard|Wakizashi-A cannot fly out of Kestrel.", x.HoldCode + "|" + x.HoldText);
            c.Cat.Grounded.Clear();
            c.Ok("swap R-005 Wakizashi cap=0");
            Assert.Equal("paused", c.Reading().HoldCode);
        }

        [Fact]
        public void AShipThatCannotFlyToTheYard_IsNamedAsTheReason_AndStaysInService()
        {
            Case c = Make(a: 2, other: 0);
            c.Home.ShipStock.Remove(A);
            c.Depot.ShipStock[A] = 2;
            c.Refresh();
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Cat.Grounded.Add(A);
            RosterSwapReading x = c.Reading();
            Assert.Equal("shipyard_unreachable|Wakizashi cannot fly from Heron to Kestrel.", x.HoldCode + "|" + x.HoldText);

            // The same with the yard elsewhere and none at home.
            Case d = Make(a: 2, other: 0, yard: false);
            d.Depot.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            d.Cat.Grounded.Add(A);
            d.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            d.Pass();
            Assert.Empty(d.St.PendingFleets);
            Assert.Equal(2, d.Home.RosterHeld[A]);
            Assert.Equal("Wakizashi cannot fly from Kestrel to Heron.", d.Reading().HoldText);
            Assert.Contains(d.Log, l => l.EndsWith("reason=shipyard_unreachable"));
        }

        /// <summary>The roster's station has no yard: ships go to one that has, in the number the cap allows,
        /// and come home as the new design.</summary>
        [Fact]
        public void WithTheYardElsewhere_ShipsAreFerriedThere_AndMusterBringsThemBack()
        {
            Case c = Make(a: 4, other: 0, yard: false);
            c.Depot.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            c.Supply(c.Depot, 4);
            RosterSwapQuote q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A, B);
            Assert.True(q.Ferried);
            Assert.Equal("DEPOT|0|4", q.Yard.Id + "|" + q.AtYard + "|" + q.Parked);
            List<string> ids = c.St.Hulls.Select(h => h.Id).OrderBy(x => x).ToList();

            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            PendingFleetAction flight = Assert.Single(c.St.PendingFleets);
            Assert.Equal("Refit|2|R-005|" + A, flight.RelocationRole + "|" + flight.ConvoySize + "|" + flight.RosterId + "|" + flight.ShipPrefabId);
            Assert.Contains(c.Log, l => l.StartsWith("F ROSTER_SWAP_FERRY roster=R-005 prefab=Wakizashi to_design=Wakizashi-A count=2 from=HOME to=DEPOT"));
            Assert.Equal(2, c.Reading().InTransit);
            c.Pass();
            Assert.Single(c.St.PendingFleets);   // the cap counts ships on the way

            for (int i = 0; i < 40 && (RosterSwap.AnySwap(c.R) || c.St.PendingFleets.Count > 0); i++)
            {
                c.World.UtcNow = c.World.UtcNow.AddDays(1);
                ReinforceMissionSupport.FlyFleets(c.World, c.World.Tuning, new List<FactionState> { c.St }, c.Log);
                c.Refresh();
                RosterDispatch.Muster(c.St, c.World, c.World.Tuning, c.Log);
                c.Pass();
                Assert.True(c.Depot.DamagedHulls.Count <= 2);
                Assert.Equal(4, c.Members(A) + c.Members(B));
            }
            Assert.False(RosterSwap.AnySwap(c.R));
            Assert.Equal(4, c.Home.ShipStock[B]);
            Assert.Equal(ids, c.St.Hulls.Select(h => h.Id).OrderBy(x => x).ToList());
            Assert.Empty(c.Home.BuildQueue);
            Assert.Empty(c.Depot.BuildQueue);
        }

        [Fact]
        public void Muster_LeavesAShipWaitingAtAYard_ForTheRefitItIsNextFor()
        {
            Case c = Make(a: 3, other: 0, yard: false);
            c.Depot.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            c.Home.ShipStock.Remove(A);
            c.Depot.ShipStock[A] = 3;
            c.Refresh();
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            RosterDispatch.Muster(c.St, c.World, c.World.Tuning, c.Log);
            Assert.Equal(2, c.Depot.ShipStock[A]);
            Assert.Equal(1, Assert.Single(c.St.PendingFleets).ConvoySize);
        }

        // ---- changing it part way ---------------------------------------------------------------------

        [Fact]
        public void Cancel_ReturnsTheShipsInTheYardWithTheirParts_AndKeepsTheConvertedOnes()
        {
            Case c = Make(a: 10, other: 4);
            c.Supply(c.Home, 3);
            Dictionary<string, long> wealth = c.Wealth();
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=3 confirm");
            c.Pass(); c.Work(); c.Pass();                 // three done, three more in the yard without parts
            c.Home.Inventory["Comp:Steel"] = 25;          // enough for one and a quarter
            wealth["Comp:Steel"] = wealth["Comp:Steel"] + 25;
            c.Pass();
            Assert.Contains(c.Home.DamagedHulls, d => d.CollectedUnits() > 0);
            List<string> inYard = c.St.Hulls.Where(h => h.State == HullState.Repair).Select(h => h.Id).ToList();
            Assert.Equal(3, inYard.Count);

            RosterCommands.Result r = c.Run("swap R-005 Wakizashi cancel");
            Assert.True(r.Ok && r.Changed);
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(new[] { A + ":7", B + ":3", Other + ":4" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count));
            Assert.All(inYard, id => Assert.Equal(A + "|Parked|R-005", c.St.Hulls.Where(h => h.Id == id).Select(h => h.PrefabId + "|" + h.State + "|" + h.RosterId).Single()));
            Assert.Equal(wealth, c.Wealth());
            Assert.Contains(c.Log, l => l == "F ROSTER_SWAP_CANCELLED roster=R-005 from=Wakizashi to=Wakizashi-A converted=3 remaining=7 returned_from_yard=3 freed=0");

            c.Home.BuildQueue.Clear();
            c.Pass();
            Assert.Equal("7|3|4", c.Members(A) + "|" + c.Members(B) + "|" + c.Members(Other));
            Assert.Empty(c.Home.BuildQueue);
        }

        [Fact]
        public void Cancel_OverSeveralSquadrons_KeepsTheWholeNumberEach_AndFreesTheRest()
        {
            Case c = Make(a: 4, other: 0, squadrons: 3, duty: RosterDuty.Raid);
            c.Supply(c.Home, 5);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=5 confirm");
            c.Pass(); c.Work();
            c.Refresh();
            HullDamage.ServiceRepairs(c.World, c.Home, "F", c.Log, c.St);
            Assert.Equal(5, c.Members(B));
            RosterCommands.Result r = c.Run("swap R-005 Wakizashi cancel");
            Assert.Contains("do not divide among the squadrons", r.Text);
            Assert.Equal(new[] { A + ":3", B + ":1" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count));
            c.Refresh();
            Assert.Equal("7|3", c.Members(A) + "|" + c.Members(B));
            Assert.Equal(2, c.St.Hulls.Count(h => h.RosterId == null && h.PrefabId == B));
        }

        [Fact]
        public void PauseAndCap_ChangeOnlyWhatGoesInNext()
        {
            Case c = Make(a: 10, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=4 confirm");
            c.Pass();
            Assert.Equal(4, c.Home.DamagedHulls.Count);
            c.Ok("swap R-005 Wakizashi cap=2");
            c.Pass();
            Assert.Equal(4, c.Home.DamagedHulls.Count);
            c.Ok("swap R-005 Wakizashi cap=0");
            c.Supply(c.Home, 4);
            c.Pass(); c.Work(); c.Pass();
            Assert.Equal(4, c.Members(B));
            Assert.Empty(c.Home.DamagedHulls);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=7 confirm");   // the running pair: the cap changes, nothing restarts
            Assert.Equal(7, c.R.Slots[0].SwapCap);
            Assert.Equal(1, c.Log.Count(l => l.Contains("ROSTER_SWAP_STARTED")));
            c.Pass();
            Assert.Equal(6, c.Home.DamagedHulls.Count);
            Assert.False(c.Run("swap R-005 Wakizashi cap=x").Ok);
            Assert.False(c.Run("swap R-005 Wakizashi Wakizashi-A cap=0 confirm").Ok);
        }

        [Fact]
        public void AnotherTarget_EndsTheRunningSwap_AndTakesTheShipsThatRemain()
        {
            Case c = Make(a: 6, other: 0);
            c.Supply(c.Home, 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass(); c.Work(); c.Pass(2);
            Assert.Equal(2, c.Home.DamagedHulls.Count);
            c.Ok("swap R-005 Wakizashi Tanto cap=3 confirm");
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(new[] { A + ":4>Tanto", B + ":2>" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count + ">" + s.SwapTo));
            c.Pass();
            // It needs nothing the old design lacks, so there are no parts to wait for and no work to do.
            Assert.Equal(3, c.Members("Tanto"));
            Assert.Equal(2, c.Members(B));
        }

        [Fact]
        public void EditingTheRoster_KeepsOrEndsTheSwap()
        {
            Case c = Make(a: 6, other: 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();

            c.Ok("set R-005 slots=Wakizashi:8,Nagamaki:2 priority=9");
            Assert.Equal(B + "|2|8", c.R.Slots[0].SwapTo + "|" + c.R.Slots[0].SwapCap + "|" + c.R.Slots[0].Count);
            Assert.Equal(2, c.Home.DamagedHulls.Count);
            Assert.Equal(2, c.Reading().Vacant);

            c.Ok("set R-005 slots=Nagamaki:2");
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(6, c.Home.ShipStock[A]);
            c.Refresh();
            Assert.Equal(6, c.St.Hulls.Count(h => h.PrefabId == A && h.RosterId == null));
            Assert.Contains(c.Log, l => l.Contains("ROSTER_SWAP_CANCELLED"));
        }

        [Theory]
        [InlineData("set R-005 squadrons=0")]
        [InlineData("set R-005 duty=Keep")]
        public void LettingTheShipsGo_EndsTheSwap_WithASlotForTheConverted(string command)
        {
            Case c = Make(a: 6, other: 0);
            c.Supply(c.Home, 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass(); c.Work(); c.Pass();
            c.Ok(command);
            Assert.Equal(new[] { A + ":4>", B + ":2>" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count + ">" + s.SwapTo));
            Assert.Empty(c.Home.DamagedHulls);

            // Given its ships back, the roster has what it had.
            c.Ok("set R-005 squadrons=1 duty=Guard home=HOME");
            c.Pass();
            Assert.Equal("4|2", c.Members(A) + "|" + c.Members(B));
            Assert.Empty(c.Home.BuildQueue);
        }

        [Fact]
        public void RemovingTheRoster_OrUnassigningAShipInTheYard_BringsItOutAsItWas()
        {
            Case c = Make(a: 3, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            string inYard = c.St.Hulls.First(h => h.State == HullState.Repair).Id;
            c.Ok("unassign " + inYard);
            Assert.Single(c.Home.DamagedHulls);
            Hull h1 = HullRegistry.Find(c.St, inYard);
            Assert.Equal(A + "|Parked|", h1.PrefabId + "|" + h1.State + "|" + h1.RosterId);
            c.Ok("remove R-005");
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(3, c.Home.ShipStock[A]);
            c.Refresh();
            Assert.Equal(3, c.St.Hulls.Count(h => h.RosterId == null && h.State == HullState.Parked));
        }

        [Fact]
        public void DecommissioningEitherDesign_LeavesTheOthersShips()
        {
            Case c = Make(a: 6, other: 0);
            c.Supply(c.Home, 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass(); c.Work(); c.Pass();
            FleetDecommission.Run(c.World, c.St, A, 0, true, c.Log);
            Assert.Equal(new[] { B + ":2>" }, c.R.Slots.Select(s => s.PrefabId + ":" + s.Count + ">" + s.SwapTo));
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(2, c.Home.ShipStock[B]);

            Case d = Make(a: 6, other: 0);
            d.Supply(d.Home, 2);
            d.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            d.Pass(); d.Work(); d.Pass();
            FleetDecommission.Run(d.World, d.St, B, 0, true, d.Log);
            Assert.Equal(new[] { A + ":6>" }, d.R.Slots.Select(s => s.PrefabId + ":" + s.Count + ">" + s.SwapTo));
            Assert.Equal(4, d.Home.ShipStock[A]);
            Assert.False(d.Home.ShipStock.TryGetValue(B, out int left) && left > 0);
            Assert.Empty(d.Home.DamagedHulls);
        }

        [Fact]
        public void ABan_HoldsTheSwap_AndItGoesOnWhenLifted()
        {
            Case c = Make(a: 4, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            c.World.PrefabBanned = id => id == B;
            PrefabBanEnforcement.Apply(c.World, new[] { c.St }, B, c.Log);
            Assert.Empty(c.Home.DamagedHulls);
            c.Pass();
            Assert.Empty(c.Home.DamagedHulls);
            Assert.Equal(4, c.Members(A));
            Assert.Equal("banned", c.Reading().HoldCode);
            c.World.PrefabBanned = null;
            c.Pass();
            Assert.Equal(2, c.Home.DamagedHulls.Count);
        }

        // ---- refusals and the price --------------------------------------------------------------------

        [Theory]
        [InlineData("swap R-005 Wakizashi Wakizashi cap=1 confirm", "already names")]
        [InlineData("swap R-005 Tanto Wakizashi-A cap=1 confirm", "no slot for")]
        [InlineData("swap R-005 Wakizashi Freighter cap=1 confirm", "not a design your yards can build")]
        [InlineData("swap R-009 Wakizashi Wakizashi-A cap=1 confirm", "No roster")]
        [InlineData("swap R-005 Wakizashi Wakizashi-A confirm", "cap=<n>")]
        [InlineData("swap R-005 Wakizashi cancel", "not being replaced")]
        [InlineData("swap R-005 Wakizashi Wakizashi-A cancel", "cancel stands alone")]
        public void ARefusedSwap_SaysWhy_AndChangesNothing(string command, string reason)
        {
            Case c = Make(a: 2, other: 1);
            c.Cat.Unarmed.Add("Freighter");
            RosterCommands.Result r = c.Run(command);
            Assert.False(r.Ok);
            Assert.False(r.Changed);
            Assert.Contains(reason, r.Text);
            Assert.False(RosterSwap.AnySwap(c.R));
        }

        [Fact]
        public void ADesignThatIsBanned_OrTangledInAnotherSwap_IsRefused()
        {
            Case c = Make(a: 2, other: 2);
            c.World.PrefabBanned = id => id == B;
            Assert.Contains("banned", c.Run("swap R-005 Wakizashi Wakizashi-A cap=1 confirm").Text);
            c.World.PrefabBanned = null;
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            Assert.Contains("is itself being replaced", c.Run("swap R-005 Nagamaki Wakizashi cap=1 confirm").Text);
            c.R.Slots.Add(new FleetRosterSlot { PrefabId = B, Count = 1 });
            Assert.Contains("is what Wakizashi is being replaced with", c.Run("swap R-005 Wakizashi-A Tanto cap=1 confirm").Text);

            // Two designs may be replaced with the same one.
            c.Ok("swap R-005 Nagamaki Wakizashi-A cap=1 confirm");
            Case keep = Make(a: 2, other: 0);
            keep.Ok("set R-005 duty=Keep");
            Assert.Contains("none of its own to refit", keep.Run("swap R-005 Wakizashi Wakizashi-A cap=1 confirm").Text);
        }

        [Fact]
        public void TheQuote_ShowsThePriceAndWhereTheShipsAre_WithoutChangingAnything()
        {
            Case c = Make();
            c.Home.Inventory["Comp:Steel"] = 1234;
            c.Home.ShipStock[A] = 190;
            c.Depot.ShipStock[A] = 6;
            c.Refresh();
            string before = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(c.St, c.World.Graph.OwnedBy("F"), 10));

            RosterSwapQuote q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A.ToLowerInvariant(), B);
            Assert.True(q.Ok, q.Refusal);
            Assert.Equal("196|196|190|0|4", q.Ships + "|" + q.Parked + "|" + q.AtYard + "|" + q.Busy + "|" + q.Vacant);
            Assert.Equal(new[] { "Comp:Steel 20 3920 1234", "Comp:Thruster 8 1568 0" }, q.Needed.Select(l => l.Key + " " + l.PerShip + " " + l.Total + " " + l.Held));
            Assert.Equal(new[] { "Comp:Gun 6 1176", "Comp:Motor 5 980" }, q.Returned.Select(l => l.Key + " " + l.PerShip + " " + l.Total));
            Assert.True(q.OldHasRecipe);
            Assert.True(q.HoursPerShip > 0);
            Assert.Equal("HOME||False", q.Yard.Id + "|" + q.HoldCode + "|" + q.Ferried);

            RosterCommands.Result text = c.Run("swap R-005 Wakizashi Wakizashi-A");
            Assert.True(text.Ok);
            Assert.False(text.Changed);
            Assert.Contains("Each ship takes 20 Steel, 8 Thruster; returns 6 Gun, 5 Motor", text.Text);
            Assert.Contains("Nothing has changed.", text.Text);
            Assert.Equal(before, JsonConvert.SerializeObject(FactionStore.ToBrainDoc(c.St, c.World.Graph.OwnedBy("F"), 10)));
        }

        [Fact]
        public void AQuoteForTheRunningPair_IsStillAnswered_WithTheShipsToGo()
        {
            Case c = Make(a: 10, other: 0);
            c.Supply(c.Home, 3);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=3 confirm");
            c.Pass(); c.Work(); c.Pass();
            RosterSwapQuote q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A, B);
            Assert.True(q.Ok);
            Assert.Equal(B + "|3|7|7|0", q.CurrentTo + "|" + q.CurrentCap + "|" + q.Ships + "|" + q.Parked + "|" + q.Vacant);
            Assert.Equal(20, q.Needed.Single(l => l.Key == "Comp:Steel").PerShip);
            Assert.Equal(6, q.Returned.Single(l => l.Key == "Comp:Gun").PerShip);

            // Also when the new design may no longer be built: that is a hold, not a refusal.
            c.World.PrefabBanned = id => id == B;
            q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A, B);
            Assert.True(q.Ok);
            Assert.Equal("banned", q.HoldCode);
        }

        [Fact]
        public void OnlyTheFormsThatChangeSomething_NeedSpendingRights()
        {
            Func<string, bool> mutates = s => RosterCommands.IsMutation(s.Split(' '), 0);
            Assert.False(mutates("swap R-005"));
            Assert.False(mutates("swap R-005 Wakizashi"));
            Assert.False(mutates("swap R-005 Wakizashi Wakizashi-A"));
            Assert.False(mutates("swap R-005 Wakizashi Wakizashi-A cap=3"));
            Assert.True(mutates("swap R-005 Wakizashi Wakizashi-A cap=3 confirm"));
            Assert.True(mutates("swap R-005 Wakizashi cap=3"));
            Assert.True(mutates("swap R-005 Wakizashi cancel"));
            Assert.True(mutates("SET R-005 squadrons=1"));
            Assert.False(mutates("list"));
            Assert.True(RosterCommands.IsMutation("swap"));
        }

        [Fact]
        public void TheRosterLine_ShowsTheSwap()
        {
            Case c = Make(a: 10, other: 4);
            c.Supply(c.Home, 3);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=3 confirm");
            c.Pass(); c.Work(); c.Pass(2);
            Assert.Contains("Wakizashi 7/10 -> Wakizashi-A 3 (3 at a time, 3 in the yard) Nagamaki 4/4", RosterCommands.List(c.St, c.World));
            RosterSwapReading x = c.Reading();
            Assert.Equal("3|3|0|4", x.Converted + "|" + x.WaitingParts + "|" + x.Working + "|" + x.Waiting);
            Assert.Equal("Comp:Steel|60|0", x.ShortKey + "|" + x.ShortNeeded + "|" + x.ShortHeld);
            Assert.Equal(-1, x.NextDoneMinutes);
            Assert.Contains("3/10 done", c.Run("swap R-005").Text);
            c.Supply(c.Home, 3);
            c.Pass();
            x = c.Reading();
            Assert.Equal(3, x.Working);
            Assert.True(x.NextDoneMinutes > 0);
            Assert.Equal("", x.ShortKey);
        }

        // ---- components ------------------------------------------------------------------------------

        /// <summary>There and back between unrelated designs, with parts arriving piecemeal, a cancel on the way
        /// and a third design between: what the faction owns never changes.</summary>
        [Fact]
        public void ComponentsAreConserved_OverEveryRoundTrip()
        {
            Case c = Make(a: 7, other: 0);
            foreach (string k in new[] { "Comp:Steel", "Comp:Gun", "Comp:Motor", "Comp:Thruster" }) c.Home.Inventory[k] = 37;
            Dictionary<string, long> start = c.Wealth();
            var owned = new Dictionary<string, long>(start);
            int cancels = 0;
            Action check = () => Assert.Equal(owned.OrderBy(kv => kv.Key), c.Wealth().OrderBy(kv => kv.Key));
            Action<string, string> change = (from, to) =>
            {
                c.Ok("swap R-005 " + from + " " + to + " cap=3 confirm");
                for (int i = 0; i < 60 && RosterSwap.AnySwap(c.R); i++)
                {
                    c.Pass();
                    check();
                    foreach (string k in new[] { "Comp:Steel", "Comp:Gun", "Comp:Motor", "Comp:Thruster" })
                    {
                        c.World.AddNodeInventory("HOME", k, 11);
                        owned[k] = owned[k] + 11;
                    }
                    if (i == 3 && c.Members(from) > 0 && RosterSwap.AnySwap(c.R))
                    {
                        c.Ok("swap R-005 " + from + " cancel");
                        check();
                        cancels++;
                        c.Ok("swap R-005 " + from + " " + to + " cap=2 confirm");
                    }
                    if (i % 2 == 1) c.Work();
                }
                Assert.False(RosterSwap.AnySwap(c.R));
                check();
            };
            change(A, B);
            change(B, A);
            change(A, "Tanto");
            change("Tanto", B);
            change(B, A);
            Assert.Equal(7, c.Home.ShipStock[A]);
            Assert.Empty(c.Home.BuildQueue);
            Assert.True(cancels >= 3);
        }

        [Fact]
        public void ARecipeChangedWhileAShipIsInTheYard_ReturnsNothingTwice()
        {
            // The new design comes to need all the guns the old one had: crediting the surplus as it was
            // agreed would hand back guns the ship keeps.
            Case c = Make(a: 1, other: 0);
            c.Supply(c.Home, 1);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Pass();
            c.Rec.Boms[B]["Gun"] = 10;
            c.Rec.Boms[B]["Steel"] = 105;
            Dictionary<string, long> wealth = c.Wealth();
            c.Work(); c.Pass();
            Assert.Equal(1, c.Home.ShipStock[B]);
            Assert.Equal(wealth, c.Wealth());

            // Without a recipe at the end there is nothing to work a credit out from.
            Case d = Make(a: 1, other: 0);
            d.Supply(d.Home, 1);
            d.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            d.Pass();
            d.Rec.Boms.Remove(B);
            d.Work(); d.Pass();
            Assert.Equal(1, d.Home.ShipStock[B]);
            Assert.False(d.Home.Inventory.ContainsKey("Comp:Gun"));
        }

        [Fact]
        public void AnOldDesignWithoutARecipe_IsWorthNothing()
        {
            Case c = Make(a: 1, other: 0);
            c.Rec.Boms.Remove(A);
            RosterSwapQuote q = RosterSwap.Quote(c.St, c.World, c.World.Tuning, c.R, A, B);
            Assert.False(q.OldHasRecipe);
            Assert.Empty(q.Returned);
            Assert.Equal(new[] { "Comp:Steel 120", "Comp:Thruster 8", "Comp:Gun 4" }, q.Needed.Select(l => l.Key + " " + l.PerShip));
        }

        // ---- dispatch --------------------------------------------------------------------------------

        [Fact]
        public void ASquadronDrawnDuringTheSwap_IsTheSameSize_NewDesignFirst()
        {
            Case c = Make(a: 3, other: 1, squadrons: 2, duty: RosterDuty.Raid);
            c.R.Slots.Add(new FleetRosterSlot { PrefabId = B, Count = 1 });
            c.Home.ShipStock[B] = 2;
            c.Refresh();
            c.Supply(c.Home, 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass(); c.Work();
            c.Refresh();
            HullDamage.ServiceRepairs(c.World, c.Home, "F", c.Log, c.St);
            c.Refresh();
            Assert.Equal("4|4", c.Home.ShipStock[A] + "|" + c.Home.ShipStock[B]);

            List<string> squadron = RosterDispatch.Draw(c.St, c.World, c.R, out _, out _);
            // Slot order; the slot naming the new design outright is sure of its own ship.
            Assert.Equal(new[] { B, B, A, Other, B }, squadron);
        }

        // ---- a swap between versions, and beside a family refit --------------------------------------------

        [Fact]
        public void ASwapToANewerVersionOfTheSameDesign_BuildsNothing_AndAFamilyRefitLeavesItAlone()
        {
            Case c = Make(a: 5, other: 0);
            c.Cat.Versions[B] = new KeyValuePair<string, int>(A, 2);
            c.Supply(c.Home, 5);
            c.St.HullRefitCaps[A] = 1;
            c.Ok("swap R-005 Wakizashi Wakizashi cap=2 confirm");
            Assert.Equal(B, c.R.Slots[0].SwapTo);
            c.Pass();
            Assert.Equal(2, c.Home.DamagedHulls.Count);
            Assert.Equal(0, HullRefit.InRefit(c.World, "F", A));
            for (int i = 0; i < 5; i++) { c.Work(); c.Pass(); }
            Assert.Equal(5, c.Members(B));
            Assert.Empty(c.Home.BuildQueue);
        }

        /// <summary>The plan's lines count every version of a design together, so a vacancy has to be read off the
        /// whole count: four ships for a line of one would look like plenty.</summary>
        [Fact]
        public void AShipLostInASwapBetweenVersions_IsStillReplaced()
        {
            Case c = Make(a: 5, other: 0);
            c.Cat.Versions[B] = new KeyValuePair<string, int>(A, 2);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Home.ShipStock[A] = 4;
            c.Pass();
            Assert.Equal(new[] { B }, c.Home.BuildQueue.Select(e => e.PrefabId).ToArray());
        }

        /// <summary>Another ship of the same design finishing a repair beside it must not be taken for the ship in
        /// the yard for the swap.</summary>
        [Fact]
        public void TheShipInTheYard_KeepsItsIdentity_WhileAnIdenticalOneIsRepairedBesideIt()
        {
            Case c = Make(a: 1, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=1 confirm");
            c.Pass();
            string id = Assert.Single(c.St.Hulls).Id;
            c.Home.DamagedHulls.Add(new DamagedHull { PrefabId = A, Integrity = 0.5, QueuedUtc = T0 });
            c.Refresh();
            c.Home.DamagedHulls.RemoveAll(d => !d.IsRefit);
            c.Home.ShipStock[A] = 1;
            c.Refresh();
            Assert.Equal("Repair|R-005", HullRegistry.Find(c.St, id).State + "|" + HullRegistry.Find(c.St, id).RosterId);
            Assert.Equal(HullState.Parked, c.St.Hulls.Single(h => h.Id != id).State);
        }

        // ---- saved state ------------------------------------------------------------------------------

        private static FactionState Reload(Case c, Func<string, string> edit, out SpatialNode home, out string json)
        {
            string dir = Path.Combine(Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(c.St, c.World.Graph.OwnedBy("F"), FactionStore.DefaultLogCap));
                json = File.ReadAllText(store.BrainPath("F"));
                if (edit != null) File.WriteAllText(store.BrainPath("F"), edit(json));
                var graph = new SpatialGraph();
                FactionState st = FactionStore.ApplyBrainDoc(store.LoadBrain("F"), graph);
                home = graph.Nodes["HOME"];
                return st;
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public void ASwapInProgress_SurvivesARestart_AndAPlainRosterSavesNothingOfIt()
        {
            Case c = Make(a: 4, other: 1);
            SpatialNode home; string json;
            Reload(c, null, out home, out json);
            Assert.DoesNotContain("Swap", json);
            Assert.DoesNotContain("\"HullSerial", json);

            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            FactionState st = Reload(c, null, out home, out json);
            FleetRosterSlot slot = st.Rosters.Single().Slots[0];
            Assert.Equal(A + "|" + B + "|2", slot.PrefabId + "|" + slot.SwapTo + "|" + slot.SwapCap);
            Assert.Equal(c.Home.DamagedHulls.Select(d => d.RosterId + d.HullSerial + d.RefitTo), home.DamagedHulls.Select(d => d.RosterId + d.HullSerial + d.RefitTo));
            Assert.All(home.DamagedHulls, d => Assert.Equal("R-005", d.RosterId));

            // The design a running swap names is not garbage.
            Assert.Empty(PrefabVersions.Unreferenced(new[] { B }, new[] { json }));
        }

        /// <summary>A build without the feature drops its fields; what it leaves, this one reads as a roster of the
        /// old design with ordinary refits in the yard.</summary>
        [Fact]
        public void ASaveStrippedOfTheSwap_LosesNoShip()
        {
            Case c = Make(a: 4, other: 0);
            c.Ok("swap R-005 Wakizashi Wakizashi-A cap=2 confirm");
            c.Pass();
            SpatialNode home; string json;
            FactionState st = Reload(c, s =>
            {
                string cut = System.Text.RegularExpressions.Regex.Replace(s, "\"(SwapTo|SwapCap|HullSerial)\":\\s*(\"[^\"]*\"|\\d+),?", "");
                cut = cut.Replace("\"RefitShare\"", "\"X\"");
                return System.Text.RegularExpressions.Regex.Replace(cut, ",\\s*}", "}");
            }, out home, out json);
            Assert.False(RosterSwap.AnySwap(st.Rosters.Single()));
            Assert.Equal(2, home.DamagedHulls.Count);
            Assert.All(home.DamagedHulls, d => Assert.Equal(B, d.RefitTo));
            Assert.Equal(2, home.ShipStock[A]);
        }

        /// <summary>A player on an agent shard: the agent keeps the feature alive while the authority answers, and the
        /// authority grants it to a relayed client.</summary>
        [Fact]
        public void APlayerOnAnAgentShard_IsOfferedTheSwap()
        {
            int protocol = Factions.Wire.FactionsWire.ProtocolVersion;
            Assert.True((UplinkFeatureSets.Grant(UplinkFeatureSets.AgentServed, false, protocol) & Factions.Wire.WireFeatures.RosterSwap) != 0);
            Assert.True((UplinkFeatureSets.Grant(Factions.Wire.WireFeatures.RosterSwap, true, protocol) & Factions.Wire.WireFeatures.RosterSwap) != 0);
        }

        [Fact]
        public void TuningCarriesNothingOfASwap()
        {
            string json = JsonConvert.SerializeObject(new FleetRosterSlot { PrefabId = A, Count = 1, SwapTo = B, SwapCap = 3 });
            Assert.DoesNotContain("Swap", json);
        }
    }
}
