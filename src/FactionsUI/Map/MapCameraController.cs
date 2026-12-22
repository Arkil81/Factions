using System;
using System.Collections.Generic;
using FactionsUI.GasGiants;
using Sandbox.Game.Entities;
using VRage.Game.Entity;
using VRage.Game.ModAPI.Interfaces;
using VRage.Game.Utils;
using VRageMath;

namespace FactionsUI.Map;

/// <summary>
/// The map's camera. Installing this as <c>MySession.Static.CameraController</c> is what makes the
/// map window show the real world: the game keeps rendering every frame regardless of which screen
/// has focus, and it asks whichever controller is installed where to look from. So the planets,
/// atmospheres, clouds, sunlight and skybox on the map are the actual ones, not a drawing of them.
///
/// Orbit state is a focus point plus spherical offset. Distances are metres, matching SE.
/// </summary>
internal sealed class MapCameraController : IMyCameraController
{
    /// <summary>The way the map is up: toward the north pole (<see cref="MapOrbit.NorthY"/>).</summary>
    private static readonly Vector3D MapUp = new Vector3D(0.0, MapOrbit.NorthY, 0.0);

    /// <summary>How far above the ground the eye is kept.</summary>
    private const double GroundClearanceM = 30.0;

    /// <summary>A view of a place on a planet that ends lower than 30 degrees above its horizon is
    /// replaced with one from straight above.</summary>
    private const double MinCosFromVertical = 0.5;

    private const double MinDistanceM = 500.0;

    /// <summary>
    /// How far out the camera may pull, and so what the far plane has to cover. Sized from the
    /// world rather than picked round: the live graph's furthest node sits ~11 760 km from origin
    /// (2 538 nodes, measured 2026-08-22), so 50 000 km frames the whole system with room to spare.
    /// Keeping this as tight as the world allows is what protects depth precision -- an arbitrarily
    /// huge far plane is the likeliest way to break the atmosphere shader and z-fighting.
    /// </summary>
    public const double MaxDistanceM = 5.0e7;   // 50 000 km

    /// <summary>How long a reframe takes. Long enough to read as travel, short enough that a
    /// double-click still feels like a command rather than a cutscene.</summary>
    private const double GlideSeconds = 0.6;

    /// <summary>Ceiling on one frame's contribution to a glide, so a hitched frame advances it by
    /// a hitch's worth rather than by however long the frame took.</summary>
    private const double MaxFrameSeconds = 0.1;

    public Vector3D Focus;
    public double DistanceM = 50_000.0;
    public double Yaw;
    public double Pitch = 0.6;

    /// <summary>The world's planets, which the eye is kept out of. The renderer's own list, refreshed
    /// every frame it draws.</summary>
    public List<MyPlanet> Planets;

    private bool _gliding;
    private Vector3D _glideFromFocus;
    private Vector3D _glideToFocus;
    private double _glideFromDistanceM;
    private double _glideToDistanceM;
    private double _glideElapsed;
    /// <summary>The glide also turns the view. Dropped when the player drags, so the drag wins.</summary>
    private bool _glideTurns;
    private double _glideFromYaw;
    private double _glideToYaw;
    private double _glideFromPitch;
    private double _glideToPitch;
    /// <summary>Both ends are on this planet, so the focus follows its curve instead of cutting
    /// through it.</summary>
    private Vector3D? _glideAround;

    public Vector3D EyePosition
    {
        get
        {
            double x, y, z;
            MapOrbit.Direction(Yaw, Pitch, out x, out y, out z);
            return Focus + new Vector3D(x, y, z) * DistanceM;
        }
    }

    /// <summary>Orbit by a screen-space drag. Scaled in radians per pixel, so the same drag turns
    /// the same amount whatever the zoom.</summary>
    public void Orbit(double deltaYaw, double deltaPitch)
    {
        _glideTurns = false;
        Yaw += deltaYaw;
        Pitch = MapOrbit.ClampPitch(Pitch + deltaPitch);
    }

    /// <summary>
    /// Pan the focus across the view plane. The step scales with distance so a drag moves the world
    /// under the cursor by roughly the same screen amount at every zoom level -- panning at system
    /// scale with a step tuned for close-up would be unusable, and vice versa.
    /// </summary>
    public void Pan(double rightPixels, double upPixels, double pixelsPerRadian)
    {
        CancelGlide();
        MatrixD orientation = MatrixD.CreateLookAt(EyePosition, Focus, MapUp);
        Vector3D right = new Vector3D(orientation.M11, orientation.M21, orientation.M31);
        Vector3D up = new Vector3D(orientation.M12, orientation.M22, orientation.M32);

        double metresPerPixel = DistanceM / Math.Max(pixelsPerRadian, 1.0);
        Focus += right * (-rightPixels * metresPerPixel) + up * (upPixels * metresPerPixel);
    }

    /// <summary>Exponential zoom: each notch is a fixed ratio, so the same wheel gesture feels the
    /// same whether the camera is 10 km or 10 million km out.</summary>
    public void Zoom(int notches)
    {
        if (notches == 0) return;
        CancelGlide();
        DistanceM = MathHelperD.Clamp(
            DistanceM * Math.Pow(0.85, notches), MinDistanceM, MaxDistanceM);
    }

    /// <summary>Frame a point at a sensible standoff, in one step. Used when the map opens on the
    /// player, where there is no previous view to travel from. On a planet it looks straight down.</summary>
    public void FrameOn(Vector3D target, double distanceM)
    {
        CancelGlide();
        Focus = target;
        DistanceM = MathHelperD.Clamp(distanceM, MinDistanceM, MaxDistanceM);
        MyPlanet planet = PlanetUnder(target);
        if (planet == null) return;
        Vector3D up = target - planet.PositionComp.GetPosition();
        MapOrbit.Angles(up.X, up.Y, up.Z, out Yaw, out Pitch);
    }

    /// <summary>
    /// Frame a point over <see cref="GlideSeconds"/> instead of in one step, so the player keeps
    /// their bearings: a map that cuts from a system view to a station gives no clue where that
    /// station was. Yaw and pitch are left alone -- the travel is the camera closing in, not the
    /// view spinning as well -- unless the target is on a planet and would be seen from its horizon
    /// or from below, when the view turns to look down on it.
    /// </summary>
    public void GlideTo(Vector3D target, double distanceM)
    {
        _glideFromFocus = Focus;
        _glideToFocus = target;
        _glideFromDistanceM = DistanceM;
        _glideToDistanceM = MathHelperD.Clamp(distanceM, MinDistanceM, MaxDistanceM);
        _glideElapsed = 0.0;
        _gliding = true;
        _glideTurns = false;
        _glideAround = null;

        MyPlanet planet = PlanetUnder(target);
        if (planet == null) return;
        Vector3D centre = planet.PositionComp.GetPosition();
        if (PlanetUnder(Focus) == planet) _glideAround = centre;

        Vector3D up = target - centre;
        // Far enough out, the whole planet is in view and the player's own angle is kept.
        if (_glideToDistanceM > GasGiantRenderRepair.DrawnRadiusM(planet) * 4.0) return;
        if (MapOrbit.CosFromVertical(up.X, up.Y, up.Z, Yaw, Pitch) >= MinCosFromVertical) return;
        _glideTurns = true;
        _glideFromYaw = Yaw;
        _glideFromPitch = Pitch;
        MapOrbit.Angles(up.X, up.Y, up.Z, out _glideToYaw, out _glideToPitch);
        _glideToYaw = MapOrbit.NearestTurn(Yaw, _glideToYaw);
    }

    /// <summary>The planet a point is on or low over, or null in open space and near a planet's
    /// centre, which is where the focus rests when the planet itself is framed.</summary>
    private MyPlanet PlanetUnder(Vector3D point)
    {
        if (Planets == null) return null;
        for (int i = 0; i < Planets.Count; i++)
        {
            MyPlanet planet = Planets[i];
            if (planet == null || planet.MarkedForClose) continue;
            double r = Vector3D.Distance(point, planet.PositionComp.GetPosition());
            double radius = GasGiantRenderRepair.DrawnRadiusM(planet);
            if (r > radius * 0.5 && r < radius * 2.0) return planet;
        }
        return null;
    }

    /// <summary>Keeps the eye above the ground, whatever moved it: a drag, a zoom, a pan, a glide or
    /// the ground itself being higher here (FAC-723).</summary>
    private void KeepAboveGround()
    {
        if (Planets == null) return;
        for (int i = 0; i < Planets.Count; i++)
        {
            MyPlanet planet = Planets[i];
            if (planet == null || planet.MarkedForClose) continue;
            Vector3D centre = planet.PositionComp.GetPosition();
            Vector3D eye = EyePosition;
            double height = Vector3D.Distance(eye, centre);
            double giantRadius;
            bool giant = GasGiantRenderRepair.IsGasGiant(planet, out giantRadius);
            double top = giant ? RggRenderRebuild.OutsideViewM(giantRadius) : planet.MaximumRadius;
            if (height >= top + GroundClearanceM) continue;

            double ground = giant ? top : GroundRadius(planet, centre, eye, height);
            Vector3D focus = Focus - centre;
            MapOrbit.KeepOutside(focus.X, focus.Y, focus.Z, ground + GroundClearanceM,
                ref Yaw, ref Pitch, ref DistanceM);
        }
    }

    /// <summary>The ground's distance from the planet's centre under a point. A failed terrain lookup
    /// answers with the average, so a planet mid-load cannot break the camera.</summary>
    private static double GroundRadius(MyPlanet planet, Vector3D centre, Vector3D point, double height)
    {
        if (height < 1.0) return planet.AverageRadius;
        try
        {
            double ground = Vector3D.Distance(planet.GetClosestSurfacePointGlobal(ref point), centre);
            return ground > 0.0 && ground <= planet.MaximumRadius ? ground : planet.AverageRadius;
        }
        catch (Exception)
        {
            return planet.AverageRadius;
        }
    }

    public void CancelGlide()
    {
        _gliding = false;
    }

    /// <summary>
    /// Advance an in-flight glide. Called once per frame by the screen, with the frame's own
    /// elapsed time clamped: a frame stalled by a world load must not teleport the camera most of
    /// the way to its target in one step.
    ///
    /// <para>The focus moves linearly and the distance <b>geometrically</b>, matching
    /// <see cref="Zoom"/>: distances here span five orders of magnitude, and a linear ramp from
    /// 11 000 km to 150 km spends nearly the whole travel inside the last few per cent of the
    /// journey, which reads as a stall followed by a lurch.</para>
    /// </summary>
    public void Advance(double seconds)
    {
        if (!_gliding) return;
        _glideElapsed += MathHelperD.Clamp(seconds, 0.0, MaxFrameSeconds);
        double t = MathHelperD.Clamp(_glideElapsed / GlideSeconds, 0.0, 1.0);
        double k = t * t * (3.0 - 2.0 * t);   // smoothstep: no jerk at either end

        Focus = Vector3D.Lerp(_glideFromFocus, _glideToFocus, k);
        if (_glideAround.HasValue)
        {
            Vector3D centre = _glideAround.Value;
            Vector3D outward = Focus - centre;
            double length = outward.Length();
            if (length > 1.0)
            {
                Focus = centre + outward / length * Mix(
                    Vector3D.Distance(_glideFromFocus, centre), Vector3D.Distance(_glideToFocus, centre), k);
            }
        }
        if (_glideTurns)
        {
            Yaw = Mix(_glideFromYaw, _glideToYaw, k);
            Pitch = Mix(_glideFromPitch, _glideToPitch, k);
        }
        DistanceM = _glideFromDistanceM * Math.Pow(_glideToDistanceM / _glideFromDistanceM, k);

        if (t < 1.0) return;
        Focus = _glideToFocus;
        DistanceM = _glideToDistanceM;
        _gliding = false;
    }

    private static double Mix(double from, double to, double k)
    {
        return from + (to - from) * k;
    }

    // ---- IMyCameraController ------------------------------------------------------------------

    public void ControlCamera(MyCamera currentCamera)
    {
        // Here rather than in each input path: this is the last thing to run before the frame is
        // rendered, so no frame is drawn from inside a planet.
        KeepAboveGround();
        Vector3D eye = EyePosition;
        // Pitch is clamped short of the poles, where the look direction would be parallel to up and
        // LookAt degenerates.
        // smooth:false -- SE would otherwise ease towards each new matrix, fighting the
        // orbit input every frame and leaving the camera permanently lagging the cursor.
        currentCamera.SetViewMatrix(MatrixD.CreateLookAt(eye, Focus, MapUp), smooth: false);
    }

    // The map camera is not attached to an entity and takes no gameplay input: the screen drives it
    // directly from HandleInput, so every member below is deliberately inert.
    public bool IsInFirstPersonView { get; set; }
    public bool ForceFirstPersonCamera { get; set; }
    public bool EnableFirstPersonView { get; set; }
    public bool AllowCubeBuilding => false;
    public MyEntity Entity => null;

    public void Rotate(Vector2 rotationIndicator, float rollIndicator) { }
    public void RotateStopped() { }
    public void OnAssumeControl(IMyCameraController previousCameraController) { }
    public void OnReleaseControl(IMyCameraController newCameraController) { }
    public bool HandleUse() => false;
    public bool HandlePickUp() => false;
    public MatrixD? GetOverridingFocusMatrix() => null;
}
