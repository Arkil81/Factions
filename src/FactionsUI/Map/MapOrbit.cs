using System;

namespace FactionsUI.Map;

/// <summary>
/// The map camera's geometry: which way is north, the angles an orbit is described by, and how the
/// eye is kept above a planet's ground. SE-free, so the test project compiles it by source include.
/// </summary>
internal static class MapOrbit
{
    /// <summary>The sign of world Y at a planet's north pole. The compass mods and scripts players
    /// use put north at -Y, so the map does too: north is up and east is to the right (FAC-722). The
    /// camera's up vector and the pole markers both read this.</summary>
    internal const double NorthY = -1.0;

    /// <summary>Pitch is clamped just short of the poles: at exactly +/-90 degrees the look
    /// direction becomes parallel to the up vector and the view matrix degenerates.</summary>
    internal const double PitchLimit = Math.PI * 0.5 - 0.01;

    /// <summary>A focus deeper than this fraction of the keep-out radius is looking at the planet as
    /// a whole; above it, at a place on the planet.</summary>
    private const double DeepFocusFraction = 0.5;

    /// <summary>Unit vector from the focus to the eye. Positive pitch is the north side. The frame is
    /// SE's turned half a turn about X, not mirrored, so a drag turns the world the same way on
    /// screen whichever sign north has.</summary>
    internal static void Direction(double yaw, double pitch, out double x, out double y, out double z)
    {
        double cosPitch = Math.Cos(pitch);
        x = Math.Cos(yaw) * cosPitch;
        y = NorthY * Math.Sin(pitch);
        z = NorthY * Math.Sin(yaw) * cosPitch;
    }

    /// <summary>The angles that put the eye in the given direction from the focus.</summary>
    internal static void Angles(double x, double y, double z, out double yaw, out double pitch)
    {
        yaw = Math.Atan2(NorthY * z, x);
        pitch = ClampPitch(Math.Atan2(NorthY * y, Math.Sqrt(x * x + z * z)));
    }

    internal static double ClampPitch(double pitch)
    {
        return Math.Max(-PitchLimit, Math.Min(PitchLimit, pitch));
    }

    /// <summary>Cosine of the angle between the view's direction and the local vertical at a focus,
    /// given relative to the planet's centre: 1 is straight overhead, 0 the horizon.</summary>
    internal static double CosFromVertical(double fx, double fy, double fz, double yaw, double pitch)
    {
        double r = Math.Sqrt(fx * fx + fy * fy + fz * fz);
        if (r <= 0.0) return 1.0;
        double x, y, z;
        Direction(yaw, pitch, out x, out y, out z);
        return (fx * x + fy * y + fz * z) / r;
    }

    /// <summary>The end of a turn from one yaw to another by the shorter way round.</summary>
    internal static double NearestTurn(double fromYaw, double toYaw)
    {
        return fromYaw + Math.IEEERemainder(toYaw - fromYaw, Math.PI * 2.0);
    }

    /// <summary>
    /// Moves the eye until it is at least <paramref name="keepOutM"/> from a planet's centre. The
    /// focus is relative to that centre. Returns false when nothing had to move.
    ///
    /// <para>Around a place on the planet the view tips toward the local vertical and keeps its
    /// distance. Around the planet's middle it backs out and keeps its direction, because every
    /// direction is as good there and tipping would lock the orbit. The result is written to the
    /// orbit itself, so a drag that pushed against the ground has no dead zone on the way back.</para>
    /// </summary>
    internal static bool KeepOutside(double fx, double fy, double fz, double keepOutM,
                                     ref double yaw, ref double pitch, ref double distanceM)
    {
        double x, y, z;
        Direction(yaw, pitch, out x, out y, out z);
        double r = Math.Sqrt(fx * fx + fy * fy + fz * fz);
        double along = fx * x + fy * y + fz * z;
        double wanted = keepOutM * keepOutM;
        if (r * r + distanceM * distanceM + 2.0 * distanceM * along >= wanted) return false;

        if (r < keepOutM * DeepFocusFraction)
        {
            distanceM = -along + Math.Sqrt(wanted - r * r + along * along);
            return true;
        }

        distanceM = Math.Max(distanceM, keepOutM - r);
        double ux = fx / r, uy = fy / r, uz = fz / r;
        double cos = along / r;

        // The horizontal part of the view direction, which the tip keeps: any one will do when the
        // eye is straight below the focus.
        double tx = x - ux * cos, ty = y - uy * cos, tz = z - uz * cos;
        double t = Math.Sqrt(tx * tx + ty * ty + tz * tz);
        if (t < 1e-9)
        {
            bool useX = Math.Abs(ux) < 0.9;
            double ax = useX ? 1.0 : 0.0, ay = useX ? 0.0 : 1.0;
            double d = ax * ux + ay * uy;
            tx = ax - ux * d;
            ty = ay - uy * d;
            tz = -uz * d;
            t = Math.Sqrt(tx * tx + ty * ty + tz * tz);
        }

        double limit = (wanted - r * r - distanceM * distanceM) / (2.0 * r * distanceM);
        // The pitch clamp can pull the result back below the limit near a pole; tip a little further.
        for (int i = 0; i < 6; i++)
        {
            double c = Math.Max(-1.0, Math.Min(1.0, limit + i * 0.01));
            double s = Math.Sqrt(1.0 - c * c) / t;
            Angles(ux * c + tx * s, uy * c + ty * s, uz * c + tz * s, out yaw, out pitch);
            if (CosFromVertical(fx, fy, fz, yaw, pitch) >= limit - 1e-9) break;
        }
        return true;
    }
}
