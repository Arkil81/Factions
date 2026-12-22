using System.Collections.Generic;

namespace FactionsUI.Map;

/// <summary>
/// Which marker a click means. SE-free, so the test project compiles it by source include. Screen
/// pixels throughout.
/// </summary>
internal static class MapPick
{
    /// <summary>How far from a marker a click still means it when the only other thing under the
    /// cursor is a planet. Near the ground a planet fills the screen, so a near miss would
    /// otherwise always take the planet (FAC-723).</summary>
    internal const float NearMissPixels = 30f;

    /// <summary>A marker as it landed on screen this frame.</summary>
    internal struct Target
    {
        public string Id;
        public float X;
        public float Y;
        public float RadiusPx;
        /// <summary>The player's own marker: it gives the click up to anything else under it, since a
        /// player standing at a station covers the station's marker with their own.</summary>
        public bool Yields;
        /// <summary>The drawn name, when there is one.</summary>
        public bool HasLabel;
        public float LabelLeft;
        public float LabelTop;
        public float LabelRight;
        public float LabelBottom;
    }

    /// <summary>The marker under the cursor, or null: the nearest icon, then a name. Targets are in
    /// draw order, so of two overlapping names the one on top wins.</summary>
    internal static string Marker(List<Target> targets, float x, float y)
    {
        return Icon(targets, x, y, 0f, false) ?? Label(targets, x, y, false)
               ?? Icon(targets, x, y, 0f, true) ?? Label(targets, x, y, true);
    }

    /// <summary>The nearest marker within <see cref="NearMissPixels"/>, or null.</summary>
    internal static string NearMiss(List<Target> targets, float x, float y)
    {
        return Icon(targets, x, y, NearMissPixels, false) ?? Icon(targets, x, y, NearMissPixels, true);
    }

    /// <summary>By cursor proximity rather than depth, so a near marker does not win over a far one
    /// the cursor is actually pointing at.</summary>
    private static string Icon(List<Target> targets, float x, float y, float minRadius, bool yields)
    {
        string hit = null;
        float best = float.MaxValue;
        for (int i = 0; i < targets.Count; i++)
        {
            Target t = targets[i];
            if (t.Yields != yields) continue;
            float radius = t.RadiusPx > minRadius ? t.RadiusPx : minRadius;
            float dx = t.X - x, dy = t.Y - y;
            float d = dx * dx + dy * dy;
            if (d > radius * radius || d >= best) continue;
            best = d;
            hit = t.Id;
        }
        return hit;
    }

    private static string Label(List<Target> targets, float x, float y, bool yields)
    {
        for (int i = targets.Count - 1; i >= 0; i--)
        {
            Target t = targets[i];
            if (t.Yields != yields || !t.HasLabel) continue;
            if (x >= t.LabelLeft && x <= t.LabelRight && y >= t.LabelTop && y <= t.LabelBottom) return t.Id;
        }
        return null;
    }
}
