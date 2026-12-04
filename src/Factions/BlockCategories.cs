using Factions.Wire;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// The category a block is counted under in the store's Ships tab bill (FAC-557), by its
    /// definition's type. The tests run in a fixed order and the first match wins, which matters
    /// where SE's types nest:
    /// <list type="bullet">
    ///   <item>Weapons come first, through <see cref="WeaponStatsHelper.IsScoreableWeapon"/>, so a
    ///   modded weapon built on a conveyor sorter is a weapon, not a conveyor.</item>
    ///   <item>Gas comes before Production, because <c>MyGasTankDefinition</c> and
    ///   <c>MyOxygenGeneratorDefinition</c> are both production block definitions.</item>
    ///   <item>Control is any ship controller, so a cryo chamber (a cockpit) counts there.</item>
    /// </list>
    /// Armor is the plain <c>CubeBlock</c> type, which is also what windows are.
    /// </summary>
    internal static class BlockCategories
    {
        public static WireBlockCategory Of(MyCubeBlockDefinition def)
        {
            if (def == null) return WireBlockCategory.Other;
            if (def is MyWeaponBlockDefinition || WeaponStatsHelper.IsScoreableWeapon(def)) return WireBlockCategory.Weapons;
            if (def is MyThrustDefinition) return WireBlockCategory.Thrusters;
            if (def is MyGyroDefinition) return WireBlockCategory.Gyroscopes;
            if (def is MyGasTankDefinition || def is MyOxygenGeneratorDefinition || def is MyOxygenFarmDefinition
                || def is MyAirVentDefinition) return WireBlockCategory.Gas;
            if (def is MyPowerProducerDefinition) return WireBlockCategory.Power;
            if (def is MyShipControllerDefinition) return WireBlockCategory.Control;
            if (def is MyCargoContainerDefinition) return WireBlockCategory.Cargo;
            if (def is MyShipToolDefinition) return WireBlockCategory.Tools;
            if (def is MyProductionBlockDefinition) return WireBlockCategory.Production;

            var type = def.Id.TypeId;
            if (type == typeof(MyObjectBuilder_Conveyor) || type == typeof(MyObjectBuilder_ConveyorConnector)
                || type == typeof(MyObjectBuilder_ConveyorSorter)) return WireBlockCategory.Conveyors;
            if (type == typeof(MyObjectBuilder_CubeBlock)) return WireBlockCategory.Armor;
            return WireBlockCategory.Other;
        }
    }
}
