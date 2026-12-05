using System;
using System.Collections.Generic;
using System.Threading;
using Factions.Wire;
using FactionsUI.Atc;
using Sandbox.Game;
using Sandbox.Game.GUI.HudViewers;
using Sandbox.Graphics;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Input;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// Client-side scanner HUD. Holds the contact set the server sends over the uplink and draws it
/// directly, rather than handing it to SE's GPS marker renderer: that path costs a slot in the
/// player's GPS list per contact and gives no control over icon, alpha or placement.
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class ScannerComponent : MySessionComponentBase
{
    // Fades. In is quick — a contact appearing should read as an acquisition, not a slow bloom.
    // Out is slower so a contact leaving the sphere is noticed rather than simply gone.
    private const double FadeInSeconds = 0.30;
    private const double FadeOutSeconds = 0.80;

    // Distance falloff: full strength close in, MinRangeAlpha at the edge of the sphere. Reads as
    // signal strength and keeps a crowded far edge from competing with what is actually near.
    private const float MinRangeAlpha = 0.35f;

    private const float IconScreenFraction = 0.016f;  // of screen HEIGHT; drawn square
    private const float EdgeMargin = 0.06f;           // clamp box inset, normalized
    private const float LabelScale = 0.605f;
    private const float LabelGap = 0.004f;            // normalized, icon top to label baseline

    /// <summary>km/min on the wire to m/s here -- the one place that boundary is crossed.</summary>
    private const double KmPerMinToMPerSec = 1000.0 / 60.0;

    public static ScannerComponent Instance { get; private set; }

    private readonly Dictionary<string, Contact> _contacts = new Dictionary<string, Contact>(StringComparer.Ordinal);

    private readonly List<IMyGps> _gpsList = new List<IMyGps>();
    private readonly List<string> _gpsTexts = new List<string>();
    private double _nextDiagnosticAt;
    private double _smallRangeKm = 50.0;
    private double _largeRangeKm = 100.0;
    private int _level;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.ScannerConfig, OnConfig);
        UplinkComponent.RegisterHandler(WireMessageKind.ScannerContacts, OnContacts);
    }

    protected override void UnloadData()
    {
        _contacts.Clear();
        VanillaMarkerOverride.Begin();
        VanillaMarkerOverride.Publish();
        _toldUnseated = false;
        Instance = null;
    }

    /// <summary>Whether the player has been told, this session, that the scanner runs only from a
    /// ship's controls. Leaving the seat clears every contact, and nothing used to say why
    /// (FAC-569, audit HUD-19). Once is enough: after that the vanishing is expected.</summary>
    private bool _toldUnseated;

    private static bool Seated()
    {
        try { return Sandbox.ModAPI.MyAPIGateway.Session?.ControlledObject is Sandbox.ModAPI.IMyShipController; }
        catch { return true; }
    }

    private void OnConfig(byte[] data)
    {
        int level;
        double smallKm, largeKm;
        if (!FactionsWire.TryReadScannerConfig(data, out level, out smallKm, out largeKm)) return;
        _level = level;
        _smallRangeKm = smallKm;
        _largeRangeKm = largeKm;
        Plugin.Log("SCANNER_CONFIG level=" + level + " smallKm=" + smallKm + " largeKm=" + largeKm);
    }

    private void OnContacts(byte[] data)
    {
        List<WireContact> present;
        List<string> removedKeys;
        bool reset;
        if (!FactionsWire.TryReadScannerContacts(data, out present, out removedKeys, out reset)) return;

        double now = NowSeconds();
        // The server has dropped its record of what we hold, so this message is the whole truth.
        // Anything not in it is gone for good and would otherwise never be named for removal.
        if (reset)
        {
            if (!_toldUnseated && _contacts.Count > 0 && present.Count == 0 && Config.Current.Enabled && !Seated())
            {
                _toldUnseated = true;
                Plugin.Notify("Scanner off: it runs only while you sit at a ship's controls.", 6000);
            }
            _contacts.Clear();
        }
        foreach (WireContact w in present)
        {
            Contact c;
            if (_contacts.TryGetValue(w.Key, out c))
            {
                // Already known: refresh in place. Re-acquiring a contact that was fading out
                // cancels the fade rather than restarting the acquisition flash.
                c.Apply(w);
                c.LostAt = 0;
            }
            else
            {
                c = new Contact(w) { AcquiredAt = now };
                _contacts[w.Key] = c;
            }
        }

        foreach (string key in removedKeys)
        {
            Contact c;
            // Marked, not deleted: the contact keeps drawing while it fades out.
            if (_contacts.TryGetValue(key, out c) && c.LostAt == 0) c.LostAt = now;
        }

        if (Config.Current.DebugLogging && now >= _nextDiagnosticAt)
        {
            _nextDiagnosticAt = now + 10.0;
            Plugin.Log("SCANNER_RECV present=" + present.Count + " removed=" + removedKeys.Count
                       + (reset ? " reset" : "")
                       + " held=" + _contacts.Count + " byKind=" + KindHistogram(present));
        }
    }

    /// <summary>Per-kind tally of one wire message, so a kind that never arrives can be told apart
    /// from one that arrives and then fails to draw.</summary>
    private static string KindHistogram(List<WireContact> contacts)
    {
        var counts = new Dictionary<byte, int>();
        foreach (WireContact c in contacts)
        {
            int n;
            counts.TryGetValue(c.Kind, out n);
            counts[c.Kind] = n + 1;
        }
        var sb = new System.Text.StringBuilder();
        foreach (KeyValuePair<byte, int> pair in counts)
        {
            if (sb.Length > 0) sb.Append(',');
            sb.Append(KindName(pair.Key)).Append('=').Append(pair.Value);
        }
        return sb.Length > 0 ? sb.ToString() : "(none)";
    }

    /// <summary>Separator <c>TacticHint.ContactLabel</c> puts between a label and its phrase.</summary>
    private const string PhraseSeparator = " \u00B7 ";

    /// <summary>
    /// The server's label with its leading class word dropped ("Station", "Outpost", "Ore field",
    /// "Rare ore field", "Ice field", "Fleet"): the icon already says what the marker is, so the word
    /// repeats it (FAC-599). Whatever follows it -- "(free)", a tactic phrase -- is kept. Done here
    /// rather than in <c>PlayerScanner</c> because the GPS fallback for an unlinked player shows that
    /// same label as a marker name, and an empty one there is no name.
    /// </summary>
    private static string WithoutClassWord(byte kind, string label)
    {
        string word = ClassWord(kind);
        if (word == null || !label.StartsWith(word, StringComparison.Ordinal)) return label;
        string rest = label.Substring(word.Length);
        if (rest.StartsWith(PhraseSeparator, StringComparison.Ordinal))
            rest = rest.Substring(PhraseSeparator.Length);
        return rest.TrimStart();
    }

    /// <summary>The word <c>PlayerScanner.Classify</c> and <c>TacticHint</c> start a label with.</summary>
    private static string ClassWord(byte kind)
    {
        switch (kind)
        {
            case 0: return "Station";
            case 1: return "Outpost";
            case 2: return "Ore field";
            case 3: return "Rare ore field";
            case 4: return "Ice field";
            case 7: return "Fleet";
            default: return null;
        }
    }

    private static string KindName(byte kind)
    {
        switch (kind)
        {
            case 0: return "Station";
            case 1: return "Outpost";
            case 2: return "OreField";
            case 3: return "RareOreField";
            case 4: return "IceField";
            case 5: return "Refinery";
            case 6: return "FuelDepot";
            case 7: return "Fleet";
            case 8: return "RaidEngagement";
            case 9: return "Grid";
            default: return "Kind" + kind;
        }
    }

    /// <summary>
    /// Called from a postfix on <c>MyGuiScreenHudSpace.Draw</c> rather than from this component's
    /// own Draw override. Sprites queued outside the GUI draw pass land in a different batch and
    /// scissor state than the HUD's, so they flickered whenever another UI element was compositing
    /// over them. Drawing inside that pass puts them in the same state vanilla HUD markers use.
    /// </summary>
    public void DrawMarkers()
    {
        // Every contact held this frame goes into the set SE's own marker gathering is checked
        // against next frame, so vanilla drops its marker for the same object (FAC-601). Published
        // even when empty, which is what hands the HUD back to vanilla when the scanner is off.
        HudOverride covered = VanillaMarkerOverride.Begin();
        try { DrawAll(covered); }
        finally { VanillaMarkerOverride.Publish(); }
    }

    /// <summary>One held contact as this frame sees it, before the relevance filter.</summary>
    private struct Frame
    {
        public string Key;
        public Contact Contact;
        public Vector3D World;
        public double Distance;
        public float Fade;
    }

    private readonly List<Frame> _frame = new List<Frame>();
    private readonly List<HudCandidate> _candidates = new List<HudCandidate>();
    private bool[] _show = new bool[64];

    /// <summary>
    /// Which contacts draw is <see cref="HudRelevance"/>'s, under the mode SE's own signal-mode key
    /// selects (<see cref="CurrentMode"/>). On screen, a drawn contact is a marker. Off screen it
    /// counts toward one of eight edge arrows (FAC-598). Everything held but not drawn is one number
    /// on the status line (FAC-599).
    /// </summary>
    private void DrawAll(HudOverride covered)
    {
        if (_contacts.Count == 0) return;

        UplinkComponent uplink = UplinkComponent.Instance;
        if (uplink == null || !uplink.HasFeature(WireFeatures.Scanner)) return;

        MatrixD view;
        MatrixD projection;
        Vector3D cameraPos;
        if (!Projection.TryGetCamera(out view, out projection, out cameraPos)) return;

        double now = NowSeconds();
        HudMode mode = CurrentMode();
        bool alt = MyInput.Static != null && MyInput.Static.IsAnyAltKeyPressed();
        RefreshPins(now);

        // One square icon size in MyGuiManager's normalized space. Deriving it from a pixel square
        // is what keeps the icon square on any aspect ratio, and keeps it in the SAME space the
        // label is positioned in — see DrawContact.
        float iconPixels = MyGuiManager.GetSafeFullscreenRectangle().Height * IconScreenFraction;
        Vector2 iconSize = MyGuiManager.GetNormalizedSizeFromScreenSize(new Vector2(iconPixels, iconPixels));

        bool diagnose = Config.Current.DebugLogging && now >= _nextDiagnosticAt;
        VanillaMarkerOverride.Sampling = Config.Current.DebugLogging;

        // Pass 1: every held contact, whatever the mode, so fades still expire while the HUD is off.
        _frame.Clear();
        _candidates.Clear();
        List<string> expired = null;
        double farthest = 0.0;
        foreach (KeyValuePair<string, Contact> pair in _contacts)
        {
            Contact c = pair.Value;
            float fade = c.FadeAlpha(now, FadeInSeconds, FadeOutSeconds);
            if (fade <= 0f)
            {
                if (expired == null) expired = new List<string>();
                expired.Add(pair.Key);
                continue;
            }
            Vector3D world = c.WorldPosition();
            double distance = Vector3D.Distance(cameraPos, world);
            farthest = Math.Max(farthest, distance);
            bool speaking;
            _frame.Add(new Frame { Key = pair.Key, Contact = c, World = world, Distance = distance, Fade = fade });
            _candidates.Add(new HudCandidate
            {
                Kind = c.Kind,
                Relation = c.Relation,
                DistanceM = distance,
                Pinned = HudOverride.IsPlace(c.Kind) && IsPinned(world),
                Speaking = pair.Key.StartsWith(NodeKeyPrefix, StringComparison.Ordinal)
                           && AtcComponent.TrySpeaking(pair.Key.Substring(NodeKeyPrefix.Length), out speaking),
            });
        }
        if (expired != null)
            foreach (string key in expired) _contacts.Remove(key);

        if (_show.Length < _frame.Count) _show = new bool[Math.Max(_frame.Count, _show.Length * 2)];
        int hidden = HudRelevance.Select(_candidates, mode, Config.Current.ScannerBudget, _show);

        // Falloff over what the sensor actually holds rather than the one-antenna reference, so the
        // range extra antennas buy still grades from near to far instead of drawing at the floor.
        double rangeM = Math.Max(_largeRangeKm * 1000.0, farthest);
        Vector3D ownVelocity = OwnVelocity();
        ClearSectors();

        int drawn = 0;
        for (int i = 0; i < _frame.Count; i++)
        {
            Frame f = _frame[i];
            Contact c = f.Contact;
            // Every held contact covers SE's marker for the same object, drawn or not: a contact the
            // filter hides is one the HUD has decided against, and SE's copy would bring it back.
            if (mode != HudMode.Off) covered.Add(f.World.X, f.World.Y, f.World.Z, c.EntityId, c.Kind, c.Relation);
            if (!_show[i]) continue;
            float alpha = f.Fade * RangeAlpha(f.Distance, rangeM);
            if (alpha <= 0.01f) continue;
            drawn++;
            c.UpdateClosing(f.World, cameraPos, ownVelocity);

            Vector2 normalized;
            bool behind;
            bool projected = Projection.Project(f.World, ref view, ref projection, out normalized, out behind);
            if (projected && !behind && !IsOffScreen(normalized))
            {
                _placed.Add(new Placed
                {
                    Key = f.Key, Contact = c, World = f.World, Distance = f.Distance, Alpha = alpha,
                    Normalized = normalized,
                });
                continue;
            }
            if (projected) AddToSector(normalized, behind, c, f.Distance, alpha);
        }
        DrawPlaced(cameraPos, ref view, ref projection, iconSize, now, alt);
        DrawSectors(iconSize, now);
        DrawStatusLine(mode, hidden, _frame.Count);

        if (diagnose)
        {
            _nextDiagnosticAt = now + 10.0;
            Plugin.Log("SCANNER_DRAW mode=" + mode + " held=" + _frame.Count + " drawn=" + drawn + " hidden=" + hidden
                       + " vanillaDropped=grids:" + Interlocked.Read(ref VanillaMarkerOverride.SuppressedGrids)
                       + ",proxies:" + Interlocked.Read(ref VanillaMarkerOverride.SuppressedProxies)
                       + ",gps:" + Interlocked.Read(ref VanillaMarkerOverride.SuppressedGps));
            string misses = VanillaMarkerOverride.TakeMisses();
            if (misses != null) Plugin.Log("SCANNER_VANILLA_KEPT " + misses);
        }
    }

    /// <summary>The scanner's mode: SE's own signal mode (the H key cycles it) unless the scanner is
    /// switched off in settings (FAC-603). SE's FullDisplay is All; its Off is Off; Default and
    /// NoNames are Threat.</summary>
    internal static HudMode CurrentMode()
    {
        if (!Config.Current.Enabled) return HudMode.Off;
        return HudRelevance.FromSignalMode((int)MyHudMarkerRender.SignalDisplayMode);
    }

    /// <summary>The seated ship's velocity, or zero on foot.</summary>
    private static Vector3D OwnVelocity()
    {
        try
        {
            var entity = MySession.Static?.ControlledEntity?.Entity;
            var physics = entity?.GetTopMostParent()?.Physics;
            return physics != null ? (Vector3D)physics.LinearVelocity : Vector3D.Zero;
        }
        catch { return Vector3D.Zero; }
    }

    // ---- Pins: a plain GPS at a place keeps it on the HUD (FAC-600) ----------------------------

    private readonly List<Vector3D> _pins = new List<Vector3D>();
    private double _pinsReadAt;
    private const double PinRefreshSeconds = 1.0;

    /// <summary>Positions of the player's plain on-HUD GPSes, re-read once a second. Contract,
    /// objective and always-visible GPSes do not pin: they keep their own marker (FAC-601), so
    /// pinning would draw the place twice.</summary>
    private void RefreshPins(double now)
    {
        if (now < _pinsReadAt) return;
        _pinsReadAt = now + PinRefreshSeconds;
        _pins.Clear();
        if (MySession.Static == null || MySession.Static.Gpss == null) return;
        long identityId = MySession.Static.LocalPlayerId;
        if (identityId == 0L) return;
        _gpsList.Clear();
        MySession.Static.Gpss.GetGpsList(identityId, _gpsList);
        foreach (IMyGps gps in _gpsList)
        {
            if (gps == null || !gps.ShowOnHud) continue;
            if (!Patches.VanillaMarkerRelation.MayOverrideGps(gps as MyGps)) continue;
            _pins.Add(gps.Coords);
        }
    }

    private bool IsPinned(Vector3D world)
    {
        double tolerance2 = HudOverride.PlaceToleranceM * HudOverride.PlaceToleranceM;
        for (int i = 0; i < _pins.Count; i++)
            if (Vector3D.DistanceSquared(_pins[i], world) <= tolerance2) return true;
        return false;
    }

    // ---- Edge arrows: off-screen contacts by direction (FAC-598) -------------------------------

    private struct Sector
    {
        public int Count;
        public byte Relation;
        public double Nearest;
        public float Alpha;
        public bool Closing;
    }

    private readonly Sector[] _sectors = new Sector[HudRelevance.Sectors];

    private void ClearSectors()
    {
        for (int s = 0; s < _sectors.Length; s++) _sectors[s] = default(Sector);
    }

    private void AddToSector(Vector2 normalized, bool behind, Contact c, double distance, float alpha)
    {
        Vector2 dir = normalized - new Vector2(0.5f, 0.5f);
        // Behind the camera the projection mirrors, so the raw direction points the wrong way.
        if (behind) dir = -dir;
        if (dir.LengthSquared() < 1e-8f) dir = new Vector2(0f, 1f);
        int s = HudRelevance.Sector(dir.X, dir.Y);
        Sector sector = _sectors[s];
        if (sector.Count == 0 || Severity(c.Relation) > Severity(sector.Relation)) sector.Relation = c.Relation;
        sector.Nearest = sector.Count == 0 ? distance : Math.Min(sector.Nearest, distance);
        sector.Alpha = Math.Max(sector.Alpha, alpha);
        sector.Closing |= c.Closing;
        sector.Count++;
        _sectors[s] = sector;
    }

    /// <summary>Which relation an arrow takes when its sector holds several: the most dangerous.</summary>
    private static int Severity(byte relation)
    {
        switch (relation)
        {
            case 3: return 4;   // Enemy
            case 0: return 3;   // Unknown
            case 2: return 2;   // Neutral
            case 4: return 1;   // Friendly
            default: return 0;  // Own
        }
    }

    /// <summary>One arrow per sector that holds anything, at the inset box in the sector's direction,
    /// tinted by its most dangerous contact, with a count when there is more than one and the
    /// nearest distance. A sector holding a closing contact pulses.</summary>
    private void DrawSectors(Vector2 iconSize, double now)
    {
        float pulse = (float)(0.5 + 0.5 * Math.Sin(now * ClosingPulseHz * 2.0 * Math.PI));
        for (int s = 0; s < _sectors.Length; s++)
        {
            Sector sector = _sectors[s];
            if (sector.Count == 0) continue;
            double dx, dy;
            HudRelevance.SectorDirection(s, out dx, out dy);
            var dir = new Vector2((float)dx, (float)dy);
            // Clamp into the margin box rather than onto a circle: a circle in normalized space is
            // an ellipse on a wide screen, which bunches indicators at the left and right edges.
            float scale = Math.Min(
                (0.5f - EdgeMargin) / Math.Max(Math.Abs(dir.X), 1e-6f),
                (0.5f - EdgeMargin) / Math.Max(Math.Abs(dir.Y), 1e-6f));
            Vector2 at = new Vector2(0.5f, 0.5f) + dir * scale;
            float alpha = sector.Closing ? sector.Alpha * (0.55f + 0.45f * pulse) : sector.Alpha;
            Color colour = Palette.RelationColour(sector.Relation);
            colour.A = (byte)(alpha * 255f);
            MyGuiManager.DrawSpriteBatch(OffScreenTexture, at, iconSize * SectorArrowScale, colour,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
                rotation: (float)Math.Atan2(dir.Y, dir.X), rotSpeed: 0f, ignoreBounds: true);

            string text = sector.Count > 1
                ? sector.Count + "  " + FormatDistance(sector.Nearest)
                : FormatDistance(sector.Nearest);
            // Toward the screen centre from the arrow, so the text never runs off the edge.
            Vector2 textAt = at - dir * iconSize.Y * 1.4f;
            HudText.Draw(text, textAt, LabelScale, new Color(colour, alpha),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }
    }

    // ---- Status line: the mode, and what it is not showing (FAC-599, FAC-603) -------------------

    private const float StatusScale = 0.6f;
    private string _signalKey;
    private double _signalKeyReadAt;

    private void DrawStatusLine(HudMode mode, int hidden, int held)
    {
        if (mode == HudMode.Off || held == 0) return;
        string text = mode == HudMode.All
            ? "Scanner: all contacts"
            : hidden > 0 ? "Scanner: threats only" + PhraseSeparator + hidden + " not shown" : "Scanner: threats only";
        string key = SignalKeyName();
        if (key.Length > 0) text += PhraseSeparator + key + " changes";
        // Under SIG in the top-right corner (HudCorner); the line stays put when SIG has no reading.
        HudText.Draw(text, HudCorner.Line(1, SignatureComponent.TextScale), StatusScale, Palette.HudDetail,
            HudCorner.Align);
    }

    /// <summary>The key bound to SE's signal-mode toggle, or empty; re-read every few seconds so a
    /// rebind shows without a restart.</summary>
    private string SignalKeyName()
    {
        double now = NowSeconds();
        if (_signalKey != null && now < _signalKeyReadAt) return _signalKey;
        _signalKeyReadAt = now + 5.0;
        try
        {
            MyControl control = MyInput.Static?.GetGameControl(MyControlsSpace.TOGGLE_SIGNALS);
            string name = control?.GetControlButtonName(MyGuiInputDeviceEnum.Keyboard);
            _signalKey = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
        }
        catch { _signalKey = ""; }
        return _signalKey;
    }

    // ---- On-screen markers ---------------------------------------------------------------------

    private const float SectorArrowScale = 1.25f;
    private const double ClosingPulseHz = 2.0;
    private const float ClosingCueScale = 0.6f;
    private const float ArmedCueScale = 0.5f;

    /// <summary>How far from screen centre, in normalized units, a marker gets its detail without
    /// Alt: SE's own name-fade radius (<c>MyHudMarkerRender</c>, gone by 0.15).</summary>
    private const float FocusRadius = 0.15f;

    private void DrawContact(Placed p, Vector2 iconSize, double now, bool detail, List<string> gpsTexts)
    {
        Contact c = p.Contact;
        Vector2 normalized = p.Normalized;
        float alpha = p.Alpha;
        Color colour = Palette.RelationColour(c.Relation);
        colour.A = (byte)(alpha * 255f);

        // Icon and label are both placed in MyGuiManager's normalized space, from the same anchor
        // and with the same useFullClientArea. Positioning the icon in raw screen pixels while the
        // label went through DrawString's normalized space put them in two different coordinate
        // systems, so they drifted apart by an amount that varied with screen position.
        MyGuiManager.DrawSpriteBatch(ContactTexture(c), normalized, iconSize, colour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
            rotation: 0f, rotSpeed: 0f, ignoreBounds: true);

        if (c.Closing) DrawClosingCue(normalized, iconSize, colour, now);
        if (c.ShowsArmedCue) DrawArmedCue(normalized, iconSize, colour);

        bool hostileLine;
        if (p.Key.StartsWith(NodeKeyPrefix, StringComparison.Ordinal)
            && AtcComponent.TrySpeaking(p.Key.Substring(NodeKeyPrefix.Length), out hostileLine))
            DrawSpeakerRing(normalized, iconSize, alpha, hostileLine, now);

        // Strength, between the marker and its label. The map puts the marks directly above the
        // marker and nothing else competes for that space; here the label already lives there, so
        // something has to give -- and it is the LABEL that moves up, not the marks that move down.
        // An echelon mark annotates the symbol and has to stay next to it; pushed below the icon it
        // would read as a separate contact, and on the far side of the label it would annotate the
        // text. Sizing and spacing come from FleetIcons so the two surfaces cannot drift apart.
        int markCount = DrawEchelon(c, normalized, iconSize, colour);

        string text = LabelText(c, detail, gpsTexts);
        var labelColour = new Color(colour, alpha);
        HudText.Draw(text.Length > 0 ? text + "  " + FormatDistance(p.Distance) : FormatDistance(p.Distance),
            new Vector2(normalized.X,
                        normalized.Y - iconSize.Y * FleetIcons.EchelonBandFraction(markCount) - LabelGap),
            LabelScale, labelColour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM);
    }

    /// <summary>A hostile or unidentified contact closing on the player (FAC-604): a pulsing alert
    /// mark at the icon's upper right.</summary>
    private static void DrawClosingCue(Vector2 centre, Vector2 iconSize, Color colour, double now)
    {
        float crest = (float)(0.5 + 0.5 * Math.Sin(now * ClosingPulseHz * 2.0 * Math.PI));
        Color pulse = colour;
        pulse.A = (byte)(colour.A * (0.45f + 0.55f * crest));
        Vector2 size = iconSize * ClosingCueScale;
        MyGuiManager.DrawSpriteBatch(ClosingTexture, centre + new Vector2(iconSize.X * 0.75f, -iconSize.Y * 0.75f), size, pulse,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
            rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
    }

    /// <summary>An armed hostile contact (FAC-604): a steady triangle at the icon's upper left,
    /// opposite the closing cue, so a ship that is both reads as both.</summary>
    private static void DrawArmedCue(Vector2 centre, Vector2 iconSize, Color colour)
    {
        MyGuiManager.DrawSpriteBatch(ArmedTexture, centre + new Vector2(-iconSize.X * 0.75f, -iconSize.Y * 0.75f),
            iconSize * ArmedCueScale, colour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
            rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
    }

    /// <summary>A marker's text before its distance. Without detail a marker keeps only what the
    /// icon cannot say: a grid its owner's tag, a fleet its phrase, a place "(free)". With detail
    /// (the marker under the crosshair, FAC-602) the name goes in front, and the owner's tag and a
    /// grid's whole sentence are added.</summary>
    private static string LabelText(Contact c, bool detail, List<string> gpsTexts)
    {
        if (string.IsNullOrEmpty(c.Label)) return "";
        string text = c.Kind == FactionsWire.ContactKindGrid && !detail
            ? ScannerNames.GridOwnerTag(c.Label)
            : WithoutClassWord(c.Kind, c.Label);
        if (!detail) return text;
        if (gpsTexts != null && ShowName(c.DisplayName, gpsTexts))
            text = text.Length > 0 ? c.DisplayName + PhraseSeparator + text : c.DisplayName;
        // Whose it is in words as well as in colour (FAC-575, audit HUD-8). A grid's label already
        // names its owner; the server sends no tag for one, nor below the identity tier.
        if (!string.IsNullOrEmpty(c.OwnerTag))
            text = text.Length > 0 ? text + " [" + c.OwnerTag + "]" : "[" + c.OwnerTag + "]";
        // A grid's label already ends in its weapons word at this tier; a fleet's does not.
        if (c.Armed && c.Kind != FactionsWire.ContactKindGrid)
            text = text.Length > 0 ? text + PhraseSeparator + "armed" : "armed";
        return text;
    }

    private static bool IsOffScreen(Vector2 normalized)
    {
        return normalized.X < EdgeMargin || normalized.X > 1f - EdgeMargin
            || normalized.Y < EdgeMargin || normalized.Y > 1f - EdgeMargin;
    }

    /// <summary>An on-screen contact, projected, waiting to be bundled.</summary>
    private struct Placed
    {
        public string Key;
        public Contact Contact;
        public Vector3D World;
        public double Distance;
        public float Alpha;
        public Vector2 Normalized;
    }

    private readonly List<Placed> _placed = new List<Placed>();
    private readonly List<Placed> _bundle = new List<Placed>();
    private double[] _xyz = new double[3 * 64];
    private bool[] _clusters = new bool[64];

    /// <summary>Contacts within SE's cluster angle of each other draw as one bundle.</summary>
    private const float BundleIconScale = 0.75f;      // SE draws a group's icons at 0.75
    private const int BundleGlyphIcons = 4;           // SE's group shows at most four
    private const int BundleListRows = 8;

    /// <summary>
    /// Draws this frame's on-screen contacts, bundling the ones close together the way SE's HUD
    /// bundles its own markers (<see cref="HudClusters"/>): a single contact draws as before; a
    /// bundle draws as up to four small icons in a square, with its count and its nearest distance.
    ///
    /// <para>Detail goes to one marker only, the one nearest the crosshair (FAC-602): within
    /// <see cref="FocusRadius"/> of the centre it shows its name, owner and sentence, as SE shows a
    /// name it is looking at. Holding Alt takes the nearest marker at any distance from the centre,
    /// and opens it into a list if it is a bundle, one row per contact.</para>
    ///
    /// <para>Hostile contacts sort first, then nearer ones, so a bundle's seed and its first icons
    /// are the ones that matter most. A station whose traffic control is speaking is never
    /// bundled: its ring is drawn on its own icon.</para>
    /// </summary>
    private void DrawPlaced(Vector3D cameraPos, ref MatrixD view, ref MatrixD projection, Vector2 iconSize,
                            double now, bool alt)
    {
        if (_placed.Count == 0) return;
        _placed.Sort((a, b) =>
        {
            bool ha = a.Contact.Relation == 3, hb = b.Contact.Relation == 3;
            if (ha != hb) return ha ? -1 : 1;
            return a.Distance.CompareTo(b.Distance);
        });
        int n = _placed.Count;
        if (_clusters.Length < n)
        {
            _clusters = new bool[Math.Max(n, _clusters.Length * 2)];
            _xyz = new double[3 * _clusters.Length];
        }
        for (int i = 0; i < n; i++)
        {
            Placed p = _placed[i];
            _xyz[3 * i] = p.World.X; _xyz[3 * i + 1] = p.World.Y; _xyz[3 * i + 2] = p.World.Z;
            bool speaking;
            _clusters[i] = !(p.Key.StartsWith(NodeKeyPrefix, StringComparison.Ordinal)
                             && AtcComponent.TrySpeaking(p.Key.Substring(NodeKeyPrefix.Length), out speaking));
        }
        int[] seedOf = HudClusters.Seeds(_xyz, _clusters, n, cameraPos.X, cameraPos.Y, cameraPos.Z,
                                         HudClusters.ClusterAngleDeg);

        // The focused group: its anchor nearest the screen centre, within the radius unless Alt.
        int focus = -1;
        float focusDistance = alt ? float.MaxValue : FocusRadius;
        for (int i = 0; i < n; i++)
        {
            if (seedOf[i] != i) continue;
            Vector2 anchor = Vector2.Zero;
            int members = 0;
            for (int j = i; j < n; j++)
                if (seedOf[j] == i) { anchor += _placed[j].Normalized; members++; }
            anchor /= members;
            float d = (anchor - new Vector2(0.5f, 0.5f)).Length();
            if (d <= focusDistance) { focus = i; focusDistance = d; }
        }
        List<string> gpsTexts = focus >= 0 ? HudGpsTexts() : null;

        for (int i = 0; i < n; i++)
        {
            if (seedOf[i] != i) continue;
            _bundle.Clear();
            for (int j = i; j < n; j++) if (seedOf[j] == i) _bundle.Add(_placed[j]);
            bool focused = i == focus;
            if (_bundle.Count == 1) DrawContact(_bundle[0], iconSize, now, focused, gpsTexts);
            else DrawBundle(_bundle, iconSize, now, focused && alt ? gpsTexts : null);
        }
        _placed.Clear();
        _bundle.Clear();
    }

    /// <summary>A bundle: up to four small icons and its count, or with <paramref name="listTexts"/>
    /// (the focused bundle under Alt) a list, one row per contact.</summary>
    private void DrawBundle(List<Placed> members, Vector2 iconSize, double now, List<string> listTexts)
    {
        Vector2 anchor = Vector2.Zero;
        float alpha = 0f;
        double nearest = double.MaxValue;
        bool closing = false;
        bool armed = false;
        for (int i = 0; i < members.Count; i++)
        {
            anchor += members[i].Normalized;
            alpha = Math.Max(alpha, members[i].Alpha);
            nearest = Math.Min(nearest, members[i].Distance);
            closing |= members[i].Contact.Closing;
            armed |= members[i].Contact.ShowsArmedCue;
        }
        anchor /= members.Count;
        Vector2 mini = iconSize * BundleIconScale;
        Color lead = Palette.RelationColour(members[0].Contact.Relation);

        if (listTexts == null)
        {
            int icons = Math.Min(BundleGlyphIcons, members.Count);
            for (int k = 0; k < icons; k++)
            {
                // Two by two, filled left to right and top to bottom; three leaves the corner empty.
                var offset = new Vector2((k % 2 == 0 ? -0.5f : 0.5f) * mini.X, (k < 2 ? -0.5f : 0.5f) * mini.Y);
                DrawMini(members[k], anchor + offset, mini);
            }
            if (closing)
            {
                Color cue = lead;
                cue.A = (byte)(alpha * 255f);
                DrawClosingCue(anchor, iconSize, cue, now);
            }
            if (armed)
            {
                Color cue = lead;
                cue.A = (byte)(alpha * 255f);
                DrawArmedCue(anchor, iconSize, cue);
            }
            HudText.Draw(members.Count + " contacts  " + FormatDistance(nearest),
                new Vector2(anchor.X, anchor.Y - mini.Y - LabelGap),
                LabelScale, new Color(lead, alpha),
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM);
            return;
        }

        // A list, one row per contact, below and to the right of the bundle's point.
        float row = Math.Max(mini.Y, HudText.LineHeight(LabelScale)) * 1.1f;
        int rows = members.Count > BundleListRows ? BundleListRows - 1 : members.Count;
        float y = anchor.Y;
        for (int k = 0; k < rows; k++)
        {
            Placed m = members[k];
            DrawMini(m, new Vector2(anchor.X, y), mini);
            string text = LabelText(m.Contact, true, listTexts);
            HudText.Draw(text.Length > 0 ? text + "  " + FormatDistance(m.Distance) : FormatDistance(m.Distance),
                new Vector2(anchor.X + mini.X, y),
                LabelScale, new Color(Palette.RelationColour(m.Contact.Relation), m.Alpha),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += row;
        }
        if (rows < members.Count)
            HudText.Draw("+" + (members.Count - rows) + " more",
                new Vector2(anchor.X + mini.X, y),
                LabelScale, new Color(lead, alpha),
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
    }

    private static void DrawMini(Placed m, Vector2 at, Vector2 size)
    {
        Color colour = Palette.RelationColour(m.Contact.Relation);
        colour.A = (byte)(m.Alpha * 255f);
        MyGuiManager.DrawSpriteBatch(ContactTexture(m.Contact), at, size, colour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
            rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
    }

    /// <summary>The text SE's HUD writes beside each of the local player's GPSes that is shown on
    /// the HUD. Read only when a marker is focused; the list is the player's own and a few dozen
    /// entries at most. A GPS whose marker a contact replaces is left out: SE is not drawing its
    /// name, so it cannot stand in for the contact's.</summary>
    private List<string> HudGpsTexts()
    {
        _gpsTexts.Clear();
        if (MySession.Static == null || MySession.Static.Gpss == null) return _gpsTexts;
        long identityId = MySession.Static.LocalPlayerId;
        if (identityId == 0L) return _gpsTexts;

        _gpsList.Clear();
        MySession.Static.Gpss.GetGpsList(identityId, _gpsList);
        HudOverride covered = VanillaMarkerOverride.Live();
        foreach (IMyGps gps in _gpsList)
        {
            if (gps == null || !gps.ShowOnHud) continue;
            var full = gps as MyGps;
            if (covered != null && Patches.VanillaMarkerRelation.MayOverrideGps(full)
                && covered.CoversPoint(gps.Coords.X, gps.Coords.Y, gps.Coords.Z, null)) continue;
            _gpsTexts.Add(ScannerNames.HudText(gps.Name, full != null ? full.DisplayName : null));
        }
        return _gpsTexts;
    }

    /// <summary>A node's name is drawn unless a GPS on the HUD already says it, which SE draws at
    /// the same spot -- two copies of one name overprint each other.</summary>
    private static bool ShowName(string name, List<string> gpsTexts)
    {
        if (string.IsNullOrEmpty(name)) return false;
        for (int i = 0; i < gpsTexts.Count; i++)
            if (ScannerNames.GpsShowsName(gpsTexts[i], name)) return false;
        return true;
    }
    /// <summary>
    /// How many hulls the convoy is, as marks above its marker, in the marker's own colour.
    /// Returns how many were drawn, which is what the label needs in order to clear them.
    ///
    /// <para>Zero for everything that is not a fleet, and for a one-hull convoy: most fleets are
    /// one hull, and a mark on every marker carries no signal. The ladder is
    /// <see cref="FleetEchelon"/>'s, shared with the map and with the web dashboard.</para>
    ///
    /// <para>Falls back to drawing nothing rather than to a stock texture. A missing mark costs a
    /// detail; a wrong one would be counted.</para>
    /// </summary>
    private static int DrawEchelon(Contact c, Vector2 normalized, Vector2 iconSize, Color colour)
    {
        if (!FactionsWire.ContactCarriesFleetFields(c.Kind)) return 0;

        FleetEchelon.Mark mark = FleetEchelon.For(c.ConvoySize);
        if (mark.Count <= 0) return 0;

        string texture = IconStore.Texture(FleetIcons.TextureName(mark.Glyph));
        if (texture == null) return 0;

        Vector2 markSize = iconSize * FleetIcons.EchelonMarkFraction;
        float spacing = iconSize.X * FleetIcons.EchelonSpacingFraction;
        float first = normalized.X - spacing * (mark.Count - 1) * 0.5f;
        // Normalized Y runs downward, so clearing the top of the marker is a subtraction.
        float y = normalized.Y - iconSize.Y * (0.5f + FleetIcons.EchelonGapFraction) - markSize.Y * 0.5f;

        for (int i = 0; i < mark.Count; i++)
        {
            MyGuiManager.DrawSpriteBatch(texture, new Vector2(first + spacing * i, y), markSize, colour,
                MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
                useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
                rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
        }
        return mark.Count;
    }

    /// <summary>Full strength up close, <see cref="MinRangeAlpha"/> at the edge of the sphere.</summary>
    private static float RangeAlpha(double distance, double maxRange)
    {
        if (maxRange <= 0) return 1f;
        float t = (float)MathHelper.Clamp(distance / maxRange, 0.0, 1.0);
        return MathHelper.Lerp(1f, MinRangeAlpha, t);
    }

    private static string FormatDistance(double metres)
    {
        return metres >= 1000.0
            ? (metres / 1000.0).ToString("0.#") + " km"
            : metres.ToString("0") + " m";
    }

    /// <summary>Wall clock rather than session time: fades are presentation, and should not
    /// stretch or freeze with sim speed or a paused session.</summary>
    private const string NodeKeyPrefix = "node:";
    private static readonly Color SpeakerColour = Palette.Speaker;
    private const float SpeakerRingScale = 2.0f;     // of the icon, at the trough of the pulse
    private const float SpeakerPulse = 0.35f;        // added at the crest
    private const double SpeakerPulseHz = 1.2;
    private const double SpeakerSpinRadPerSec = 0.6;

    /// <summary>
    /// A dashed ring pulsing around a station's icon while its controller speaks: the radio line no
    /// longer names the station (operator, 2026-10-02: the name on every callout "gets very
    /// repetitive"; the marker belongs "at the station's HUD icon ... a dashed pulsating circle").
    /// Red for a hostile warning. Nothing is drawn when the art did not extract.
    /// </summary>
    private static void DrawSpeakerRing(Vector2 centre, Vector2 iconSize, float alpha, bool hostile, double now)
    {
        string ring = IconStore.Texture("radio_ring");
        if (ring == null) return;
        float crest = (float)(0.5 + 0.5 * Math.Sin(now * SpeakerPulseHz * 2.0 * Math.PI));
        Color colour = hostile ? Color.Red : SpeakerColour;
        colour.A = (byte)(alpha * (0.55f + 0.45f * crest) * 255f);
        MyGuiManager.DrawSpriteBatch(ring, centre, iconSize * (SpeakerRingScale + SpeakerPulse * crest), colour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER,
            useFullClientArea: true, waitTillLoaded: false, maskTexture: null,
            rotation: (float)(now * SpeakerSpinRadPerSec % (2.0 * Math.PI)), rotSpeed: 0f, ignoreBounds: true);
    }

    private static double NowSeconds()
    {
        return DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond;
    }

    // ---- Presentation tables ------------------------------------------------------------------
    // Nodes are stock SE HUD/GUI textures tinted per kind. Convoys are this plugin's own art,
    // shared with the map window — see FleetIcons and IconStore.

    private const string OffScreenTexture = "Textures\\HUD\\marker_gps.dds";

    /// <summary>A grid the sim does not own: SE's own grid marker, tinted by relation like every
    /// other contact. The map draws the same texture for the same grid.</summary>
    internal const string GridTexture = "Textures\\HUD\\marker_friendly.dds";

    /// <summary>What a convoy draws when this client could not write its own icon art to disk.
    /// Stock SE, so it cannot fail for the same reason the art did.</summary>
    private const string FleetFallbackTexture = "Textures\\HUD\\marker_alert.dds";

    /// <summary>The closing cue (FAC-604): SE's alert mark, small, beside the contact's own icon.</summary>
    private const string ClosingTexture = "Textures\\HUD\\marker_alert.dds";
    /// <summary>SE's enemy marker, a white downward triangle that takes the relation tint.</summary>
    private const string ArmedTexture = "Textures\\HUD\\marker_enemy.dds";

    /// <summary>
    /// The marker for one contact. A node is named by its <c>ScannerContactKind</c>; a convoy is
    /// named by its <b>mission</b>, out of the same <see cref="FleetIcons"/> table the map marker
    /// reads, so one fleet does not draw as two different things on two surfaces.
    ///
    /// <para><b>A fight does not override the mission here either.</b> This is where a
    /// <c>RaidEngagement</c> contact used to swap to <c>marker_enemy.dds</c> — the only way to say
    /// "fighting" when every convoy drew the same exclamation triangle. The HUD still says it, and
    /// more plainly than the map can: the contact's label is already <c>"Raid: &lt;place&gt;"</c>
    /// rather than <c>"Fleet"</c>, and it names the node being fought over. The map gave this up
    /// for a pulsing ring; the HUD gives it up for a label that was already there.</para>
    /// </summary>
    private static string ContactTexture(Contact c)
    {
        if (FactionsWire.ContactCarriesFleetFields(c.Kind))
        {
            string art = IconStore.Texture(FleetIcons.TextureName(FleetIcons.GlyphFor(c.FleetKind)));
            return art ?? FleetFallbackTexture;
        }

        return KindTexture(c.Kind);
    }

    /// <summary>A place contact's marker by its <c>ScannerContactKind</c>. The map legend draws its
    /// HUD row from this, so the two cannot disagree.</summary>
    internal static string KindTexture(byte kind)
    {
        switch (kind)
        {
            case 0: return "Textures\\HUD\\marker_scenario.dds";             // Station
            case 1: return "Textures\\HUD\\marker_neutral.dds";              // Outpost
            case 2: return "Textures\\GUI\\Icons\\filter_ore.dds";           // OreField
            case 3: return "Textures\\GUI\\Icons\\ore_Pt_platinum.dds";      // RareOreField
            case 4: return "Textures\\GUI\\Icons\\ore_H2O_ice.dds";          // IceField
            case 5: return "Textures\\GUI\\Icons\\filter_ingot.dds";         // Refinery (ingots = its output)
            case 6: return "Textures\\GUI\\Icons\\filter_hydrogen.dds";      // FuelDepot
            case FactionsWire.ContactKindGrid: return GridTexture;
            default: return "Textures\\HUD\\marker_gps.dds";
        }
    }

    private sealed class Contact
    {
        public byte Kind;
        /// <summary>The convoy's mission, as a Core ActionKind ordinal; zero unless this contact
        /// is a fleet. Drives the silhouette through the table the map marker also reads.</summary>
        public byte FleetKind;
        /// <summary>Hulls in the convoy; zero unless this contact is a fleet. Carried for the
        /// strength mark, which the HUD does not draw yet.</summary>
        public byte ConvoySize;
        public string Label;
        /// <summary>The node's own name, or empty; drawn only while Alt is held.</summary>
        public string DisplayName;
        /// <summary>The owner faction's tag for a node or fleet, or empty; drawn only while Alt is held.</summary>
        public string OwnerTag;
        public Vector3D PositionM;
        public long EntityId;
        public bool Unclaimed;
        public byte Relation;
        public double AcquiredAt;
        /// <summary>Non-zero once the server says the contact left the sphere; it keeps drawing
        /// until the fade-out completes.</summary>
        public double LostAt;

        /// <summary>A hostile or unidentified ship or grid whose range to the player is falling
        /// (FAC-604). Hysteresis between <see cref="ClosingOnMps"/> and <see cref="ClosingOffMps"/>
        /// keeps the cue from flickering on a contact that holds its range.</summary>
        public bool Closing;

        /// <summary>The server read this ship or grid at the Armament tier and it carries weapons
        /// (FAC-604). False from a server that predates the field.</summary>
        public bool Armed;

        /// <summary>Whether the armed cue draws: an armed contact that is hostile or unidentified.
        /// An armed friend or neutral is not a threat the HUD needs to point at.</summary>
        public bool ShowsArmedCue
        {
            get { return Armed && !HudOverride.IsPlace(Kind) && (Relation == 3 || Relation == (byte)WireRelation.Unknown); }
        }

        private const double ClosingOnMps = 15.0;
        private const double ClosingOffMps = 5.0;

        private bool _moving;
        /// <summary>Whether the destination was offered. Without it the contact coasts on its
        /// velocity for a pass instead of stopping at a target it was never told.</summary>
        private bool _hasTarget;
        private Vector3D _velocityMPerSec;
        private Vector3D _targetM;
        private double _sampledAtSeconds;

        public Contact(WireContact w) { Apply(w); }

        public void Apply(WireContact w)
        {
            Kind = w.Kind;
            FleetKind = w.FleetKind;
            ConvoySize = w.ConvoySize;
            Label = w.Label;
            DisplayName = w.DisplayName;
            OwnerTag = w.OwnerTag;
            PositionM = new Vector3D(w.XKm * 1000.0, w.YKm * 1000.0, w.ZKm * 1000.0);
            EntityId = w.EntityId;
            Unclaimed = w.Unclaimed;
            Relation = w.Relation;
            Armed = w.Armed;

            _moving = w.Moving;
            _velocityMPerSec = _moving
                ? new Vector3D(
                    w.VelXKmPerMin * KmPerMinToMPerSec,
                    w.VelYKmPerMin * KmPerMinToMPerSec,
                    w.VelZKmPerMin * KmPerMinToMPerSec)
                : Vector3D.Zero;
            _hasTarget = _moving && w.HasTarget;
            _targetM = _hasTarget
                ? new Vector3D(w.TargetXKm * 1000.0, w.TargetYKm * 1000.0, w.TargetZKm * 1000.0)
                : Vector3D.Zero;
            _sampledAtSeconds = NowSeconds();
        }

        /// <summary>
        /// Where the contact is right now. A contact whose entity is streamed to this client is
        /// drawn at the grid's real position; a moving one without a streamed grid is dead-reckoned
        /// from the last sample, so it tracks at frame rate rather than stepping once per scanner
        /// pass. Anchored contacts are simply where the server put them.
        ///
        /// Extrapolation is <see cref="DeadReckon"/>'s, which is also what the map draws fleets by.
        /// </summary>
        public Vector3D WorldPosition()
        {
            if (EntityId != 0)
            {
                IMyEntity entity;
                if (MyAPIGateway.Entities.TryGetEntityById(EntityId, out entity)
                    && entity != null && !entity.MarkedForClose)
                    return entity.GetPosition();
            }
            if (!_moving) return PositionM;

            double x, y, z;
            if (!_hasTarget)
            {
                DeadReckon.ExtrapolateOpen(
                    PositionM.X, PositionM.Y, PositionM.Z,
                    _velocityMPerSec.X, _velocityMPerSec.Y, _velocityMPerSec.Z,
                    NowSeconds() - _sampledAtSeconds,
                    out x, out y, out z);
                return new Vector3D(x, y, z);
            }
            DeadReckon.Extrapolate(
                PositionM.X, PositionM.Y, PositionM.Z,
                _velocityMPerSec.X, _velocityMPerSec.Y, _velocityMPerSec.Z,
                _targetM.X, _targetM.Y, _targetM.Z,
                NowSeconds() - _sampledAtSeconds,
                out x, out y, out z);
            return new Vector3D(x, y, z);
        }

        /// <summary>Re-evaluates <see cref="Closing"/> from the contact's velocity (the streamed grid's
        /// own when there is one, else the server's last sample) against the player's.</summary>
        public void UpdateClosing(Vector3D world, Vector3D own, Vector3D ownVelocity)
        {
            if (HudOverride.IsPlace(Kind) || (Relation != 3 && Relation != (byte)WireRelation.Unknown))
            {
                Closing = false;
                return;
            }
            Vector3D velocity = _moving ? _velocityMPerSec : Vector3D.Zero;
            if (EntityId != 0)
            {
                IMyEntity entity;
                if (MyAPIGateway.Entities.TryGetEntityById(EntityId, out entity) && entity?.Physics != null)
                    velocity = entity.Physics.LinearVelocity;
            }
            Vector3D toward = world - own;
            double range = toward.Length();
            if (range < 1.0) { Closing = false; return; }
            double rate = -Vector3D.Dot(velocity - ownVelocity, toward / range);
            Closing = Closing ? rate > ClosingOffMps : rate > ClosingOnMps;
        }

        public float FadeAlpha(double now, double fadeIn, double fadeOut)
        {
            if (LostAt > 0)
            {
                double remaining = 1.0 - (now - LostAt) / fadeOut;
                return remaining <= 0 ? 0f : (float)MathHelper.Clamp(remaining, 0.0, 1.0);
            }
            double age = now - AcquiredAt;
            return age >= fadeIn ? 1f : (float)MathHelper.Clamp(age / fadeIn, 0.0, 1.0);
        }
    }
}
