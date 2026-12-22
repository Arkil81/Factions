# Factions UI reference

> **In short:** **M** opens the map, holding **Alt** shows contact names, and everything else is
> reached from the two tabs the plugin adds to the terminal (**K**): **Assets** and **Events**.
> Some keys start unset; set them in Pulsar's plugin settings (**Ctrl+Alt+/** in game).

Factions UI is the client plugin that shows you what Factions is doing. To install it, see
[Installing Factions UI](../install-client.md).

## Keys

| Key | What it does |
|---|---|
| **M** | Opens the Factions map. On the map: **L** legend, **H** you, **F** fit all, **N** next station, **J** next fight, **Enter** open node. |
| **Alt** (hold) | Shows the name and detail of the scanner contact nearest the middle of the screen, and opens a group of contacts into a list. |
| **H** (SE's signal mode) | Also switches the scanner: default shows threats and where you are going, Full display shows every contact, Off shows none. |
| Market key (unset) | Opens the market window. |
| Expand key (unset) | Shows or hides the readout for creating a node where you are. |
| Expand commit key (unset) | Creates a node where you are, after asking you to confirm. |
| **Ctrl+Shift+R** | Draws every grid and the terrain within 10 km again. Use it when you bump into a ship you cannot see, or rock looks solid where it has been dug out. |

The keys marked *unset* do nothing until you choose a key for them in the settings; the map's
**Expand here** and **Create node...** buttons do the same as the two Expand keys. All keys only
work while you are playing, not while you are typing in a text box. A key set without Ctrl, Alt or
Shift also works with Alt or Shift held.

When you join a server running Factions, the plugin lists its keys on screen once. If the server
does not answer, it says so: **Factions UI is not linked to this server**. Pressing the map key then
tries again.

## Settings

Open Pulsar's plugin list from the game's main menu (**Plugins**), select **Factions UI** and open
its settings. In game, **Ctrl+Alt+/** opens Pulsar's plugin settings.

| Section | Setting | Default | What it does |
|---|---|---|---|
| Link | (status line) | | Whether the plugin is linked to the server you are on, and the server's Factions version. |
| Link | Welcome notice | On | Lists the plugin's keys on screen when you join a Factions server. |
| Scanner | Scanner contacts | On | Draws scanner contacts on your HUD. |
| Scanner | Markers in threats-only mode | 12 | The most scanner markers drawn at once in the default signal mode. |
| Map | Open the map | M | The key that opens the map. |
| Map | Map legend | On | The legend on the map's right edge. **L** toggles it on the map. |
| Map | Station labels | On | Names on the map. |
| Map | Fleet routes | On | Lines showing where your own and friendly fleets are going. |
| Map | Empty nodes | Off | Also shows nodes with nothing built on them. |
| Map | Planet markers | On | Rings and names planets and moons. |
| Map | Exclusion sphere | Off | Shows the area that must be free of other nodes before you can create one where you are. Always shown while the site readout is open. |
| Market | Open the market | Unset | The key that opens the market window. |
| Expand | Placement readout | Unset | The Expand key: shows or hides the site readout. |
| Expand | Create node here | Unset | The Expand commit key: creates a node where you are, after asking you to confirm. |
| Radio | Voice volume | Full | The traffic-control voice's volume. |
| Drawing | Redraw nearby | Ctrl+Shift+R | The redraw key. |
| Diagnostics | Log diagnostics | Off | Writes extra detail to the game log. Leave it off unless asked. |
| Diagnostics | Rock collision on contact | Off | Saves memory by giving asteroids collision only near moving objects. |

Clicking a key opens a box that records the next key you press, with any Ctrl, Alt or Shift held;
it never takes the key away from the game's own controls. Right-click clears a key.

The radio voice itself is switched on or off in the **Radio** window, not here. With the voice volume
at zero, the written convoy and traffic messages come back.

## On your HUD

- **Scanner contacts**, coloured by owner. See [Finding your way](finding-your-way.md).
- **SIG**, top right, while you sit at a ship's controls: your ship's signature, which decides how far
  away others notice you.
- **The site readout**, top centre, while the Expand key or the map's **Expand here** has it switched on.
- **The status panel**, right edge, during a siege or occupation.

## Windows

| Window | How to open it | What it is for |
|---|---|---|
| Map | **M** | Every node and fleet you know about. Raid, conquer and defend campaigns. **Expand here**: create a node where you are. |
| Node window | **Open node** on the map or in the Assets tab | A station's details, and for your own stations its shipyard, development, trade, hold and stock. |
| Market | Market key, or **Market** in the Assets tab | Prices at stations you know, and trade routes. |
| Fleet | **Fleet** in the Assets tab | Your faction's fleet doctrine. |
| Store | **Store** in the Assets tab | Your faction's ship shop, and bank sales. |
| Campaigns | **Campaigns** in the Assets tab | Your faction's raid, conquer and defend campaigns. |
| Demand | **Demand** in the Assets tab | What your faction's stations need. |
| Diplomacy | **Diplomacy…** on the game's Factions tab, with an NPC faction selected | Your faction's diplomacy with that faction. |
| Radio | **Radio…** on the terminal's Comms tab | Switches the traffic-control voice on or off. |

## Additions to the game's own screens

- **Terminal (K):** an **Assets** tab and an **Events** tab.
- **Factions tab:** your stance with the selected NPC faction, and the **Diplomacy…** button. A
  faction's balance is shown only to its own members and to admins.
- **Store blocks:** a **Ship inventory (whole docked ship)** choice to trade from your whole docked ship, and **Withdraw goods**
  and **Deposit goods** tabs at your own station.
- **Services Terminal:** **Refuel H2**, **Refuel O2** and **Rearm** for a docked ship; **Gear** for
  plating, shields and training for your suit; **Restore** in place of the repair price; and at your own station, **Send to Node** and **Pull** for stored ships.
- **Respawn screen:** your faction's founded stations as respawn options.
- **Antennas:** a **Radio squelch** slider in each antenna's terminal settings, which sets how faint
  a radio call can be before you stop hearing it.

## The radio voice

Station traffic control speaks to you over the radio: arrivals and departures, hostile fleets,
queues and holds, and the hails you receive when you enter a faction's space. It replaces the
written messages about convoys and traffic.

You hear it in your suit within about 10 km of the station, or from a ship's controls within about
30 km. Antennas extend that range.

## If it does not work

See *Checking that it works* and *Troubleshooting* in [Installing Factions UI](../install-client.md).
