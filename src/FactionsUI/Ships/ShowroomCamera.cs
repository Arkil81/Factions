using System;
using VRage.Game.Entity;
using VRage.Game.ModAPI.Interfaces;
using VRage.Game.Utils;
using VRageMath;

namespace FactionsUI.Ships;

/// <summary>
/// The ship preview's camera: an orbit around one hull. Installed as
/// <c>MySession.Static.CameraController</c> the way <see cref="Map.MapCameraController"/> is, so
/// what the window shows is the game's own renderer drawing a real grid, under the real sun.
///
/// <para>The orbit is expressed in a basis the window chooses (<see cref="Up"/> away from
/// gravity, <see cref="Forward"/> towards the sun), not in world axes: a hull previewed above a
/// planet must stand the right way up, and opening on its lit side is what makes the first frame
/// readable.</para>
/// </summary>
internal sealed class ShowroomCamera : IMyCameraController
{
    /// <summary>Short of the poles, for the reason the map's is: at exactly +/-90 degrees the look
    /// direction is parallel to <see cref="Up"/> and the view matrix degenerates.</summary>
    private const double PitchLimit = Math.PI * 0.5 - 0.01;

    internal Vector3D Focus;
    internal Vector3D Up = Vector3D.Up;
    internal Vector3D Forward = Vector3D.Forward;
    internal double DistanceM = 50.0;
    internal double MinDistanceM = 5.0;
    internal double MaxDistanceM = 500.0;
    internal double Yaw;
    internal double Pitch = 0.35;

    internal Vector3D EyePosition
    {
        get
        {
            Vector3D right = Vector3D.Cross(Forward, Up);
            double cosPitch = Math.Cos(Pitch);
            Vector3D dir = (Forward * Math.Cos(Yaw) + right * Math.Sin(Yaw)) * cosPitch + Up * Math.Sin(Pitch);
            return Focus + dir * DistanceM;
        }
    }

    /// <summary>Frames a sphere: the hull fills about half the view at the opening distance, and
    /// the zoom limits keep the camera outside it and within sight of it.</summary>
    internal void Frame(BoundingSphereD sphere)
    {
        double r = Math.Max(sphere.Radius, 1.0);
        Focus = sphere.Center;
        MinDistanceM = r * 1.1;
        MaxDistanceM = r * 8.0;
        DistanceM = r * 2.4;
    }

    internal void Orbit(double deltaYaw, double deltaPitch)
    {
        Yaw += deltaYaw;
        Pitch = MathHelperD.Clamp(Pitch + deltaPitch, -PitchLimit, PitchLimit);
    }

    /// <summary>A fixed ratio per notch, so a wheel gesture feels the same on a drone and a
    /// freighter.</summary>
    internal void Zoom(int notches)
    {
        if (notches == 0) return;
        DistanceM = MathHelperD.Clamp(DistanceM * Math.Pow(0.88, notches), MinDistanceM, MaxDistanceM);
    }

    // ---- IMyCameraController ------------------------------------------------------------------

    public void ControlCamera(MyCamera currentCamera)
    {
        // smooth:false, as on the map: SE's easing would otherwise trail every drag.
        currentCamera.SetViewMatrix(MatrixD.CreateLookAt(EyePosition, Focus, Up), smooth: false);
    }

    // Not attached to an entity and takes no gameplay input: the window drives it from HandleInput.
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
