# Reading the map

> **In short:** every place on the map is drawn as one marker that answers four questions. The
> **picture in the middle** is what is there, the **shape around it** is how built-up it is, the
> **colour** is who owns it, and **dots above it** are how well it is defended. **Grey means nobody
> you know of**: either unclaimed, or not yet identified. Click it, and the panel tells you which.

Press **M** to open the map (client plugin only). The map has this legend built in: press **L** on
the map to show or hide it. Fleets have markers of their own, explained in
[Reading a fleet marker](finding-your-way.md#reading-a-fleet-marker).

**North is up**, and on a planet east is to the right, as the usual compass mods and scripts read it. Each
planet has a line out of its poles marked **N** and **S**. Click a marker or its name to select it. Planet
maps found online are often drawn the other way up.

## What is there: the picture in the middle

The picture is the reason to fly there, so the ore comes first.

| Marker | Meaning |
|---|---|
| ![Grey rock](../images/nodes/glyph-ore.png) | An ore site: iron, nickel, cobalt, silicon, magnesium. The panel names the ore. |
| ![Shiny speckled rock](../images/nodes/glyph-rare.png) | A rare ore site: platinum, gold, silver or uranium. |
| ![Pale blue ice](../images/nodes/glyph-ice.png) | An ice field. |

Places with no ore are drawn by what has been built there:

| Marker | Meaning |
|---|---|
| ![Flag](../images/nodes/glyph-shipyard.png) | A station with a shipyard, or a station with nothing else to show. |
| ![Flame with H2](../images/nodes/glyph-fuel.png) | A fuel depot. |
| ![Ingot](../images/nodes/glyph-industry.png) | Industry: a refinery or a manufactory. |
| ![Diamond](../images/nodes/glyph-bare.png) | A site with nothing on it. Hidden unless you turn on **Empty nodes** in the plugin settings. |

## How built-up it is: the shape around it

| Marker | Stage | What it is |
|---|---|---|
| ![Rock on its own](../images/nodes/stage-field.png) | **Field** | Nothing built. A claimed field is still just ground. |
| ![Rock on a platform](../images/nodes/stage-outpost.png) | **Outpost** | Equipment, but no station. |
| ![Rock in a hexagon](../images/nodes/stage-settlement.png) | **Settlement** | A station, with a store and a safe zone. |
| ![Hexagon with three docking arms](../images/nodes/stage-hub.png) | **Hub** | A large, well-equipped station. |
| ![Hub inside a ring](../images/nodes/stage-capital.png) | **Capital** | A faction's biggest hub. Each faction has one at most. |

## Who owns it: the colour

| Field | Station | Owner |
|---|---|---|
| ![Blue rock](../images/nodes/field-own.png) | ![Blue hexagon](../images/nodes/colour-own.png) | **Your own faction** |
| ![Green rock](../images/nodes/field-friendly.png) | ![Green hexagon](../images/nodes/colour-friendly.png) | A friendly faction |
| ![White rock](../images/nodes/field-neutral.png) | ![White hexagon](../images/nodes/colour-neutral.png) | A neutral faction |
| ![Red rock](../images/nodes/field-enemy.png) | ![Red hexagon](../images/nodes/colour-enemy.png) | An enemy faction |
| ![Grey rock](../images/nodes/field-unclaimed.png) | ![Grey hexagon](../images/nodes/colour-unclaimed.png) | **Unclaimed**, or not yet identified |

A place you saw earlier but are not detecting right now is drawn faded:

![Faded red hexagon](../images/nodes/remembered-enemy.png)

*A remembered enemy station. Who owns it may have changed since you looked.*

### Unclaimed, or just not identified?

Both are grey. Two things tell them apart:

- **A filled shape is identified; an outline is not.** You know who owns a filled grey station, and
  the answer is nobody.

  | Identified, unclaimed | Not identified yet |
  |---|---|
  | ![Filled grey platform](../images/nodes/stage-outpost-unclaimed.png) | ![Grey platform outline](../images/nodes/stage-outpost-unidentified.png) |
  | ![Filled grey hexagon](../images/nodes/stage-settlement-unclaimed.png) | ![Grey hexagon outline](../images/nodes/stage-settlement-unidentified.png) |
  | ![Filled grey hub](../images/nodes/stage-hub-unclaimed.png) | ![Grey hub outline](../images/nodes/stage-hub-unidentified.png) |

- **Click it.** The panel on the right says **Owner: unclaimed** for a free site, and **Owner: not
  identified** for one you have not been close enough to read. A field has no shape around it, so
  for a grey rock the panel is the only way to tell.

A grey dot is something seen from so far away that you cannot tell what it is yet:

![Grey dot](../images/nodes/unclassed.png)

The panel says *Unidentified contact*. Fly closer.

How close you need to be is in [How much you learn about a place](finding-your-way.md#how-much-you-learn-about-a-place).

## How well defended it is: the dots above

Fly within roughly a sixth of your detection range of a station and you learn its defences. The
map then draws dots above the marker, and remembers them after you leave.

| Marker | Defence |
|---|---|
| ![Red hexagon, no dots](../images/nodes/colour-enemy.png) | Not scanned yet, or undefended. The panel says which. |
| ![One dot](../images/nodes/defence-1.png) | Light |
| ![Two dots](../images/nodes/defence-2.png) | Contested: a raid would have a fight |
| ![Three dots](../images/nodes/defence-3.png) | Fortress: beyond most raids |

## Rings around a station

| Ring | Meaning |
|---|---|
| Orange-red, pulsing | Under attack. |
| Red | Under attack, and its shield is down. |
| Amber, steady | Its safe zone is off after a raid. |
| Violet, steady | Defenders are holding it. |

## On your HUD

The scanner draws places on your HUD with simpler markers, coloured the same way: blue yours, green
friendly, white neutral, red enemy, grey unclaimed or unidentified. Hold **Alt** to see their names.

**SIG** at the top right of the HUD is how far away you can be detected, with a word for it: *quiet*
below 0.5, *normal* up to 1.5, *loud* up to 4, and *lit up* above that. 1.0 is a typical ship.
Thrust, antennas, weapons and jump drives raise it.

| Marker | Place |
|---|---|
| ![Flag](../images/nodes/hud-station.png) | Station |
| ![Diamond](../images/nodes/hud-outpost.png) | Outpost |
| ![Ore outline](../images/nodes/hud-ore.png) | Ore field |
| ![Shiny rock](../images/nodes/hud-rare.png) | Rare ore field |
| ![Ice](../images/nodes/hud-ice.png) | Ice field |
| ![Ingot outline](../images/nodes/hud-refinery.png) | Refinery |
| ![Hydrogen outline](../images/nodes/hud-fuel.png) | Fuel depot |

![Grey flag](../images/nodes/hud-station-unclaimed.png) ![Grey ore outline](../images/nodes/hud-ore-unclaimed.png)

*The same markers in grey: unclaimed, or not identified yet.*

A station that is talking to you on the radio gets a pulsing ring, red if it is warning you off.

Without the client plugin there is no map, and places appear as temporary GPS markers while you are
seated at a ship's controls.
