#!/usr/bin/env python3
"""Turn a folder of rendered facings into a sprite sheet OpenRA can load.

Section 7 of `roster/MEGAPLAN-art-pipeline.md`, and the second of the two things
that stood between the render backbone and a bulk run. A rendered PNG is not a
loadable sprite: it has to be cropped, anchored into a uniform cell, reduced to an
indexed palette whose team-colour range the engine will remap, assembled into a
sheet, and given sequence yaml.

WHAT THE ENGINE ACTUALLY WANTS, read from the source rather than assumed:

  Sheet layout   One horizontal strip, frames left to right, all cells the same
                 size. `BakeSequenceCommand.cs:120-124` builds exactly this.
  Metadata       PNG text chunks `FrameSize` ("W,H") and `FrameAmount` ("N").
                 `PngSheetLoader.RegionsFromSlices` reads them to slice the strip.
  Team colour    `PngSheetLoader.cs:87-88` attaches an `EmbeddedSpritePalette`
                 ONLY when the PNG carries a palette. A truecolor sheet has no
                 palette, so it can never be player-coloured. Team colour is why
                 this tool writes 8-bit indexed PNG and not RGBA.
  Remap range    `mods/cameo/rules/palettes.yaml:360-362` sets
                 `PlayerColorPalette RemapIndex: 176..191`. Those sixteen indices
                 are the team-colour ramp, so nothing else may land on them.
  Remap maths    `PlayerColorRemap.GetRemappedColor` keeps each pixel's own
                 BRIGHTNESS and substitutes the player's hue and saturation. The
                 order of the RemapIndex list does not affect the result, so this
                 tool spreads the mask by luminance across 176-191 and does not
                 try to reproduce the interleaved Westwood ordering.

The HOUSECOLOR mask is a second render pass, not a colour guess. Generals models
carry named `HOUSECOLOR01..03` sub-objects, and
`blender_render_facings.py --only "(?i)housecolor"` renders them with every other
mesh as a holdout, so occlusion is preserved. Detecting team-colour pixels by hue
instead would mis-fire on any unit whose paint is near the mask colour.

Anchoring is bottom-centre, matching `--bake-sequence`'s default: horizontal
centre of the content box, bottom edge pinned. A unit's mount line is its
footprint on the ground, and it is the one thing that must not move between
facings.

Usage:
    py tools/finish-sprite-sheet.py --frames roster/art-probe/avleopard/render \\
        --image usa_crusadertank --sequence idle --out roster/art-probe/avleopard

    py tools/finish-sprite-sheet.py --frames <dir> --mask <dir> --image X \\
        --sequence idle --facings 32 --out <dir>

    py tools/finish-sprite-sheet.py --self-check
"""

from __future__ import annotations

import argparse
import os
import collections
import json
import pathlib
import re
import sys

try:
    import numpy as np
    from PIL import Image
except ImportError:                                       # pragma: no cover
    print("needs Pillow and numpy: py -m pip install pillow numpy", file=sys.stderr)
    raise

HERE = pathlib.Path(__file__).resolve().parent
PROJECT_ROOT = HERE.parent

# mods/cameo/rules/palettes.yaml:360-362. Sixteen indices, and no non-team pixel
# may be quantised onto any of them.
REMAP_FIRST, REMAP_LAST = 176, 191
REMAP_COUNT = REMAP_LAST - REMAP_FIRST + 1

# Index 0 is the transparent entry, by Westwood convention and by OpenRA's own
# shp handling. Colours are quantised into what is left below the remap range.
TRANSPARENT_INDEX = 0
COLOR_FIRST = 1
COLOR_LAST = REMAP_FIRST - 1                              # 175
COLOR_SLOTS = COLOR_LAST - COLOR_FIRST + 1                # 175
EXTRA_SLOTS = 0                                             # set by a palette that declares extra body colors at 192+

FRAME_RE = re.compile(r"(\d+)\.png$", re.I)


def load_frames(folder: pathlib.Path) -> list[Image.Image]:
    paths = sorted((p for p in folder.glob("*.png") if FRAME_RE.search(p.name)),
                   key=lambda p: int(FRAME_RE.search(p.name).group(1)))
    if not paths:
        raise SystemExit(f"no numbered PNG frames in {folder}")
    return [Image.open(p).convert("RGBA") for p in paths]


def content_box(frames: list[Image.Image]) -> tuple[int, int]:
    """Largest content width and height across every frame.

    Measured across the whole set, never per frame: a per-frame crop would give
    each facing its own cell size and the unit would jump as it turned.
    """
    width = height = 0
    for image in frames:
        box = image.getbbox()
        if box is None:
            continue
        width = max(width, box[2] - box[0])
        height = max(height, box[3] - box[1])
    if width == 0 or height == 0:
        raise SystemExit("every frame is empty; nothing was rendered")
    return width, height


def anchor(image: Image.Image, cell: tuple[int, int]) -> Image.Image:
    """Bottom-centre a frame's content in a cell of the given size."""
    out = Image.new("RGBA", cell, (0, 0, 0, 0))
    box = image.getbbox()
    if box is None:
        return out
    crop = image.crop(box)
    x = (cell[0] - crop.width) // 2
    y = cell[1] - crop.height
    out.paste(crop, (x, y))
    return out


def union_box(frames: list[Image.Image], threshold: int = 128,
              pad: int = 1) -> tuple[int, int, int, int]:
    """The one rectangle, in RENDER pixels, that contains every frame's content.

    THRESHOLDED, AND THAT IS NOT A DETAIL. `Image.getbbox()` counts any pixel
    with non-zero alpha, and several Generals models carry glow geometry:
    headlights, blinking lights, ECM emitters. Those render as a very faint
    haze spreading tens of pixels past the hull. On `china_ecmtank` the solid
    body is 39x35 px and the haze reaches the frame border on all four sides, so
    an unthresholded box was the whole 128 px frame. Since the scale factor is
    the target size divided by that box, the tank came out at 0.26 when it
    should have been about 0.69: a third of its correct size, from pixels a
    player cannot see.

    `threshold` is the same alpha the rest of this tool calls opaque, so the
    sprite has one definition of where it is. `pad` then gives back a ring of
    genuinely antialiased edge pixels, which sit below the threshold by nature
    and would otherwise be cropped into a hard edge.
    """
    lo_x = lo_y = 1 << 30
    hi_x = hi_y = -(1 << 30)
    for image in frames:
        alpha = np.asarray(image)[:, :, 3]
        solid = np.argwhere(alpha >= threshold)
        if not len(solid):
            continue
        lo_y, lo_x = min(lo_y, int(solid[:, 0].min())), min(lo_x, int(solid[:, 1].min()))
        hi_y, hi_x = max(hi_y, int(solid[:, 0].max()) + 1), max(hi_x, int(solid[:, 1].max()) + 1)
    if hi_x <= lo_x or hi_y <= lo_y:
        raise SystemExit(
            f"no pixel reaches alpha {threshold} in any frame; either nothing "
            f"was rendered or the model is entirely translucent")
    w, h = frames[0].size
    return (max(0, lo_x - pad), max(0, lo_y - pad),
            min(w, hi_x + pad), min(h, hi_y + pad))


def anchor_origin(image: Image.Image,
                  box: tuple[int, int, int, int]) -> Image.Image:
    """Crop to a FIXED rectangle, keeping each frame where the render put it.

    THIS IS THE DIFFERENCE BETWEEN A TURRET THAT TRACKS AND ONE THAT FLIES
    AROUND THE TANK. `anchor()` re-crops every frame to its own content box and
    bottom-centres it, which is survivable for a hull (measured on the Crusader:
    2.5 px of horizontal drift, 5 px vertical) and catastrophic for a turret,
    whose barrel swings the content box 37.5 px sideways and 22 px vertically as
    it rotates. Re-centring that puts the turret dome in a different place in
    every frame.

    Every facing is rendered from ONE camera about ONE pivot, so a fixed
    rectangle keeps all of them registered to each other and to any other pass of
    the same model. That is what lets a body sheet and a turret sheet composite,
    and it is exactly what Westwood's own SHP frames do: a shared canvas with
    each frame placed at its true position inside it.
    """
    return image.crop(box)


def load_shared_palette(path: str | None) -> np.ndarray | None:
    """Read the roster-wide palette, and REFUSE a malformed one.

    A silently wrong palette is the worst failure available here: it produces a
    sheet that loads, registers, passes every gate and draws as confetti, which
    is exactly the bug this whole change exists to fix. So the shape is checked
    rather than trusted.
    """
    if not path:
        return None
    data = json.loads(pathlib.Path(path).read_text(encoding="utf-8"))
    table = np.array(data["palette"], dtype=np.uint8)
    if table.shape != (256, 3):
        raise SystemExit(f"{path}: palette is {table.shape}, expected (256, 3)")
    for key, want in (("colorFirst", COLOR_FIRST), ("colorSlots", COLOR_SLOTS),
                      ("remapFirst", REMAP_FIRST), ("remapCount", REMAP_COUNT),
                      ("transparentIndex", TRANSPARENT_INDEX)):
        if data.get(key) != want:
            raise SystemExit(
                f"{path}: {key} is {data.get(key)}, this finisher expects {want}. "
                f"The palette was built against a different layout; rebuild it "
                f"with tools/build-generals-palette.py --apply.")
    # 2026-12-22: a palette may declare more body colors after the player ramp ("extraFirst": 192, "extraSlots": 64; entries 192-255 were unused).
    # Without the two keys nothing changes: the sheet is byte for byte what it was.
    first, slots = data.get("extraFirst"), data.get("extraSlots", 0)
    if slots and (first != REMAP_FIRST + REMAP_COUNT or first + slots > 256):
        raise SystemExit(f"{path}: extraFirst {first} / extraSlots {slots} must start right after the player ramp and end by 255")
    global EXTRA_SLOTS
    EXTRA_SLOTS = slots
    return table


def build_palette(pixels: np.ndarray, slots: int) -> np.ndarray:
    """Median-cut a set of RGB pixels down to `slots` colours, via Pillow."""
    if len(pixels) == 0:
        return np.zeros((0, 3), dtype=np.uint8)
    side = int(np.ceil(np.sqrt(len(pixels))))
    padded = np.zeros((side * side, 3), dtype=np.uint8)
    padded[:len(pixels)] = pixels
    strip = Image.fromarray(padded.reshape(side, side, 3), "RGB")
    quantised = strip.quantize(colors=min(slots, 256), method=Image.MEDIANCUT)
    table = np.array(quantised.getpalette()[:3 * slots], dtype=np.uint8)
    return table.reshape(-1, 3)


def nearest(colors: np.ndarray, table: np.ndarray) -> np.ndarray:
    """Index of the closest table entry for each colour, in chunks."""
    out = np.zeros(len(colors), dtype=np.int64)
    step = 4096
    tab = table.astype(np.int32)
    for start in range(0, len(colors), step):
        chunk = colors[start:start + step].astype(np.int32)
        d = ((chunk[:, None, :] - tab[None, :, :]) ** 2).sum(axis=2)
        out[start:start + step] = d.argmin(axis=1)
    return out


def lab(rgb: np.ndarray) -> np.ndarray:
    """CIE Lab of sRGB colours: distances in it are close to what an eye sees."""
    c = rgb.astype(np.float64) / 255.0
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    xyz = c @ np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]]).T / np.array([0.9505, 1.0, 1.089])
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16 / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], axis=-1)


HUE_LIMIT, HUE_CHROMA, PATCH_DE = 20.0, 20.0, 12.0
L_WEIGHT, WRONG_HUE = 1.6, 12.0
EXTRA_MARGIN = 2.0      # a surface leaves today's colors only when its pixels gain at least this much (Lab, lightness weighted) on average


def surface(px_lab: np.ndarray, where: np.ndarray) -> np.ndarray:
    """each body pixel's colour averaged with the neighbours of its own surface (Lab within PATCH_DE): what the patch looks like, not the single pixel."""
    h, w = where.shape
    grid = np.zeros((h, w, 3))
    grid[where] = px_lab
    total, count = np.zeros((h, w, 3)), np.zeros((h, w))
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            other, there = np.roll(grid, (dy, dx), (0, 1)), np.roll(where, (dy, dx), (0, 1))
            same = where & there & (((grid - other) ** 2).sum(axis=2) < PATCH_DE ** 2)
            total += other * same[..., None]
            count += same
    return (total / np.maximum(count, 1)[..., None])[where]


def match(colors: np.ndarray, shared: np.ndarray, where: np.ndarray) -> np.ndarray:
    """Today's choice (entries 1-175, nearest in RGB) stays unless the surface around the pixel is plainly better served with the extra colors. Where a surface switches,
    its HUE is decided by the patch (only colors within HUE_LIMIT of the patch's hue, when it is colored) and each pixel's LIGHT AND DARK by the pixel itself, chosen
    from all 175 + extra colors of that hue with lightness counted L_WEIGHT times, so the shading inside a patch stays."""
    out = nearest(colors, shared[COLOR_FIRST:COLOR_FIRST + COLOR_SLOTS]) + COLOR_FIRST
    if not EXTRA_SLOTS or not len(colors):
        return out
    slots = np.concatenate([np.arange(COLOR_FIRST, COLOR_FIRST + COLOR_SLOTS), np.arange(REMAP_FIRST + REMAP_COUNT, REMAP_FIRST + REMAP_COUNT + EXTRA_SLOTS)])
    table = lab(shared[slots])
    weight = np.array([L_WEIGHT, 1.0, 1.0])
    px = lab(colors)
    patch = surface(px, where)
    hue_table = np.degrees(np.arctan2(table[:, 2], table[:, 1]))
    chroma_table = np.hypot(table[:, 1], table[:, 2])
    picked = out.copy()
    gain = np.zeros(len(colors))
    for start in range(0, len(colors), 4096):
        mine, want = px[start:start + 4096], patch[start:start + 4096]
        d = np.sqrt((((mine[:, None, :] - table[None, :, :]) * weight) ** 2).sum(axis=2))
        off = np.abs((hue_table[None, :] - np.degrees(np.arctan2(want[:, 2], want[:, 1]))[:, None] + 180) % 360 - 180)
        colored = np.hypot(want[:, 1], want[:, 2])[:, None] > HUE_CHROMA
        wrong = colored & ((off > HUE_LIMIT) | (chroma_table[None, :] < HUE_CHROMA / 2))
        d = np.where(wrong, d + WRONG_HUE, d)
        best = d.argmin(axis=1)
        was = np.sqrt((((mine - lab(shared[out[start:start + 4096]])) * weight) ** 2).sum(axis=1))
        now = d[np.arange(len(best)), best]
        picked[start:start + 4096] = slots[best]
        gain[start:start + 4096] = was - np.minimum(now, was + WRONG_HUE)
    # one decision for the surface: the pixel and its neighbors of the same surface must gain on average
    grid = np.zeros((where.shape[0], where.shape[1], 1))
    grid[where, 0] = gain
    lg = np.zeros((where.shape[0], where.shape[1], 3))
    lg[where] = px
    total, count = np.zeros(where.shape), np.zeros(where.shape)
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            same = where & np.roll(where, (dy, dx), (0, 1)) & (((lg - np.roll(lg, (dy, dx), (0, 1))) ** 2).sum(axis=2) < PATCH_DE ** 2)
            total += np.roll(grid[..., 0], (dy, dx), (0, 1)) * same
            count += same
    switch = (total / np.maximum(count, 1))[where] > EXTRA_MARGIN
    return np.where(switch, picked, out)


def luminance(rgb: np.ndarray) -> np.ndarray:
    return (0.2126 * rgb[:, 0] + 0.7152 * rgb[:, 1] + 0.0722 * rgb[:, 2])


def resize_rgba(image: Image.Image, size: tuple[int, int]) -> Image.Image:
    """Downscale, premultiplying alpha so edges do not halo.

    Resampling straight RGBA averages the colour of fully transparent pixels
    into the visible edge. Blender writes black under transparency, so a plain
    resize draws a dark outline around every unit; premultiplying and dividing
    back out is the correct operation.
    """
    arr = np.asarray(image).astype(np.float32)
    alpha = arr[:, :, 3:4] / 255.0
    pre = np.concatenate([arr[:, :, :3] * alpha, arr[:, :, 3:4]], axis=2)
    small = np.asarray(
        Image.fromarray(pre.astype(np.uint8), "RGBA").resize(size, Image.LANCZOS)
    ).astype(np.float32)
    a = np.clip(small[:, :, 3:4], 0, 255)
    rgb = np.where(a > 0, small[:, :, :3] / np.maximum(a / 255.0, 1e-6), 0)
    out = np.concatenate([np.clip(rgb, 0, 255), a], axis=2).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def finish(frames: list[Image.Image], masks: list[Image.Image] | None,
           alpha_threshold: int, mode: str = "content",
           box: tuple[int, int, int, int] | None = None,
           scale: float = 1.0,
           shared: np.ndarray | None = None
           ) -> tuple[Image.Image, tuple[int, int], dict]:
    """`shared` is a 256x3 palette every Generals sheet is quantised into.

    WHY A SHARED PALETTE IS THE DEFAULT NOW. A per-sheet palette is inert in the
    engine. `PngSheetLoader.cs:87-88` attaches an `EmbeddedSpritePalette` only
    when the PNG carries one, but the only thing that can PUBLISH it is the
    `PaletteFromEmbeddedSpritePalette` trait, which names one palette per FILE.
    Per sheet that is 251 palette definitions against the 150
    `mods/cameo/rules/palettes.yaml` already declares, so the sheets have to
    agree on one table and every sequence has to name it with `Palette:`.

    Sharing costs nothing in the team range: the engine replaces indices
    176..191 with the player's own ramp and keeps only each pixel's bucket, so
    the RGB stored there is never drawn.
    """
    if mode == "origin":
        if box is None:
            box = union_box(frames)
        posed = [anchor_origin(f, box) for f in frames]
        posed_masks = [anchor_origin(m, box) for m in masks] if masks else None
        if scale != 1.0:
            w = max(1, int(round((box[2] - box[0]) * scale)))
            h = max(1, int(round((box[3] - box[1]) * scale)))
            posed = [resize_rgba(f, (w, h)) for f in posed]
            if posed_masks is not None:
                posed_masks = [resize_rgba(m, (w, h)) for m in posed_masks]
        cell = posed[0].size
    else:
        cell = content_box(frames)
        posed = [anchor(f, cell) for f in frames]
        posed_masks = [anchor(m, cell) for m in masks] if masks else None

    count = len(posed)
    sheet_w, sheet_h = cell[0] * count, cell[1]
    rgba = np.zeros((sheet_h, sheet_w, 4), dtype=np.uint8)
    team = np.zeros((sheet_h, sheet_w), dtype=bool)
    for i, image in enumerate(posed):
        rgba[:, i * cell[0]:(i + 1) * cell[0], :] = np.array(image)
        if posed_masks is not None:
            m = np.array(posed_masks[i])[:, :, 3] >= alpha_threshold
            team[:, i * cell[0]:(i + 1) * cell[0]] = m

    opaque = rgba[:, :, 3] >= alpha_threshold
    team &= opaque                     # a mask pixel the body does not draw is noise

    body = opaque & ~team
    body_rgb = rgba[:, :, :3][body]
    if os.environ.get("FINISH_TRUTH"):       # the finished picture before it is matched to a palette
        Image.fromarray(np.dstack([rgba[:, :, :3], np.where(opaque, 255, 0)]).astype(np.uint8), "RGBA").save(os.environ["FINISH_TRUTH"])
    team_rgb = rgba[:, :, :3][team]

    palette = np.zeros((256, 3), dtype=np.uint8)
    indexed = np.full((sheet_h, sheet_w), TRANSPARENT_INDEX, dtype=np.uint8)

    if shared is not None:
        # The table is fixed for the whole roster, so this sheet only chooses
        # which entries its pixels land on. The palette is copied out WHOLE
        # rather than rebuilt, so every sheet's index N means the same colour and
        # one `PaletteFromEmbeddedSpritePalette` can serve all of them.
        palette[:] = shared
        if len(body_rgb):
            indexed[body] = match(body_rgb, shared, body).astype(np.uint8)
    elif len(body_rgb):
        table = build_palette(body_rgb, COLOR_SLOTS)
        palette[COLOR_FIRST:COLOR_FIRST + len(table)] = table
        indexed[body] = nearest(body_rgb, table).astype(np.uint8) + COLOR_FIRST

    # The team-colour ramp is a brightness ramp, because the engine re-hues each
    # index while keeping its own value. Sixteen equal luminance buckets of the
    # masked pixels reproduce the shading the render already has.
    team_used = 0
    if len(team_rgb):
        lum = luminance(team_rgb)
        lo, hi = float(lum.min()), float(lum.max())
        if hi - lo < 1e-6:
            bucket = np.zeros(len(lum), dtype=np.int64)
        else:
            bucket = np.clip(
                ((lum - lo) / (hi - lo) * (REMAP_COUNT - 1)).round(), 0,
                REMAP_COUNT - 1).astype(np.int64)
        indexed[team] = (bucket + REMAP_FIRST).astype(np.uint8)
        for b in range(REMAP_COUNT):
            sel = bucket == b
            if sel.any():
                team_used += 1
            # UNDER A SHARED PALETTE THE RAMP IS NOT THIS SHEET'S TO WRITE.
            # Every sheet has to agree on all 256 entries or they cannot share
            # one published palette. Nothing is lost: the engine overwrites
            # 176..191 with the player's ramp and reads only the bucket, so
            # these values never reach the screen either way.
            if shared is not None:
                continue
            if sel.any():
                palette[REMAP_FIRST + b] = team_rgb[sel].mean(axis=0).astype(np.uint8)
            else:
                # Unused ramp entries still need a sane colour: interpolate so a
                # palette dump does not show black holes in the team range.
                t = b / max(REMAP_COUNT - 1, 1)
                palette[REMAP_FIRST + b] = (np.array([255, 255, 255]) * t).astype(np.uint8)

    out = Image.fromarray(indexed, "P")
    out.putpalette(palette.reshape(-1).tolist())
    out.info["transparency"] = TRANSPARENT_INDEX

    stats = {
        "frames": count,
        "cell": list(cell),
        "sheet": [sheet_w, sheet_h],
        "opaquePixels": int(opaque.sum()),
        "teamPixels": int(team.sum()),
        "teamRampUsed": team_used,
        "bodyColors": int(len(np.unique(body_rgb.reshape(-1, 3), axis=0))
                          if len(body_rgb) else 0),
    }
    return out, cell, stats


# Sheets whose picture is MEANT to reach the edge (a full-tile overlay, a beam): one "image sequence" or "image *" a line.
FILL_LIST = pathlib.Path(__file__).resolve().parent.parent / "roster" / "data" / "frame-fill-sheets.txt"


def cut_frames(frames, box=None) -> list[str]:
    """Frames whose picture is cut off: 2 or more solid pixels on the render canvas border (the canvas was too small for the pose), or 2 or more outside the
crop box. Looked at in the RENDERED frames: after the downscale a picture with the usual 1 px box pad touches its cell border without being cut."""
    out = []
    for i, image in enumerate(frames):
        a = np.asarray(image.convert("RGBA"))[:, :, 3] >= 128
        border = int(a[0, :].sum() + a[-1, :].sum() + a[1:-1, 0].sum() + a[1:-1, -1].sum())
        outside = 0
        if box is not None:
            x0, y0, x1, y1 = box
            inside = a[max(0, y0):max(0, y1), max(0, x0):max(0, x1)].sum()
            outside = int(a.sum() - inside)
        if border >= 2 or outside >= 2:
            out.append(f"{i} (canvas edge {border} px, outside the box {outside} px)")
    return out


def mask_shift(frames_dir, mask_dir):
    """How far (render px) the house-colour mask's camera record sits from the colour render's: 0 when either has none. A mask rendered about another turning
point paints the player colour beside its trim."""
    records = [pathlib.Path(d) / "render-meta.json" for d in (frames_dir, mask_dir)]
    if not all(r.is_file() for r in records):
        return 0.0
    a, b = (json.loads(r.read_text(encoding="utf-8")) for r in records)
    if "pivot" not in a or "pivot" not in b:
        return 0.0
    d = sum((a["pivot"][i] - b["pivot"][i]) ** 2 for i in range(3)) ** 0.5 * a.get("pxPerWorld", 1.0)
    return d + abs(a["originPx"][0] - b["originPx"][0]) + abs(a["originPx"][1] - b["originPx"][1])


def meant_to_fill(image: str, sequence: str) -> bool:
    if not FILL_LIST.is_file():
        return False
    for line in FILL_LIST.read_text(encoding="utf-8").splitlines():
        parts = line.split("#")[0].split()
        if len(parts) == 2 and parts[0] == image and parts[1] in (sequence, "*"):
            return True
    return False


def save_sheet(image: Image.Image, path: pathlib.Path, cell, count) -> None:
    """Write the indexed PNG with the FrameSize / FrameAmount text chunks that
    PngSheetLoader slices on."""
    from PIL import PngImagePlugin
    meta = PngImagePlugin.PngInfo()
    meta.add_text("FrameSize", f"{cell[0]},{cell[1]}")
    meta.add_text("FrameAmount", str(count))
    path.parent.mkdir(parents=True, exist_ok=True)
    image.save(path, "PNG", pnginfo=meta, transparency=TRANSPARENT_INDEX,
               optimize=False)


def remap_preview(sheet: Image.Image, color: tuple[int, int, int]) -> Image.Image:
    """Apply the player-colour remap the way the engine does, for a preview.

    Reimplements `PlayerColorRemap.GetRemappedColor`: for any pixel on an index in
    176-191, keep that pixel's own BRIGHTNESS and substitute the player's hue and
    saturation. Everything else passes through.

    This exists because a raw render is not what the player sees. The team-colour
    regions of a Generals unit are a large part of its silhouette, and unremapped
    they show the flat grey `Housecolor` texture, which reads as washed out and
    invites a lighting change that is not actually needed. Look at this before
    judging a unit's colour.
    """
    import colorsys
    palette = np.array(sheet.getpalette(), dtype=np.float64).reshape(-1, 3) / 255.0
    hue, sat, _ = colorsys.rgb_to_hsv(*[c / 255.0 for c in color])
    out = palette.copy()
    for i in range(REMAP_FIRST, REMAP_LAST + 1):
        value = float(palette[i].max())
        out[i] = colorsys.hsv_to_rgb(hue, sat, value)
    preview = Image.fromarray(np.array(sheet), "P")
    preview.putpalette((out * 255).astype(np.uint8).reshape(-1).tolist())
    preview.info["transparency"] = TRANSPARENT_INDEX
    return preview


def sequence_offset(box: tuple[int, int, int, int],
                    origin_px: tuple[float, float],
                    scale: float) -> tuple[float, float]:
    """The sequence `Offset:` that puts a fixed-box sheet back where it belongs.

    `SpriteRenderable.ScreenPosition` draws a frame CENTRED on the draw position
    and then displaces it by `Sprite.Offset`, in pixels, positive Y downward
    (`SpriteRenderer.DrawSprite`: `location + scale * s.Offset`, with location
    already backed off by half the sprite size). So a cell whose centre is not
    the actor's origin needs an offset equal to the gap between the two.

    The origin is the turntable pivot, which is the model's ground centre and
    the point OpenRA draws the actor at. It is the same pixel in every frame and
    in every pass of the same model, which is what makes a body sheet and a
    turret sheet line up without hand tuning.
    """
    x0, y0, x1, y1 = box
    origin_in_cell = (origin_px[0] - x0, origin_px[1] - y0)
    centre = ((x1 - x0) / 2.0, (y1 - y0) / 2.0)
    return ((centre[0] - origin_in_cell[0]) * scale,
            (centre[1] - origin_in_cell[1]) * scale)


def sequence_yaml(image: str, sequence: str, filename: str, count: int,
                  facings: int | None,
                  offset: tuple[float, float] | None = None,
                  scale_field: float = 1.0, classic: bool = True) -> str:
    """Emit the sequence node.

    LENGTH IS FRAMES PER FACING, NOT TOTAL FRAMES. The engine consumes
    Length * Facings frames, so a 32-frame turntable written as
    `Length: 32, Facings: 32` asks for 1024 and the boot fails out of
    `SpriteCache.LoadReservations` with "does not contain frames: 32..1023".
    A static unit at 32 facings is Length 1, and Cameo's own sequences omit
    Length entirely because 1 is the default.
    """
    if facings:
        if count % facings:
            raise SystemExit(
                f"{count} frames do not divide into {facings} facings; the engine "
                f"consumes Length * Facings frames and needs a whole number")
        length = count // facings
    else:
        length = count

    lines = [f"{image}:", f"\t{sequence}:", f"\t\tFilename: {filename}"]
    if length != 1:
        lines.append(f"\t\tLength: {length}")
    if facings:
        lines.append(f"\t\tFacings: {facings}")
        if facings == 32:
            # rule 1 (2026-11-27): the flag follows the render's facing mode (render-meta `classic`); a linear sheet drawn with the classic table is
            # up to 18 facing units off. install-yaw-pilot.py sets the live flag and refuses a mismatch.
            lines.append(f"\t\tUseClassicFacings: {'True' if classic else 'False'}")
    if offset is not None:
        # Round to whole pixels and normalise -0 away: the engine parses this as
        # an int2 and a literal "-0" is noise in a diff, not a value.
        ox, oy = int(round(offset[0])) or 0, int(round(offset[1])) or 0
        if ox or oy:
            lines.append(f"\t\tOffset: {ox},{oy}")
    lines.append(f"\t\tScale: {scale_field:g}")
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--frames", help="folder of rendered facing PNGs")
    ap.add_argument("--mask", help="folder of HOUSECOLOR mask PNGs, same count")
    ap.add_argument("--image", help="OpenRA image name for the sequence yaml")
    ap.add_argument("--sequence", default="idle")
    ap.add_argument("--facings", type=int, default=None)
    ap.add_argument("--out", help="output folder")
    ap.add_argument("--alpha-threshold", type=int, default=128)
    ap.add_argument("--preview-color", default="3C64C8",
                    help="hex player colour for the in-game remap preview, or "
                         "'none' to skip it. Default is a mid blue, matching the "
                         "USA player colour in the player's reference screenshots.")
    ap.add_argument("--anchor", choices=("content", "origin"), default="content",
                    help="content: bottom-centre each frame's own content box, "
                         "the original behaviour and what the live infantry were "
                         "built with. origin: crop every frame to ONE fixed "
                         "rectangle so the frames stay registered to each other "
                         "and to other passes of the same model. A turret pass "
                         "REQUIRES origin.")
    ap.add_argument("--box", default=None,
                    help="x0,y0,x1,y1 crop rectangle in render pixels, for "
                         "--anchor origin. Give the body pass's box to a turret "
                         "pass so the two share one canvas, the way a Westwood "
                         "SHP body and turret share theirs.")
    ap.add_argument("--scale", type=float, default=1.0,
                    help="downscale factor applied after cropping. This is a "
                         "REAL resample, not the engine's `Scale:` field, so the "
                         "result stays sharp. tools/compare-sprite-scale.py "
                         "measures the factor that matches the art being replaced.")
    ap.add_argument("--own-palette", action="store_true", help="write the sheet in its own palette on purpose (never drawn through the Generals palette); without it --palette is required")
    ap.add_argument("--palette", default=None,
                    help="a shared 256-entry palette from "
                         "tools/build-generals-palette.py. Every Generals sheet "
                         "must be quantised into the SAME table: an embedded "
                         "per-sheet palette is inert in the engine, because only "
                         "the PaletteFromEmbeddedSpritePalette trait can publish "
                         "one and it names a single file. Omit it only to "
                         "reproduce the old per-sheet behaviour.")
    ap.add_argument("--meta", default=None,
                    help="render-meta.json from the render pass. Defaults to one "
                         "inside --frames. Carries the pixel the sheet is "
                         "anchored on, so this tool never re-derives the "
                         "projection from pitch and ortho scale.")
    ap.add_argument("--allow-mask-shift", action="store_true", help="use a mask whose camera record differs from the frames' (only to rebuild an old sheet for a comparison)")
    ap.add_argument("--allow-edge", action="store_true",
                    help="write the sheet even though a picture is cut off (only to rebuild an old sheet for a comparison)")
    ap.add_argument("--json", help="write the stats to this path")
    ap.add_argument("--self-check", action="store_true")
    args = ap.parse_args()

    if args.self_check:
        return self_check()

    for required in ("frames", "image", "out"):
        if not getattr(args, required):
            ap.error(f"--{required} is required unless --self-check is given")

    frames = load_frames(pathlib.Path(args.frames))
    masks = None
    if args.mask:
        masks = load_frames(pathlib.Path(args.mask))
        if len(masks) != len(frames):
            raise SystemExit(
                f"mask has {len(masks)} frames but the render has {len(frames)}")

    box = None
    if args.box:
        parts = [int(v) for v in args.box.split(",")]
        if len(parts) != 4:
            raise SystemExit("--box wants x0,y0,x1,y1")
        box = tuple(parts)
    if args.anchor == "origin" and box is None:
        box = union_box(frames)
        if masks:
            # The mask is a subset of the body, so it cannot widen the box, but a
            # union across both is free insurance against a mask pass that
            # rendered a mesh the body pass hid.
            mb = union_box(masks)
            box = (min(box[0], mb[0]), min(box[1], mb[1]),
                   max(box[2], mb[2]), max(box[3], mb[3]))

    if args.mask and not args.allow_mask_shift and mask_shift(args.frames, args.mask) > 2.0:
        raise SystemExit(f"refusing {args.image} {args.sequence}: the house-colour mask was rendered about another point than the frames ({mask_shift(args.frames, args.mask):.1f} render px off). "
                         "Render the mask with --frame-from the frames' render-meta.json AND --borrow-pivot.")
    cut = cut_frames(frames, box if args.anchor == "origin" else None)
    if cut and not args.allow_edge and not meant_to_fill(args.image, args.sequence):
        raise SystemExit(f"refusing {args.image} {args.sequence}: {len(cut)} frame(s) are cut off: {'; '.join(cut[:4])}. Render on a larger canvas "
                         f"(--canvas-pad) or give a larger --box. A sheet meant to reach its edge goes in {FILL_LIST.name}; --allow-edge only rebuilds an old sheet.")
    # every Generals sheet is written in the SHARED palette; a sheet in its own palette draws in the wrong colours in the engine. Refuse unless the
    # caller says on purpose that the palette is its own.
    if not args.palette and not args.own_palette:
        raise SystemExit("refusing to write without --palette roster/generals-palette.json (the engine ignores a sheet's own palette; "
                         "pass --own-palette only for a sheet that is never drawn through the Generals palette)")
    shared = load_shared_palette(args.palette)
    sheet, cell, stats = finish(frames, masks, args.alpha_threshold,
                                args.anchor, box, args.scale, shared)
    out_dir = pathlib.Path(args.out)
    filename = f"{args.image}.png"
    save_sheet(sheet, out_dir / filename, cell, len(frames))

    offset = None
    meta = None
    if args.anchor == "origin":
        meta_path = pathlib.Path(args.meta) if args.meta else \
            pathlib.Path(args.frames) / "render-meta.json"
        if not meta_path.is_file():
            raise SystemExit(
                f"--anchor origin needs {meta_path.name} beside the frames; "
                f"re-render with the current blender_render_facings.py, which "
                f"writes it. The anchor pixel must come from the renderer, not "
                f"be recomputed here from pitch and ortho scale.")
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        offset = sequence_offset(box, tuple(meta["originPx"]), args.scale)

    if args.preview_color and args.preview_color.lower() != "none":
        rgb = tuple(int(args.preview_color[i:i + 2], 16) for i in (0, 2, 4))
        remap_preview(sheet, rgb).convert("RGBA").save(
            out_dir / f"{args.image}.preview.png")

    own_meta = pathlib.Path(args.frames) / "render-meta.json"   # the frames' own render mode (a turret pass may anchor on another meta)
    classic = json.loads(own_meta.read_text(encoding="utf-8")).get("classic", True) if own_meta.is_file() else True
    yaml = sequence_yaml(args.image, args.sequence, filename, len(frames),
                         args.facings, offset, classic=classic is not False)
    (out_dir / f"{args.image}.sequence.yaml").write_text(yaml, encoding="utf-8")

    # The box and the offset are what a companion pass needs to line up with this
    # one, so they are written down rather than recomputed. A turret pass reads
    # the body's box out of this file and crops to the same rectangle.
    if args.anchor == "origin":
        (out_dir / f"{args.image}.finish.json").write_text(json.dumps({
            "image": args.image, "sequence": args.sequence,
            "anchor": args.anchor, "box": list(box), "scale": args.scale,
            "cell": list(cell), "frames": len(frames),
            "offset": [round(offset[0], 2), round(offset[1], 2)],
            "originPx": meta["originPx"], "renderSize": meta["size"],
        }, indent=1), encoding="utf-8")

    print(f"frames        {stats['frames']}")
    print(f"cell          {cell[0]}x{cell[1]}")
    if args.anchor == "origin":
        print(f"anchor        origin, box {box[0]},{box[1]},{box[2]},{box[3]} "
              f"scale {args.scale:g}")
        print(f"offset        {offset[0]:.1f},{offset[1]:.1f} px "
              f"(sequence Offset field)")
    print(f"sheet         {stats['sheet'][0]}x{stats['sheet'][1]}")
    print(f"body colours  {stats['bodyColors']} distinct -> "
          f"{COLOR_SLOTS} palette slots ({COLOR_FIRST}-{COLOR_LAST})")
    if masks is None:
        print("team colour   NO MASK GIVEN. The sheet has no player-colour range, "
              "so this unit will not take the player's colour in game.")
    else:
        print(f"team colour   {stats['teamPixels']} px over "
              f"{stats['teamRampUsed']} of {REMAP_COUNT} ramp entries "
              f"({REMAP_FIRST}-{REMAP_LAST})")
    print(f"\nwrote {out_dir / filename}")
    print(f"wrote {out_dir / (args.image + '.sequence.yaml')}")
    if args.preview_color and args.preview_color.lower() != "none":
        print(f"wrote {out_dir / (args.image + '.preview.png')}  "
              f"(team colour applied, this is what the player sees)")

    if args.json:
        path = PROJECT_ROOT / args.json
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(stats, indent=1), encoding="utf-8")
        print(f"wrote {path}")
    return 0


def self_check() -> int:
    """Round-trip a synthetic 4-frame unit through the whole stage."""
    failures = 0
    print("self-check:")

    frames, masks = [], []
    for i in range(4):
        f = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
        m = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
        for y in range(20 + i, 50):
            for x in range(16, 48 - i):
                f.putpixel((x, y), (90 + y, 70, 60, 255))
        for y in range(24, 30):                     # a team-colour stripe
            for x in range(20, 40):
                f.putpixel((x, y), (40, 160, 40, 255))
                m.putpixel((x, y), (255, 255, 255, 255))
        frames.append(f)
        masks.append(m)

    sheet, cell, stats = finish(frames, masks, 128)
    checks = [
        ("sheet is indexed", sheet.mode == "P"),
        ("one strip of equal cells",
         sheet.size == (cell[0] * 4, cell[1])),
        ("team pixels landed in the remap range", stats["teamPixels"] > 0),
        ("team ramp used", stats["teamRampUsed"] > 0),
    ]
    data = np.array(sheet)
    body_on_remap = ((data >= REMAP_FIRST) & (data <= REMAP_LAST)).sum()
    checks.append(("only masked pixels use 176-191",
                   body_on_remap == stats["teamPixels"]))
    checks.append(("index 0 is transparent everywhere else",
                   int((data == 0).sum()) > 0))

    import tempfile
    with tempfile.TemporaryDirectory() as tmp:
        path = pathlib.Path(tmp) / "t.png"
        save_sheet(sheet, path, cell, 4)
        back = Image.open(path)
        checks.append(("FrameSize survives the write",
                       back.text.get("FrameSize") == f"{cell[0]},{cell[1]}"))
        checks.append(("FrameAmount survives the write",
                       back.text.get("FrameAmount") == "4"))
        checks.append(("reloads as indexed", back.mode == "P"))
        checks.append(("palette is embedded", back.getpalette() is not None))

    # No mask means no team colour, and the tool must not invent one.
    _, _, plain = finish(frames, None, 128)
    checks.append(("no mask means no remap pixels", plain["teamPixels"] == 0))

    # Length is frames PER FACING. Getting this wrong failed the boot gate with
    # "does not contain frames: 32..1023", which is how it was found.
    turntable = sequence_yaml("img", "idle", "img.png", 32, 32)
    checks.append(("32 frames at 32 facings emits no Length",
                   "Length:" not in turntable))
    checks.append(("32 facings sets UseClassicFacings",
                   "UseClassicFacings: True" in turntable))
    linear = sequence_yaml("img", "idle", "img.png", 32, 32, classic=False)
    checks.append(("a linear 32-facing sheet sets UseClassicFacings False",
                   "UseClassicFacings: False" in linear))
    animated = sequence_yaml("img", "run", "img.png", 64, 8)
    checks.append(("64 frames at 8 facings is Length 8", "Length: 8" in animated))
    checks.append(("8 facings does not set UseClassicFacings",
                   "UseClassicFacings" not in animated))

    # ---- ORIGIN ANCHORING ------------------------------------------------- #
    # These lock down the property the turret split depends on: two passes of one
    # model, cropped to one box, stay registered to each other.

    # A pair of frames whose content is in DIFFERENT places. Content anchoring
    # re-centres them onto each other; origin anchoring must not.
    a = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    b = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    for y in range(10, 20):
        for x in range(10, 20):
            a.putpixel((x, y), (200, 30, 30, 255))
    for y in range(40, 50):
        for x in range(44, 54):
            b.putpixel((x, y), (200, 30, 30, 255))

    # pad=0 to assert the raw span; the 1 px default is the antialias ring.
    shared = union_box([a, b], pad=0)
    checks.append(("union box spans both frames", shared == (10, 10, 54, 50)))
    checks.append(("the default 1 px pad widens it by one on each side",
                   union_box([a, b]) == (9, 9, 55, 51)))

    # THE HAZE CASE. A frame with a solid body and a wide veil of near-zero alpha
    # must measure the body, not the veil. `china_ecmtank` measured 128x91 this
    # way against 39x35 of actual tank, and came out a third of its right size.
    hazy = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    for y in range(0, 64):
        for x in range(0, 64):
            hazy.putpixel((x, y), (80, 80, 80, 6))       # invisible veil
    for y in range(28, 36):
        for x in range(28, 36):
            hazy.putpixel((x, y), (200, 200, 200, 255))  # the actual body
    checks.append(("a faint veil does not define the content box",
                   union_box([hazy], pad=0) == (28, 28, 36, 36)))
    checks.append(("an unthresholded read would have taken the whole frame",
                   hazy.getbbox() == (0, 0, 64, 64)))

    oa, ob = anchor_origin(a, shared), anchor_origin(b, shared)
    checks.append(("origin anchoring keeps the two apart",
                   np.asarray(oa)[:, :, 3].argmax() != np.asarray(ob)[:, :, 3].argmax()))
    ca, cb = anchor(a, content_box([a, b])), anchor(b, content_box([a, b]))
    checks.append(("content anchoring collapses them onto each other, "
                   "which is why a turret needs origin",
                   np.array_equal(np.asarray(ca)[:, :, 3], np.asarray(cb)[:, :, 3])))

    # A box centred exactly on the origin needs no offset at all.
    checks.append(("box centred on the origin gives offset 0",
                   sequence_offset((10, 20, 30, 40), (20.0, 30.0), 1.0) == (0.0, 0.0)))
    # Two passes sharing one box and one origin must agree, or the turret is
    # drawn somewhere the hull is not.
    body_off = sequence_offset((11, 26, 116, 96), (64.0, 74.3), 0.5556)
    turret_off = sequence_offset((11, 26, 116, 96), (64.0, 74.3), 0.5556)
    checks.append(("body and turret share an offset when they share a box",
                   body_off == turret_off))
    # Scaling the sheet scales the offset with it.
    half = sequence_offset((0, 0, 40, 40), (10.0, 10.0), 0.5)
    full = sequence_offset((0, 0, 40, 40), (10.0, 10.0), 1.0)
    checks.append(("offset scales with the sheet",
                   abs(half[0] - full[0] / 2) < 1e-9
                   and abs(half[1] - full[1] / 2) < 1e-9))

    # Downscaling must not drag transparent black into the edges.
    solid = Image.new("RGBA", (32, 32), (0, 0, 0, 0))
    for y in range(8, 24):
        for x in range(8, 24):
            solid.putpixel((x, y), (255, 255, 255, 255))
    small = np.asarray(resize_rgba(solid, (16, 16))).astype(int)
    lit = small[:, :, 3] > 200
    checks.append(("downscale keeps opaque pixels white, not haloed grey",
                   bool(lit.any()) and small[:, :, :3][lit].min() > 200))

    for label, ok in checks:
        print(f"  {'ok  ' if ok else 'FAIL'} {label}")
        failures += 0 if ok else 1
    print(f"  {failures} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
