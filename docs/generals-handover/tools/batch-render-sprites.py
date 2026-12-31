#!/usr/bin/env python3
r"""Render and finish every mapped Generals unit, from the work list.

Drives the whole pipeline over `roster/actor-model-map.json`: extract, render the
facings, render the HOUSECOLOR mask, finish to an indexed sheet, emit sequence
yaml. One entry per IMAGE, because many actors share one.

RESUMABLE AND PER-UNIT FAULT TOLERANT. Each image is independent: a model the
importer chokes on is recorded and skipped, and the batch continues. Re-running
skips anything already finished unless `--force` is given, so an interrupted run
costs only the unit it was on. This matters because a full pass is hours of Cycles
CPU rendering.

WHAT IT DELIBERATELY DOES NOT DO:

  Infantry   render posed, not in bind pose. A `_SKN` model imports as a T-pose
             with the rifle floating on an unposed BONE-GUN, so the driver pulls
             the animation clips and applies the resting stance (`_STA`, then
             `_STB`, `_IDA`). A skinned model with no usable clip is reported
             `no-stand-clip` and skipped rather than rendered wrong. THE "ONE POSE
             ONLY" LIMIT IS GONE as of 2026-09-06: all 40 infantry ship `stand`,
             `run`, `shoot`, `die1`/`die2`, idle variants and damaged states.
             Verified by parsing each faction's `sequences_rendered.yaml`.
  Turrets.   DONE as of 2026-09-06, and this note used to say otherwise. Cameo
             draws a turret as its OWN sequence, so a body sheet with the turret
             baked in draws two turrets. The pipeline now renders a body pass
             (`--hide-bone`) and a turret pass (`--only-bone`) and all 44 turreted
             vehicles and aircraft ship with both, LIVE, not inert. Verified by
             listing `bits/generals/*-turret.png` against the turreted set.
  Buildings. P6 (scale) is settled and implemented as of 2026-09-05, so structures
             now install. Three things changed and all three only matter to
             structures: the render yaw is per building from retail's
             `PlacementViewAngle` instead of a flat 90; `^box\d*$` is dropped from
             `--hide`, because it was written for a unit's collision helper and was
             deleting building WALLS; and both the canvas and the finish factor come
             from `Building: Dimensions` at 48px a cell, so a building fills the
             ground it owns instead of matching the legacy SHP it replaces.
             Anything rendered before that date is stale and needs `--force`.

Usage:
    py tools/batch-render-sprites.py --category vehicle --check
    py tools/batch-render-sprites.py --category vehicle,aircraft,structure --run
    py tools/batch-render-sprites.py --run --limit 5
    py tools/batch-render-sprites.py --self-check
"""

from __future__ import annotations

import sys as _rbh_sys; _rbh_sys.path.insert(0, str(__import__("pathlib").Path(__file__).resolve().parent)); import run_blender_hidden as _rbh; _rbh.install_guard()  # RBH-GUARD: blender.exe starts only hidden
import argparse
import json
import math
import os
import pathlib
import re
import subprocess
import sys
import time

HERE = pathlib.Path(__file__).resolve().parent
PROJECT_ROOT = HERE.parent
ARCHIVE_ROOT = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Cameo-mod (archive)")
ARCHIVE_TOOLS = ARCHIVE_ROOT / "tools"
BLENDER = pathlib.Path(__import__("os").environ.get("BLENDER_EXE", "<set this: BLENDER_EXE>"))
# GENERALS_ACTOR_MAP: a staged work list in the same form (the hull husks), without touching the generated map.
MAP_JSON = pathlib.Path(os.environ["GENERALS_ACTOR_MAP"]) if os.environ.get("GENERALS_ACTOR_MAP") \
    else PROJECT_ROOT / "roster" / "actor-model-map.json"
# GENERALS_RENDER_OUT redirects every render output (sheets, _models, batch-log.json) to a
# fresh folder, so a re-render never has to touch the sprites already in place. Unset, the
# output stays where it always was.
OUT_ROOT = pathlib.Path(os.environ["GENERALS_RENDER_OUT"]) if os.environ.get("GENERALS_RENDER_OUT") \
    else PROJECT_ROOT / "roster" / "sprites"
LOG = OUT_ROOT / "batch-log.json"

READY = ("CURATED", "EXACT", "STRONG")
OBJECTS_JSON = PROJECT_ROOT / "roster" / "generals-objects.json"
OVERRIDES_JSON = PROJECT_ROOT / "roster" / "actor-model-overrides.json"

# READ OUT OF THE RENDERER, not copied. This was a hand-kept duplicate of
# `blender_render_facings.py`'s `--hide` default, and the two silently diverged:
# `^box\d*$` was added there to kill the Hacker's BOX01 collision helper, the batch
# kept passing its own stale copy, and the re-render came out unchanged. One
# definition, parsed at run time, so they cannot drift again.
def _renderer_hide_default() -> str:
    src = (HERE / "blender_render_facings.py").read_text(encoding="utf-8")
    m = re.search(r'"--hide"[\s\S]*?default=([\s\S]*?)help=', src)
    if not m:
        raise SystemExit(
            "could not read the --hide default out of blender_render_facings.py; "
            "the two must not be maintained separately")
    return "".join(re.findall(r'r"(.*?)"', m.group(1), re.S))


BASE_HIDE = _renderer_hide_default()
# Facings the engine will accept for a turntable. 32 is the only count allowed to
# use the classic non-uniform table (ClassicSpriteSequence.cs:39).
# EVERY render used to pass `--yaw-offset 90`, which is right for anything that
# turns: a vehicle's facing 0 has to line up with OpenRA's, and 90 is what does it.
# A STRUCTURE does not turn, so its single frame IS its orientation, and retail
# gives each building its own placement yaw. `AmericaPowerPlant` is -45 and
# `AmericaWarFactory` is -135, a quarter turn apart, inside one faction. Rendering
# both at a flat 90 puts 42 of our 127 retail-backed buildings a quarter turn wrong.
#
# The yaml already knows this. Footprints were authored per building, and on the
# `-135` group the cell dimensions are TRANSPOSED against retail's local-frame
# extents: 10 of 10 decidable cases agree that way and 0 of 10 agree without the
# transpose. So the build areas are already turned correctly and it is the sprite
# that would have arrived square to them.
#
# `BASE_YAW` stays 90 because that is what the existing framing was tuned against,
# and the tuning was done on the -45 majority (85 of 127). So -45 must keep
# resolving to exactly 90 and only the others move; hence the offset is expressed
# as a delta from `DEFAULT_PLACEMENT_ANGLE` rather than as an absolute.
BASE_YAW = 90.0
DEFAULT_PLACEMENT_ANGLE = -45.0

# STRUCTURES ONLY. Do not fold this back into BASE_YAW: that one aligns a UNIT's facing 0 with OpenRA's convention, and moving it rotates every
# vehicle's whole facing table. Derived, not chosen. Retail Zero Hour's `GameData.ini` states CameraPitch = 37.5 CameraYaw = 0.0 so the retail camera
# has NO yaw of its own, and a building therefore appears on screen rotated by its own `PlacementViewAngle` and nothing else. For our render yaw to
# equal that angle, solve `STRUCTURE_BASE_YAW + (angle - DEFAULT_PLACEMENT_ANGLE) = angle`, which gives -45 and satisfies both groups at once:
# PlacementViewAngle -45 -> yaw 315 (was 90, flat-on) PlacementViewAngle -135 -> yaw 225 (was 0, flat-on) Both diagonal, and the quarter turn between
# the two groups is preserved. ⚠ The ORIGINAL Cameo `.shp` art is axis-aligned and matches the OLD 90/0 mapping. It is NOT the reference: Cameo's
# Generals art is a 2D fan recreation and was never faithful to the retail camera. Decode the old art with `tools/shp-to-png.py` if you want to see
# this for yourself; comparisons are in `roster/_building-yaw-derived.png` and `roster/_original-art-two-groups.png`.
STRUCTURE_BASE_YAW = -45.0

DEFAULT_FACINGS = {"vehicle": 32, "aircraft": 32, "structure": 1,
                   "infantry": 8, "naval": 32}
# A structure does not rotate, so one frame is the whole sprite.
SIZE = {"vehicle": 128, "aircraft": 128, "structure": 192, "infantry": 96,
        "naval": 128}

# BUILDINGS ARE SIZED FROM THEIR OWN BUILD AREA, NOT FROM A FIXED CANVAS. `SIZE["structure"] = 192` fitted every model to one canvas, so `orthoScale`
# came out per model: the War Factory rendered at 140 and the Power Plant at 71 and both landed at ~170px, though the factory is 2.4x the plant in
# world units. Measured over the 127 retail-backed buildings, the source spans 18.7x in real size and the shipped art spans 6.9x, and not one building
# covered its own footprint (15% to 58%, median 39%). That is playtest finding P6, "all building scales are undersized by 2 to 4 times".  So the
# canvas is derived per building from `Building: Dimensions` at `TileSize: 48,48`, and a building that owns 4 cells of ground renders 4 cells wide.
# The 1.15 is `--ortho-pad`, the renderer's own margin: a model fitted to an N px canvas lands at about N/1.15 px of visible pixels, measured at
# 170/192 = 0.885 on the War Factory. Dividing it back out makes the VISIBLE sprite hit the footprint rather than the canvas.
CELL_PX = 48
ORTHO_PAD = 1.15
# GENERALS_STRUCTURE_RES names a JSON file {image: multiplier}. A building listed there is rendered at `multiplier` times the usual pixel size (canvas
# and finish target both), so a building drawn at sequence Scale 1.5625 can be re-rendered crisp at Scale 1.0 with the same drawn size (multiplier
# 1.5625), or resized by choosing another multiplier. Unset or an unlisted image: multiplier 1.0, nothing changes. Added 2026-11-12 for  and "command
# center needs a res increase for its scale".
def structure_target_width(dims: tuple[int, int]) -> float:
    """Drawn width a building should have, in px, from its footprint (W, H) cells.

    THE RULE (2026-11-12, found while answering ): the art is an isometric view, so a W x H cell footprint at a 45 degree yaw projects to a diamond (W
    + H) * CELL_PX / sqrt(2) px wide. The old rule fitted the sprite to W * CELL_PX and ignored H, which is right only when H is about 0.41 W.
    Measured on the installed sheets after the 1.25 x 1.25 enlargement, drawn / reference came out 0.88 for 2x3, 1.10 for 3x3, 1.26 for 4x3, 1.31 for
    3x2 and 1.46 for 4x2. See ENGINEERING-NOTES.md, "BUILDINGS ARE FITTED TO W + H", and `self_check` below."""
    w, h = dims
    return (w + h) * CELL_PX / math.sqrt(2)


STRUCTURE_RES_FILE = os.environ.get("GENERALS_STRUCTURE_RES")
_STRUCTURE_RES: dict | None = None


def structure_res(image: str | None) -> float:
    global _STRUCTURE_RES
    if _STRUCTURE_RES is None:
        _STRUCTURE_RES = {}
        if STRUCTURE_RES_FILE and os.path.isfile(STRUCTURE_RES_FILE):
            _STRUCTURE_RES = json.loads(open(STRUCTURE_RES_FILE, encoding="utf-8").read())
    try:
        return float(_STRUCTURE_RES.get(image or "", 1.0))
    except (TypeError, ValueError):
        return 1.0

# 48px a cell / 26.0 retail world units a cell. Both measured: the 48 from every
# tileset's `TileSize`, the 26.0 as the median over the buildings whose footprints
# agree with retail. See `tools/audit-building-orientation.py`.
PX_PER_WORLD_UNIT = 48.0 / 26.0
UNIT_WORLD_SCALE = os.environ.get("GENERALS_UNIT_WORLD_SCALE") == "1"
# GENERALS_UNIT_MODEL_PX=<px> draws every non-structure unit at that many screen px per stock MODEL unit, the stock rule (no faction Object INI has a
# Scale line, so stock draws every model at scale 1). The render records px per model unit (render-meta.json pxPerWorld), so the finish factor is
# exactly MODEL_PX / pxPerWorld and the sheet is installed at Scale 1.
UNIT_MODEL_PX = float(os.environ["GENERALS_UNIT_MODEL_PX"]) if os.environ.get("GENERALS_UNIT_MODEL_PX") else None
# GENERALS_INFANTRY_HEIGHT_RULE=1 fits infantry by retail geometry HEIGHT instead of collision
# width; see the branch in scale_for. Off by default, like the world-scale switch.
INFANTRY_HEIGHT_RULE = os.environ.get("GENERALS_INFANTRY_HEIGHT_RULE") in ("1", "model", "physical")
# "1" fits the retail collision height; "model" fits the W3D model box height.
INFANTRY_HEIGHT_MODE = os.environ.get("GENERALS_INFANTRY_HEIGHT_RULE")
# GENERALS_UNIT_PHYSICAL=1: aircraft are finished at the retail physical width (tools/retail-scale-table.py:
# FILL x W3D box width at 1.846 px per unit, rotor meshes dropped for rotorcraft).
UNIT_PHYSICAL = os.environ.get("GENERALS_UNIT_PHYSICAL") == "1"
# GENERALS_RENDER_RES: a JSON {image: multiplier} for the render canvas of units, so a part that has to be
# enlarged (the Helix, 3x) is rendered at that resolution instead of being stretched in the engine.
_RENDER_RES: dict | None = None


def unit_res(image: str) -> float:
    global _RENDER_RES
    if _RENDER_RES is None:
        path = os.environ.get("GENERALS_RENDER_RES")
        _RENDER_RES = json.loads(open(path, encoding="utf-8").read()) if path and os.path.isfile(path) else {}
    try:
        return float(_RENDER_RES.get(image, 1.0))
    except (TypeError, ValueError):
        return 1.0


def median_frame_width(folder) -> float | None:
    """Median opaque width over the facing frames of a render folder, in render pixels."""
    import statistics
    from PIL import Image
    if folder is None or not folder.is_dir():
        return None
    ws = []
    for p in sorted(folder.glob("*.png")):
        if FRAME_RE.search(p.name):
            bb = Image.open(p).convert("RGBA").getchannel("A").getbbox()
            if bb:
                ws.append(bb[2] - bb[0])
    return statistics.median(ws) if ws else None


def physical_aircraft_width(image: str, object_name: str | None) -> float | None:
    import importlib.util
    spec = importlib.util.spec_from_file_location("retail_scale_table", str(HERE / "retail-scale-table.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    obj = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"].get(object_name or "") or {}
    model = obj.get("primaryModel")
    if not model:
        return None
    box, _why = mod.model_box(model, drop_rotors=image in mod.ROTORCRAFT)
    return mod.expected_px(box, "aircraft")[0] * mod.FILL if box else None


def _model_height(model: str | None) -> float | None:
    """Retail W3D box height in world units, from the game archives (tools/retail-scale-table.py)."""
    if not model:
        return None
    import importlib.util
    spec = importlib.util.spec_from_file_location("retail_scale_table", str(HERE / "retail-scale-table.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    box, _why = mod.model_box(model)
    return (box[1][2] - box[0][2]) if box else None


INFANTRY_PX_PER_HEIGHT_UNIT = 55.0 / 13.0
FOOTPRINT_CACHE: dict[str, tuple[int, int]] = {}


# `^box\d*$` is a UNIT fix and it is actively destructive on buildings. It was added
# to kill the Hacker's BOX01 collision helper, and retail names a unit's helper
# geometry BOX01/BOX02. Buildings name real WALLS the same way: `AmericaWarFactory`
# carries BOX38, and rendering it with this clause active drops most of the factory,
# which is what the shipped `usa_warfactory.png` is a picture of. The genuine
# collision helpers are matched by `^pickbox`, `^boundingbox`, `^bbox` and
# `^collision`, which stay on for every category.
BOX_CLAUSE = r"|^box\d*$"


def hide_regex(object_name: str | None, category: str | None = None) -> str:
    """The `--hide` regex for one unit: the default, plus its own hide list.

    Retail keeps optional geometry out of sight with `HideSubObject` in the
    resting condition state: a Humvee's upgrade turret, a Technical's missile
    racks, a Quad Cannon's crate-upgrade barrels. 123 objects do it. A renderer
    that ignores it draws every optional part at once, and chasing that by mesh
    name across 63 models never converges.

    Nine of those lists name a HOUSECOLOR region. That is NOT the blanket
    HOUSECOLOR ban being violated: the ban is on a regex that hides team colour
    wholesale, and this is the game's own per-object instruction for one region it
    genuinely does not draw in the resting state.
    """
    names: list[str] = []
    drop: list[str] = []
    if object_name and OBJECTS_JSON.is_file():
        data = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))
        obj = data["objects"].get(object_name)
        if obj:
            names += obj.get("hideSubObjects") or []
    if object_name and OVERRIDES_JSON.is_file():
        extra = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
        names += (extra.get("extraHideMeshes") or {}).get(object_name, [])
        drop += (extra.get("dropHideClauses") or {}).get(object_name, [])

    base = BASE_HIDE
    if category == "structure" and BOX_CLAUSE in base:
        base = base.replace(BOX_CLAUSE, "")
    for clause in drop:
        if clause in base:
            base = base.replace(clause, "")

    names = [re.escape(n) for n in dict.fromkeys(names) if n and n.upper() != "NONE"]
    if not names:
        return base
    return base[:-1] + "|^(?:" + "|".join(names) + ")$)"


STOCK_INI_DIR = pathlib.Path((__import__("os").environ.get("GENERALS_INI", "<set this: GENERALS_INI>") + '/ZeroHour/Data/INI/Object'))


def damaged_hide_regex(hide: str, object_name: str | None) -> str:
    """(2026-11-24): the damaged passes also hide what the stock REALLYDAMAGED ConditionState hides (W3DModelDraw::doHideShowSubObjs, W3DModelDraw.cpp
2342-2364, applies the state's own list to the damaged model). Example: the Sentry Drone model, AmericaMiscUnit.ini 1646-1654, hides TURRETUP09 only
when REALLYDAMAGED. The default list stays on as before."""
    if not object_name or not STOCK_INI_DIR.is_dir():
        return hide
    names = []
    for f in sorted(STOCK_INI_DIR.glob("*.ini")):
        t = f.read_text(encoding="latin1")
        m = re.search(r"^Object\s+" + re.escape(object_name) + r"\s*$(.*?)^End\s*$", t, re.M | re.S)
        if not m:
            continue
        for st in re.finditer(r"^\s*ConditionState\s*=\s*REALLYDAMAGED\s*$(.*?)^\s*End\s*$", m.group(1), re.M | re.S):
            for l in re.findall(r"^\s*HideSubObject\s*=\s*([^\n;]*)", st.group(1), re.M):
                names += l.split()
        break
    have = re.search(r"\^\(\?:([^)]*)\)\$", hide)
    old = [x.lower() for x in have.group(1).split("|")] if have else []
    add = [re.escape(n) for n in dict.fromkeys(names) if n.upper() != "NONE" and re.escape(n).lower() not in old]
    if not add:
        return hide
    if have:
        return hide.replace(have.group(0), "^(?:" + have.group(1) + "|" + "|".join(add) + ")$")
    return hide[:-1] + "|^(?:" + "|".join(add) + ")$)"


def load_worklist(categories: set[str], only_ready: bool) -> list[dict]:
    data = json.loads(MAP_JSON.read_text(encoding="utf-8"))
    out = []
    for entry in data["images"]:
        if entry["category"] not in categories:
            continue
        if only_ready and entry["confidence"] not in READY:
            continue
        if not entry.get("model"):
            continue
        out.append(entry)
    # Distinct models first: several images share one model and each only has to
    # be rendered once, but each still needs its own finished sheet.
    out.sort(key=lambda e: (e["model"].lower(), e["image"]))
    return out


TARGET_JSON = PROJECT_ROOT / "roster" / "sprite-target-extent.json"
FRAME_RE = re.compile(r"(\d+)\.png$", re.I)


ALPHA_SOLID = 128       # matches finish-sprite-sheet.py's --alpha-threshold

# THE ROSTER-WIDE PALETTE. Every Generals sheet must be quantised into the SAME
# table, because an embedded per-sheet palette is inert in the engine: only the
# `PaletteFromEmbeddedSpritePalette` trait can publish one and it names a single
# file. Passed to every finisher call from one place so the four call sites
# cannot drift, which is the failure the `--hide` default already had.
SHARED_PALETTE = PROJECT_ROOT / "roster" / "generals-palette.json"


def palette_args() -> list[str]:
    """`--palette` for the finisher, or nothing if it has not been built yet."""
    return ["--palette", str(SHARED_PALETTE)] if SHARED_PALETTE.is_file() else []
BOX_PAD = 1             # give back the antialiased fringe the threshold drops


def content_union(*folders: pathlib.Path) -> tuple[int, int, int, int] | None:
    """One crop rectangle, in render pixels, covering every frame of every pass.

    A BODY SHEET AND ITS TURRET SHEET MUST SHARE ONE CANVAS. Both passes come
    from the same camera about the same pivot, so a shared rectangle keeps them
    registered and the engine composites them by drawing one on top of the other.
    Cropping each to its own content box instead gives two differently sized
    cells with no common origin, and the turret lands wherever its barrel happened
    to swing. Cameo's own art works exactly this way: `usacrusader.shp` and
    `usacrusadertur.shp` are both a 60x40 canvas.

    THRESHOLDED, for the reason spelled out in `finish-sprite-sheet.py`'s
    `union_box`: several models carry glow geometry (headlights, blinking
    lights) that renders as a faint haze reaching the frame border, and an
    unthresholded box takes in the whole frame. That box then divides the target
    size, so the unit comes out a fraction of its correct scale. `china_ecmtank`
    measured 128x91 unthresholded against 39x35 of actual body.
    """
    import numpy as np
    from PIL import Image
    lo_x = lo_y = 1 << 30
    hi_x = hi_y = -(1 << 30)
    size = None
    for folder in folders:
        if folder is None or not folder.is_dir():
            continue
        for p in folder.glob("*.png"):
            if not FRAME_RE.search(p.name):
                continue
            image = Image.open(p).convert("RGBA")
            size = image.size
            alpha = np.asarray(image)[:, :, 3]
            solid = np.argwhere(alpha >= ALPHA_SOLID)
            if not len(solid):
                continue
            lo_y = min(lo_y, int(solid[:, 0].min()))
            lo_x = min(lo_x, int(solid[:, 1].min()))
            hi_y = max(hi_y, int(solid[:, 0].max()) + 1)
            hi_x = max(hi_x, int(solid[:, 1].max()) + 1)
    if size is None or hi_x <= lo_x or hi_y <= lo_y:
        return None
    return (max(0, lo_x - BOX_PAD), max(0, lo_y - BOX_PAD),
            min(size[0], hi_x + BOX_PAD), min(size[1], hi_y + BOX_PAD))


def single_frame_extent(folder: pathlib.Path) -> tuple[int, int] | None:
    """Width and height of the content in ONE frame, in render pixels.

    ⚠ WORLD SCALE MUST DIVIDE BY THIS, NOT BY `content_union`.

    `content_union` deliberately spans every frame of every pass, because a body
    sheet and its turret sheet have to share one canvas. That makes it the right
    crop rectangle and the WRONG denominator for a size target: a unit's retail
    `geometryMajorRadius` describes ONE unit, not the area its whole facing table
    sweeps. Measured on this tree:

        usa_ranger        single frame 16x32   union across facings 36x45   2.25x
        usa_crusadertank  single frame 44x49   union 112x79                 2.55x

    Dividing the retail target by the union therefore undershoots by exactly that
    inflation. `usa_ranger` asks for 26 px and lands at 10, and the world-scale
    render came out SMALLER than the sheet it was meant to replace, which is very
    likely why round 43 rendered 40 infantry at world scale and then did not
    install them.

    Facing 0 is the canonical frame: the renderer writes facings in order and
    `scale_for` only ever needs one representative pose.
    """
    import numpy as np
    from PIL import Image
    if folder is None or not folder.is_dir():
        return None
    frames = sorted(p for p in folder.glob("*.png") if FRAME_RE.search(p.name))
    if not frames:
        return None
    alpha = np.asarray(Image.open(frames[0]).convert("RGBA"))[:, :, 3]
    solid = np.argwhere(alpha >= ALPHA_SOLID)
    if not len(solid):
        return None
    return (int(solid[:, 1].max()) - int(solid[:, 1].min()) + 1,
            int(solid[:, 0].max()) - int(solid[:, 0].min()) + 1)


def scale_for(image: str, body_box: tuple[int, int, int, int],
              actors=None,
              category: str | None = None,
              object_name: str | None = None,
              frame_dir: pathlib.Path | None = None) -> tuple[float, str]:
    """How much to shrink this image so it matches the art it replaces.

    A BUILDING DOES NOT MATCH THE ART IT REPLACES. It matches its build area.
    `sprite-target-extent.json` is keyed on the Cameo SHP an image replaces, and for
    Generals buildings that SHP is legacy C&C-era art authored for a much smaller
    cell. Matching it is what made every building 2 to 4 times too small: measured
    over 127 retail-backed buildings, not one covered its own footprint (15% to 58%,
    median 39%). That is playtest finding P6, and the target table is where it lives,
    not the render canvas, because this factor overrides the canvas entirely.

    So a structure with a `Building: Dimensions` targets `cells * 48` and ignores the SHP. Everything else is untouched.


    The factor is measured against the render that has JUST been produced, not
    read from a stored number, because a stored one goes stale the moment the
    framing changes. It did: the first measurement was taken from renders that
    were clipped at the frame edge, so their extents were pinned at the render
    size and every factor computed from them was wrong.

    Only the BODY pass is compared. A turret pass has to take the body's factor
    whatever its own size, or the turret and the hull are drawn at two different
    scales."""
    if category == "structure":
        dims = building_dimensions(actors)
        if dims:
            bw, bh = body_box[2] - body_box[0], body_box[3] - body_box[1]
            if bw > 0 and bh > 0:
                # Width only. A building's sprite HEIGHT carries the model's height as
                # well as its depth, so fitting height to the footprint would squash
                # anything tall; the ground extent is what has to line up with the grid.
                res = structure_res(image)
                target = structure_target_width(dims) * res
                factor = target / bw
                return factor, (f"fitted to its footprint, {dims[0]}x{dims[1]} cells "
                                f"= (W+H)*{CELL_PX}/sqrt(2) = {target:.0f}px wide"
                                + (f" (res x{res})" if res != 1.0 else ""))
    # A UNIT SHARES THE WORLD WITH A BUILDING, so it shares the building's scale. Off by default. `sprite-target-extent.json` sizes each unit to the
    # legacy Cameo SHP its image replaces, so every unit carries whatever scale that SHP happened to have. Measured against retail's own geometry
    # radii the result is a 5x spread INSIDE a single category and it is per image, not per category: `usa_paladintank` sits at 1.95 px per world unit
    # and `gla_scorpiontank` at 1.02, both tanks; `china_redguard` at 1.86 and `usa_ranger` at 4.79, both soldiers. The right number is not a
    # preference. Buildings draw at 48px a cell over 26.0 retail world units a cell, both measured, so 1.846 px per world unit, and the infantry
    # median (1.805, n=29) independently lands on it.
    if category != "structure" and UNIT_MODEL_PX and frame_dir:
        mp = pathlib.Path(frame_dir) / "render-meta.json"
        if mp.is_file():
            ppw = json.loads(mp.read_text(encoding="utf-8")).get("pxPerWorld")
            if ppw:
                return UNIT_MODEL_PX / ppw, f"model scale: {UNIT_MODEL_PX:g} px a stock model unit / render {ppw:.3f} px a unit"
    if category == "infantry" and INFANTRY_HEIGHT_RULE:
        # INFANTRY ARE FITTED BY HEIGHT (2026-11-12). The world-scale rule above fits the single frame's WIDTH to the retail collision DIAMETER. For
        # 28 of 40 infantry that diameter is the same placeholder (geometryMajorRadius 10, so 37 px), and a body is 2 to 3 times taller than it is
        # wide, so drawn heights came out 43 to 111 px while retail gives every infantry a geometry height of 12 to 13.
        obj = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"].get(
            object_name or "") or {}
        gh = obj.get("geometryHeight")
        single = single_frame_extent(frame_dir) if frame_dir else None
        if INFANTRY_HEIGHT_MODE == "physical" and single and single[1] > 0:
            # PHYSICAL: same px per retail unit as the vehicles (k = 48/26 = 1.846). A standing body of model height z at pitch 40 draws z*cos(40)
            # tall, plus about 3 units of foot depth (3*sin(40)). Ranger: (14.6*0.766 + 3*0.643) * 1.846 = 24 px, against 55 under the model rule.
            mh = _model_height(obj.get("primaryModel"))
            if mh:
                want = (mh * math.cos(math.radians(40)) + 3.0 * math.sin(math.radians(40))) * PX_PER_WORLD_UNIT
                return want / single[1], (f"infantry physical rule, retail model {mh:.1f} units -> {want:.0f}px tall")
        if INFANTRY_HEIGHT_MODE == "model" and single and single[1] > 0:
            # MODEL HEIGHT (2026-11-12, tools/retail-scale-table.py): the W3D box height, not the collision
            # height. They differ by 12 to 50 percent (median 25) and the body is what is drawn. Anchored
            # so the Ranger, whose 55 px height is the accepted size, stays 55.
            mh, anchor = _model_height(obj.get("primaryModel")), _model_height("AIRngr_SKN")
            if mh and anchor:
                want = mh * 55.0 / anchor
                return want / single[1], (f"infantry model-height rule, retail model {mh:.1f} units "
                                          f"(Ranger {anchor:.1f} = 55px) -> {want:.0f}px tall")
        if gh and single and single[1] > 0:
            want = gh * INFANTRY_PX_PER_HEIGHT_UNIT
            return want / single[1], (f"infantry height rule, retail height {gh:g} units "
                                      f"-> {want:.0f}px tall")
    if category == "aircraft" and UNIT_PHYSICAL and frame_dir:
        want, have = physical_aircraft_width(image, object_name), median_frame_width(frame_dir)
        if want and have:
            return want / have, f"aircraft physical width {want:.0f}px from the retail box (render frames {have:.0f}px)"
    if category != "structure" and UNIT_WORLD_SCALE:
        obj = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"].get(
            object_name or "") or {}
        maj, mnr = obj.get("geometryMajorRadius"), obj.get("geometryMinorRadius")
        # ONE FRAME, NOT THE UNION. `body_box` spans every facing, and a retail
        # geometry radius describes one unit rather than the area its facing table
        # sweeps, so dividing by the union undershoots by the inflation between them
        # (2.25x for usa_ranger, 2.55x for usa_crusadertank). See
        # `single_frame_extent`. Falls back to the union if a frame cannot be read,
        # which keeps the old behaviour rather than crashing a batch.
        single = single_frame_extent(frame_dir) if frame_dir else None
        bw = single[0] if single else (body_box[2] - body_box[0])
        if maj and mnr and bw > 0:
            want = max(maj, mnr) * 2 * PX_PER_WORLD_UNIT
            return want / bw, (f"world scale, retail {max(maj, mnr) * 2:.0f} units "
                               f"-> {want:.0f}px at {PX_PER_WORLD_UNIT:.3f} px/unit")

    if not TARGET_JSON.is_file():
        return 1.0, "no target table; run tools/compare-sprite-scale.py --apply"
    targets = json.loads(TARGET_JSON.read_text(encoding="utf-8"))["images"]
    rec = targets.get(image)
    if rec is None:
        # NO SOURCE ART, AND FALLING BACK TO 1.0 SHIPS THE RAW RENDER.
        #
        # Round 40 found 45 of 171 installed images sitting at exactly
        # scale 1.000, which is a 102-170 px cell against a roster median of 40:
        # roughly four times the size they should be, across every category.
        # Nothing failed, because 1.0 is a legal scale. It is the single largest
        # remaining size defect and it was invisible to every gate.
        #
        # The cause is narrow: `sprite-target-extent.json` is keyed on the Cameo
        # SHP an image REPLACES, and a variant has no SHP of its own.
        # `usa_humvee` has one and gets 0.250; `usa_losathumvee`,
        # `usa_microwavehumvee` and `usa_mortarhumvee` are the same `avhummer`
        # model with no SHP, so all three shipped at 1.0 and drew four times the
        # size of the Humvee they are a variant of.
        #
        # THE SAME MODEL DRAWN AT TWO DIFFERENT SPRITE SCALES IS NEVER RIGHT, so
        # borrow the factor from a sibling image that draws the same model and
        # does have a target. Its FACTOR is taken directly rather than its target
        # extent: the two share a model and therefore a camera, so the same
        # factor puts them at the same world scale, whereas re-deriving from this
        # image's own box would shrink a variant that carries an extra rack or
        # pod until its BODY was smaller than the sibling's.
        borrowed = _sibling_factor(image)
        if borrowed is not None:
            factor, source = borrowed
            res = unit_res(image) if category != "structure" else 1.0     # the resolution multiplier applies to a borrowed factor too
            return factor * res, f"no source art; borrowed {factor:.4f} from {source} (same model)" + (f" (res x{res:g})" if res != 1.0 else "")
        return 1.0, ("no source art to match, AND no same-model sibling has a "
                     "target: this image WILL ship at raw render size")
    tw, th = rec["targetExtent"]
    bw, bh = body_box[2] - body_box[0], body_box[3] - body_box[1]
    if bw <= 0 or bh <= 0:
        return 1.0, "empty body render"
    factor = min(tw / bw, th / bh)
    # RESOLUTION MULTIPLIER (2026-11-17, unit resolution sweep, ): GENERALS_RENDER_RES names a per-image multiplier; the render canvas already grows
    # by it (process()), and without this line the finish fitted the frame back to the legacy target width, so the sheet stayed small and the game
    # drew it at Scale 2.8. With it the sheet is res x the target, and tools/install-keep-scale.py installs it at the same on-screen size (Scale about
    # installed / res).
    res = unit_res(image) if category != "structure" else 1.0
    if res != 1.0:
        return factor * res, f"matching {rec['shp']} at {tw:g}x{th:g} (res x{res:g})"
    return factor, f"matching {rec['shp']} at {tw:g}x{th:g}"


def _sibling_factor(image: str) -> tuple[float, str] | None:
    """The scale factor of a finished image drawing the SAME model, if any.

    Reads `<image>.finish.json`, which the finisher already writes for every
    image it completes, so this needs no new data file and cannot go stale
    against one. A sibling still sitting at 1.0 is skipped rather than copied,
    since propagating the bug is worse than reporting it.
    """
    try:
        data = json.loads(MAP_JSON.read_text(encoding="utf-8"))["images"]
    except (OSError, ValueError, KeyError):
        return None
    model = None
    for entry in data:
        if entry["image"] == image:
            model = (entry.get("model") or "").lower()
            break
    if not model:
        return None

    best = None
    for entry in data:
        if entry["image"] == image or (entry.get("model") or "").lower() != model:
            continue
        meta = OUT_ROOT / entry["image"] / f"{entry['image']}.finish.json"
        if not meta.is_file():
            continue
        try:
            scale = json.loads(meta.read_text(encoding="utf-8")).get("scale")
        except (OSError, ValueError):
            continue
        if not scale or abs(scale - 1.0) < 1e-9:
            continue
        # Deterministic pick, so a re-run cannot silently choose a different
        # sibling and change the size of an already-shipped unit.
        if best is None or entry["image"] < best[1]:
            best = (float(scale), entry["image"])
    return best


def run(cmd: list[str], timeout: int) -> tuple[bool, str]:
    # THE SHARED PALETTE IS ATTACHED HERE, at the ONE place every finisher call
    # passes through, rather than at the four sites that build the command.
    # Those four already have to agree on `--box` and `--scale`; making them
    # agree on a fifth flag by hand is how the `--hide` default came to be
    # maintained in two places and silently diverge.
    if len(cmd) > 1 and cmd[1].endswith("finish-sprite-sheet.py") \
            and "--palette" not in cmd:
        cmd = cmd + palette_args()
    try:
        # No console window: this runs from a background batch on a shared desktop. 2026-12-10: BLENDER_THREADS limits Blender's threads;
        # BLENDER_LOW=1 runs the render at below normal priority
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout,
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0) | (0x4000 if os.environ.get("BLENDER_LOW") == "1" else 0))
    except subprocess.TimeoutExpired:
        return False, f"timed out after {timeout}s"
    if proc.returncode != 0:
        tail = (proc.stdout or "")[-600:] + (proc.stderr or "")[-600:]
        return False, tail.strip() or f"exit {proc.returncode}"
    return True, proc.stdout or ""


# Retail clip suffixes, in preference order, for the resting stance. A skinned
# model with no clip applied renders in BIND POSE, which is a T-pose.
STAND_SUFFIXES = ("_STN", "_STA", "_STB", "_IDA", "_STAND")   # _STN first (retail GLAInfantryRebel DefaultConditionState IdleAnimation; only the GLA rebel model carries one)


def stand_clip(entry: dict, model_dir: pathlib.Path) -> pathlib.Path | None:
    """The animation file to pose an infantry model with, or None."""
    clips = [a.split(".")[-1] for a in entry.get("animations") or []]
    for suffix in STAND_SUFFIXES:
        for clip in clips:
            if clip.upper().endswith(suffix):
                path = model_dir / f"{clip.lower()}.w3d"
                if path.is_file():
                    return path
    for clip in clips:
        path = model_dir / f"{clip.lower()}.w3d"
        if path.is_file():
            return path
    return None


def building_dimensions(actors) -> tuple[int, int] | None:
    """`Building: Dimensions` for an image, resolved through the live tree.

    Takes the work list's `actors` LIST, not a single name, because that is what the
    entry carries: one image serves several actors (`usa_warfactory` and
    `usa_shockwavewarfactory` share one sheet). Reading `entry["actor"]`, which does
    not exist, returned None for every building and left this whole path dead while
    the yaw path beside it worked, because that one reads `object`. The first pass of
    the structure re-render shipped at the old SHP factors because of exactly that.

    Everything sharing an image is the same building, so the first actor that states
    dimensions answers for all of them.
    """
    if isinstance(actors, str):
        actors = [actors]
    if not actors:
        return None
    if not FOOTPRINT_CACHE:
        sys.path.insert(0, str(ARCHIVE_TOOLS))
        from audit import miniyaml
        rules = miniyaml.Ruleset(ARCHIVE_ROOT)
        for name in rules.actors:
            if name.startswith("^"):
                continue
            node = rules.resolve(name)
            if node is None:
                continue
            for child in node.children:
                if child.key.split("@", 1)[0] != "Building":
                    continue
                for g in child.children:
                    if g.key != "Dimensions":
                        continue
                    try:
                        dx, dy = [int(v) for v in g.value.replace(" ", "").split(",")]
                    except ValueError:
                        continue
                    FOOTPRINT_CACHE[name] = (dx, dy)
    # A sheet shared by a base building and its ShockWave variant is fitted to the BASE
    # building: the war factory sheet was being fitted to usa_shockwavewarfactory's 6x3.
    for name in sorted(actors, key=lambda n: ("shockwave" in n.lower(), n)):
        dims = FOOTPRINT_CACHE.get(name)
        if dims:
            return dims
    return None


def structure_size(actors, fallback: int, image: str | None = None) -> int:
    """Canvas px for one building, from the build area it occupies.

    Falls back to the flat canvas for anything with no `Building: Dimensions`: the
    coming-soon placeholders and any actor that is categorised structure but does
    not actually place on the grid. Those are unchanged by this.
    """
    dims = building_dimensions(actors)
    if not dims:
        return fallback
    return max(64, round(max(max(dims) * CELL_PX, structure_target_width(dims))
                         * ORTHO_PAD * structure_res(image)))


PLACEMENT_YAW_CACHE: dict[str, float] = {}


def placement_yaw(category: str, object_name: str | None) -> float:
    """The yaw to render this actor at.

    Only STRUCTURES move off `BASE_YAW`. A unit's yaw offset aligns facing 0 with
    OpenRA's convention and has nothing to do with placement; retail states a
    `PlacementViewAngle` on some units too, and honouring it would rotate every
    tank a quarter turn against its own facing table.

    A structure with no retail object behind it (our coming-soon placeholders, the
    naval yards, the borrowed pillbox/helipad art) keeps `BASE_YAW`, because there
    is no retail orientation to match.
    """
    if category != "structure":
        return BASE_YAW
    if not PLACEMENT_YAW_CACHE:
        objs = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"]
        for name, rec in objs.items():
            angle = rec.get("placementViewAngle")
            if angle is not None:
                PLACEMENT_YAW_CACHE[name] = float(angle)
    angle = PLACEMENT_YAW_CACHE.get(object_name or "")
    if angle is None:
        # No retail object behind it. Take the STRUCTURE base rather than BASE_YAW so
        # it stands the same way as its neighbours; an axis-aligned building among
        # diagonal ones reads as a bug even when its art is only borrowed.
        return STRUCTURE_BASE_YAW
    return STRUCTURE_BASE_YAW + (angle - DEFAULT_PLACEMENT_ANGLE)


def render(model_dir: pathlib.Path, stem: str, out: pathlib.Path, facings: int,
           size: int, mask: bool, timeout: int,
           animation: pathlib.Path | None = None,
           hide: str | None = None, anim_frames: int = 1,
           only: str | None = None, only_bone: str | None = None,
           hide_bone: str | None = None,
           canvas_pad: int = 0,
           frame_clips: str | None = None,
           anim_range: str | None = None,
           frame_from: pathlib.Path | None = None,
           yaw: float = BASE_YAW,
           occluder: pathlib.Path | None = None,
           borrow_pivot: bool = False,
           cut_below: float | None = None,
           pivot_xy: str | None = None,
           rotate_bone: str | None = None, rotate_deg: float = 0.0,
           attach_model: str | None = None, attach_bone: str = "FIREPOINT01", attach_deg: float = 0.0) -> tuple[bool, str]:
    cmd = [str(BLENDER), "-b"] + (["-t", os.environ["BLENDER_THREADS"]] if os.environ.get("BLENDER_THREADS") else []) + ["-P", str(HERE / "blender_render_facings.py"), "--",
           "--model", str(model_dir / f"{stem}.w3d"),
           "--out", str(out),
           "--facings", str(facings),
           "--pitch", "40", "--size", str(size),
           "--yaw-offset", f"{yaw:g}"]
    # rule 1: the fork-wide screen-true re-render is LINEAR (frame i at facing i x 32); the installer (install-yaw-pilot.py) sets UseClassicFacings:
    # False on those sequences in the same step and refuses a mismatch.
    if facings == 32 and os.environ.get("GENERALS_LINEAR_FACINGS") != "1":
        cmd.append("--classic")
    if os.environ.get("GENERALS_SCREEN_TRUE") == "1":   # (2026-11-27): drawn heading = the facing's screen angle (blender_render_facings.py)
        cmd.append("--screen-true-facings")
    if mask:
        cmd += ["--only", "(?i)housecolor"]
    elif only:
        cmd += ["--only", only]
    # Bone selection composes WITH the mask: --only-bone narrows to the turret
    # assembly first, then --only housecolor picks the team-colour part of it.
    if only_bone:
        cmd += ["--only-bone", only_bone]
    if hide_bone:
        cmd += ["--hide-bone", hide_bone]
    if canvas_pad:
        cmd += ["--canvas-pad", str(canvas_pad)]   # 2026-12-05: with frame_from, the same camera on a canvas canvas_pad px larger on every side (size = borrowed size + 2 x pad)
    if animation is not None:
        cmd += ["--animation", str(animation),
                "--anim-frames", str(anim_frames)]
    # FRAME WINDOW inside the action. An embedded action is often several
    # motions end to end, and sampling evenly across all of it mixes them:
    # uvradarvan.w3d's UVRADARVAN runs 1-79 and RAISES the dish before it
    # spins, so 8 poses over the whole clip produced frames with the dish
    # floating above the van. Narrowing to the spinning window fixes it.
    if anim_range:
        cmd += ["--anim-range", str(anim_range)]
    if animation is None and anim_frames > 1:
        # AN EMBEDDED ACTION NEEDS NO --animation PATH. `animation` is only set
        # for SKINNED models (infantry pull an external clip), so a vehicle or
        # aircraft whose motion lives inside its own .w3d never got
        # --anim-frames at all and silently rendered one frozen pose.
        # That blocked every spinning rotor: avchinook.w3d carries the action
        # AVCHINOOK, frames 1-19, and the renderer finds it unaided. Proven by
        # calling it directly, which reports "baking 4 pose(s) x 32 facing(s)
        # = 128 frames" while the same request through here produced poses=1.
        cmd += ["--anim-frames", str(anim_frames)]
    # EVERY SEQUENCE OF ONE UNIT GETS THE SAME FRAMING CLIPS, so every one of
    # them computes the same camera and the finished sheets stay registered to
    # each other. A run cycle reaches further than a stance, so framing each
    # sequence from its own pose alone both clips the wide ones and draws the
    # unit at a different size in each.
    if frame_clips:
        cmd += ["--frame-clips", frame_clips]
    # BORROWED FRAMING for a bolt-on attachment that lives on ANOTHER model.
    # Without it each attachment frames against its own silhouette and lands at
    # its own scale and centre, which put the Overlord's three upgrades at three
    # different sizes in three different places.
    if frame_from:
        cmd += ["--frame-from", str(frame_from)]
    if occluder:
        cmd += ["--occluder-model", str(occluder)]
    if borrow_pivot and frame_from:
        cmd += ["--borrow-pivot"]
    if rotate_bone and rotate_deg:
        cmd += ["--rotate-bone", rotate_bone, f"--rotate-deg={rotate_deg:g}"]
    if attach_model:
        cmd += ["--attach-model", str(attach_model), "--attach-bone", attach_bone, f"--attach-deg={attach_deg}"]
    if pivot_xy:
        cmd += [f"--pivot-xy={pivot_xy}"]  # = form: a negative x would read as an option
    if cut_below is not None:
        cmd += [f"--cut-below={cut_below:g}"]
    if hide:
        cmd += ["--hide", hide]
    ok, output = run(cmd, timeout)
    if not ok:
        return False, output

    # BLENDER EXITS 0 EVEN WHEN ITS -P SCRIPT RAISES. A returncode check alone
    # reports success for a run that rendered nothing, and the failure then
    # surfaces two stages later as "no numbered PNG frames", pointing at the
    # finisher instead of at the render. Count the frames instead of trusting
    # the exit code.
    produced = len(list(out.glob("facing-*.png"))) if out.is_dir() else 0
    if produced == 0:
        tail = "\n".join(output.strip().splitlines()[-6:])
        return False, f"blender exited 0 but wrote no frames. tail:\n{tail}"
    return True, output


SEQ_MAP_JSON = PROJECT_ROOT / "roster" / "infantry-sequence-map.json"


def load_sequence_map() -> dict:
    """The OpenRA-sequence to retail-condition table, or an empty plan."""
    if not SEQ_MAP_JSON.is_file():
        return {"sequences": {}, "order": []}
    return json.loads(SEQ_MAP_JSON.read_text(encoding="utf-8"))


def load_extra_turret_passes() -> dict:
    """image -> {sequence name: bone}, from the curated overrides file.

    Empty when absent or malformed, so a bad edit degrades to the previous
    behaviour instead of failing a render batch that 177 installed units
    depend on. See `_extraTurretNotes` beside the data for why each entry is
    there and, more usefully, why china_overlordtank and gla_combatbuggy are
    NOT: their upgrade turrets are separate retail objects and shared art
    respectively, neither of which a bone pass can produce.
    """
    if not OVERRIDES_JSON.is_file():
        return {}
    try:
        data = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
    except ValueError:
        return {}
    table = data.get("extraTurretPasses")
    if not isinstance(table, dict):
        return {}
    return {k: v for k, v in table.items() if isinstance(v, dict)}


def load_extra_model_passes() -> dict:
    """image -> {sequence name: MODEL}, from the curated overrides file.

    The companion to `load_extra_turret_passes`. Some parts are not a bone on
    the body model at all: the engine draws them as a SEPARATE W3DModelDraw
    under a ConditionState. The Cold Fusion Reactor's control rods are the
    worked example. ABPWRPLANT's bones are SMOKE02, CYLINDER01/02 and
    SPARK01-06 - no rods among them - because FactionBuilding.ini's
    POWER_PLANT_UPGRADED state draws `ABPWRPLANT_A1.ABPWRPLANT_A1`, its own
    model with its own LINE01 and 'POWER GLOW01' bones.

    Same empty-on-error contract as the turret table.
    """
    if not OVERRIDES_JSON.is_file():
        return {}
    try:
        data = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
    except ValueError:
        return {}
    table = data.get("extraModelPasses")
    if not isinstance(table, dict):
        return {}
    return {k: v for k, v in table.items() if isinstance(v, dict)}


def load_turret_bone_overrides() -> dict:
    """image -> bone, overriding the retail object's `turretSubObject`."""
    if not OVERRIDES_JSON.is_file():
        return {}
    try:
        data = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
    except ValueError:
        return {}
    table = data.get("turretBoneOverrides")
    return table if isinstance(table, dict) else {}


def load_extra_model_passes() -> dict:
    """image -> {sequence name: retail model}, from the curated overrides file.

    The sibling of `load_extra_turret_passes`. That one names a BONE on this
    unit's own model; this one names a DIFFERENT model entirely, for upgrades
    that ship as separate retail objects. Same empty-on-error contract.
    """
    if not OVERRIDES_JSON.is_file():
        return {}
    try:
        data = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
    except ValueError:
        return {}
    table = data.get("extraModelPasses")
    if not isinstance(table, dict):
        return {}
    return {k: v for k, v in table.items() if isinstance(v, dict)}


def clean_faint_alpha(folder: pathlib.Path, floor: int = 32) -> int:
    """Zero every pixel whose alpha is below `floor` in each frame of an OCCLUDED pass, and return how many pixels were cleared.

    A pass rendered with `--occluder-model` leaves a faint alpha haze (up to about 24 of 255, measured 2026-11-16 on the War Factory
    door, 979 stray pixels over the whole hull in a frame where the door is fully hidden) where the holdout hull meets the film. It is
    invisible on its own but it widens the crop box to the whole hull and tints the body when the pass is baked or overlaid."""
    import numpy as np
    from PIL import Image
    cleared = 0
    for p in sorted(folder.glob("*.png")):
        if not FRAME_RE.search(p.name):
            continue
        a = np.array(Image.open(p).convert("RGBA"))
        low = (a[:, :, 3] > 0) & (a[:, :, 3] < floor)
        if low.any():
            a[low] = 0
            cleared += int(low.sum())
            Image.fromarray(a, "RGBA").save(p)
    return cleared


def bake_over(body_dir: pathlib.Path, part_png: pathlib.Path, dx: int = 0, dy: int = 0) -> None:
    """Alpha-composite one render frame of a SEPARATE retail model into every frame of a body render, in place.

    For a part that is part of the body in the finished building but ships as its own model, so the body mesh
    never carried it: the Command Center's garage door (ABBtCmdHQ_A7 holds only the DOOR mesh, the body model
    ABBTCMDHQ has an open doorway). Both renders share one camera (the part is rendered with the body's
    `frame_from`), so with dx = dy = 0 the part lands exactly where the building has it. (dx, dy) is for a
    body rendered with another camera (the damaged model); it is the difference of the two originPx.
    """
    from PIL import Image
    part = Image.open(part_png).convert("RGBA")
    for p in sorted(body_dir.glob("*.png")):
        if not FRAME_RE.search(p.name):
            continue
        body = Image.open(p).convert("RGBA")
        layer = Image.new("RGBA", body.size, (0, 0, 0, 0))
        layer.paste(part, (dx, dy))
        body.alpha_composite(layer)
        body.save(p)


def baked_part_specs(image: str) -> dict:
    """{pass name: spec} of the extraModelPasses entries that carry `"bake": <frame>`, for the DAMAGED body."""
    allp = {n: sp for n, sp in (load_extra_model_passes().get(image) or {}).items()
            if isinstance(sp, dict) and sp.get("bake") is not None}
    # a part marked bakeInto "damaged" is the retail damaged version: when one exists it replaces the healthy part
    dam = {n: sp for n, sp in allp.items() if sp.get("bakeInto") == "damaged"}
    return dam or {n: sp for n, sp in allp.items() if sp.get("bakeInto") != "damaged"}


def clip_for_conditions(obj: dict, candidates: list[list[str]],
                        model_dir: pathlib.Path,
                        clip_index: int = 0) -> pathlib.Path | None:
    """The animation file for the first matching condition set.

    `animationsByCondition` comes straight from the INI, so this is a lookup
    rather than a guess about what a clip name means. Candidates are tried in the
    order the map lists them, because a unit fires under `USING_WEAPON_A` or under
    `FIRING_A` depending on how it was authored.

    A STATE OFTEN LISTS SEVERAL CLIPS, AND THEY ARE DIFFERENT ANIMATIONS. The
    Ranger's default state is `STA, IDA, IDB`: the stance, then two idle
    fidgets. Its DYING state is `DTA, DTB`, two distinct deaths. Taking only the
    first, as this did, throws away exactly the animations OpenRA wants for
    `idle1`-`idle4` and `die2`, and there is no other source for them.
    `clip_index` picks which one, and a state that is too short is a miss rather
    than a silent fallback to the stance.
    """
    states = obj.get("animationsByCondition") or []
    for wanted in candidates:
        target = [c.upper() for c in wanted]
        for st in states:
            got = [c.upper() for c in st["conditions"]]
            is_default = st["kind"] == "defaultconditionstate"
            if (got == target) or (not target and is_default):
                anims = st["animations"]
                if clip_index >= len(anims):
                    continue
                path = model_dir / f"{anims[clip_index].split('.')[-1].lower()}.w3d"
                if path.is_file():
                    return path
    return None


def process(entry: dict, args) -> dict:
    image = entry["image"]
    stem = entry["model"].lower()
    category = entry["category"]
    facings = args.facings or DEFAULT_FACINGS.get(category, 32)
    size = SIZE.get(category, 128)
    if category == "structure":
        size = structure_size(entry.get("actors"), size, image)
    else:
        size = round(size * unit_res(image))
    work = OUT_ROOT / image
    sheet = work / f"{image}.png"
    started = time.time()

    result = {"image": image, "model": stem, "category": category,
              "object": entry.get("object"), "facings": facings,
              "confidence": entry["confidence"]}

    if sheet.is_file() and not args.force:
        result.update(status="skipped", detail="already finished")
        return result

    # A FORCED RE-RENDER STARTS FROM A CLEAN FOLDER. Sequence subfolders are
    # created per plan row, so a row removed from the map (die3/die4, the
    # exploded deaths) leaves its folder behind forever, still carrying frames
    # and render-meta.json from whatever camera that run used. Stale folders
    # poisoned the audit of china_minigunner with an ortho scale of 1,790 that
    # no current pass produces. --refinish keeps the frames on purpose; --force
    # means redo, so redo from nothing.
    if args.force and not args.refinish and work.is_dir():
        import shutil
        shutil.rmtree(work)

    models = OUT_ROOT / "_models" / stem
    if not (models / f"{stem}.w3d").is_file():
        cmd = ["node", str(HERE / "extract-w3d-unit.mjs"), "--out", str(models)]
        if entry.get("object"):
            cmd += ["--object", entry["object"]]
            # Infantry need the skeleton AND the clips: the skeleton to import at
            # all, a clip to stand up out of the T-pose.
            if entry.get("skinned"):
                cmd.append("--animations")
        else:
            cmd += ["--unit", stem]
        ok, out = run(cmd, 300)
        if not ok:
            result.update(status="extract-failed", detail=out[:300])
            return result
        # HUSK RETRY (ported 2026-11-30 from roster/shadow-2026-11-28/batch-render-sprites-huskfix.py): extracting by --object gives the
        # object's MAIN model, so a husk entry (object AmericaJetB3, model AVB3bmbr_D1) got avb3bmbr.w3d in its _d1 folder and Blender
        # loaded nothing. When the requested model is still missing, extract it by name.
        if entry.get("object") and not (models / f"{stem}.w3d").is_file():
            ok, out = run(["node", str(HERE / "extract-w3d-unit.mjs"), "--out", str(models), "--unit", stem], 300)
            if not ok or not (models / f"{stem}.w3d").is_file():
                result.update(status="extract-failed", detail=("husk retry: " + out)[:300])
                return result

    animation = stand_clip(entry, models) if entry.get("skinned") else None
    if entry.get("skinned") and animation is None:
        result.update(status="no-stand-clip",
                      detail="skinned model with no usable animation clip; "
                             "rendering it would give a T-pose")
        return result
    result["animation"] = animation.name if animation else None

    hide = hide_regex(entry.get("object"), category)
    result["hide"] = hide if hide != BASE_HIDE else None

    # THE FRAMING BASIS FOR THIS UNIT, resolved before anything renders.
    # Every sequence of an infantry image has to be drawn by the same camera or
    # the soldier changes size when he moves, so every render of this unit is
    # given the same list of clips to measure against.
    # THE FRAMING BASIS FOR THIS UNIT, and every one of its sequences gets the
    # SAME list. That is what makes them share a camera: identical inputs give
    # identical framing, so a soldier is the same size standing, running and
    # dying, and no pose reaches outside its frame.
    #
    # This took three attempts and each cause hid the next:
    #   1. a quaternion assigned to a bone still in Euler rotation mode, so the
    #      sampled pose was garbage and ortho scale came out 1,778
    #   2. every import_animation pushes an NLA track, and a stacked NLA refuses
    #      keyframe insertion, so the bake silently produced no frames
    #   3. restoring the render's own clip by re-importing it RAISES, because
    #      the action already exists
    # The third is unfixable in place, so `main()` was reordered instead: the
    # framing sweep now runs BEFORE the render's animation is imported and there
    # is nothing to restore. Verified on the MiniGunner: stand, attack and run
    # all report ortho_scale 26.28 and origin_px 48.0,67.3, and none clips.
    frame_clips = None
    if category == "infantry":
        plan = load_sequence_map()
        objs_all = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"]
        obj_all = objs_all.get(entry.get("object") or "", {})
        paths = []
        if animation is not None:
            paths.append(str(animation))
        for name in plan.get("order", []):
            spec = plan["sequences"].get(name) or {}
            clip = clip_for_conditions(obj_all, spec.get("conditions", []),
                                       models, int(spec.get("clip", 0)))
            if clip is not None:
                paths.append(str(clip))
        frame_clips = ",".join(dict.fromkeys(paths)) or None
    result["frameClips"] = len(frame_clips.split(",")) if frame_clips else 0

    # THE TURRET IS A SEPARATE SPRITE, so it must not be baked into the body. Cameo draws `idle` and `turret` as two sequences and composites them, so
    # a body sheet containing the turret shows two turrets, and a body sheet whose turret cannot rotate shows one that never tracks its target. The
    # retail Draw state names the sub-object (`Turret = Turret01`), so it is read, not guessed. STRUCTURES ARE IN THIS LIST AS OF 2026-09-06 AND THE
    # OMISSION WAS A REGRESSION.  The Firebase does not lack a turret bone: retail's `AmericaFireBase` names `TURRET01`, exactly like a tank names
    # `Turret01`. This lookup simply never ran for buildings, so no turret pass was rendered, so `suppress_stale_turret` in
    # install-generals-sprites.py did its job and blanked the turret sequence to `invisibleitem.shp` at `Facings: 1`. The gun in the body sheet then
    # pointed one way forever while an invisible turret tracked behind it. That comment in the installer says "no Turret bone is exactly why they were
    # not split", which is true of the vehicles it was written for and false here. It is a REGRESSION because Cameo's original art rotated:
    # `usapatriotturret.shp`, `chgattlingt.shp` and `usafirebase2.shp` are all 32-frame turret sheets. Eleven structure images are affected, across
    # the Firebase, Patriot and Gattling Cannon. `naval` joined the list on the same day and for the same reason: retail names `Turret01` on
    # `AmericaVehicleBattleShip` and the category was simply never in the tuple. Checked exhaustively afterwards, and these four are all of them: of
    # the 59 images still without turret art, 58 have no retail turret bone at all, so the installer blanking those is correct rather than a bug.
    turret_name = None
    if category in ("vehicle", "aircraft", "structure", "naval"):
        objs = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"]
        turret_name = (objs.get(entry.get("object") or "") or {}).get(
            "turretSubObject")
        # TURRET BONE OVERRIDE. `turretSubObject` is what the retail object
        # declares, and for a unit with two turret STATES it names the base one,
        # which is not always what the `turret` sequence should draw.
        #
        # usa_sentrydrone is the case that forced this: AVSENTRY carries TURRET01
        # and TURRETUP09, `turretSubObject` is TURRET01, but the legacy art says
        # `turret` is usasentrytur2.shp (the UPGRADED turret) and `turretnone` is
        # usasentrytur1.shp (the base). Taking the retail default would render
        # the base as `turret` and leave the upgrade unrendered: backwards.
        override = load_turret_bone_overrides().get(image)
        if override:
            turret_name = override
    result["turret"] = turret_name

    def have_frames(folder: pathlib.Path) -> bool:
        return folder.is_dir() and any(folder.glob("facing-*.png"))

    # One yaw for every pass of this actor. Injected in `do_render` rather than at
    # the twelve `do_render(...)` call sites, because the body, the housecolour
    # mask, the turret, the sub-models and the damage states must all be rendered
    # from the SAME angle or they composite as separate buildings.
    yaw = placement_yaw(category, entry.get("object")) + float(entry.get("yawAdd") or 0)   # 2026-12-04: a work-list entry may turn the whole actor (a model whose retail front is not +x, the carrier: bow at -x)
    result["yaw"] = yaw

    def do_render(*a, **kw):
        """Under --refinish, reuse frames that exist and RENDER what does not.

        The first version failed on a missing folder, to keep a re-finish from
        silently finishing an empty pass. Falling through to a real render is
        the better contract: it makes --refinish mean "bring this image up to
        date at minimum cost", which is exactly what adding damage states to 87
        already-rendered images needs. The healthy passes are reused in
        seconds; only the genuinely new passes pay for Cycles.
        """
        out_dir = a[2]
        if args.refinish and have_frames(out_dir):
            return True, "reused"
        kw.setdefault("yaw", yaw)
        return render(*a, **kw)

    ok, out = do_render(models, stem, work / "render", facings, size, False,
                        args.timeout, animation, hide, hide_bone=turret_name,
                        frame_clips=frame_clips)
    if not ok:
        result.update(status="render-failed", detail=out[:300])
        return result

    # The mask pass is optional: a model with no HOUSECOLOR mesh has no team
    # colour, and --only fails loudly rather than rendering an empty set. That is
    # not an error for this unit, it just means no player colour.
    has_mask = True
    ok, out = do_render(models, stem, work / "mask", facings, size, True,
                        args.timeout, animation, hide, hide_bone=turret_name,
                        frame_clips=frame_clips)
    if not ok:
        has_mask = False

    # SEQUENCE NAME IS NOT COSMETIC. Infantry stand on `stand`
    # (WithInfantryBody.cs:45 StandSequences = ["stand"]); `idle` is only an
    # occasional fidget in IdleSequences. A sheet installed on `idle` passes every
    # gate and is invisible in play, which is exactly what happened to the first
    # 32 infantry. Vehicles and structures do use `idle`.
    seq_name = "stand" if category == "infantry" else "idle"

    # THE TURRET PASS RENDERS BEFORE ANYTHING IS FINISHED, because the body sheet
    # cannot be cropped until the turret's reach is known. A Crusader's barrel
    # swings 37 px wider than its hull, and a canvas sized to the hull alone would
    # cut the gun off at every diagonal facing.
    turret_dir = work / "turret" if turret_name else None
    turret_ok = False
    turret_mask = False
    # A STRUCTURE'S BODY IS ONE FACING AND ITS TURRET IS THIRTY-TWO. `facings` is 1 for
    # a structure because the building never turns, but the thing bolted to its roof
    # does, and rendering the turret at 1 facing would reproduce the bug this pass
    # exists to fix: a gun that points one way while `Turreted` swings underneath it.
    # Vehicles already share one count for both, so they are unaffected.
    turret_facings = 32 if category == "structure" else facings
    if turret_name:
        ok, out = do_render(models, stem, turret_dir / "render", turret_facings,
                            size, False, args.timeout, animation, hide, 1,
                            only_bone=turret_name, frame_clips=frame_clips)
        turret_ok = ok
        if ok:
            turret_mask, _ = do_render(models, stem, turret_dir / "mask",
                                       turret_facings, size, True, args.timeout,
                                       animation, hide, 1,
                                       only_bone=turret_name,
                                       frame_clips=frame_clips)
        else:
            result.setdefault("failed", []).append(
                f"turret render: {out.strip()[-200:]}")

    # EXTRA INFANTRY SEQUENCES ALSO RENDER BEFORE ANYTHING IS FINISHED, for the
    # same reason the turret does. Every sequence of one soldier has to be
    # cropped to ONE canvas at ONE scale: a `run` cycle reaches further than a
    # stance, so a canvas measured from the stance alone clips the run, and a
    # scale measured per sequence makes the soldier change size the moment he
    # starts moving.
    extra: list[tuple[str, pathlib.Path, bool]] = []

    # EXTRA NAMED TURRET PASSES. Some units draw their UPGRADE states as their
    # own sequences (`turret2`, `turret3`) and the model carries a bone for
    # each, so they can be rendered exactly like the main turret. Probed
    # 2026-09-19: UVQuadCann has TURRET, TURRETUP01 and TURRETUP02, and
    # UVMarauder the same, which is precisely the turret2/turret3 pair those
    # units declare.
    #
    # They are appended to `extra`, the list the infantry sequences already
    # use, so they inherit the parts that matter for free: the shared canvas,
    # the single scale factor, and the sequence yaml. A turret rendered on its
    # own canvas would drift off the hull.
    #
    # OPT-IN BY DATA. An image with no entry in `extraTurretPasses` renders
    # exactly as it did before, which is what makes this safe to add to a
    # pipeline that 177 installed units already depend on.
    for name, spec in (load_extra_turret_passes().get(image) or {}).items():
        # A pass is either a bare bone name, or {"bone": X, "hideBone": Y} for
        # a STATE of one assembly rather than a different assembly. The Tomahawk
        # is the worked example: its legacy art is `usattnktm.shp` for `turret`
        # (launcher with the missile loaded) and `usattnkt.shp` for
        # `turret-reload` (the same launcher, missile gone), and AVTomahawk
        # carries TURRET, TURRETEL and MISSILE. So the reload state is the
        # turret rendered with MISSILE hidden, not a second turret.
        bone = spec if isinstance(spec, str) else spec.get("bone")
        hide_b = None if isinstance(spec, str) else spec.get("hideBone")
        # `frames` bakes the model's EMBEDDED action instead of one static
        # pose. A helicopter rotor is geometry that spins in the base clip, so
        # {"bone": "PROPELLER01", "frames": 4} renders a real rotation rather
        # than a frozen blade. Verified on avchinook.w3d: the renderer reports
        # "embedded action AVCHINOOK: frames 1-19, sampling 4" and the four
        # frames hash differently. Default stays 1, so every existing entry is
        # unaffected.
        nframes = 1 if isinstance(spec, str) else max(1, int(spec.get("frames") or 1))
        # `range: [lo, hi]` narrows which part of the embedded action is
        # sampled. Needed whenever the clip holds more than one motion.
        arange = None
        if isinstance(spec, dict) and spec.get("range"):
            arange = ",".join(str(int(v)) for v in spec["range"][:2])
        # `only` is a MESH-name regex applied INSIDE the chosen bone.
        # `--only-bone` selects a bone and its children RECURSIVELY, which can
        # sweep in parts that do not belong in the sequence: the Radar Van's
        # RADAR bone also carries RADARUPGRADE, the upgraded-dish state, and it
        # rendered floating above the van in the base `spinner`. The renderer
        # already composes the two ("--only-bone narrows to the turret
        # assembly first, then --only picks part of it"); this just exposes it.
        monly = spec.get("only") if isinstance(spec, dict) else None
        sub = work / name
        # NO GLOBAL HIDE REGEX ON A BONE-LIMITED PASS. `--only-bone` already
        # narrows to exactly this assembly, and the unit's hide list now names
        # the very meshes some passes exist to draw: the Chinook's PROPELLER01
        # and PROPELLER02 are hidden from the BODY so the blades are not baked
        # into the hull AND drawn again on top. Passing that same regex here
        # would hide the rotor from its own rotor pass.
        ok, out = do_render(models, stem, sub / "render", turret_facings, size,
                            False, args.timeout, animation, None, nframes,
                            only=monly, only_bone=bone, hide_bone=hide_b,
                            frame_clips=frame_clips, anim_range=arange)
        if not ok:
            result.setdefault("failed", []).append(
                f"{name} (bone {bone}): {out.strip()[-200:]}")
            continue
        sub_mask, _ = do_render(models, stem, sub / "mask", turret_facings,
                                size, True, args.timeout, animation, None,
                                nframes, only_bone=bone, hide_bone=hide_b,
                                frame_clips=frame_clips, anim_range=arange)
        extra.append((name, sub, sub_mask))

    # EXTRA MODEL PASSES. The other half of the upgrade-turret problem. Some
    # units draw an upgrade as its own sequence where the art is not a bone on
    # this model at all, but a SEPARATE retail model that bolts onto the hull.
    # The Overlord is the worked example: NVOvrlrd carries only TURRET01, while
    # `turretbun`, `turretgat` and `turretpro` live on three other objects.
    #
    # Probed 2026-09-19, and the models are exactly the attachments:
    #     NVOvrlrd_B   BUNKER01 plus firepoints
    #     NVOvrlrd_G   GATTLING01, TURRET01, TURRETEL, barrels, muzzles
    #     NVOvrlrd_S   SPEAKER01, REDLIGHT01
    #
    # They are authored in the HULL'S OWN coordinate space, so rendering one
    # alone with the same camera and yaw lands it where it belongs. Feeding
    # them through `extra` is what keeps that true: they join the box union that
    # sizes the body, and take the body's single scale factor. Rendered to their
    # own canvas they would sit at the wrong size in the wrong place.
    for name, mspec in (load_extra_model_passes().get(image) or {}).items():
        if isinstance(mspec, dict) and (mspec.get("bake") is not None or mspec.get("occluder")):
            continue    # baked into the body, or rendered with an occluder by the loop below (it carries the per-pass hide and frames), never a sequence
        # Either a bare model name, or {"model": X, "frames": N} for an
        # ANIMATED overlay. Generals' animated structure parts ship the
        # animation inside the same .w3d, so NBWarFact_A2 imports with an
        # action already bound and samples straight from it.
        model_name = mspec if isinstance(mspec, str) else mspec.get("model")
        nframes = 1 if isinstance(mspec, str) else int(mspec.get("frames", 1))
        # FACINGS DEFAULT TO THE BODY'S, not the turret's. `turret_facings` is
        # 32 even for a structure, because a turret bolted to a roof rotates
        # while the building does not. An animated overlay does NOT rotate: the
        # War Factory's crane is one facing and six frames, and rendering it at
        # 32 would produce a turntable of a crane and a sheet 32x too big.
        # Vehicles are unaffected, facings and turret_facings agree there.
        pfacings = facings if isinstance(mspec, str) else int(
            mspec.get("facings", facings))
        mstem = model_name.lower()
        mdir = OUT_ROOT / "_models" / mstem
        if not (mdir / f"{mstem}.w3d").is_file():
            ok, out = run(["node", str(HERE / "extract-w3d-unit.mjs"),
                           "--out", str(mdir), "--unit", mstem], 300)
            if not ok:
                result.setdefault("failed", []).append(
                    f"{name} extract {model_name}: {out.strip()[-200:]}")
                continue
        sub = work / name
        ok, out = do_render(mdir, mstem, sub / "render", pfacings, size,
                            False, args.timeout, None, hide, nframes,
                            frame_clips=frame_clips,
                            frame_from=work / "render" / "render-meta.json")
        if not ok:
            result.setdefault("failed", []).append(
                f"{name} ({model_name}): {out.strip()[-200:]}")
            continue
        sub_mask, _ = do_render(mdir, mstem, sub / "mask", pfacings, size,
                                True, args.timeout, None, hide, nframes,
                                frame_clips=frame_clips,
                                frame_from=work / "render" / "render-meta.json")
        extra.append((name, sub, sub_mask))

    # EXTRA MODEL PASSES. Same idea one level up: the part is not a bone on this
    # model, it is a separate model the engine swaps in under a ConditionState.
    # Rendered at the SAME facings, size and yaw as the body and fed through the
    # same `extra` list, so it shares the canvas and scale and lands in register.
    # Rendering it standalone would put the part on its own canvas and it would
    # float off the building.
    for name, spec in (load_extra_model_passes().get(image) or {}).items():
        # A bare string is a STATIC add-on and takes the body's facing count.
        # A rotating part needs {"model": X, "rotates": true} and takes the
        # turret count. Got this wrong first time: the Cold Fusion control rods
        # rendered at 32 facings against a 1-facing building body, producing a
        # 3104px sheet for a 97px building. Rods do not rotate; an Overlord's
        # swappable turret does, and both go through this same loop.
        if isinstance(spec, dict):
            model_name = spec.get("model") or ""
            pass_facings = turret_facings if spec.get("rotates") else facings
        else:
            model_name = str(spec)
            pass_facings = facings
        if not model_name:
            continue
        mstem2 = model_name.lower()
        mdir = OUT_ROOT / "_models" / mstem2
        if not mdir.is_dir():
            result.setdefault("failed", []).append(
                f"{name}: model {model_name} not extracted "
                f"(node tools/extract-w3d-unit.mjs --unit {mstem2} --out {mdir})")
            continue
        sub = work / name
        # BORROW THE BODY'S CAMERA. Without this the separate model frames
        # against its OWN silhouette and fills the canvas: the Cold Fusion rods
        # first rendered as a building-sized box over a small reactor. The
        # renderer's own help names this case, "bolt-on attachments that belong
        # to a different model's hull". Bone passes never needed it because
        # scene_bounds() is taken before bone narrowing, so body and turret
        # already share a projection.
        # PER-PASS `hide` (a mesh regex) and `frames` (an animation of that many frames, the model's own
        # clip). Needed for an animated part cut out of a model that also carries a body (the war
        # factory door: ABWARFACT_A8 holds MESH01 and MESH02 beside the DOOR mesh).
        p_hide = spec.get("hide") if isinstance(spec, dict) and spec.get("hide") else hide
        p_frames = int(spec.get("frames") or 1) if isinstance(spec, dict) else 1
        # `"hideBone": "<bone>"`: the pass hides that bone's meshes, as the body pass does with the retail turret bone (a REALLYDAMAGED model carries
        # its gun; the turret is its own sprite)
        p_hide_bone = spec.get("hideBone") if isinstance(spec, dict) and spec.get("hideBone") else None
        p_clip = (mdir / f"{mstem2}.w3d") if p_frames > 1 else None
        # `"occluder": "<hull model>"`: the hull is imported as a holdout so the part slides out of sight behind it (a garage door
        # rising into the roof), instead of floating over it. See blender_render_facings.py --occluder-model.
        occ = None
        bp = bool(isinstance(spec, dict) and (spec.get("occluder") or spec.get("borrowPivot") or spec.get("cutBelow") is not None))
        # `"cutBelow": <model z>`: render only the hull above that height, the part below held out; the pass is the building's upper layer, drawn by
        # an overlay above units in the doorway. See blender_render_facings.py --cut-below.
        cb = float(spec["cutBelow"]) if isinstance(spec, dict) and spec.get("cutBelow") is not None else None
        if isinstance(spec, dict) and spec.get("occluder"):
            ostem = str(spec["occluder"]).lower()
            occ = OUT_ROOT / "_models" / ostem / f"{ostem}.w3d"
            if not occ.is_file():
                result.setdefault("failed", []).append(f"{name}: occluder {spec['occluder']} not extracted ({occ})")
                continue
        ok, out = do_render(mdir, mstem2, sub / "render", pass_facings, size,
                            False, args.timeout, p_clip, p_hide, p_frames,
                            frame_clips=None,
                            frame_from=work / "render" / "render-meta.json", occluder=occ, borrow_pivot=bp, cut_below=cb, hide_bone=p_hide_bone)
        if not ok and p_clip is not None and "added no animation action" in out:
            # The motion is EMBEDDED in the model (a door, a construction site): no separate clip file exists, and
            # passing the model as its own clip adds no action. The renderer finds the embedded one with --anim-frames
            # alone (2026-11-15: ABBtCmdHQ_A7, _A7E and _A4 all failed this way until retried without the clip).
            p_clip = None
            ok, out = do_render(mdir, mstem2, sub / "render", pass_facings, size,
                                False, args.timeout, None, p_hide, p_frames,
                                frame_clips=None,
                                frame_from=work / "render" / "render-meta.json", occluder=occ, borrow_pivot=bp, cut_below=cb, hide_bone=p_hide_bone)
        if not ok:
            result.setdefault("failed", []).append(
                f"{name} (model {model_name}): {out.strip()[-200:]}")
            continue
        if occ is not None:
            clean_faint_alpha(sub / "render")
        sub_mask, _ = do_render(mdir, mstem2, sub / "mask", pass_facings,
                                size, True, args.timeout, p_clip, p_hide, p_frames,
                                frame_clips=None,
                                frame_from=work / "render" / "render-meta.json", borrow_pivot=bp, cut_below=cb, hide_bone=p_hide_bone)   # 2026-12-21: the mask turns about the SAME point as its colour pass; without it player colour was painted 1 to 30 px off the trim
        if isinstance(spec, dict) and spec.get("bake") is not None:
            # BAKED INTO THE BODY: the part is drawn by the building at all times (a closed door), so it
            # joins the body render before the crop box and the scale are taken and no sequence of its own
            # is written. The body's own render-meta is the camera both passes share.
            # `"bakeInto": "damaged"` marks the part for the damaged body only (the retail damaged door model).
            if spec.get("bakeInto") != "damaged":
                bake_over(work / "render", sub / "render" / ("facing-%04d.png" % int(spec["bake"])))
                result.setdefault("baked", []).append(name)
            continue
        extra.append((name, sub, sub_mask))

    if category == "infantry" and not args.stand_only:
        plan = load_sequence_map()
        objects = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"]
        obj = objects.get(entry.get("object") or "", {})
        for name in plan.get("order", []):
            if name == seq_name:
                continue
            spec = plan["sequences"].get(name) or {}
            clip = clip_for_conditions(obj, spec.get("conditions", []), models,
                                       int(spec.get("clip", 0)))
            if clip is None:
                result.setdefault("noClip", []).append(name)
                continue
            nframes = int(spec.get("frames", 1))
            # (2026-11-17): GENERALS_SEQ_FRAMES = a json file {sequence: frames} or {image: {sequence: frames}} overriding the plan's frame count, so
            # a long retail clip (a 6.7 s death) is sampled with enough frames instead of 8 stretched.
            if os.environ.get("GENERALS_SEQ_FRAMES"):
                ov = json.loads(pathlib.Path(os.environ["GENERALS_SEQ_FRAMES"]).read_text(encoding="utf-8"))
                ov = ov.get(image, ov) if isinstance(ov.get(image), dict) else ov
                if isinstance(ov.get(name), int):
                    nframes = ov[name]
                    result.setdefault("framesOverride", {})[name] = nframes
            sub = work / name
            ok, out = do_render(models, stem, sub / "render", facings, size,
                                False, args.timeout, clip, hide, nframes,
                                frame_clips=frame_clips)
            if not ok:
                result.setdefault("failed", []).append(
                    f"{name}: {out.strip()[-400:]}")
                continue
            sub_mask, _ = do_render(models, stem, sub / "mask", facings, size,
                                    True, args.timeout, clip, hide, nframes,
                                    frame_clips=frame_clips)
            extra.append((name, sub, sub_mask))

    body_box = content_union(work / "render",
                             work / "mask" if has_mask else None)
    if body_box is None:
        result.update(status="finish-failed", detail="body render is empty")
        return result
    box = content_union(
        work / "render", work / "mask" if has_mask else None,
        turret_dir / "render" if turret_ok else None,
        turret_dir / "mask" if turret_mask else None,
        *[s / "render" for _, s, _ in extra]) or body_box

    factor, why = scale_for(image, body_box, entry.get("actors"), category,
                            entry.get("object"), frame_dir=work / "render")
    result["scale"] = round(factor, 4)
    result["scaleReason"] = why
    result["box"] = list(box)
    box_arg = ",".join(str(v) for v in box)

    cmd = [sys.executable, str(HERE / "finish-sprite-sheet.py"),
           "--frames", str(work / "render"),
           "--image", image, "--sequence", seq_name, "--out", str(work),
           "--anchor", "origin", "--box", box_arg, "--scale", f"{factor:.6f}"]
    if has_mask:
        cmd += ["--mask", str(work / "mask")]
    if facings > 1:
        cmd += ["--facings", str(facings)]
    ok, out = run(cmd, 600)
    if not ok:
        result.update(status="finish-failed", detail=out[:300])
        return result

    done = [seq_name]

    # The turret pass: ONLY the turret sub-object, everything else a holdout so
    # occlusion still cuts it correctly. The engine takes QuantizedFacings from the
    # TURRET's own sequence (WithSpriteTurret.cs:100), so this must be the count the
    # turret was RENDERED at, `turret_facings`, and not the body's.
    #
    # For a vehicle the two are the same and nothing changes. For a STRUCTURE the body
    # is 1 and the turret is 32, and passing the body's count here emitted
    #     turret:  Length: 32   Facings: 1
    # which reads as a 32-frame ANIMATION on a single facing: the gun would cycle
    # through every angle on its own instead of pointing where it is aiming. Exactly
    # the bug the structure turret pass was added to fix, one step further on.
    if turret_ok:
        cmd = [sys.executable, str(HERE / "finish-sprite-sheet.py"),
               "--frames", str(turret_dir / "render"), "--image", image,
               "--sequence", "turret", "--out", str(turret_dir),
               "--facings", str(turret_facings),
               # THE SAME BOX AND THE SAME SCALE AS THE BODY. Anything else and
               # the turret is drawn at a different size or a different origin
               # from the hull it sits on.
               "--anchor", "origin", "--box", box_arg, "--scale", f"{factor:.6f}"]
        if turret_mask:
            cmd += ["--mask", str(turret_dir / "mask")]
        ok3, out3 = run(cmd, 600)
        if ok3:
            done.append("turret")
        else:
            result.setdefault("failed", []).append(
                f"turret finish: {out3.strip()[-200:]}")

    # DAMAGE STATES, and the mechanism is entirely engine-side.
    # `RenderSprites.NormalizeSequence` swaps any sequence for `damaged-<seq>`
    # at Heavy damage WHEN THE SEQUENCE EXISTS, so rendering the retail
    # REALLYDAMAGED model as `damaged-idle` is the whole job: no rules change,
    # no C#. Without it a unit that takes fire reverts to the OLD art
    # mid-fight, which is the regression ART-GAP item 3 describes.
    #
    # A TURRETED VEHICLE'S DAMAGE STATE IS ALSO SPLIT: `WithSpriteTurret`
    # normalizes its own sequence, so it looks for `damaged-turret` the same
    # way the body looks for `damaged-idle`. The `_D` model carries the same
    # turret bone as the healthy one; if a particular damaged model does not,
    # the split render fails on the missing bone and the damaged model is
    # rendered unsplit as `damaged-idle` alone (the healthy turret keeps
    # drawing on top, which is what happens today for everything).
    #
    # THE DAMAGED SHEET TAKES THE HEALTHY BODY'S SCALE FACTOR, never its own.
    # It is a different model with its own box and its own Offset (that is what
    # keeps it registered), but the same factor: the same unit must not change
    # size when it starts burning.
    if category in ("structure", "vehicle", "aircraft") and not args.skip_damaged:
        objs_d = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))["objects"]
        dm_list = (objs_d.get(entry.get("object") or "", {})
                   .get("damagedModels") or [])
        for dm in dm_list[:1]:                    # REALLYDAMAGED; RUBBLE is later work
            dstem = dm.lower()
            dmodels = OUT_ROOT / "_models" / dstem
            if not (dmodels / f"{dstem}.w3d").is_file():
                ok, out = run(["node", str(HERE / "extract-w3d-unit.mjs"),
                               "--out", str(dmodels), "--unit", dstem], 300)
                if not ok:
                    result.setdefault("failed", []).append(
                        f"damaged extract {dm}: {out.strip()[-200:]}")
                    continue
            ddir = work / "damaged-idle"
            dtdir = work / "damaged-turret"
            hide_healthy, hide = hide, damaged_hide_regex(hide, entry.get("object"))
            # GENERALS_DAMAGED_BORROW=1 renders the damaged passes on the healthy body's camera and pivot (--frame-from + --borrow-pivot), so the hull
            # does not jump when the unit is damaged. Each pass otherwise centres on its own visible geometry: the Robot Tank's damaged hull sat 4.2
            # model units (7.8 px) off the healthy one once its stock REALLYDAMAGED hide (TURRETUP09) applied
            # (roster/shadow-2026-11-24/damaged-pivot-shift-2026-11-24.txt).
            dkw = ({"frame_from": work / "render" / "render-meta.json", "borrow_pivot": True}
                   if os.environ.get("GENERALS_DAMAGED_BORROW") == "1" and (work / "render" / "render-meta.json").is_file() else {})
            # GENERALS_DAMAGED_PAD=<px>: with the borrowed camera, render the damaged passes on a canvas <px> larger on every side at the same px per
            # world unit, so a damaged model whose debris reaches past the healthy body's canvas is not cut off (china_shockwavereinforcedbunker:
            # nbbunker_d spans 56 x 68 world units against the body's 41 x 41).
            dpad = int(os.environ.get("GENERALS_DAMAGED_PAD") or 0) if dkw else 0
            dsize = size + 2 * dpad
            if dpad:
                dkw = dict(dkw, canvas_pad=dpad)
            split = bool(turret_name)
            ok, out = do_render(dmodels, dstem, ddir / "render", facings, dsize,
                                False, args.timeout, None, hide,
                                hide_bone=turret_name if split else None, **dkw)
            if not ok and split and "no bone named" in out.lower():
                # This _D model does not carry the healthy turret bone: render
                # it unsplit and let the healthy turret keep drawing on top.
                split = False
                ok, out = do_render(dmodels, dstem, ddir / "render", facings,
                                    dsize, False, args.timeout, None, hide, **dkw)
            if not ok:
                result.setdefault("failed", []).append(
                    f"damaged render: {out.strip()[-200:]}")
                continue
            dmask, _ = do_render(dmodels, dstem, ddir / "mask", facings, dsize,
                                 True, args.timeout, None, hide,
                                 hide_bone=turret_name if split else None, **dkw)
            for bname, bspec in baked_part_specs(image).items():
                # the damaged model has its own camera: shift the part by the difference of the two origins
                part_png = work / bname / "render" / ("facing-%04d.png" % int(bspec["bake"]))
                try:
                    mb = json.loads((work / "render" / "render-meta.json").read_text(encoding="utf-8"))["originPx"]
                    md = json.loads((ddir / "render" / "render-meta.json").read_text(encoding="utf-8"))["originPx"]
                except (OSError, ValueError, KeyError):
                    continue
                if part_png.is_file():
                    bake_over(ddir / "render", part_png, int(round(md[0] - mb[0])), int(round(md[1] - mb[1])))
                    result.setdefault("baked", []).append("damaged " + bname)
            dt_ok = dt_mask = False
            if split:
                # `turret_facings`, for the same reason as the healthy pass: a
                # structure's damaged turret still has to rotate even though its
                # damaged body is one facing.
                dt_ok, out = do_render(dmodels, dstem, dtdir / "render",
                                       turret_facings, dsize, False, args.timeout,
                                       None, hide, only_bone=turret_name, **dkw)
                if dt_ok:
                    dt_mask, _ = do_render(dmodels, dstem, dtdir / "mask",
                                           turret_facings, dsize, True, args.timeout,
                                           None, hide, only_bone=turret_name, **dkw)
                else:
                    result.setdefault("failed", []).append(
                        f"damaged turret render: {out.strip()[-200:]}")
            # ONE box across the damaged body and its turret, same rule as the
            # healthy pair: two passes of one model share one canvas.
            dbox = content_union(
                ddir / "render", ddir / "mask" if dmask else None,
                dtdir / "render" if dt_ok else None,
                dtdir / "mask" if dt_mask else None)
            if dbox is None:
                result.setdefault("failed", []).append("damaged render empty")
                continue
            dbox_arg = ",".join(str(v) for v in dbox)
            passes = [("damaged-idle", ddir, dmask)]
            if dt_ok:
                passes.append(("damaged-turret", dtdir, dt_mask))
            for seq_n, sdir, smask in passes:
                # The turret pass carries its own count; see the healthy turret
                # finish above. Same value for a vehicle, 32 against 1 for a
                # structure.
                seq_facings = (turret_facings if seq_n == "damaged-turret"
                               else facings)
                cmd = [sys.executable, str(HERE / "finish-sprite-sheet.py"),
                       "--frames", str(sdir / "render"), "--image", image,
                       "--sequence", seq_n, "--out", str(sdir),
                       "--anchor", "origin", "--box", dbox_arg,
                       "--scale", f"{factor:.6f}"]
                if seq_facings > 1:
                    cmd += ["--facings", str(seq_facings)]
                if smask:
                    cmd += ["--mask", str(sdir / "mask")]
                ok, out = run(cmd, 600)
                if ok:
                    done.append(seq_n)
                    result["damagedModel"] = dm
                else:
                    result.setdefault("failed", []).append(
                        f"{seq_n} finish: {out.strip()[-200:]}")

    # One stance is not a replacement: a soldier plays `run` whenever he moves and
    # `shoot` whenever he fires, and those keep the OLD art until they are
    # rendered too. Each finished sheet goes in its own subfolder so the sheets
    # and their yaml do not collide, and every one of them takes the shared
    # canvas and the shared scale.
    for name, sub, sub_mask in extra:
        cmd = [sys.executable, str(HERE / "finish-sprite-sheet.py"),
               "--frames", str(sub / "render"), "--image", image,
               "--sequence", name, "--out", str(sub), "--facings", str(facings),
               "--anchor", "origin", "--box", box_arg, "--scale", f"{factor:.6f}"]
        if sub_mask:
            cmd += ["--mask", str(sub / "mask")]
        ok, out = run(cmd, 600)
        if ok:
            done.append(name)
        else:
            result.setdefault("failed", []).append(f"{name}: {out.strip()[-400:]}")

    result.update(status="ok", teamColour=has_mask, sequences=done,
                  seconds=round(time.time() - started, 1))
    return result


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    # `naval` BELONGS IN THIS DEFAULT. It was missing until 2026-09-19 while
    # every other part of the pipeline already handled it (facing counts above,
    # BASE_YAW handling in the finisher), so a naval unit with a perfectly good
    # curated model was simply invisible to every default run. usa_battleship
    # (AVBattleSh) and usa_carrier (PSAirCarrier) both sat unrendered for that
    # reason alone, and nothing reported it, because "not in the work list" and
    # "nothing to do" look identical from outside.
    ap.add_argument("--category",
                    default="vehicle,aircraft,structure,infantry,naval",
                    help="comma separated")
    ap.add_argument("--facings", type=int, default=None)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--timeout", type=int, default=900)
    ap.add_argument("--force", action="store_true", help="re-do finished images")
    ap.add_argument("--refinish", action="store_true",
                    help="reuse the frames already on disk and only re-run the "
                         "finishing stage: crop box, scale, palette, sheet, "
                         "yaml. Rendering is hours and finishing is seconds, and "
                         "the crop box and the scale are finish-time decisions, "
                         "so a change to either must never cost a re-render.")
    ap.add_argument("--stand-only", action="store_true",
                    help="infantry: render only the stance, skipping run/shoot/die")
    ap.add_argument("--skip-damaged", action="store_true",
                    help="structures: skip the damaged-idle pass")
    ap.add_argument("--rehide", action="store_true",
                    help="re-do ONLY the images whose per-unit HideSubObject list "
                         "differs from the default, and force them. Use after "
                         "changing a hide list so a full batch is not repeated.")
    ap.add_argument("--all-confidence", action="store_true",
                    help="include WEAK matches, which have not been read")
    ap.add_argument("--image", default=None,
                    help="comma separated image names, or substrings, to restrict "
                         "the run to. Drive ONE unit end to end and look at it "
                         "before committing hours of Cycles to a batch.")
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--run", action="store_true")
    ap.add_argument("--self-check", action="store_true")
    args = ap.parse_args()

    if args.self_check:
        return self_check()

    categories = {c.strip() for c in args.category.split(",") if c.strip()}
    work = load_worklist(categories, not args.all_confidence)
    if args.rehide:
        work = [e for e in work if hide_regex(e.get("object")) != BASE_HIDE]
        args.force = True
        print(f"--rehide: {len(work)} image(s) carry a non-default hide list")
    if args.refinish:
        args.force = True
    if args.image:
        wanted = [s.strip().lower() for s in args.image.split(",") if s.strip()]
        work = [e for e in work
                if any(w == e["image"].lower() or w in e["image"].lower()
                       for w in wanted)]
        if not work:
            print(f"--image {args.image!r} matched nothing in the work list")
            return 1
        args.force = True
    if args.limit:
        work = work[:args.limit]

    models = {e["model"].lower() for e in work}
    print(f"categories   {', '.join(sorted(categories))}")
    print(f"confidence   {'ALL (includes unread WEAK)' if args.all_confidence else ', '.join(READY)}")
    print(f"images       {len(work)}")
    print(f"models       {len(models)}")
    if "infantry" in categories:
        print("\nnote: infantry are posed from their resting animation clip "
              "(_STA, then _STB, _IDA). Only the stance is rendered; walk, attack "
              "and death sequences are further work.")
    if not args.run or args.check:
        print("\n--check: nothing rendered. Re-run with --run.")
        for e in work[:12]:
            print(f"  {e['confidence']:8} {e['category']:10} {e['image'][:34]:34} "
                  f"{e['model']}")
        if len(work) > 12:
            print(f"  ... and {len(work) - 12} more")
        return 0

    OUT_ROOT.mkdir(parents=True, exist_ok=True)
    results = []
    for i, entry in enumerate(work, 1):
        print(f"[{i}/{len(work)}] {entry['image']} ({entry['model']})", flush=True)
        result = process(entry, args)
        results.append(result)
        print(f"    {result['status']}"
              + (f"  {result.get('seconds')}s" if result.get("seconds") else "")
              + (f"  {result.get('detail', '')[:120]}"
                 if result["status"] != "ok" else ""), flush=True)
        LOG.write_text(json.dumps(results, indent=1), encoding="utf-8")

    counts: dict[str, int] = {}
    for r in results:
        counts[r["status"]] = counts.get(r["status"], 0) + 1
    print("\n=== batch complete ===")
    for status, n in sorted(counts.items()):
        print(f"  {status:16} {n}")

    # NAME EVERY IMAGE THAT SHIPPED UNSCALED, because scale 1.0 is a legal value
    # and therefore silent. Round 40 found 45 of 171 installed images sitting at
    # exactly 1.000, drawing 102-170 px cells against a roster median of 40:
    # about four times their correct size, in every category, past every gate.
    # `scale_for` had computed a reason string for each of them and nothing ever
    # printed it. A defect that only shows up by eye needs to shout in the log.
    unscaled = []
    for entry in sorted(OUT_ROOT.iterdir()) if OUT_ROOT.is_dir() else []:
        meta = entry / f"{entry.name}.finish.json"
        if not meta.is_file():
            continue
        try:
            data = json.loads(meta.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        if abs(data.get("scale", 1.0) - 1.0) < 1e-9:
            unscaled.append((entry.name, data.get("cell"),
                             data.get("scaleReason", "")))
    if unscaled:
        # ASCII ONLY. Windows redirects this stdout as cp1252, and a `⚠`
        # here raised UnicodeEncodeError and took the whole batch down at the
        # summary, AFTER every unit had rendered successfully.
        print(f"\n  !! {len(unscaled)} image(s) SHIPPED AT SCALE 1.000, i.e. the raw "
              f"render size, roughly 4x too large:")
        for name, cell, why in unscaled:
            print(f"      {name:<34} cell {str(cell):<12} {why}")
        print("    Fix: give the image a same-model sibling that has a measured "
              "target, or add a curated")
        print("    entry to roster/sprite-target-overrides.json and re-run "
              "tools/compare-sprite-scale.py --apply.")

    print(f"\nlog: {LOG}")
    return 0 if counts.get("ok") else 1


def self_check() -> int:
    failures = 0
    print("self-check:")
    checks = [("blender is where the driver expects", BLENDER.is_file()),
              ("the work list exists", MAP_JSON.is_file())]
    if MAP_JSON.is_file():
        veh = load_worklist({"vehicle"}, True)
        checks.append(("vehicle work list is non-empty", len(veh) > 0))
        checks.append(("every entry has a model",
                       all(e.get("model") for e in veh)))
        checks.append(("only ready confidences are included",
                       all(e["confidence"] in READY for e in veh)))
        icons = load_worklist({"icononly"}, True)
        checks.append(("icon-only images are never queued", len(icons) == 0))

        # EXTRA-PASS CONFIG. These tables are hand-edited JSON and a typo in one
        # currently surfaces as a failed pass deep inside a long batch, long
        # after the run started. Cheap to assert here instead.
        known = {e["image"] for e in load_worklist(
            {"vehicle", "aircraft", "structure", "infantry", "naval"}, True)}
        tp, mp = load_extra_turret_passes(), load_extra_model_passes()
        checks.append(("every extraTurretPasses image is in the work list",
                       all(i in known for i in tp)))
        checks.append(("every extraModelPasses image is in the work list",
                       all(i in known for i in mp)))
        checks.append((
            "every turret pass names a bone",
            all(isinstance(v, str) or (isinstance(v, dict) and v.get("bone"))
                or (isinstance(v, dict) and v.get("hideBone"))
                for tbl in tp.values() for v in tbl.values())))
        checks.append((
            "every model pass names a model",
            all(isinstance(v, str) or (isinstance(v, dict) and v.get("model"))
                for tbl in mp.values() for v in tbl.values())))
        # A model pass on a STRUCTURE must not silently inherit 32 facings; the
        # War Factory crane is one facing and six frames. See the comment at the
        # pass loop for why this asymmetry exists.
        by_img = {e["image"]: e for e in load_worklist(
            {"vehicle", "aircraft", "structure", "infantry", "naval"}, True)}
        checks.append((
            "structure model passes do not pin 32 facings by accident",
            all(not (by_img.get(i, {}).get("category") == "structure"
                     and isinstance(v, dict) and v.get("facings") == 32)
                for i, tbl in mp.items() for v in tbl.values())))
    # THE FOOTPRINT RULE, pinned so nobody re-derives it: a structure is fitted to the isometric
    # width of its footprint, (W + H) * 48 / sqrt(2), not to W * 48.
    checks.append(("a 3x3 footprint fits 204 px wide",
                   round(structure_target_width((3, 3))) == 204))
    checks.append(("a 4x3 footprint fits 238 px wide (the War Factory)",
                   round(structure_target_width((4, 3))) == 238))
    checks.append(("a 2x3 footprint fits 170 px wide (the power plant)",
                   round(structure_target_width((2, 3))) == 170))
    checks.append(("the width depends on H, not on W alone",
                   structure_target_width((4, 3)) > structure_target_width((4, 2))))
    checks.append(("a shared sheet is fitted to the base building, not its ShockWave variant",
                   building_dimensions(["usa_shockwavewarfactory", "usa_warfactory"]) == (4, 3)))
    for label, ok in checks:
        print(f"  {'ok  ' if ok else 'FAIL'} {label}")
        failures += 0 if ok else 1
    print(f"  {failures} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
