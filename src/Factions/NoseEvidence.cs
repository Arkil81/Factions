using Factions.Core;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using VRage.Game;
using VRage.ObjectBuilders;
using VRageMath;

namespace Factions
{
    /// <summary>The blocks other than seats that say which way a hull points, read from definitions so
    /// the prefab scan and the live grid agree (<see cref="HullOrientation.SelectNose"/>).</summary>
    internal static class NoseEvidence
    {
        private static readonly MyObjectBuilderType FlightBlockType = typeof(MyObjectBuilder_FlightMovementBlock);

        /// <summary>True for an AI Flight block or a fixed gun.</summary>
        internal static bool TryRead(MyCubeBlockDefinition def, MyBlockOrientation orientation, out HullSeat evidence)
        {
            evidence = new HullSeat();
            if (def == null) return false;
            evidence.IsFlightBlock = def.Id.TypeId == FlightBlockType;
            evidence.IsGun = def is MyWeaponBlockDefinition && !(def is MyLargeTurretBaseDefinition);
            if (!evidence.IsFlightBlock && !evidence.IsGun) return false;
            evidence.Forward = ThrustStatsHelper.ToThrustDirection(orientation.Forward);
            evidence.Up = ThrustStatsHelper.ToThrustDirection(orientation.Up);
            return true;
        }
    }
}
