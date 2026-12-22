using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FactionsUI.Settings;
using FactionsUI.Settings.Elements;
using FactionsUI.Settings.Tools;
using VRage.Input;

namespace FactionsUI;

/// <summary>
/// Persisted client settings. Every property carrying a Settings element attribute becomes a
/// control in the in-game config dialog (Plugins list -> FactionsUI -> Config); the screen writes
/// the file back on close. Persisted as XML under the game's Storage folder by
/// <see cref="ConfigStorage"/>, so keep every option XML-serializable.
/// </summary>
public class Config : INotifyPropertyChanged
{
    #region Options

    private bool enabled = true;
    private int scannerBudget = Factions.Wire.HudRelevance.DefaultBudget;
    private bool welcomeNotice = true;
    private bool debugLogging = false;
    private bool rockContactPhysics = false;
    private bool trafficVoice = true;
    private bool fleetChat = true;
    private float voiceVolume = 1f;
    private bool blockPrediction = true;

    private Binding mapKey = new Binding(MyKeys.M);

    private Binding marketKey = new Binding();
    private Binding expandKey = new Binding();
    private Binding expandCommitKey = new Binding();
    private Binding redrawKey = new Binding(MyKeys.R, ctrl: true, shift: true);
    private bool mapShowLabels = true;
    private bool mapShowRoutes = true;
    private bool mapShowEmptyNodes = false;
    private bool mapShowSeparation = false;
    private bool mapShowBodies = true;
    private bool mapShowLegend = true;

    #endregion

    #region User interface

    public readonly string Title = "Factions UI";

    // Read-only properties are not serialised (XmlSerializer writes read/write members only), so the
    // two lines below are display, not settings. Both are read when the dialog opens.

    [Separator("Link")]

    [Note]
    public string LinkStatus => UplinkComponent.StatusLine();

    [Note(lines: 3)]
    public string HoverHint => "Hover a setting to read what it does. Click a key to set it, holding Ctrl, Alt or Shift for a chord; right-click clears it.";

    [Checkbox(label: "Welcome notice", description: "On joining a Factions server, list what this plugin adds and which keys reach it: the map, the scanner's Alt detail and the terminal's Assets and Events tabs. Once per session.")]
    public bool WelcomeNotice
    {
        get => welcomeNotice;
        set => SetField(ref welcomeNotice, value);
    }

    [Separator("Scanner")]

    /// <summary>Named <c>Enabled</c> for the saved file's sake; the label says what it enables.</summary>
    [Checkbox(label: "Scanner contacts", description: "Show Factions scanner contacts on the HUD while you sit at a ship's controls. SE's signal mode key (H) also switches them: default shows threats and where you are going, Full display shows every contact, Off shows none. Look at a marker, or hold Alt, for its name and detail.")]
    public bool Enabled
    {
        get => enabled;
        set => SetField(ref enabled, value);
    }

    [Slider(4f, 40f, 1f, SliderAttribute.SliderType.Integer, label: "Markers in threats-only mode", description: "The most scanner markers drawn at once when SE's signal mode (H) is on its default. Hostile ships come first, then close unknown grids, a station that is talking to you, places you have a GPS on, and the nearest station. The rest are counted on the status line; switch the signal mode to Full display to see every contact.")]
    public int ScannerBudget
    {
        get => scannerBudget;
        set => SetField(ref scannerBudget, value);
    }

    [Separator("Map")]

    [Keybind(label: "Open the map", description: "Vanilla binds M to Symmetry Switch, which only acts while building; the map does not open while the block placer is active, so the two can share the key.")]
    public Binding MapKey
    {
        get => mapKey;
        set => SetField(ref mapKey, value);
    }

    [Checkbox(label: "Map legend", description: "Explain the map's colours, shapes, marks and rings in a panel on its right edge. L toggles it on the map.")]
    public bool MapShowLegend
    {
        get => mapShowLegend;
        set => SetField(ref mapShowLegend, value);
    }

    [Checkbox(label: "Station labels", description: "Names beside stations on the map. The nearest few dozen are labelled; beyond that the text would overlap into noise.")]
    public bool MapShowLabels
    {
        get => mapShowLabels;
        set => SetField(ref mapShowLabels, value);
    }

    [Checkbox(label: "Fleet routes", description: "Draw each convoy's remaining itinerary.")]
    public bool MapShowRoutes
    {
        get => mapShowRoutes;
        set => SetField(ref mapShowRoutes, value);
    }

    [Checkbox(label: "Empty nodes", description: "Show graph nodes with nothing built on them. Off by default; they outnumber everything worth looking at.")]
    public bool MapShowEmptyNodes
    {
        get => mapShowEmptyNodes;
        set => SetField(ref mapShowEmptyNodes, value);
    }

    [Checkbox(label: "Planet markers", description: "Ring and name each planet and moon on the map, and mark its north and south poles. A body is the only thing on the map drawn by the game itself rather than by us, so without a marker it has no name, no selection and nothing to double-click at system scale, where the largest planet is a few pixels wide.")]
    public bool MapShowBodies
    {
        get => mapShowBodies;
        set => SetField(ref mapShowBodies, value);
    }

    [Checkbox(label: "Exclusion sphere", description: "Draw the volume that decides your next Expand: everything within the separation in force where you are standing. Nothing may be inside it, so any node caught within is exactly what would refuse you, and those are ringed. Green when the site is clear, red when it is taken. Centred on where the node would actually LAND - over a planet that is the ground below you, not the ship. Off by default; always drawn while the placement readout is open.")]
    public bool MapShowSeparation
    {
        get => mapShowSeparation;
        set => SetField(ref mapShowSeparation, value);
    }

    [Separator("Market")]

    [Keybind(label: "Open the market", description: "Prices at every station your faction knows, and the trades they imply. Unbound by default - pick a key that does not clash with your build binds.")]
    public Binding MarketKey
    {
        get => marketKey;
        set => SetField(ref marketKey, value);
    }

    [Separator("Expand")]

    [Keybind(label: "Placement readout", description: "Toggle the readout that says whether a node may be created where you are standing, what it costs, and where it would actually settle. Unbound by default; the map's Expand here button opens it too. The server answers only while it is open.")]
    public Binding ExpandKey
    {
        get => expandKey;
        set => SetField(ref expandKey, value);
    }

    [Keybind(label: "Create node here", description: "Ask to create a node at your position. Only acts while the placement readout is open and says CLEAR, and always asks for confirmation first - it is the largest single purchase in the game and cannot be undone. Unbound by default; the map's Create node button does the same.")]
    public Binding ExpandCommitKey
    {
        get => expandCommitKey;
        set => SetField(ref expandCommitKey, value);
    }

    [Separator("Radio (on or off: K > Comms > Radio...)")]

    /// <summary>The Station ATC channel. Switched from the Radio window on the Comms page
    /// (<see cref="Radio.RadioScreen"/>), not from this settings screen; still saved here.</summary>
    public bool TrafficVoice
    {
        get => trafficVoice;
        set => SetField(ref trafficVoice, value);
    }

    /// <summary>The fleet chat messages the Station ATC voice replaces, for when the voice is off.
    /// Off as well, the server sends neither (FAC-575, audit HUD-18). Switched from the Radio window.</summary>
    public bool FleetChat
    {
        get => fleetChat;
        set => SetField(ref fleetChat, value);
    }

    [Slider(0f, 1f, 0.05f, SliderAttribute.SliderType.Float, label: "Voice volume", description: "On top of the game's Sound volume, which the radio also follows. At zero the server goes back to sending the fleet chat messages the voice replaces.")]
    public float VoiceVolume
    {
        get => voiceVolume;
        set => SetField(ref voiceVolume, value);
    }

    [Separator("Building")]

    [Checkbox(label: "Show placed blocks and paint at once", description: "On a slow connection a placed block, or paint, appears only when the server answers. With this on, a placed block shows at once, see-through, with a soft click, and becomes solid when the server builds it; paint shows at once. Either goes back if the server refuses it or has not answered in 30 seconds.")]
    public bool BlockPrediction
    {
        get => blockPrediction;
        set => SetField(ref blockPrediction, value);
    }

    [Separator("Drawing")]

    [Keybind(label: "Redraw nearby", description: "Draw every grid and the terrain within 10 km again. For a ship you can bump into but not see, or rock that looks solid where it has been dug out. Nothing but the picture changes.")]
    public Binding RedrawKey
    {
        get => redrawKey;
        set => SetField(ref redrawKey, value);
    }

    [Separator("Diagnostics")]

    [Checkbox(label: "Log diagnostics", description: "Writes scanner per-kind counts, map message sizes and landing-gear probes (LANDING_PROBE) to SpaceEngineers.log. Off by default; only useful when something is missing.")]
    public bool DebugLogging
    {
        get => debugLogging;
        set => SetField(ref debugLogging, value);
    }

    [Checkbox(label: "Rock collision on contact", description: "Asteroids this client builds get collision only near a moving ship, character or object, instead of everywhere in view. Saves ~640 KB of physics memory per asteroid.")]
    public bool RockContactPhysics
    {
        get => rockContactPhysics;
        set => SetField(ref rockContactPhysics, value);
    }

    /// <summary>Ship designs this player starred in the roster editor (<see cref="Fleet.RosterEditScreen"/>):
    /// they head its design list, and the designs neither starred nor the faction's own are hidden
    /// until "Show all" is ticked. Saved here; not on the settings screen.</summary>
    public List<string> FavouriteDesigns
    {
        get => favouriteDesigns;
        set => favouriteDesigns = value ?? new List<string>();
    }
    private List<string> favouriteDesigns = new List<string>();

    #endregion

    #region Property change notification boilerplate

    public static readonly Config Default = new Config();
    public static readonly Config Current = ConfigStorage.Load();

    public event PropertyChangedEventHandler PropertyChanged;

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    #endregion
}
