using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Engine.Voxels;            // MyStorageBase
using Sandbox.Game.Entities;            // MyVoxelBase
using VRage.Voxels;                     // IMyStorageDataProvider

namespace Factions
{
    /// <summary>
    /// Gives a feature rock whose storage was read without its plan its authored ore back (FAC-739).
    ///
    /// <para>A stored rock holds only its edited leaves; the rest is regenerated from generator, seed and
    /// size. A rock read before its plan was registered (<see cref="RockPlanScope"/>) therefore carries SE's
    /// own ore mix. Replacing the storage's provider with one built under the plan corrects every unstored
    /// leaf and leaves the stored ones alone. Both ends do it, so the rock a player sees is the rock they
    /// mine.</para>
    /// </summary>
    internal static class RockOreRestore
    {
        private static readonly string[] ShapeFields = { "Generator", "Seed", "Size", "GeneratorSeed" };

        /// <summary>Swaps in <paramref name="shape"/>, a <c>MyCompositeShapeProvider</c> built under the rock's
        /// plan. Refused, with the reason, unless it describes the same shape as the current provider: another
        /// seed, size or generator would move the ground around a player's tunnel.</summary>
        public static bool TryApply(MyVoxelBase voxel, object shape, out string refusal)
        {
            refusal = null;
            var provider = shape as IMyStorageDataProvider;
            var storage = voxel == null ? null : voxel.Storage as MyStorageBase;
            if (provider == null) { refusal = "no shape"; return false; }
            if (storage == null) { refusal = "no storage"; return false; }
            object current = storage.DataProvider;
            if (current == null) { refusal = "the storage has no provider"; return false; }
            if (!SameShape(current, provider)) { refusal = "the stored rock has another shape"; return false; }

            // The setter reports the whole rock as changed, which marks a voxel map edited. A rock nobody
            // edited stays unedited, or it could never be despawned.
            bool changed = voxel.ContentChanged, before = voxel.BeforeContentChanged;
            storage.DataProvider = provider;
            if (!changed)
            {
                voxel.ContentChanged = false;
                voxel.BeforeContentChanged = before;
            }
            return true;
        }

        private static bool SameShape(object a, object b)
        {
            if (a.GetType() != b.GetType()) return false;
            FieldInfo state = AccessTools.Field(a.GetType(), "m_state");
            if (state == null) return false;
            object sa = state.GetValue(a), sb = state.GetValue(b);
            foreach (string name in ShapeFields)
            {
                FieldInfo f = AccessTools.Field(state.FieldType, name);
                if (f == null || !Equals(f.GetValue(sa), f.GetValue(sb))) return false;
            }
            return true;
        }
    }
}
