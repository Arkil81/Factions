using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ObjectBuilders.Private;

namespace Factions
{
    /// <summary>What <see cref="BlueprintCheck.Run"/> found: the grids ready to register, root first,
    /// or the sentence that refuses them.</summary>
    internal sealed class BlueprintCheckResult
    {
        public string Refusal;
        public MyObjectBuilder_CubeGrid[] Grids;
        public int Blocks;
        /// <summary>The root grid is static: the design is a station.</summary>
        public bool Station;
        public int ScriptsRemoved;
        public int ScriptsKept;
        public int ProjectionsRemoved;
        public int CharactersRemoved;
    }

    /// <summary>
    /// The server's check of a blueprint published from the F10 window (FAC-438), run on a worker
    /// thread because a blueprint near the block cap takes long enough to parse to be felt on the game
    /// thread. Reads definitions only; registers nothing.
    ///
    /// <para><b>The grids are untrusted.</b> They were built by no one the server watched, so the
    /// grid count is bounded before any block is walked, every block must name a definition this
    /// server loads, and what a blueprint can carry that a scanned grid would not bring into a node
    /// is removed: projector blueprints, seated characters, and programmable-block scripts unless
    /// the publisher may write scripts here (<see cref="MayKeepScripts"/>).</para>
    ///
    /// <para><b>Kind follows the root grid</b>, the one with the most blocks, which is the grid a
    /// station is built around. The static rules after that are the live scans' own: a station's
    /// grids are all static and a ship's none.</para>
    /// </summary>
    internal static class BlueprintCheck
    {
        /// <summary>Bound on a blueprint's grids, checked before any block is read.</summary>
        public const int MaxGrids = 32;

        private const int MissingNamed = 5;

        /// <summary>Whether a blueprint from this player keeps its programmable-block scripts: they
        /// hold the Scripter role or a higher one on this server. Game thread.</summary>
        public static bool MayKeepScripts(ulong steamId)
        {
            return steamId != 0UL && MySession.Static != null
                && MySession.Static.GetUserPromoteLevel(steamId) >= MyPromoteLevel.Scripter;
        }

        public static BlueprintCheckResult Run(byte[] compressed, int maxShipBlocks, int maxStationBlocks, bool keepScripts)
        {
            var result = new BlueprintCheckResult();

            byte[] raw;
            if (!FactionsWire.TryInflateBlueprint(compressed, FactionsWire.MaxPublishInflatedBytes, out raw))
            {
                result.Refusal = "The blueprint could not be read: it is damaged, or larger than "
                                 + (FactionsWire.MaxPublishInflatedBytes >> 20) + " MB unpacked.";
                return result;
            }

            MyObjectBuilder_Definitions defs;
            ulong size;
            if (!MyObjectBuilderSerializerKeen.DeserializeXML(raw, out defs, out size) || defs == null)
            {
                result.Refusal = "The blueprint could not be read.";
                return result;
            }

            MyObjectBuilder_CubeGrid[] grids = null;
            if (defs.ShipBlueprints != null && defs.ShipBlueprints.Length > 0 && defs.ShipBlueprints[0] != null)
                grids = defs.ShipBlueprints[0].CubeGrids;
            else if (defs.Prefabs != null && defs.Prefabs.Length > 0 && defs.Prefabs[0] != null)
                grids = defs.Prefabs[0].CubeGrids;
            if (grids == null || grids.Length == 0)
            {
                result.Refusal = "The blueprint holds no grids.";
                return result;
            }
            if (grids.Length > MaxGrids)
            {
                result.Refusal = "The blueprint has " + grids.Length + " grids; at most " + MaxGrids + " can be published.";
                return result;
            }

            var list = new List<MyObjectBuilder_CubeGrid>(grids.Length);
            int blocks = 0;
            foreach (MyObjectBuilder_CubeGrid g in grids)
            {
                if (g == null || g.CubeBlocks == null || g.CubeBlocks.Count == 0) continue;
                list.Add(g);
                blocks += g.CubeBlocks.Count;
            }
            if (list.Count == 0)
            {
                result.Refusal = "The blueprint holds no blocks.";
                return result;
            }

            PromoteLargestToRoot(list);
            bool station = list[0].IsStatic;
            int cap = station ? maxStationBlocks : maxShipBlocks;
            if (blocks > cap)
            {
                result.Refusal = "That " + (station ? "station" : "ship") + " has " + blocks + " blocks — the cap is " + cap + ".";
                return result;
            }

            foreach (MyObjectBuilder_CubeGrid g in list)
            {
                if (station && !g.IsStatic)
                {
                    result.Refusal = "That is not a station: " + (g.DisplayName ?? "a grid") + " is a ship grid. "
                                     + "Every grid of a station blueprint must be static.";
                    return result;
                }
                if (!station && g.IsStatic)
                {
                    result.Refusal = "That blueprint mixes a ship with a static grid (" + (g.DisplayName ?? "a grid")
                                     + "). A ship blueprint must have no static grid.";
                    return result;
                }
            }

            var missing = new List<string>();
            int missingCount = 0;
            foreach (MyObjectBuilder_CubeGrid g in list)
            {
                foreach (MyObjectBuilder_CubeBlock b in g.CubeBlocks)
                {
                    MyCubeBlockDefinition def;
                    if (b != null && MyDefinitionManager.Static.TryGetCubeBlockDefinition(b.GetId(), out def) && def != null)
                        continue;
                    missingCount++;
                    string name = b == null ? "(empty)" : b.GetId().ToString();
                    if (missing.Count < MissingNamed && !missing.Contains(name)) missing.Add(name);
                }
            }
            if (missingCount > 0)
            {
                result.Refusal = "The blueprint uses " + missingCount + " block(s) this server does not have: "
                                 + string.Join(", ", missing) + (missingCount > missing.Count ? ", ..." : "") + ".";
                return result;
            }

            foreach (MyObjectBuilder_CubeGrid g in list)
            {
                foreach (MyObjectBuilder_CubeBlock b in g.CubeBlocks)
                {
                    var pb = b as MyObjectBuilder_MyProgrammableBlock;
                    if (pb == null) continue;
                    if (keepScripts)
                    {
                        if (!string.IsNullOrEmpty(pb.Program)) result.ScriptsKept++;
                        continue;
                    }
                    if (!string.IsNullOrEmpty(pb.Program)) result.ScriptsRemoved++;
                    pb.Program = null;
                    pb.Storage = "";
                    pb.DefaultRunArgument = null;
                }
                result.ProjectionsRemoved += GridAssembler.StripProjections(g.CubeBlocks);
                result.CharactersRemoved += GridAssembler.StripCharacters(g.CubeBlocks);
            }

            result.Grids = list.ToArray();
            result.Blocks = blocks;
            result.Station = station;
            return result;
        }

        /// <summary>The grid with the most blocks to index 0; a tie keeps the blueprint's order. The
        /// object-builder twin of <see cref="FactionRuntime.PromoteLargestGridToRoot"/>.</summary>
        internal static void PromoteLargestToRoot(List<MyObjectBuilder_CubeGrid> grids)
        {
            if (grids == null || grids.Count < 2) return;
            int best = 0;
            for (int i = 1; i < grids.Count; i++)
                if (grids[i].CubeBlocks.Count > grids[best].CubeBlocks.Count) best = i;
            if (best == 0) return;
            MyObjectBuilder_CubeGrid root = grids[best];
            grids[best] = grids[0];
            grids[0] = root;
        }
    }
}
