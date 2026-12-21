# Finding your way

> **In short:** the scanner draws what you have detected on your HUD; the map (**M**) shows every
> place you have found, and the fleets you can see now. The closer you get, the more you learn: first that something is
> there, then what it is, then who owns it. Colour is always the owner: **blue** yours, **green**
> friendly, **white** neutral, **red** enemy, **grey** unclaimed or unknown. Others detect you the
> same way, and a big, armed, loaded ship is seen from far away.
> For a picture of every map marker, see [Reading the map](reading-the-map.md).

## The scanner

The scanner shows you the nodes and fleets that you have detected: stations, outposts, ore fields,
rare ore fields, ice fields, refineries, fuel depots, fleets and fights in progress. It also shows
other grids: other players' ships and bases, NPC grids and unowned wrecks. Your own faction's grids
are shown too; the ship you are flying is not.

**With the client plugin**, contacts are drawn directly on your HUD. The HUD is for flying, so by
default it shows only what you need right now, and the map shows the rest. SE's signal mode key
(**H**) switches it:

- **Default** (and *No names*): hostile ships and grids at any range, unidentified grids within
  10 km, a station that is talking to you, places you have a GPS on, the nearest station within
  20 km, and hostile stations within 25 km. At most 12 markers at once, the most urgent first (you can
  change the number in the plugin settings). A line at the top right, under SIG, says how many more contacts
  the scanner holds.
- **Full display**: every contact the scanner holds.
- **Off**: no scanner markers.

Contacts behind you or off the screen are shown as arrows at the edge of the screen, one for each
direction, with how many contacts are that way and the nearest distance. An arrow takes the colour
of the most dangerous contact in its direction.

What the markers show:

- Blue contacts belong to your own faction, green to friendly factions, white to neutral factions
  and red to enemies. Grey contacts are unclaimed or not yet identified.
- Look at a marker to see its name, owner and detail. Hold **Alt** to see them for the marker
  nearest the middle of the screen; on a group of markers, **Alt** opens it into a list.
- A hostile or unidentified ship that is getting closer to you has a pulsing **!** beside its
  marker. An edge arrow pulses when one is that way.
- Where the scanner has a contact, SE's own marker for it (a station's antenna, or a GPS of yours) is
  not drawn, even if the scanner is not showing that contact right now: switch the signal mode to
  Full display to see it. Your GPS is still in your GPS list and on the map, and its marker comes
  back when the contact leaves the scanner or you turn the scanner off. GPS markers for contracts,
  and GPSes you set to always show, are always drawn.
- Contacts you are not detecting right now, but saw earlier, are drawn dimmed.
- Fleets show how many ships they have, and what they are doing, such as *Raid: (place)*, once you
  are close enough to make them out. See *How much you learn* and *Reading a fleet marker* below.
- A station that is talking to you on the radio is marked with a pulsing ring, which is red if it
  is warning you off.
- A grid reads *Grid* at first. Closer in, it shows its size (*Large grid, 340 blocks*), then its
  owner, its name (look at it, or hold **Alt**) and whether its owner is offline, then whether it is armed. A grid
  that broadcasts with an antenna or beacon shows its owner straight away. *Owner offline* means
  attacking it is an offline raid: see [Fleets and combat](fleets-and-combat.md#attacking-other-players).
- The map shows the same grids.

The scanner can be turned off in the plugin settings: see [Factions UI reference](factions-ui.md).

**Without the client plugin**, contacts appear as temporary GPS markers, and only while you are
seated at a cockpit or other ship controller. They are removed when you leave the seat. Unclaimed
sites are marked *(free)*.

### How far you can see

Your detection range comes from the antennas on your ship. A ship with no working antenna still
sees about 25 km. Each antenna adds range: a bigger antenna adds more, and so does setting it to a
larger broadcast radius. A large ship's antenna at full radius sees roughly 100 km. A player
on foot who is not in a faction sees stations and sites but not fleets.

The map also sees through your faction, wherever you are: every station it holds (about 25 km,
more with a Sensor Array) and every one of its ships in flight (about 15 km).

Once you have detected a node, you remember it, so it stays on your map and scanner after you fly
away.

### How much you learn about a fleet

Detecting a fleet does not tell you everything about it. The closer it is, compared with how far your
sensors reach, the more you learn:

| Distance, as a share of your range | You see |
|---|---|
| Edge of range | A grey marker: something is there, and where it is heading. |
| Within about half | How many ships, and what kind of mission. |
| Within about a third | Who owns it, and its colour. |

- **Traders, haulers, miners and ferries announce themselves.** You see who owns them at any range.
  Raids, patrols and guards do not.
- **A fleet attacking your station is always identified to you.**
- **Your own faction's fleets are always fully shown.**
- **Only your own and friendly factions' fleets show where they are going** (route and arrival time).
  For any other fleet you see its heading and have to work out the rest.

### Reading a fleet marker

The scanner and the map draw fleets with the same marker, and it answers three questions at once:
**its shape is the mission**, **its colour is the owner**, and **the marks above it are the number
of ships**.

![An enemy raid of seven to eleven ships: a red arrowhead with two red bars above it](../images/icons/example-enemy-raid.png)

*An enemy raid of seven to eleven ships.*

**Shape: what the fleet is doing.** Several missions share one shape, grouped by what you would do
about them. A fleet's label, such as *Raid: (place)*, shows beside its marker; hold **Alt** to add
names. For your own fleets the Assets tab names the exact mission.

| Marker | Shape | Missions | What it means for you |
|---|---|---|---|
| ![Arrowhead](../images/icons/fleet-raid.png) | Arrowhead | Raid, Conquest, Retaliation | A strike force on its way to attack a station. Dangerous to its target and to anyone near it. |
| ![Shield](../images/icons/fleet-guard.png) | Shield | Guard, Reinforce | Warships defending a station, or on their way to strengthen one. |
| ![Ring](../images/icons/fleet-patrol.png) | Ring | Patrol, Muster | Warships patrolling their faction's space, or gathering for a campaign. They watch for intruders. |
| ![Tag](../images/icons/fleet-trade.png) | Tag | Trade, Gift | Goods or a gift travelling between factions. Harmless. |
| ![Hexagon](../images/icons/fleet-haul.png) | Hexagon | Haul, Ferry | Cargo moving between one faction's own stations. Harmless. |
| ![Diamond](../images/icons/fleet-mine.png) | Diamond | Mine | Mining ships working an ore field. Harmless. |
| ![Dot](../images/icons/fleet-generic.png) | Dot | Not known | You have not made out its mission yet. Fly closer, or wait for it to come closer. |

**Colour: whose it is.** The same colours as every other contact. A fleet stays grey until you are
close enough to tell who owns it, unless it is one that announces itself.

| Marker | Colour | Owner |
|---|---|---|
| ![Blue marker](../images/icons/colour-own.png) | Blue | Your own faction |
| ![Green marker](../images/icons/colour-friendly.png) | Green | A friendly faction |
| ![White marker](../images/icons/colour-neutral.png) | White | A neutral faction |
| ![Red marker](../images/icons/colour-enemy.png) | Red | An enemy faction |
| ![Grey dot](../images/icons/colour-unknown.png) | Grey | Not yet identified |

**Marks above: how many ships.** A lone ship has no marks. Two or three ships show one dot per ship;
larger fleets show bars, and the largest a cross. The marks are drawn in the fleet's colour, and the
map's fleet panel gives the exact count.

| Marker | Ships |
|---|---|
| ![No marks](../images/icons/echelon-1.png) | 1 |
| ![Two dots](../images/icons/echelon-2.png) | 2 |
| ![Three dots](../images/icons/echelon-3.png) | 3 |
| ![One bar](../images/icons/echelon-4-6.png) | 4 to 6 |
| ![Two bars](../images/icons/echelon-7-11.png) | 7 to 11 |
| ![Three bars](../images/icons/echelon-12-17.png) | 12 to 17 |
| ![A cross](../images/icons/echelon-18.png) | 18 or more |

You see the marks and the mission shape only once you are close enough to make out the fleet's size
and mission: see *How much you learn about a fleet* above.

**Rings: fighting or holding.** On the map, a ring around a fleet says what it is doing right now.
The marker itself does not change, so you can still read its mission during a fight.

| Marker | Ring | Meaning |
|---|---|---|
| ![Arrowhead inside an orange-red ring](../images/icons/ring-engaging.png) | Orange-red, pulsing | The fleet is fighting. |
| ![Shield inside a steady ring](../images/icons/ring-holding.png) | Violet, steady | The fleet is holding position to defend a station. |

Stations get rings of their own: a pulsing orange-red ring while one is under attack, red once its
shield is down, and a steady amber ring while its safe zone is off after a raid.

### How much you learn about a place

Places are graded the same way, and **you keep the best look you have had**. A close pass is not
undone by a later long-range one; it only goes out of date after three days, when the next sighting
replaces it.

- **Stations announce themselves.** You learn a station's name and owner as soon as you detect it.
- **A field or claim seen from far off** is a grey marker with no name. Closer, you learn what is
  there (station or field, the ore, how developed it is). Closer still, its name and owner.
- **Your own faction's places are always fully shown**, and anything already on your map before
  this change keeps what it showed.

### How developed a place is

The map icon shows how built-up a node is, around its ore icon:

| Icon | Unidentified | Stage |
|---|---|---|
| ![Rock on its own](../images/nodes/stage-field.png) | | **Field**: nothing built |
| ![Rock on a platform](../images/nodes/stage-outpost.png) | ![Grey platform outline](../images/nodes/stage-outpost-unidentified.png) | **Outpost**: equipment, but no station |
| ![Rock in a hexagon](../images/nodes/stage-settlement.png) | ![Grey hexagon outline](../images/nodes/stage-settlement-unidentified.png) | **Settlement**: a station |
| ![Hexagon with three docking arms](../images/nodes/stage-hub.png) | ![Grey hub outline](../images/nodes/stage-hub-unidentified.png) | **Hub**: a large, well-equipped station |
| ![Hub inside a ring](../images/nodes/stage-capital.png) | ![Grey capital outline](../images/nodes/stage-capital-unidentified.png) | **Capital**: a faction's biggest hub; one per faction at most |

The icon is filled in the owner's colour once you know who owns it, and drawn as a grey outline
until then. An unidentified station is labelled with its stage (*Hub*, *Capital*) instead of its name.
Every marker, with what grey means, is on [Reading the map](reading-the-map.md).

### How well defended a place is

Fly close to a station (roughly a sixth of your detection range) and you also learn how well it is
defended: its turrets and the warships parked there. The map draws up to three dots over the icon:

| Dots | Defence |
|---|---|
| ![No dots](../images/nodes/colour-enemy.png) none, and the panel says *undefended* | nothing but the station itself |
| ![One dot](../images/nodes/defence-1.png) | light |
| ![Two dots](../images/nodes/defence-2.png) | contested: a raid would have a fight |
| ![Three dots](../images/nodes/defence-3.png) | fortress: beyond most raids |

You keep the last reading. The node window shows it with its age (*light (1/3), 3 d ago*), and says
*not scanned* until you have been close. A defence can change after you leave, so an old reading is a
guess. Your own faction's places always show their current defence.

### What you know of a faction

The Factions page (**K**, Factions) opens on an **Overview** of the selected faction. The member
list is on the **Members** tab next to it.

| Row | Built from |
|---|---|
| Known nodes | the places you have identified as theirs |
| Estimated wealth | how developed those places are: *Poor*, *Modest*, *Comfortable*, *Prosperous* or *Rich* |
| Estimated fleet strength | the defences you have scanned up close, plus the strongest of their fleets you have seen up close in the last three days, compared with your own faction's strength: *Much weaker*, *Weaker*, *Comparable*, *Stronger* or *Much stronger than yours*, with the age of the newest reading. If your faction holds no node there is nothing to compare against, and it reads *Negligible*, *Light*, *Moderate*, *Strong* or *Overwhelming* instead |

These are your own estimates, and they only count what you have seen. A faction you have scouted
once can be far bigger than it looks. A row you have nothing for reads *Unknown*. Your own faction
shows its real figures.

## The map

Press **M** to open the Factions map (client plugin only). The key can be changed in the plugin
settings. If you use the game's symmetry mode, note that it shares the M key; Factions leaves M
alone while you are placing blocks, and tells you so the first time.

The map reopens where you left it. A **legend** on its right edge explains every colour, shape,
mark and ring (press **L** to hide or show it), and the keys are listed in its bottom right corner.

- Scroll to zoom, drag with the left mouse button to rotate, and drag with the right mouse button
  to move the view.
- Click a node or fleet to select it, and double-click to centre the view on it.
- **H** centres on you, **F** fits everything in view, **N** steps through stations from the nearest
  out, **J** goes to the next fight, and **Enter** opens the selected station.
- The buttons under the status line turn names, routes, empty nodes, planet markers and the
  exclusion sphere on and off. They are the same settings as in the plugin settings.
- The panel for a selected node shows its owner, and anything happening there: a siege, an attack,
  a raid that succeeded, a safe zone that is down. A node you have not identified shows only its
  stage, and the node window says *Unidentified station*.
- The panel for a selected fleet shows its mission, how many ships it has, where it is going and
  when it arrives.

From the selected node's panel you can:

- **Open node** to open its node window.
- **GPS** to add a GPS marker for it (fleets and ships too, where they are now). It says *In GPS*
  if you already have that marker.
- **Raid**, **Conquer** or **Defend**, if you lead a faction: see
  [Fleets and combat](fleets-and-combat.md).

Other windows can open the map on a place: **Show on map** in the Events, Assets, Market, Demand and
Campaigns windows closes the menu and shows the selected row's station, fleet or ship.

If the map says *No map uplink to this server*, the plugin is not connected to Factions on this
server. *Waiting for the world…* means it is connected and still receiving data.

## The terminal tabs

The client plugin adds two tabs to the terminal screen (**K**):

- **Assets** lists everything your faction owns: stations, convoys, ships and grids. From here you
  can open a station's window, and the Demand, Fleet, Store, Market and Campaigns windows.
- **Events** lists what has happened recently to your faction: attacks and losses, trades and
  convoys, industry and logistics. *Under attack now*, *Raided*, *Convoy plundered* and similar
  headlines are marked with an exclamation mark.

## How others detect you

NPC factions detect your ship with their own sensors, which reach out from their stations and
their ships. How far away they notice you depends on your ship's **signature**. Signature grows with
the ship's size and mass, with the weapons it carries, and with how full its cargo is. A big armed
hauler is seen from a long way off; a small empty scout is hard to spot.

A broadcasting antenna gives you away regardless: a ship whose antenna is broadcasting can be seen at
least as far away as its broadcast radius, just as in the normal game. Turn broadcasting off if you
do not want to be noticed.

The client plugin shows your current signature in the bottom-left corner of the screen, as **SIG**
followed by a number:

| Colour | Meaning |
|---|---|
| Green (below 0.5) | Quiet. Hard to detect. |
| Grey (below 1.5) | Ordinary. |
| Amber (below 4.0) | Loud. |
| Red (4.0 and above) | Lit up. Visible from a long way off. |

Without the plugin the readout is not shown, but your signature is still used to detect you.
