using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using NLog;
using Sandbox.Game.World;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// Reads the NE Shields mod's config from world storage at session load and logs it, so the NPC-shield
    /// settings a world runs with are in the Torch log (FAC-678). Nothing when the mod is not on the world.
    /// </summary>
    internal static class NeShieldsWorld
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        /// <summary>The mod's script folder; its world storage is <c>Storage\&lt;id&gt;.sbm_&lt;folder&gt;</c>.</summary>
        private const string StorageFolder = "3651874886.sbm_NE_Shield";

        /// <summary>The config read at the last session load; null when the mod is absent or the file
        /// could not be read.</summary>
        internal static NeShieldsConfig Config { get; private set; }

        internal static void ReadAtSessionLoad()
        {
            Config = null;
            try
            {
                if (!ModOnWorld()) return;
                string path = Path.Combine(Path.Combine(Path.Combine(MySession.Static.CurrentPath, "Storage"), StorageFolder),
                                           NeShieldsConfig.FileName);
                if (!File.Exists(path))
                {
                    Log.Warn("NE Shields: on the world, no " + NeShieldsConfig.FileName + " at " + path + "; the mod's defaults apply (NPC shields off).");
                    return;
                }
                NeShieldsConfig cfg = NeShieldsConfig.Parse(File.ReadAllText(path));
                if (cfg == null)
                {
                    Log.Warn("NE Shields: " + path + " did not parse; the mod falls back to its defaults (NPC shields off).");
                    return;
                }
                Config = cfg;
                Log.Info("NE Shields: " + cfg.Describe());
                if (!cfg.NpcShieldsEnabled)
                    Log.Warn("NE Shields: NPC shields are off; Factions NPCs carry no shields.");
            }
            catch (Exception ex)
            {
                Log.Warn("NE Shields: config not read: " + ex.Message);
            }
        }

        private static bool ModOnWorld()
        {
            List<MyObjectBuilder_Checkpoint.ModItem> mods = MySession.Static == null ? null : MySession.Static.Mods;
            if (mods == null) return false;
            foreach (MyObjectBuilder_Checkpoint.ModItem m in mods)
                if (m.PublishedFileId == NeShieldsConfig.WorkshopId) return true;
            return false;
        }
    }
}
