using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Factions.Core;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.ModAPI;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Replaces the voxel scans of Resource Radar (Workshop 3749868699) with <see cref="RadarVoxelSweep"/>
    /// and folds an ore ping's result into the dots its screen can show (FAC-717).
    ///
    /// <para>On 2026-12-21 one ore ping held production Main's game thread for over 80 s and the
    /// watchdog killed the server. The mod's 360 ping reads about 6.6 million single voxels on a worker
    /// thread, which takes the 5-10 s players see and invites a second press, and then, on the game
    /// thread, serialises one dot per ore cell it found into one XML packet and sends it to every player.
    /// Nothing bounds the dot count. The mod reads material only, so on a surface whose material it counts
    /// as ore the sky counts too.</para>
    ///
    /// <para>Each of the mod's four voxel workers gets a prefix that does the same job and skips the mod's
    /// body: the planet and space 360 pings (<c>Sonar360ParallelWorker</c>,
    /// <c>SpaceSonar360ParallelWorker</c>) and the planet and space live scans
    /// (<c>OreScanParallelWorker</c>, <c>SpaceOreScanParallelWorker</c>). Their inputs, outputs, wedge
    /// filters and ice rules are the mod's; only the sampling differs. The pings' dots then go through
    /// <see cref="RadarBlipClusters"/>. Who receives the packets is <see cref="ResourceRadarRouting"/>.</para>
    ///
    /// <para>Applied by hand at session load, as <see cref="SvsRayRangeCap"/> is: the mod compiles with the
    /// world, after plugin init. A worker whose fields are not the ones named here is left unpatched and
    /// named in <see cref="InactiveReason"/>; any exception inside a prefix runs the mod's own body.</para>
    /// </summary>
    internal static class ResourceRadarPatch
    {
        internal const string ModNamespace = "ResourceRadar.";

        /// <summary>The mod's ping cell (<c>lodShift = 5</c>, 32 m) and live-scan cell (<c>4</c>, 16 m).</summary>
        private const int PingLod = 5, LiveLod = 4;

        /// <summary>The mod's planet live scan stops collecting ice at this many cells and flags an ice lake.</summary>
        private const int LiveIceLakeCells = 30;

        /// <summary>False runs the mod's own scans (<c>factions bench radar off</c>). Not persisted.</summary>
        internal static volatile bool Enabled = true;

        /// <summary>Where a ping's one-line summary goes: the Factions day log.</summary>
        internal static Action<string> Sink;

        internal static int Patched { get; private set; }
        internal static string InactiveReason { get; private set; }

        [ThreadStatic] private static bool t_bypass;

        private static Binding _planetPing, _spacePing, _planetLive, _spaceLive;
        private static readonly Dictionary<string, Stat> Stats = new Dictionary<string, Stat>(StringComparer.Ordinal);

        private sealed class Stat
        {
            public long Runs, Fallbacks, Failures;
            public double TotalMs, MaxMs;
            public RadarVoxelSweep.Totals Last;
            public int LastRaw, LastOut;
            public string LastError;
        }

        /// <summary>The reflected shape of one of the mod's workers.</summary>
        private sealed class Binding
        {
            public string Kind;
            public Type Type;
            public MethodInfo DoWork;
            public FieldInfo VoxelMap, Asteroids, Center, MaxRange, Orientation, UiRadius, MinAngle, MaxAngle;
            public FieldInfo Blips, Patches, IcePoints, IceFlag;
            public Type BlipType;
            public FieldInfo BlipScreen, BlipName, BlipDistance;
            public Type PatchType;
            public FieldInfo PatchCentroid, PatchLabel;
        }

        /// <summary>Patches every loaded copy of the mod's workers. Returns a line for the Torch log, or null
        /// when the mod is not loaded.</summary>
        internal static string TryPatch(Harmony harmony)
        {
            Patched = 0;
            InactiveReason = null;
            if (harmony == null) { InactiveReason = "no Harmony instance"; return "Resource Radar NOT patched: " + InactiveReason + "."; }
            var missing = new List<string>();
            bool found = false;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type planetPing;
                try { planetPing = asm.GetType(ModNamespace + "Sonar360ParallelWorker", false); }
                catch (Exception) { continue; }
                if (planetPing == null) continue;
                found = true;
                Apply(harmony, BindPlanetPing(asm, missing), nameof(PlanetPingPrefix), ref _planetPing);
                Apply(harmony, BindSpacePing(asm, missing), nameof(SpacePingPrefix), ref _spacePing);
                Apply(harmony, BindLive(asm, "OreScanParallelWorker", false, missing), nameof(PlanetLivePrefix), ref _planetLive);
                Apply(harmony, BindLive(asm, "SpaceOreScanParallelWorker", true, missing), nameof(SpaceLivePrefix), ref _spaceLive);
                ApplySector(harmony, asm, missing);
                ApplySolo(harmony, asm, missing);
            }
            if (!found) return null;
            if (missing.Count > 0) InactiveReason = string.Join("; ", missing);
            string line = "Resource Radar scans replaced: " + Patched + " of 4 workers"
                          + (InactiveReason != null ? " (NOT patched: " + InactiveReason + ")" : "") + "."
                          + (_sectorPatched ? " Sector space scan has its own turn." : "")
                          + (_soloPatched ? " Live results reach a lone player." : "");
            return line;
        }

        // ---------------------------------------------------------------- the sector space scan's turn

        private static bool _sectorPatched;
        private static MethodInfo _clearStale;
        private static readonly Dictionary<long, long> LastSpaceScan = new Dictionary<long, long>();
        private static long _planetSkipped, _spaceHeld;
        private static volatile string _lastSpaceOres;

        /// <summary>The mod keeps one scan slot per cockpit, and any heartbeat starts a planet scan in it before
        /// the space scan is considered, whatever the distance to the planet. These prefixes keep the planet
        /// scan out of the slot when no planet is in reach, and space the space scans out.</summary>
        private static void ApplySector(Harmony harmony, Assembly asm, List<string> missing)
        {
            Type engine = asm.GetType(ModNamespace + "UnifiedScanningEngine", false);
            MethodInfo planet = engine == null ? null : AccessTools.Method(engine, "QueueTargetedOreServerScan");
            MethodInfo space = engine == null ? null : AccessTools.Method(engine, "QueueTargetedSpaceOreServerScan");
            MethodInfo clear = engine == null ? null : AccessTools.Method(engine, "ClearStaleOreScanResult", new[] { typeof(long), typeof(bool) });
            if (planet == null || space == null || clear == null) { missing.Add("sector scan queue"); return; }
            try
            {
                Patches info = Harmony.GetPatchInfo(planet);
                if (info == null || !info.Owners.Contains(harmony.Id))
                {
                    harmony.Patch(space, prefix: new HarmonyMethod(typeof(ResourceRadarPatch).GetMethod(nameof(QueueSpacePrefix), BindingFlags.NonPublic | BindingFlags.Static)));
                    harmony.Patch(planet, prefix: new HarmonyMethod(typeof(ResourceRadarPatch).GetMethod(nameof(QueuePlanetPrefix), BindingFlags.NonPublic | BindingFlags.Static)));
                }
                _clearStale = clear;
                LastSpaceScan.Clear();
                _sectorPatched = true;
            }
            catch (Exception ex) { missing.Add("sector scan queue: " + ex.GetType().Name + ": " + ex.Message); }
        }

        // ---------------------------------------------------------------- results for a lone player

        private static bool _soloPatched;
        private static long _soloSent;

        /// <summary>The mod's <c>TransmitTelemetry</c>, which sends every live scan result, returns before
        /// sending when <c>Players.Count</c> is 1 or less. On a dedicated server that one player is a client
        /// and needs the packet, so the postfix sends what the mod did not.</summary>
        private static void ApplySolo(Harmony harmony, Assembly asm, List<string> missing)
        {
            Type net = asm.GetType(ModNamespace + "UnifiedRadarNetworkManager", false);
            MethodInfo send = net == null ? null : AccessTools.Method(net, "TransmitTelemetry", new[] { typeof(long), typeof(string), typeof(string) });
            if (send == null) { missing.Add("live result sender"); return; }
            try
            {
                Patches info = Harmony.GetPatchInfo(send);
                if (info == null || !info.Owners.Contains(harmony.Id))
                    harmony.Patch(send, postfix: new HarmonyMethod(typeof(ResourceRadarPatch).GetMethod(nameof(TransmitPostfix), BindingFlags.NonPublic | BindingFlags.Static)));
                _soloPatched = true;
            }
            catch (Exception ex) { missing.Add("live result sender: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void TransmitPostfix(long __0, string __1, string __2)
        {
            if (!Enabled) return;
            try
            {
                if (MyAPIGateway.Session == null || !MyAPIGateway.Session.IsServer || MyAPIGateway.Utilities == null || !MyAPIGateway.Utilities.IsDedicated) return;
                if (MyAPIGateway.Multiplayer == null || !RadarSector.ModWithholds(MyAPIGateway.Multiplayer.Players.Count)) return;
                MyAPIGateway.Multiplayer.SendMessageToOthers(ResourceRadarRouting.ChannelId, Encoding.UTF8.GetBytes(__1 + ":" + __0.ToString(CultureInfo.InvariantCulture) + ":" + __2));
                _soloSent++;
            }
            catch (Exception ex) { Fail("live result sender", ex); }
        }

        private static bool QueuePlanetPrefix(object __instance, IMyTerminalBlock __0)
        {
            if (!Enabled || __0 == null || _clearStale == null) return true;
            try
            {
                Vector3D at = __0.WorldMatrix.Translation;
                foreach (MyPlanet p in MyPlanets.GetPlanets())
                    if (p != null && RadarSector.PlanetInReach(Vector3D.Distance(p.PositionComp.GetPosition(), at), p.MaximumRadius)) return true;
                _clearStale.Invoke(__instance, new object[] { __0.EntityId, false });
                _planetSkipped++;
                return false;
            }
            catch (Exception ex) { Fail("sector scan queue", ex); return true; }
        }

        private static bool QueueSpacePrefix(IMyTerminalBlock __0)
        {
            if (!Enabled || __0 == null) return true;
            long now = Stopwatch.GetTimestamp(), last;
            if (LastSpaceScan.TryGetValue(__0.EntityId, out last) && now - last < RadarSector.SpaceScanSeconds * Stopwatch.Frequency) { _spaceHeld++; return false; }
            if (LastSpaceScan.Count > 512) LastSpaceScan.Clear();
            LastSpaceScan[__0.EntityId] = now;
            return true;
        }

        private static void Apply(Harmony harmony, Binding b, string prefixName, ref Binding slot)
        {
            if (b == null) return;
            try
            {
                Patches info = Harmony.GetPatchInfo(b.DoWork);
                if (info == null || !info.Owners.Contains(harmony.Id))
                    harmony.Patch(b.DoWork, prefix: new HarmonyMethod(typeof(ResourceRadarPatch).GetMethod(prefixName, BindingFlags.NonPublic | BindingFlags.Static)));
                slot = b;
                Patched++;
            }
            catch (Exception ex)
            {
                InactiveReason = (InactiveReason == null ? "" : InactiveReason + "; ") + b.Kind + ": " + ex.GetType().Name + ": " + ex.Message;
            }
        }

        private static FieldInfo F(Type t, string name, Type fieldType, List<string> missing, string kind)
        {
            FieldInfo f = t == null ? null : t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null || (fieldType != null && !fieldType.IsAssignableFrom(f.FieldType)))
            {
                missing.Add(kind + "." + name);
                return null;
            }
            return f;
        }

        private static MethodInfo DoWorkOf(Type t)
        {
            return t == null ? null : AccessTools.Method(t, "DoWork");
        }

        private static Binding BindPlanetPing(Assembly asm, List<string> missing)
        {
            Type t = asm.GetType(ModNamespace + "Sonar360ParallelWorker", false);
            var b = new Binding { Kind = "planet ping", Type = t, DoWork = DoWorkOf(t) };
            int before = missing.Count;
            b.VoxelMap = F(t, "VoxelMap", typeof(IMyVoxelBase), missing, b.Kind);
            b.Center = F(t, "CenterPos", typeof(Vector3D), missing, b.Kind);
            b.MaxRange = F(t, "MaxRange", typeof(float), missing, b.Kind);
            b.Orientation = F(t, "LocalOrientationMatrix", typeof(MatrixD), missing, b.Kind);
            b.UiRadius = F(t, "UiRadius", typeof(float), missing, b.Kind);
            b.Blips = F(t, "CalculatedBlips", typeof(IList), missing, b.Kind);
            b.BlipType = t == null ? null : t.GetNestedType("ComputedSonarBlip", BindingFlags.Public | BindingFlags.NonPublic);
            BindBlip(b, missing);
            if (b.DoWork == null) missing.Add(b.Kind + ".DoWork");
            return missing.Count == before ? b : null;
        }

        private static Binding BindSpacePing(Assembly asm, List<string> missing)
        {
            Type t = asm.GetType(ModNamespace + "SpaceSonar360ParallelWorker", false);
            var b = new Binding { Kind = "space ping", Type = t, DoWork = DoWorkOf(t) };
            int before = missing.Count;
            if (t == null) { missing.Add(b.Kind); return null; }
            b.Asteroids = F(t, "AsteroidVoxels", typeof(IEnumerable), missing, b.Kind);
            b.Center = F(t, "CenterPos", typeof(Vector3D), missing, b.Kind);
            b.MaxRange = F(t, "MaxRange", typeof(float), missing, b.Kind);
            b.Orientation = F(t, "LocalOrientationMatrix", typeof(MatrixD), missing, b.Kind);
            b.UiRadius = F(t, "UiRadius", typeof(float), missing, b.Kind);
            b.Blips = F(t, "CalculatedBlips", typeof(IList), missing, b.Kind);
            b.BlipType = asm.GetType(ModNamespace + "SonarLogTargetBlueprint", false);
            BindBlip(b, missing);
            if (b.DoWork == null) missing.Add(b.Kind + ".DoWork");
            return missing.Count == before ? b : null;
        }

        private static void BindBlip(Binding b, List<string> missing)
        {
            if (b.BlipType == null) { missing.Add(b.Kind + " blip type"); return; }
            b.BlipScreen = F(b.BlipType, "ScreenOffset", typeof(Vector2), missing, b.Kind + " blip");
            b.BlipName = F(b.BlipType, "DisplayName", typeof(string), missing, b.Kind + " blip");
            b.BlipDistance = F(b.BlipType, "Distance", typeof(double), missing, b.Kind + " blip");
        }

        private static Binding BindLive(Assembly asm, string typeName, bool space, List<string> missing)
        {
            Type t = asm.GetType(ModNamespace + typeName, false);
            var b = new Binding { Kind = space ? "space live scan" : "planet live scan", Type = t, DoWork = DoWorkOf(t) };
            int before = missing.Count;
            if (t == null) { missing.Add(b.Kind); return null; }
            if (space) b.Asteroids = F(t, "AsteroidVoxels", typeof(IEnumerable), missing, b.Kind);
            else b.VoxelMap = F(t, "VoxelMap", typeof(IMyVoxelBase), missing, b.Kind);
            b.Center = F(t, "CenterPos", typeof(Vector3D), missing, b.Kind);
            b.MaxRange = F(t, "MaxRange", typeof(float), missing, b.Kind);
            b.Orientation = F(t, "OrientationMatrix", typeof(MatrixD), missing, b.Kind);
            b.MinAngle = F(t, "MinAngleDeg", typeof(float), missing, b.Kind);
            b.MaxAngle = F(t, "MaxAngleDeg", typeof(float), missing, b.Kind);
            b.Patches = F(t, "FinalPatches", typeof(IList), missing, b.Kind);
            b.IcePoints = F(t, "RawIcePoints", typeof(List<Vector3D>), missing, b.Kind);
            b.IceFlag = F(t, "EarlyIceLakeFlag", typeof(bool), missing, b.Kind);
            Type outer = asm.GetType(ModNamespace + "OreScanParallelWorker", false);
            b.PatchType = outer == null ? null : outer.GetNestedType("ProcessedPatchData", BindingFlags.Public | BindingFlags.NonPublic);
            if (b.PatchType == null) missing.Add(b.Kind + " patch type");
            else
            {
                b.PatchCentroid = F(b.PatchType, "Centroid", typeof(Vector3D), missing, b.Kind + " patch");
                b.PatchLabel = F(b.PatchType, "Label", typeof(string), missing, b.Kind + " patch");
            }
            if (b.DoWork == null) missing.Add(b.Kind + ".DoWork");
            return missing.Count == before ? b : null;
        }

        // ---------------------------------------------------------------- prefixes

        private static bool PlanetPingPrefix(object __instance) { return Ping(_planetPing, __instance, false); }
        private static bool SpacePingPrefix(object __instance) { return Ping(_spacePing, __instance, true); }
        private static bool PlanetLivePrefix(object __instance) { return Live(_planetLive, __instance, false); }
        private static bool SpaceLivePrefix(object __instance) { return Live(_spaceLive, __instance, true); }

        private static bool Ping(Binding b, object worker, bool space)
        {
            if (b == null || !Enabled || t_bypass || worker == null) return true;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                IList blips = (IList)b.Blips.GetValue(worker);
                if (blips == null) return true;
                Vector3D center = (Vector3D)b.Center.GetValue(worker);
                float maxRange = (float)b.MaxRange.GetValue(worker);
                MatrixD m = (MatrixD)b.Orientation.GetValue(worker);
                float ui = (float)b.UiRadius.GetValue(worker);
                var hits = new List<RadarVoxelSweep.Hit>();
                var totals = new RadarVoxelSweep.Totals();
                foreach (MyVoxelBase map in Maps(b, worker))
                {
                    int k = space ? -1 : RadarVoxelSweep.DepthCells(map, PingLod);
                    if (!RadarVoxelSweep.Sweep(map, center, maxRange, PingLod, k, null, hits, ref totals))
                    {
                        Record(b.Kind, sw, totals, 0, 0, fallback: true);
                        return true;
                    }
                }
                var raw = new List<RadarBlip>(hits.Count);
                foreach (RadarVoxelSweep.Hit h in hits)
                {
                    Vector3D rel = h.World - center;
                    float px = (float)Vector3D.Dot(rel, m.Right), py = (float)Vector3D.Dot(rel, m.Forward);
                    double flat = Math.Sqrt(px * px + py * py);
                    if (flat > maxRange || flat <= 0.01d) continue;
                    float ratio = (float)(flat / maxRange);
                    float heading = (float)Math.Atan2(px, py);
                    raw.Add(new RadarBlip(RadarOre.Name(h.Material), ratio * ui * (float)Math.Sin(heading), -ratio * ui * (float)Math.Cos(heading), flat));
                }
                float dot = RadarBlipClusters.DotUnits * (ui > 0 ? ui / RadarBlipClusters.UiRadius : 1f);
                List<RadarBlip> dots = RadarBlipClusters.Cluster(raw, dot, RadarBlipClusters.MaxDots, !space);
                blips.Clear();
                foreach (RadarBlip d in dots)
                {
                    object o = Activator.CreateInstance(b.BlipType);
                    b.BlipScreen.SetValue(o, new Vector2(d.X, d.Y));
                    b.BlipName.SetValue(o, d.Name);
                    b.BlipDistance.SetValue(o, d.Distance);
                    blips.Add(o);
                }
                double ms = Record(b.Kind, sw, totals, raw.Count, dots.Count, fallback: false);
                Action<string> sink = Sink;
                if (sink != null)
                    sink("RADAR_PING kind=" + (space ? "space" : "planet") + " ms=" + ms.ToString("0", CultureInfo.InvariantCulture)
                         + " chunks=" + totals.Chunks + " chunksRead=" + totals.ChunksRead + " candidates=" + totals.Candidates
                         + " reads=" + totals.Reads + " hits=" + totals.Hits + " dots=" + dots.Count);
                return false;
            }
            catch (Exception ex)
            {
                Fail(b.Kind, ex);
                return true;
            }
        }

        private static bool Live(Binding b, object worker, bool space)
        {
            if (b == null || !Enabled || t_bypass || worker == null) return true;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                IList patches = (IList)b.Patches.GetValue(worker);
                var ice = (List<Vector3D>)b.IcePoints.GetValue(worker);
                if (patches == null || ice == null) return true;
                Vector3D center = (Vector3D)b.Center.GetValue(worker);
                float maxRange = (float)b.MaxRange.GetValue(worker);
                MatrixD m = (MatrixD)b.Orientation.GetValue(worker);
                float minDeg = (float)b.MinAngle.GetValue(worker), maxDeg = (float)b.MaxAngle.GetValue(worker);
                Vector3D right = m.Right, forward = m.Forward, up = m.Up;
                // The mod's wedge: ahead of the ship, within [min, max] degrees of yaw, and in space within
                // 45 degrees of pitch.
                Func<Vector3D, bool> keep = w =>
                {
                    Vector3D rel = w - center;
                    float lx = (float)Vector3D.Dot(rel, right), ly = (float)Vector3D.Dot(rel, forward);
                    if (ly <= 0f) return false;
                    float yaw = (float)Math.Atan2(lx, ly) * 57.29578f;
                    if (yaw < minDeg || yaw > maxDeg) return false;
                    if (!space) return true;
                    float pitch = (float)Math.Atan2((float)Vector3D.Dot(rel, up), ly) * 57.29578f;
                    return pitch >= -45f && pitch <= 45f;
                };
                var hits = new List<RadarVoxelSweep.Hit>();
                var totals = new RadarVoxelSweep.Totals();
                foreach (MyVoxelBase map in Maps(b, worker))
                {
                    int k = space ? -1 : RadarVoxelSweep.DepthCells(map, LiveLod);
                    if (!RadarVoxelSweep.Sweep(map, center, maxRange, LiveLod, k, keep, hits, ref totals))
                    {
                        Record(b.Kind, sw, totals, 0, 0, fallback: true);
                        return true;
                    }
                }
                patches.Clear();
                ice.Clear();
                if (space)
                {
                    // Ice goes in as any other ore: the mod turns ice points more than 100 m apart into one
                    // "Ice Lake" at their mean, which in an asteroid field is empty space.
                    var points = new List<RadarPoint>(hits.Count);
                    foreach (RadarVoxelSweep.Hit h in hits) points.Add(new RadarPoint(h.World.X, h.World.Y, h.World.Z, RadarOre.Name(h.Material)));
                    foreach (RadarPoint p in RadarSector.Nearest(points, center.X, center.Y, center.Z, RadarSector.MaxDots))
                    {
                        object dot = Activator.CreateInstance(b.PatchType);
                        b.PatchCentroid.SetValue(dot, new Vector3D(p.X, p.Y, p.Z));
                        b.PatchLabel.SetValue(dot, p.Ore);
                        patches.Add(dot);
                    }
                    b.IceFlag.SetValue(worker, false);
                    Record(b.Kind, sw, totals, hits.Count, patches.Count, fallback: false);
                    _lastSpaceOres = RadarSector.Tally(points);
                    return false;
                }
                bool iceLake = false;
                foreach (RadarVoxelSweep.Hit h in hits)
                {
                    string name = RadarOre.Name(h.Material);
                    if (string.Equals(name, "Ice", StringComparison.OrdinalIgnoreCase))
                    {
                        if (iceLake) continue;
                        ice.Add(h.World);
                        if (ice.Count >= LiveIceLakeCells) iceLake = true;
                        continue;
                    }
                    object o = Activator.CreateInstance(b.PatchType);
                    b.PatchCentroid.SetValue(o, h.World);
                    b.PatchLabel.SetValue(o, name);
                    patches.Add(o);
                }
                b.IceFlag.SetValue(worker, iceLake);
                Record(b.Kind, sw, totals, hits.Count, patches.Count + ice.Count, fallback: false);
                return false;
            }
            catch (Exception ex)
            {
                Fail(b.Kind, ex);
                return true;
            }
        }

        private static IEnumerable<MyVoxelBase> Maps(Binding b, object worker)
        {
            if (b.VoxelMap != null)
            {
                var one = b.VoxelMap.GetValue(worker) as MyVoxelBase;
                if (one != null) yield return one;
                yield break;
            }
            var many = b.Asteroids.GetValue(worker) as IEnumerable;
            if (many == null) yield break;
            foreach (object o in many)
            {
                var map = o as MyVoxelBase;
                if (map != null) yield return map;
            }
        }

        private static double Record(string kind, Stopwatch sw, RadarVoxelSweep.Totals totals, int raw, int output, bool fallback)
        {
            double ms = sw.Elapsed.TotalMilliseconds;
            lock (Stats)
            {
                Stat s;
                if (!Stats.TryGetValue(kind, out s)) Stats[kind] = s = new Stat();
                if (fallback) s.Fallbacks++;
                else
                {
                    s.Runs++;
                    s.TotalMs += ms;
                    if (ms > s.MaxMs) s.MaxMs = ms;
                    s.Last = totals;
                    s.LastRaw = raw;
                    s.LastOut = output;
                }
            }
            return ms;
        }

        private static void Fail(string kind, Exception ex)
        {
            lock (Stats)
            {
                Stat s;
                if (!Stats.TryGetValue(kind, out s)) Stats[kind] = s = new Stat();
                s.Failures++;
                s.LastError = ex.GetType().Name + ": " + ex.Message;
            }
        }

        // ---------------------------------------------------------------- bench

        internal const string Usage = "bench: usage 'factions bench radar [status|on|off]' | 'factions bench radar ping <xKm> <yKm> <zKm> [altitudeM] [space]' | 'factions bench radar ping near <storageName> [space]' | 'factions bench radar live <xKm> <yKm> <zKm> [rangeM]' | 'factions bench radar sector [gridName]'"
                                      + " (the mod's planet or space 360 ping and this one at the surface below that point, on a worker thread; result in the Torch log)";

        internal static string Bench(string[] t)
        {
            string sub = t.Length > 3 ? t[3].ToLowerInvariant() : "status";
            switch (sub)
            {
                case "status": return Status();
                case "on": Enabled = true; ResourceRadarRouting.Enabled = true; return "radar: the mod's voxel scans run through Factions' sweep, and its packets go only to the players they are for.";
                case "off": Enabled = false; ResourceRadarRouting.Enabled = false; return "radar: the mod's own voxel scans run and its packets go to every player (until 'factions bench radar on' or a restart).";
                case "ping": return BenchPing(t);
                case "live": return BenchLive(t);
                case "sector": return BenchSector(t);
                default: return Usage;
            }
        }

        internal static string Status()
        {
            var sb = new StringBuilder();
            sb.Append("radar: patched=").Append(Patched).Append("/4 enabled=").Append(Enabled ? "yes" : "no");
            if (InactiveReason != null) sb.Append(" inactive=\"").Append(InactiveReason).Append('"');
            lock (Stats)
            {
                foreach (KeyValuePair<string, Stat> kv in Stats)
                {
                    Stat s = kv.Value;
                    sb.Append(" | ").Append(kv.Key).Append(": runs=").Append(s.Runs)
                      .Append(" avgMs=").Append((s.Runs > 0 ? s.TotalMs / s.Runs : 0).ToString("0", CultureInfo.InvariantCulture))
                      .Append(" maxMs=").Append(s.MaxMs.ToString("0", CultureInfo.InvariantCulture))
                      .Append(" fallbacks=").Append(s.Fallbacks).Append(" failures=").Append(s.Failures)
                      .Append(" last: chunksRead=").Append(s.Last.ChunksRead).Append(" candidates=").Append(s.Last.Candidates)
                      .Append(" reads=").Append(s.Last.Reads).Append(" hits=").Append(s.LastRaw).Append(" out=").Append(s.LastOut);
                    if (s.LastError != null) sb.Append(" error=\"").Append(s.LastError).Append('"');
                }
            }
            sb.Append(" | sector: patched=").Append(_sectorPatched ? "yes" : "no").Append(" planetScansSkipped=").Append(_planetSkipped)
              .Append(" spaceScansHeld=").Append(_spaceHeld);
            string ores = _lastSpaceOres;
            if (ores != null) sb.Append(" lastOres=").Append(ores.Length > 0 ? ores : "none");
            sb.Append(" | lone player: patched=").Append(_soloPatched ? "yes" : "no").Append(" sent=").Append(_soloSent);
            sb.Append(" | ").Append(ResourceRadarRouting.Status());
            return sb.ToString();
        }

        /// <summary>What a client's sector space screen makes the server hold: both leases, for the first cockpit
        /// whose grid has the antenna and ore detector the mod asks for. The mod's own queue does the rest;
        /// the result shows in <c>status</c>.</summary>
        private static string BenchSector(string[] t)
        {
            if (_clearStale == null) return "radar: the sector scan queue is not patched.";
            string want = t.Length > 4 ? string.Join(" ", t, 4, t.Length - 4) : null;
            Type engineType = _clearStale.DeclaringType;
            Type validator = engineType.Assembly.GetType(ModNamespace + "RadarHardwareValidator", false);
            MethodInfo antenna = validator == null ? null : AccessTools.Method(validator, "HasWorkingAntenna");
            MethodInfo detector = validator == null ? null : AccessTools.Method(validator, "HasWorkingOreDetector");
            FieldInfo instance = AccessTools.Field(engineType, "Instance");
            object engine = instance != null ? instance.GetValue(null) : AccessTools.Property(engineType, "Instance")?.GetValue(null, null);
            var scanner = AccessTools.Field(engineType, "ActiveScannerLeases")?.GetValue(engine) as Dictionary<long, int>;
            var space = AccessTools.Field(engineType, "ActiveSpaceOreLeases")?.GetValue(engine) as Dictionary<long, int>;
            if (engine == null || antenna == null || detector == null || scanner == null || space == null) return "radar: the mod's scan engine is not reachable.";
            int cockpits = 0;
            foreach (MyEntity e in MyEntities.GetEntities())
            {
                var grid = e as MyCubeGrid;
                if (grid == null || grid.Physics == null) continue;
                if (want != null && (grid.DisplayName ?? "").IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    var cockpit = block as Sandbox.ModAPI.IMyCockpit;
                    if (cockpit == null || !cockpit.IsFunctional) continue;
                    cockpits++;
                    var arg = new object[] { cockpit };
                    if (!(bool)antenna.Invoke(null, arg) || !(bool)detector.Invoke(null, arg)) continue;
                    scanner[cockpit.EntityId] = 300;
                    space[cockpit.EntityId] = 300;
                    return "radar: sector scan leased for 5 s for a cockpit on '" + grid.DisplayName + "' at " + Km(cockpit.WorldMatrix.Translation) + " km; read 'factions bench radar status'.";
                }
            }
            return "radar: no cockpit with a broadcasting antenna and an ore detector (" + cockpits + " cockpits looked at).";
        }

        private static string BenchPing(string[] t)
        {
            bool space = t.Length > 4 && string.Equals(t[t.Length - 1], "space", StringComparison.OrdinalIgnoreCase);
            int argc = space ? t.Length - 1 : t.Length;
            Binding b = space ? _spacePing : _planetPing;
            if (b == null) return "radar: the " + (space ? "space" : "planet") + " ping is not patched" + (InactiveReason != null ? " (" + InactiveReason + ")" : "") + ".";
            double x, y, z, alt = 20;
            if (argc >= 5 && string.Equals(t[4], "near", StringComparison.OrdinalIgnoreCase))
            {
                // 'near <storageName>': 200 m outside the named voxel map's bounds, for an asteroid field.
                if (argc < 6) return Usage;
                var all = new List<IMyVoxelBase>();
                MyAPIGateway.Session.VoxelMaps.GetInstances(all);
                IMyVoxelBase named = all.Find(v => string.Equals(v.StorageName, t[5], StringComparison.OrdinalIgnoreCase));
                if (named == null) return "radar: no voxel map named '" + t[5] + "'.";
                Vector3D c = named.PositionComp.WorldAABB.Center;
                Vector3D near = c + new Vector3D(named.PositionComp.WorldAABB.HalfExtents.X + 200, 0, 0);
                x = near.X / 1000; y = near.Y / 1000; z = near.Z / 1000;
                alt = double.NaN;
            }
            else if (argc < 7 || !double.TryParse(t[4], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                || !double.TryParse(t[5], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                || !double.TryParse(t[6], NumberStyles.Float, CultureInfo.InvariantCulture, out z)
                || (argc > 7 && !double.TryParse(t[7], NumberStyles.Float, CultureInfo.InvariantCulture, out alt)))
                return Usage;
            var at = new Vector3D(x * 1000, y * 1000, z * 1000);
            bool free = double.IsNaN(alt);
            MyPlanet planet = null;
            double best = double.MaxValue;
            foreach (MyPlanet p in MyPlanets.GetPlanets())
            {
                double d = Vector3D.DistanceSquared(p.PositionComp.GetPosition(), at);
                if (d < best) { best = d; planet = p; }
            }
            if (planet == null) return "radar: no planet in this world.";
            Vector3D surface = planet.GetClosestSurfacePointGlobal(ref at);
            Vector3D up = Vector3D.Normalize(surface - planet.PositionComp.GetPosition());
            Vector3D pos = free ? at : surface + up * alt;
            MatrixD orientation = MatrixD.CreateWorld(pos, Vector3D.CalculatePerpendicularVector(up), up);
            string where = planet.Generator != null ? planet.Generator.Id.SubtypeName : planet.StorageName;
            object input = planet;
            float range = 3000f;
            if (space)
            {
                // The mod's space ping: every loaded voxel map that is not a planet, within 10 km.
                range = 10000f;
                var maps = new List<IMyVoxelBase>();
                MyAPIGateway.Session.VoxelMaps.GetInstances(maps);
                maps.RemoveAll(v => v is MyPlanet || v.Storage == null || v.Storage.Size == Vector3I.Zero
                                    || Vector3D.DistanceSquared(pos, v.PositionComp.WorldMatrixRef.Translation) > (double)range * range);
                input = maps;
                where += " (" + maps.Count + " voxel maps within 10 km)";
            }
            Task.Run(() => RunBenchPing(b, input, range, planet, pos, orientation, where));
            return "radar: benchmarking the " + (space ? "space" : "planet") + " ping on " + where + " at "
                   + Km(pos) + " km; the result goes to the Torch log as 'Radar ping bench'.";
        }

        /// <summary>The planet live scan, both wedges, 2 m above the surface below the point: the mod's own
        /// sampling, then this one's first and repeated run.</summary>
        private static string BenchLive(string[] t)
        {
            Binding b = _planetLive;
            if (b == null) return "radar: the planet live scan is not patched" + (InactiveReason != null ? " (" + InactiveReason + ")" : "") + ".";
            double x, y, z;
            float range = 500f;
            if (t.Length < 7 || !double.TryParse(t[4], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                || !double.TryParse(t[5], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                || !double.TryParse(t[6], NumberStyles.Float, CultureInfo.InvariantCulture, out z)
                || (t.Length > 7 && (!float.TryParse(t[7], NumberStyles.Float, CultureInfo.InvariantCulture, out range) || range < 50f || range > 1000f)))
                return Usage;
            var at = new Vector3D(x * 1000, y * 1000, z * 1000);
            MyPlanet planet = null;
            double best = double.MaxValue;
            foreach (MyPlanet p in MyPlanets.GetPlanets())
            {
                double d = Vector3D.DistanceSquared(p.PositionComp.GetPosition(), at);
                if (d < best) { best = d; planet = p; }
            }
            if (planet == null) return "radar: no planet in this world.";
            Vector3D surface = planet.GetClosestSurfacePointGlobal(ref at);
            Vector3D up = Vector3D.Normalize(surface - planet.PositionComp.GetPosition());
            Vector3D pos = surface + up * 2;
            MatrixD orientation = MatrixD.CreateWorld(pos, Vector3D.CalculatePerpendicularVector(up), up);
            string where = planet.Generator != null ? planet.Generator.Id.SubtypeName : planet.StorageName;
            Task.Run(() =>
            {
                try
                {
                    string line = "Radar live bench on " + where + " at " + Km(pos) + " km, range " + range.ToString("0", CultureInfo.InvariantCulture)
                                  + " m: mod " + RunLive(b, planet, range, pos, orientation, true)
                                  + " | Factions first " + RunLive(b, planet, range, pos, orientation, false)
                                  + " | again " + RunLive(b, planet, range, pos, orientation, false);
                    FactionsPlugin.Log.Info(line);
                }
                catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Radar live bench failed."); }
            });
            return "radar: benchmarking the planet live scan on " + where + " at " + Km(pos) + " km; the result goes to the Torch log as 'Radar live bench'.";
        }

        private static string RunLive(Binding b, MyPlanet planet, float range, Vector3D pos, MatrixD orientation, bool modOwn)
        {
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            int ice = 0;
            Stopwatch sw = Stopwatch.StartNew();
            for (int slice = 0; slice < 2; slice++)
            {
                object worker = Activator.CreateInstance(b.Type);
                b.VoxelMap.SetValue(worker, planet);
                b.Center.SetValue(worker, pos);
                b.MaxRange.SetValue(worker, range);
                b.Orientation.SetValue(worker, orientation);
                b.MinAngle.SetValue(worker, slice == 0 ? -60f : 0f);
                b.MaxAngle.SetValue(worker, slice == 0 ? 0f : 60f);
                t_bypass = modOwn;
                try { b.DoWork.Invoke(worker, new object[] { null }); }
                finally { t_bypass = false; }
                foreach (object o in (IList)b.Patches.GetValue(worker))
                {
                    string n = (string)b.PatchLabel.GetValue(o) ?? "?";
                    int c;
                    names.TryGetValue(n, out c);
                    names[n] = c + 1;
                }
                ice += ((List<Vector3D>)b.IcePoints.GetValue(worker)).Count;
            }
            var sb = new StringBuilder();
            sb.Append("ms=").Append(sw.Elapsed.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)).Append(" ice=").Append(ice).Append(" ores=");
            bool any = false;
            foreach (KeyValuePair<string, int> kv in names) { sb.Append(any ? "," : "").Append(kv.Key).Append(':').Append(kv.Value); any = true; }
            return sb.ToString();
        }

        private static string Km(Vector3D p)
        {
            return (p.X / 1000).ToString("0.000", CultureInfo.InvariantCulture) + " " + (p.Y / 1000).ToString("0.000", CultureInfo.InvariantCulture)
                   + " " + (p.Z / 1000).ToString("0.000", CultureInfo.InvariantCulture);
        }

        private static void RunBenchPing(Binding b, object input, float range, MyPlanet planet, Vector3D pos, MatrixD orientation, string where)
        {
            try
            {
                string original = RunWorker(b, input, range, pos, orientation, true);
                string patched = RunWorker(b, input, range, pos, orientation, false);
                string line = "Radar ping bench (" + b.Kind + ") on " + where + " at " + Km(pos) + " km, depth cells "
                              + RadarVoxelSweep.DepthCells(planet, PingLod) + ": mod " + original + " | Factions " + patched;
                FactionsPlugin.Log.Info(line);
                Action<string> sink = Sink;
                if (sink != null) sink("RADAR_BENCH " + line);
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, "Radar ping bench failed.");
            }
        }

        private static string RunWorker(Binding b, object input, float range, Vector3D pos, MatrixD orientation, bool modOwn)
        {
            object worker = Activator.CreateInstance(b.Type);
            if (b.VoxelMap != null) b.VoxelMap.SetValue(worker, input);
            else b.Asteroids.SetValue(worker, input);
            b.Center.SetValue(worker, pos);
            b.MaxRange.SetValue(worker, range);
            b.Orientation.SetValue(worker, orientation);
            b.UiRadius.SetValue(worker, 100f);
            Stopwatch sw = Stopwatch.StartNew();
            t_bypass = modOwn;
            try { b.DoWork.Invoke(worker, new object[] { null }); }
            finally { t_bypass = false; }
            double ms = sw.Elapsed.TotalMilliseconds;
            IList blips = (IList)b.Blips.GetValue(worker);
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (object o in blips)
            {
                string n = (string)b.BlipName.GetValue(o) ?? "?";
                int c;
                names.TryGetValue(n, out c);
                names[n] = c + 1;
            }
            var top = new List<KeyValuePair<string, int>>(names);
            top.Sort((p, q) => q.Value.CompareTo(p.Value));
            var sb = new StringBuilder();
            sb.Append("ms=").Append(ms.ToString("0", CultureInfo.InvariantCulture)).Append(" dots=").Append(blips.Count);
            double xmlMs, xmlBytes;
            EstimateXml(b, blips, out xmlMs, out xmlBytes);
            sb.Append(" xmlBytes~").Append(xmlBytes.ToString("0", CultureInfo.InvariantCulture))
              .Append(" xmlMs~").Append(xmlMs.ToString("0", CultureInfo.InvariantCulture));
            sb.Append(" ores=");
            for (int i = 0; i < top.Count && i < 4; i++) sb.Append(i > 0 ? "," : "").Append(top[i].Key).Append(':').Append(top[i].Value);
            return sb.ToString();
        }

        /// <summary>What serialising these dots costs the game thread in the mod's completion callback,
        /// measured on up to 2,000 of them and scaled.</summary>
        private static void EstimateXml(Binding b, IList blips, out double ms, out double bytes)
        {
            ms = 0;
            bytes = 0;
            if (blips.Count == 0) return;
            Type log = b.Type.Assembly.GetType(ModNamespace + "SonarLogTargetBlueprint", false);
            if (log == null) return;
            FieldInfo ln = log.GetField("DisplayName"), ld = log.GetField("Distance"), ls = log.GetField("ScreenOffset");
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(log));
            int sample = Math.Min(blips.Count, 2000);
            for (int i = 0; i < sample; i++)
            {
                object src = blips[i];
                object o = Activator.CreateInstance(log);
                ln.SetValue(o, b.BlipName.GetValue(src));
                ld.SetValue(o, b.BlipDistance.GetValue(src));
                ls.SetValue(o, b.BlipScreen.GetValue(src));
                list.Add(o);
            }
            MethodInfo ser = typeof(VRage.Game.ModAPI.IMyUtilities).GetMethod("SerializeToXML").MakeGenericMethod(list.GetType());
            Stopwatch sw = Stopwatch.StartNew();
            string xml = (string)ser.Invoke(MyAPIGateway.Utilities, new object[] { list });
            double scale = (double)blips.Count / sample;
            ms = sw.Elapsed.TotalMilliseconds * scale;
            bytes = Encoding.UTF8.GetByteCount(xml) * scale;
        }
    }
}
