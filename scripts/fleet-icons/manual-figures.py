#!/usr/bin/env python3
"""Renders the fleet-icon figures for the players' guide from the shipped icon art.

Usage:
    python3 scripts/fleet-icons/manual-figures.py

Reads   scripts/fleet-icons/*.png            (the same files gen-fleet-icons.py ships)
Writes  scripts/public-export/overlay/docs/images/icons/*.png

The art is white, premultiplied alpha, so its alpha channel is the coverage. Each figure tints it
the way the client does (src/FactionsUI/Palette.cs) and lays echelon marks out with the fractions
in src/FactionsUI/FleetIcons.cs, on a dark tile standing in for space. Re-run after changing the
art, the palette or those fractions.
"""

from pathlib import Path

from PIL import Image, ImageDraw

REPO = Path(__file__).resolve().parent.parent.parent
ART = REPO / "scripts" / "fleet-icons"
OUT = REPO / "scripts" / "public-export" / "overlay" / "docs" / "images" / "icons"

BACKGROUND = (14, 17, 24, 255)
TILE = 72          # figure height in pixels
MARKER = 36        # marker size within a tile: twice the map's 18 px, so it reads in a browser
SUPERSAMPLE = 4    # for the rings, which are drawn here rather than read from art

# src/FactionsUI/Palette.cs
OWN = (90, 160, 255)
NEUTRAL = (255, 255, 255)
ENEMY = (230, 60, 60)
FRIENDLY = (80, 210, 100)
UNKNOWN = (128, 128, 128)

# src/FactionsUI/Map/MapRenderer.cs
ATTACK_RING = (255, 107, 74)
DEFENCE_RING = (93, 173, 226)

# src/FactionsUI/FleetIcons.cs
MARK_FRACTION = 0.38
SPACING_FRACTION = 0.46
GAP_FRACTION = 0.20


def tile(width=TILE, height=TILE):
    return Image.new("RGBA", (width, height), BACKGROUND)


def stamp(canvas, name, centre, size, colour, alpha=1.0):
    """Draws one art file, tinted, centred at centre."""
    art = Image.open(ART / (name + ".png")).convert("RGBA").resize((size, size), Image.LANCZOS)
    coverage = art.getchannel("A").point(lambda a: int(a * alpha))
    ink = Image.new("RGBA", art.size, colour + (255,))
    canvas.paste(ink, (int(round(centre[0] - size / 2)), int(round(centre[1] - size / 2))), coverage)


def marks(canvas, glyph, count, centre, colour):
    """FleetIcons echelon layout: a row of marks above the marker, in the marker's colour."""
    size = int(round(MARKER * MARK_FRACTION))
    spacing = MARKER * SPACING_FRACTION
    first = centre[0] - spacing * (count - 1) * 0.5
    y = centre[1] - MARKER * (0.5 + GAP_FRACTION) - size * 0.5
    for i in range(count):
        stamp(canvas, glyph, (first + spacing * i, y), size, colour)


def ring(canvas, centre, radius, colour, width, alpha):
    big = Image.new("L", (canvas.width * SUPERSAMPLE, canvas.height * SUPERSAMPLE), 0)
    d = ImageDraw.Draw(big)
    cx, cy, r = centre[0] * SUPERSAMPLE, centre[1] * SUPERSAMPLE, radius * SUPERSAMPLE
    d.ellipse((cx - r, cy - r, cx + r, cy + r), outline=int(255 * alpha), width=width * SUPERSAMPLE)
    coverage = big.resize(canvas.size, Image.LANCZOS)
    canvas.paste(Image.new("RGBA", canvas.size, colour + (255,)), (0, 0), coverage)


def save(image, name):
    OUT.mkdir(parents=True, exist_ok=True)
    image.save(OUT / (name + ".png"), optimize=True)


def main():
    centre = (TILE / 2, TILE / 2)
    low = (TILE / 2, TILE * 0.60)   # room above for echelon marks

    for glyph in ("raid", "guard", "patrol", "trade", "haul", "mine", "generic"):
        image = tile()
        stamp(image, "fleet_" + glyph, centre, MARKER, NEUTRAL)
        save(image, "fleet-" + glyph)

    for name, colour in (("own", OWN), ("friendly", FRIENDLY), ("neutral", NEUTRAL),
                         ("enemy", ENEMY), ("unknown", UNKNOWN)):
        image = tile()
        stamp(image, "fleet_trade" if name != "unknown" else "fleet_generic", centre, MARKER, colour)
        save(image, "colour-" + name)

    for name, glyph, count in (("1", None, 0), ("2", "echelon_dot", 2), ("3", "echelon_dot", 3),
                               ("4-6", "echelon_bar", 1), ("7-11", "echelon_bar", 2),
                               ("12-17", "echelon_bar", 3), ("18", "echelon_cross", 1)):
        image = tile()
        stamp(image, "fleet_patrol", low, MARKER, NEUTRAL)
        if glyph:
            marks(image, glyph, count, low, NEUTRAL)
        save(image, "echelon-" + name)

    image = tile()
    stamp(image, "fleet_raid", centre, MARKER, ENEMY)
    ring(image, centre, MARKER * 0.85, ATTACK_RING, 2, 0.95)
    save(image, "ring-engaging")

    image = tile()
    stamp(image, "fleet_guard", centre, MARKER, OWN)
    ring(image, centre, MARKER * 0.85, DEFENCE_RING, 2, 0.75)
    save(image, "ring-holding")

    image = tile()
    stamp(image, "fleet_raid", low, MARKER, ENEMY)
    marks(image, "echelon_bar", 2, low, ENEMY)
    save(image, "example-enemy-raid")


# ---------------------------------------------------------------------------------------------
# Node markers. The ore and kind glyphs are stock Space Engineers textures (the client draws the
# game's own art: src/FactionsUI/NodeLabels.cs Texture() and ScannerComponent.ContactTexture()),
# so these figures need a Space Engineers install to read them from:
#
#     python3 scripts/fleet-icons/manual-figures.py --se-textures "<SE>/Content/Textures"
#
# Pillow decodes the BC7 .dds files directly. Without --se-textures only the fleet figures above
# are rendered. The game's textures are never committed here, only the rendered figures.
# Writes scripts/public-export/overlay/docs/images/nodes/*.png
# ---------------------------------------------------------------------------------------------

# src/FactionsUI/Map/MapRenderer.cs: GlyphOnShell, and the per-stage glyph scale and offset
GLYPH_ON_SHELL = (12, 12, 16)
STAGES = {  # name: (shell art, glyph scale, glyph offset above centre)
    "field": (None, 1.0, 0.0),
    "outpost": ("stage_outpost", 0.62, 0.14),
    "settlement": ("stage_settlement", 0.52, 0.0),
    "hub": ("stage_hub", 0.42, 0.0),
    "capital": ("stage_capital", 0.34, 0.0),
}

# src/FactionsUI/NodeLabels.cs Texture(): ore first, then capability, then station
MAP_GLYPHS = {
    "ore": "GUI/Icons/ore_rock.dds",
    "ice": "GUI/Icons/ore_H2O_ice.dds",
    "rare": "GUI/Icons/ore_Pt_platinum.dds",
    "shipyard": "HUD/marker_scenario.dds",
    "fuel": "GUI/Icons/HydrogenIcon.dds",
    "industry": "GUI/Icons/ingot/ingot_class.dds",
    "bare": "HUD/marker_neutral.dds",
}

# src/FactionsUI/ScannerComponent.cs ContactTexture(): the HUD draws nodes by kind
SCANNER_GLYPHS = {
    "station": "HUD/marker_scenario.dds",
    "outpost": "HUD/marker_neutral.dds",
    "ore": "GUI/Icons/filter_ore.dds",
    "rare": "GUI/Icons/ore_Pt_platinum.dds",
    "ice": "GUI/Icons/ore_H2O_ice.dds",
    "refinery": "GUI/Icons/filter_ingot.dds",
    "fuel": "GUI/Icons/filter_hydrogen.dds",
}


def se_stamp(canvas, textures, rel, centre, size, colour, alpha=1.0):
    """Draws an SE texture the way MyGuiManager.DrawSpriteBatch does: the texel colour multiplied
    by the tint, composited premultiplied (SE's GUI textures carry black transparent texels)."""
    art = Image.open(textures / rel).convert("RGBA").resize((size, size), Image.LANCZOS)
    x0 = int(round(centre[0] - size / 2))
    y0 = int(round(centre[1] - size / 2))
    src = art.load()
    dst = canvas.load()
    for y in range(size):
        for x in range(size):
            cx, cy = x0 + x, y0 + y
            if not (0 <= cx < canvas.width and 0 <= cy < canvas.height):
                continue
            r, g, b, a = src[x, y]
            a = a / 255.0 * alpha
            if a <= 0:
                continue
            br, bg, bb, ba = dst[cx, cy]
            ink = (r * colour[0] / 255.0 * alpha, g * colour[1] / 255.0 * alpha,
                   b * colour[2] / 255.0 * alpha)
            dst[cx, cy] = (int(min(255, br * (1 - a) + ink[0])),
                           int(min(255, bg * (1 - a) + ink[1])),
                           int(min(255, bb * (1 - a) + ink[2])), ba)


def dimmed(colour):
    """Palette.KnowledgeColour for a remembered, not currently detected, contact."""
    keep, grey = 0.45, 70
    return tuple(int(c * keep + grey * (1 - keep)) for c in colour), 190 / 255.0


def node(textures, glyph, stage, colour, identified=True, pips=0, alpha=1.0):
    """One map node marker: MapRenderer.NodeIconFor and its draw call."""
    centre = (TILE / 2, TILE * (0.60 if pips else 0.5))
    image = tile()
    shell, scale, offset = STAGES[stage]
    if shell is None:
        se_stamp(image, textures, MAP_GLYPHS[glyph], centre, MARKER, colour, alpha)
    else:
        stamp(image, shell if identified else shell + "_outline", centre, MARKER, colour, alpha)
        dark = identified and stage != "outpost"
        at = (centre[0], centre[1] - MARKER * offset)
        se_stamp(image, textures, MAP_GLYPHS[glyph], at, int(round(MARKER * scale)),
                 GLYPH_ON_SHELL if dark else colour, alpha)
    if pips:
        marks(image, "echelon_dot", pips, centre, colour)
    return image


def node_figures(textures):
    out = OUT.parent / "nodes"

    def put(image, name):
        out.mkdir(parents=True, exist_ok=True)
        image.save(out / (name + ".png"), optimize=True)

    for stage in STAGES:
        put(node(textures, "ore", stage, NEUTRAL), "stage-" + stage)
        put(node(textures, "ore", stage, OWN), "stage-" + stage + "-own")
        if stage != "field":
            put(node(textures, "ore", stage, UNKNOWN), "stage-" + stage + "-unclaimed")
            put(node(textures, "ore", stage, UNKNOWN, identified=False),
                "stage-" + stage + "-unidentified")

    for glyph in MAP_GLYPHS:
        put(node(textures, glyph, "field", NEUTRAL), "glyph-" + glyph)

    for name, colour in (("own", OWN), ("friendly", FRIENDLY), ("neutral", NEUTRAL),
                         ("enemy", ENEMY), ("unclaimed", UNKNOWN)):
        put(node(textures, "ore", "settlement", colour), "colour-" + name)
        put(node(textures, "ore", "field", colour), "field-" + name)

    for pips in (1, 2, 3):
        put(node(textures, "ore", "settlement", ENEMY, pips=pips), "defence-" + str(pips))

    colour, alpha = dimmed(ENEMY)
    put(node(textures, "ore", "settlement", colour, alpha=alpha), "remembered-enemy")

    # The plain contact blip for a node seen too far off to tell what it is.
    image = tile()
    stamp(image, "fleet_generic", (TILE / 2, TILE / 2), MARKER, UNKNOWN)
    put(image, "unclassed")

    for kind, rel in SCANNER_GLYPHS.items():
        for name, colour in (("neutral", NEUTRAL), ("unclaimed", UNKNOWN)):
            image = tile()
            se_stamp(image, textures, rel, (TILE / 2, TILE / 2), MARKER, colour)
            put(image, "hud-" + kind + ("" if name == "neutral" else "-unclaimed"))


if __name__ == "__main__":
    import argparse

    parser = argparse.ArgumentParser(description="Render the players' guide figures.")
    parser.add_argument("--se-textures", type=Path,
                        help="Space Engineers Content/Textures, for the node figures")
    args = parser.parse_args()
    main()
    if args.se_textures:
        node_figures(args.se_textures)
    else:
        print("node figures skipped: pass --se-textures <SpaceEngineers>/Content/Textures")
