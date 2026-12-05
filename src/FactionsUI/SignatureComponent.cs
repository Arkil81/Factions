using System.Globalization;
using Factions.Wire;
using Sandbox.Graphics;
using VRage.Game.Components;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// Shows the player how loud their own ship currently is.
///
/// <para><b>Why this belongs on the HUD at all.</b> Every other fog surface answers "what can I
/// see"; this is the only one that answers "what can see me". The server already computes the number
/// — it is the same value a faction's sensors detect the player by — and without it the emission
/// model is invisible: a player has no way to tell that firing a weapon or charging a jump just
/// tripled the range at which they are found.</para>
///
/// <para><b>One number, deliberately.</b> The breakdown is not sent. What is adding to it is legible
/// from what the ship is doing — burning, broadcasting, shooting, charging — and putting the
/// per-source weights on the wire would publish the whole emission model to anyone reading packets,
/// for a readout the player can infer by flying.</para>
///
/// <para>Drawn only while the player sits at a ship's controls, for the grid the reading came from,
/// and for <see cref="SignatureReading.StaleSeconds"/> after the last sample; not drawn without the
/// link or the feature. It used to keep the last value on foot, in the next ship and across a link
/// reset (FAC-569, audit HUD-4).</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
public class SignatureComponent : MySessionComponentBase
{
    public static SignatureComponent Instance { get; private set; }

    /// <summary>The server's last word on this player's signature, and the grid and time it came
    /// for. Dimensionless: 1.0 is the model's reference hull.</summary>
    private static readonly SignatureReading Reading = new SignatureReading();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    private const float Scale = 0.65f;

    /// <summary>The SIG line's text scale, so the line below it in <see cref="HudCorner"/> clears it.</summary>
    internal const float TextScale = Scale;


    public override void LoadData()
    {
        Instance = this;
        Reading.Clear();
        UplinkComponent.RegisterHandler(WireMessageKind.SignatureStatus, OnStatus);
    }

    protected override void UnloadData()
    {
        Instance = null;
        Reading.Clear();
    }

    /// <summary>The grid whose controls the local player sits at, or 0.</summary>
    private static long SeatedGridId()
    {
        try
        {
            var controller = Sandbox.ModAPI.MyAPIGateway.Session?.ControlledObject as Sandbox.ModAPI.IMyShipController;
            return controller?.CubeGrid?.EntityId ?? 0;
        }
        catch { return 0; }
    }

    private static void OnStatus(byte[] data)
    {
        double value;
        if (!FactionsWire.TryReadSignatureStatus(data, out value)) return;
        // A non-positive value would mean the server could not resolve the grid; keep the last good
        // reading rather than flashing a zero the player cannot act on.
        Reading.Accept(value, Clock.Elapsed.TotalSeconds, SeatedGridId());
    }

    /// <summary>Called from the same HUD draw pass the scanner markers use — see
    /// <see cref="Patches.HudMarkerPatch"/>. Sprites queued outside that pass land in a different
    /// batch and flicker when other UI composites over them.</summary>
    public void Draw()
    {
        UplinkComponent uplink = UplinkComponent.Instance;
        if (uplink == null || !uplink.HasFeature(WireFeatures.Signature)) return;
        double signature = Reading.Current(Clock.Elapsed.TotalSeconds, SeatedGridId());
        if (signature <= 0) return;

        MyGuiManager.DrawString("Blue",
            // The word says what the number means (FAC-570, HUD-10); the map legend says the rest.
            "SIG " + signature.ToString("0.00", CultureInfo.InvariantCulture) + " "
            + Map.MapLegend.SignatureWord(signature),
            HudCorner.Line(0, Scale), Scale, Colour(signature),
            HudCorner.Align,
            useFullClientArea: true, maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
    }

    /// <summary>Quiet reads calm, loud reads urgent. Banded rather than a gradient so the colour is a
    /// glanceable state and not a second number to interpret; the figure beside it carries the
    /// precision. Thresholds sit either side of the model's 1.0 reference hull.</summary>
    private static Color Colour(double signature)
    {
        if (signature < Map.MapLegend.SignatureQuietBelow) return Palette.SigQuiet;   // quiet
        if (signature < Map.MapLegend.SignatureLoudFrom) return Palette.HudInfo;     // ordinary
        if (signature < Map.MapLegend.SignatureLitFrom) return Palette.HudPending;       // loud
        return Palette.SigLitUp;                          // lit up
    }
}
