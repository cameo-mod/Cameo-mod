#!/usr/bin/env python3
"""Render one W3D model to a set of OpenRA facing frames. RUNS INSIDE BLENDER.

Stage 2 of the render pipeline in `roster/MEGAPLAN-art-pipeline.md`. Invoke through
`tools/render-unit-sprites.ps1`, or directly:

    blender -b -P tools/blender_render_facings.py -- \
        --model <path.w3d> --out <dir> [--facings 32] [--classic] \
        [--pitch 33.0] [--size 128] [--yaw-offset 0] [--ortho-pad 1.15]

Everything after the bare `--` is ours; Blender ignores it.

WHY THE ANGLES ARE NOT EVENLY SPACED
------------------------------------
Cameo's Generals vehicle sequences declare `Facings: 32` with `UseClassicFacings: True`.
That is NOT 32 steps of 11.25 degrees. `OpenRA.Mods.Cnc/Util.cs:31-37` gives the actual
facing of each sprite frame as a table in WAngle units (1024 = 360 degrees):

    0, 40, 74, 112, 146, 172, 200, 228, 256, 284, 312, 340, 370, 402, 436, 472,
    512, 552, 588, 626, 658, 684, 712, 740, 768, 796, 824, 852, 882, 914, 948, 984

which is 0deg, 14.06deg, 26.02deg, 39.375deg, ... Frames bunch differently near the
cardinals than near the diagonals. **Rendering 32 evenly spaced angles produces a unit
that visibly snaps and lags as it turns**, because every frame is shown for a facing
range it was not drawn for. `ClassicSpriteSequence.cs:39` also refuses
`UseClassicFacings` on anything except 32 facings, so the table applies there and
nowhere else. Use `--classic` for those sequences and plain spacing otherwise.

THE CAMERA
----------
Cameo declares `MapGrid: Type: Rectangular` in `mod.yaml`, so it uses the flat
C&C1 / Red Alert 1 projection, NOT the 2:1 isometric grid of Tiberian Sun and Red
Alert 2. Almost every Blender "isometric sprite" addon assumes 2:1 isometric and is
wrong here.

The camera is ORTHOGRAPHIC, elevated `--pitch` degrees above the horizontal and
looking at the origin. The model is rotated about Z for each facing while the camera
and lights stay put, so lighting is identical across frames. That is what makes the
set frame-consistent, and it is the property no diffusion model can offer.

`--pitch` default 40.0 is NOT a taste call. It is the engine's own constant:

    OpenRA.Mods.Common/Traits/BodyOrientation.cs:24
        public readonly WAngle CameraPitch = WAngle.FromDegrees(40);

`mods/cameo/rules/defaults.yaml:12-13` puts `BodyOrientation:` on `^SpriteActor` with no
`CameraPitch`, so every Cameo sprite actor takes 40, and nothing under
`ContentPacks/Generals/` overrides it. `BodyOrientation.LocalToWorld` foreshortens the Y
axis by `CameraPitch.Sin()` when projecting model-local offsets, so **turret and muzzle
attachment points are already computed as if the art were drawn at 40 degrees.** Render
at another pitch and the turret will not sit where the engine draws its muzzle flash.

MODEL ORIENTATION
-----------------
W3D models do not agree on which axis is "forward". `--yaw-offset` rotates every frame
by a constant so frame 0 can be made to face the direction OpenRA expects. Check frame
0 by eye before trusting a batch; getting this wrong yields a set that looks right in
isolation and drives sideways in game.
"""

import argparse
import json
import math
import os
import re
import sys

import bpy

# OpenRA.Mods.Cnc/Util.cs:31-37. WAngle units, 1024 = 360 degrees.
# A framing pose wider than this many times the un-posed model is not a body.
# Two retail death clips stretch the skinned mesh across ~1,780 units.
POSE_SANITY = 4.0

CLASSIC_SPRITE_FACINGS = [
    0, 40, 74, 112, 146, 172, 200, 228, 256, 284, 312, 340, 370, 402, 436, 472,
    512, 552, 588, 626, 658, 684, 712, 740, 768, 796, 824, 852, 882, 914, 948, 984,
]


def parse_args():
    argv = sys.argv
    argv = argv[argv.index("--") + 1:] if "--" in argv else []
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--model", required=True, help="path to the .w3d file")
    ap.add_argument("--out", required=True, help="output directory for the frames")
    ap.add_argument("--facings", type=int, default=32)
    ap.add_argument("--classic", action="store_true",
                    help="use the non-uniform 32-facing table (Facings: 32 + UseClassicFacings)")
    ap.add_argument("--pitch", type=float, default=40.0,
                    help="camera elevation above horizontal, degrees. 40 is the engine's "
                         "own BodyOrientation.CameraPitch default; do not change it lightly.")
    ap.add_argument("--size", type=int, default=128, help="square render size in pixels")
    ap.add_argument("--yaw-offset", type=float, default=0.0,
                    help="constant yaw added to every facing, to fix model forward axis")
    ap.add_argument("--canvas-pad", type=int, default=0, help="with --frame-from: render on a canvas this many px larger on every side with the same px per world unit (--size must be the borrowed size + 2 x pad)")
    ap.add_argument("--frame-from", default=None,
                    help="path to another pass's render-meta.json; borrow its "
                         "ortho scale and centre instead of framing this model "
                         "against its own silhouette. For bolt-on attachments "
                         "that belong to a different model's hull.")
    ap.add_argument("--ortho-pad", type=float, default=1.15,
                    help="orthographic scale multiplier around the model bounds")
    ap.add_argument("--samples", type=int, default=32, help="EEVEE/Cycles samples")
    ap.add_argument("--denoise", default="off", choices=("on", "off"),
                    help="Cycles denoising. DEFAULT OFF, and that is a "
                         "correctness call, not a speed one: the denoiser "
                         "invents low-level ALPHA far outside the model. On the "
                         "ECM tank it smeared alpha 33 px past the hull, across "
                         "the whole frame width, which made the sprite's content "
                         "box the entire 128 px frame and shrank the finished "
                         "unit to a third of its correct size. Invisible in a "
                         "render, fatal to anything that measures one.")
    ap.add_argument("--animation", default=None,
                    help="path to a W3D animation clip to pose the skeleton with. "
                         "Without one a skinned model renders in BIND POSE, which "
                         "for infantry is a T-pose.")
    ap.add_argument("--anim-range", default=None,
                    help="LO,HI frame window to sample within the action. "
                         "An embedded action is often several motions end to "
                         "end; without this, --anim-frames spreads evenly "
                         "across all of them and mixes a deploy into a spin.")
    ap.add_argument("--anim-frames", type=int, default=1,
                    help="how many poses to sample evenly across the clip. 1 gives "
                         "a single stance (an OpenRA `stand` sequence); more gives "
                         "an animated sequence of Length N per facing.")
    ap.add_argument("--time-of-day", default="afternoon",
                    choices=sorted(GAME_LIGHTING),
                    help="which GameData.ini lighting preset to use. afternoon is "
                         "the daytime default and the only one with all three "
                         "lights defined.")
    ap.add_argument("--frame-clips", default=None,
                    help="comma separated animation clips to include when "
                         "MEASURING the frame, on top of --animation. An "
                         "infantry model's run and death cycles reach well "
                         "outside its bind pose, so a frame measured from one "
                         "pose clips the others. Every sequence of one unit "
                         "must be given the SAME list, because that is what "
                         "makes them share a camera: same inputs, same framing, "
                         "so the finished sheets stay registered to each other "
                         "and can share one canvas.")
    ap.add_argument("--only-bone", default=None,
                    help="comma-separated; render ONLY meshes parented to these bones or any of "
                         "its descendants, everything else a holdout. This is what "
                         "a turret pass needs: `Turret = Turret01` in the retail "
                         "Draw state names a BONE, and the barrel is a SEPARATE "
                         "mesh hanging off it.")
    ap.add_argument("--hide-bone", default=None,
                    help="hide the meshes parented to this bone or any of its "
                         "descendants. The body pass of a turret split.")
    ap.add_argument("--shrink-bone", default=None,
                    help="comma-separated bone names (exact, case-insensitive): scale those bones to a point in every sampled pose of the clip, so the "
                         "vertices skinned to them collapse and vanish. For a prop that is SKIN WEIGHT on the body mesh and so cannot be hidden with "
                         "--hide-bone (that hides whole meshes parented to a bone), for example the hacker's laptop case (BONE_CASE_MAIN, BONE_CASE_LID) "
                         "in a thrown clip. Applies to the whole clip rendered; render another clip without it to keep the prop there. Needs --animation.")
    ap.add_argument("--borrow-pivot", action="store_true",
                    help="with --frame-from: turn about the borrowed hull's `pivot` (recorded in its render-meta.json) instead of this model's "
                         "own vertex middle. For a small separate part (a garage door) that must land where the hull puts it. Off by default: "
                         "every older pass (make sites, rods, upgrades) keeps the pivot it was registered with.")
    ap.add_argument("--marker", action="append", default=[],
                    help="x,y,z,size,r,g,b (repeatable): add a bright cube at that MODEL-SPACE point, turned with the model. For checking where a "
                         "bone or a retail coordinate lands in the render: --marker 36.9,-30.6,18.5,3,1,0,1. "
                         "A6: @BONE,size,r,g,b[,dx,dy,dz] puts the cube at that armature bone's head (rest pose, model space) plus an optional model-space offset: "
                         "--marker @MUZZLE01,2,1,0,0")
    ap.add_argument("--occluder-model", default=None,
                    help="a second .w3d imported as a HOLDOUT: it is never drawn but it hides what stands behind it. For a bolt-on part "
                         "rendered from its own model (a garage door) that has to slide out of sight behind the hull: "
                         "--model ABWARFACT_A8 --occluder-model ABWARFACT. Pair it with --frame-from so both share one camera and pivot.")
    ap.add_argument("--cut-below", type=float, default=None,
                    help="render only geometry above this world height (model units); the part below each mesh is a holdout. The upper "
                         "layer of a factory split: roof and arch tops drawn over units in the doorway. Use --cut-below=<z>.")
    ap.add_argument("--bone-report", default=None,
                    help="regex of armature bone names; writes <out>/bones.json with each matching bone's render-pixel position per output frame "
                         "(and its position moved 1 unit along world X, Y, Z) for 2D effect placement, e.g. --bone-report \"(?i)FX\\d\"")
    ap.add_argument("--occluder-frame", default=None,
                    help="keep the --occluder-model's own action (evaluated at --action-frame); default: its action is dropped (rest pose)")
    ap.add_argument("--screen-true-facings", action="store_true",
                    help="render each facing at the ground yaw whose DRAWN heading equals the facing's screen angle (OpenRA moves units at the "
                         "uncompressed screen angle; without this a diagonal facing draws up to about 10 degrees off its travel at pitch 40)")
    ap.add_argument("--mesh-report", default=None,
                    help="regex of mesh names; writes <out>/meshes.json with each one's world bounds and ground-level x,y extent (model units)")
    ap.add_argument("--hide-untextured", action="store_true",
                    help="hide every mesh whose materials carry no image texture (the _A4 sites' white placeholder boxes)")
    ap.add_argument("--allow-embedded-sampling", action="store_true",
                    help="allow --anim-frames on an embedded action (it draws action frames 1..N; only to reproduce an old sheet)")
    ap.add_argument("--action-frame", type=int, default=None,
                    help="render the one output frame at scene frame F, evaluating the model's own embedded action there (visibility keys "
                         "included); for exact frames of an _A4 construction fence. One facing, no --anim-frames.")
    ap.add_argument("--freeze-action", type=int, default=None,
                    help="2026-12-21: pose the model as its own embedded action draws it at scene frame F (transforms, bone poses and mesh visibility), then drop the "
                         "action, so one run renders all facings of that exact frame (--action-frame allows one facing a run). Not with --animation or --action-frame.")
    ap.add_argument("--ground-holdout", type=float, default=None,
                    help="a large horizontal HOLDOUT plane at this world height (model units, 0 = the ground), so whatever an embedded "
                         "action carries below it is hidden at every frame (the _A4 construction sites rise out of the ground; --cut-below "
                         "splits meshes at rest, before the action moves them, so it cannot do this).")
    ap.add_argument("--occluder-sink", type=float, default=0.0,
                    help="lower the --occluder-model by this many model units (the building under construction behind its fence)")
    ap.add_argument("--sink", type=float, default=0.0,
                    help="lower the model by this many model units before --cut-below (stock ADJUST_HEIGHT_BY_CONSTRUCTION_PERCENT: "
                         "GeometryHeight x (1 - percent)); use with --cut-below=0 and --frame-from/--borrow-pivot of the idle pass.")
    ap.add_argument("--pivot-xy", default=None,
                    help="turn about this model-space point x,y (the height stays the borrowed or own pivot's): a TURRET pass rendered about its own stock bone, "
                         "so the sheet only rotates and the engine's Turreted Offset (the bone's position from the body pivot) places it. With --frame-from the camera "
                         "moves with the pivot, so the bone lands on the same origin pixel as the body's pivot does.")
    ap.add_argument("--rotate-bone", default=None,
                    help="reference render: rotate the meshes on these bones (and children) about the vertical axis through the FIRST named bone's head by --rotate-deg "
                         "(degrees, counter-clockwise from above): the complete retail model with its turret turned against the hull.")
    ap.add_argument("--rotate-deg", type=float, default=0.0)
    ap.add_argument("--attach-model", default=None,
                    help="reference render: import this SECOND model (the Avenger turret AVAVNGER_G) with its origin at --attach-bone of the first (hull FIREPOINT01) and turn it --attach-deg about its own TURRET01 bone.")
    ap.add_argument("--attach-bone", default="FIREPOINT01")
    ap.add_argument("--beam", action="append", default=[],
                    help="x1,y1,z1,x2,y2,z2,radius,r,g,b (MODEL space, repeatable): an emissive cylinder named BEAMn between the two points, turned with "
                         "the model and z-buffered with it (a laser line against the hull that hides it).")
    ap.add_argument("--place-model", action="append", default=[],
                    help="stock reference: PATH|x|y|z|deg (repeatable): import another model with its origin at this MODEL-SPACE point of the first model, "
                         "turned deg degrees counter-clockwise about its own origin; it turns with the first model and is z-buffered with it "
                         "(the stock jet inside the stock airfield at a traced tick).")
    ap.add_argument("--attach-deg", type=float, default=0.0)
    ap.add_argument("--top-mask", type=float, default=None,
                    help="render a mask of the UP-FACING surfaces instead of the colours: every surface whose world normal z is above this "
                         "(0 to 1, 0.6 is a good start) is white, the rest black, no lighting. Used to put snow on the tops of a model.")
    ap.add_argument("--shadow-drop-low", type=float, default=None,
                    help="with --shadow-only, faces of any direction lying wholly at or below this height cast nothing (floors, rims, ground sheets)")
    ap.add_argument("--shadow-drop-flat", type=float, default=None, metavar="Z",
                    help="with --shadow-only: flat faces no higher than world height Z cast nothing")
    ap.add_argument("--shadow-only", default=None, metavar="X,Y,Z[,SOFT_DEGREES]",
                    help="draw ONLY the model's shadow on the ground plane z=0, as alpha: the model is unseen but casts, one soft sun travelling along X,Y,Z")
    ap.add_argument("--only", default=None,
                    help="render ONLY meshes matching this regex, with everything "
                         "else turned into a holdout so occlusion is preserved. "
                         "Used to render the HOUSECOLOR team-colour mask: "
                         "--only \"(?i)housecolor\"")
    # `^headlight` is a CURATED DECISION, added Round 40, and the reasoning has to
    # stay attached to it because retail does not state this one.
    #
    # A `HEADLIGHT*` mesh is the light BEAM, not the lamp. Measured across the 19
    # models that carry one: on 17 of them the mesh is 0.45x to 2.28x the size of
    # the entire rest of the body (`uvcombike` 32.9 units against a 14.4 unit
    # chassis), which is a cone of light, not a bulb. Only `nvgatttank` and
    # `avthundrblt` have a real lamp, a 0.5 to 0.76 unit cube that is sub-pixel at
    # sprite scale either way.
    #
    # Because the beam sits inside the camera frame, it INFLATES the frame and the
    # unit is then scaled down to fit. Six models render at 43% to 66% of the size
    # they should: avhummer 2.34x too small, uvcombike 2.27x, uvrockbug 2.15x,
    # uvbattbus 1.89x, avsentry 1.51x, nvloutpost 1.50x. Data in
    # `roster/frame-inflation.json`.
    #
    # RETAIL DOES NOT CONFIRM THIS AND THAT IS THE HONEST CAVEAT.
    # `roster/generals-objects.json` holds 32 distinct `HideSubObject` names across
    # the 123 objects that use the mechanism and HEADLIGHT is not one of them, so
    # Generals must gate the beam some other way, presumably a day/night draw
    # condition the W3D importer never sees. Hiding it is a judgement: a single
    # static daytime top-down sprite cannot represent geometry that only exists at
    # night, and drawing it costs up to 2.34x of the unit's size.
    #
    # NEVER ADD `HOUSECOLOR*` HERE. It is the team-colour source and hiding it
    # costs the unit its player colour.
    ap.add_argument("--hide",
                    default=r"(?i)(fx\d*$|smoke\d*$|muzzle|^pickbox|^boundingbox"
                            r"|^bbox|^box\d*$|^shadow|^collision|^headlight)",
                    help="regex; mesh names matching it are excluded from the render "
                         "(effect meshes). HOUSECOLOR* must NOT match.")
    ap.add_argument("--hide-fullname", default=None,
                    help="2026-11-29 (door stock depth): regex matched against the FULL Blender object name, duplicate suffix kept (.001), so one model's "
                         "mesh can be hidden while a placed copy of a same-named mesh stays (the airfield's HOUSECOLOR01 against the jet's HOUSECOLOR01.002). "
                         "Added to --hide, which matches names with the suffix stripped.")
    ap.add_argument("--thicken", default=None, metavar="REGEX:FACTOR",
                    help="2026-12-24 (thin barrels at game size): meshes whose name (suffix stripped) matches REGEX are scaled by FACTOR across their longest axis, "
                         "about their own centre line, so the ends stay where they are. Off by default.")
    ap.add_argument("--engine", default="CYCLES",
                    help="CYCLES (safe headless) or BLENDER_EEVEE_NEXT (faster, needs a GPU context)")
    ap.add_argument("--device", default="CPU", choices=("CPU",),
                    help="Cycles device. The processor only: set on the scene and printed in the log.")
    ap.add_argument("--heading-report", action="store_true", help="write <out>/heading.json: the drawn angle of the model's forward line in every frame")
    return ap.parse_args(argv)


# Data/INI/GameData.ini, TerrainObjectsLighting<TimeOfDay>{,2,3}. Each entry is
# (direction the light travels, diffuse RGB 0-255); the second value is the single
# ambient RGB. Afternoon is the daytime default and is what a unit sprite wants.
GAME_LIGHTING = {
    "afternoon": ([((-0.81, 0.38, -0.45), (255, 255, 255)),
                   ((0.79, 0.62, 0.00), (60, 60, 80)),
                   ((0.81, -0.48, -0.34), (30, 30, 20))],
                  (56, 52, 44)),
    "morning": ([((-0.96, 0.05, -0.29), (230, 179, 153))], (128, 102, 77)),
    "evening": ([((-1.0, 0.0, -0.2), (153, 128, 102))], (64, 59, 51)),
    "night": ([((-1.0, 1.0, -2.0), (51, 51, 77))], (26, 26, 39)),
}


def import_animation(path):
    """Load a W3D animation clip onto the already-imported skeleton.

    A clip is a separate archive entry named after the clip rather than the
    skeleton: `NICNSC_SKL.NICNSC_STA` is the file `nicnsc_sta.w3d`. Importing one
    creates an action and assigns it to the armature. Without it the model stays
    in BIND POSE, which for infantry is a T-pose with the rifle floating beside
    the soldier on an unposed BONE-GUN.
    """
    before = {a.name for a in bpy.data.actions}
    import_w3d(path)
    new = [a for a in bpy.data.actions if a.name not in before]
    if not new:
        raise SystemExit(f"{path} added no animation action")
    return new[0]


def sample_poses(armature, count, frame_range=None):
    """Read `count` poses evenly spaced across the armature's action.

    Returns a list of {bone name: (location, quaternion, scale)}. Sampled up front
    because the bake rewrites the armature's own action, so the source poses have
    to be captured before they are overwritten.

    `frame_range` narrows the sampling to part of the clip. A model's embedded
    action is often SEVERAL motions end to end, and sampling evenly across all
    of it mixes them. `uvradarvan.w3d` is the worked example: its UVRADARVAN
    action runs frames 1-79 and begins by RAISING the dish before it spins, so
    asking for 8 poses over the whole clip produced frames with the dish
    floating in mid-air above the van. A spinner wants only the spinning part.
    """
    if armature is None or count <= 1 or not armature.animation_data \
            or not armature.animation_data.action:
        return [None]

    action = armature.animation_data.action
    lo, hi = (int(v) for v in action.frame_range)
    if frame_range:
        want_lo, want_hi = (int(v) for v in frame_range)
        # clamp into the action, and refuse to invert
        lo, hi = max(lo, want_lo), min(hi, want_hi)
        if hi < lo:   # a single frame (f,f) is allowed
            raise SystemExit(f"--anim-range {want_lo},{want_hi} leaves no frames "
                             f"inside the action's {action.frame_range}")
    poses = []
    for i in range(count):
        frame = lo if count == 1 else lo + round(i * (hi - lo) / count)
        bpy.context.scene.frame_set(frame)
        snapshot = {}
        for bone in armature.pose.bones:
            snapshot[bone.name] = (
                tuple(bone.location),
                tuple(bone.rotation_quaternion),
                tuple(bone.scale))
        poses.append(snapshot)
    return poses


def apply_pose(armature, pose, frame):
    """Set and key one sampled pose on every bone at the given output frame."""
    for bone in armature.pose.bones:
        snapshot = pose.get(bone.name)
        if snapshot is None:
            continue
        bone.location = snapshot[0]
        bone.rotation_mode = "QUATERNION"
        bone.rotation_quaternion = snapshot[1]
        bone.scale = snapshot[2]
        bone.keyframe_insert(data_path="location", frame=frame)
        bone.keyframe_insert(data_path="rotation_quaternion", frame=frame)
        bone.keyframe_insert(data_path="scale", frame=frame)


def facing_angles(n, classic):
    """Yield (frame_index, yaw_degrees) in the order OpenRA expects the frames."""
    if classic:
        if n != 32:
            raise SystemExit("--classic is only valid with --facings 32 "
                             "(ClassicSpriteSequence.cs:39 enforces the same rule)")
        return [(i, w * 360.0 / 1024.0) for i, w in enumerate(CLASSIC_SPRITE_FACINGS)]
    return [(i, i * 360.0 / n) for i in range(n)]


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def import_w3d(path):
    # The OpenSAGE plugin registers as io_mesh_w3d. Its operator name has moved
    # between releases, so try the known spellings and fail with a clear message
    # rather than a bare AttributeError.
    # Enable it here rather than relying on saved preferences, so a clean profile or
    # a different machine still works. Verified name on 0.7.2 / Blender 5.2.1.
    try:
        import addon_utils
        addon_utils.enable("io_mesh_w3d", default_set=True, persistent=True)
    except Exception as exc:                      # noqa: BLE001 - reported below
        print(f"note: could not enable io_mesh_w3d automatically ({exc})")

    candidates = [
        ("import_mesh", "westwood_w3d"),          # 0.7.2
        ("import_mesh", "w3d"),
        ("import_scene", "w3d"),
    ]
    for mod, op in candidates:
        group = getattr(bpy.ops, mod, None)
        fn = getattr(group, op, None) if group else None
        if fn is None:
            continue
        fn(filepath=path)
        return
    raise SystemExit(
        "Could not find the W3D import operator. Is io_mesh_w3d installed and enabled?\n"
        "Install: blender --command extension install-file -r user_default <io_mesh_w3d.zip>\n"
        "or enable 'Import-Export: Westwood 3d (.w3d)' in Preferences > Add-ons.")


def scene_bounds():
    """World-space bounding box of every VISIBLE mesh, as (min, max) tuples.

    `hide_render` meshes are excluded, and that changes the framing. The
    `--hide` regex drops effect and helper geometry (muzzle flashes, PICKBOX
    collision boxes, per-unit `HideSubObject` lists), and several of those are
    much larger than the unit: the Humvee's hidden upgrade turret stretched its
    bounding box to 63.5 units against a body that draws far shorter, so the
    camera framed empty space and the finished sprite came out at a fraction of
    its correct size.

    IT IS DELIBERATE THAT BONE SELECTION RUNS AFTER THIS. `--only-bone` and
    `--hide-bone` split one model into a body pass and a turret pass, and those
    two MUST share a camera or the turret does not sit on the hull. Bounds are
    taken over everything both passes draw between them, before either is
    narrowed, so the projection is identical for both.
    """
    lo = [float("inf")] * 3
    hi = [float("-inf")] * 3
    for ob in bpy.context.scene.objects:
        if ob.type != "MESH" or ob.hide_render:
            continue
        for corner in ob.bound_box:
            world = ob.matrix_world @ __import__("mathutils").Vector(corner)
            for i in range(3):
                lo[i] = min(lo[i], world[i])
                hi[i] = max(hi[i], world[i])
    if lo[0] == float("inf"):
        raise SystemExit("no mesh objects after import; the model failed to load")
    return lo, hi


def visible_points():
    """Every VERTEX of every visible mesh, in world space, as an (N, 3) array.

    MODULE LEVEL ON PURPOSE, and this is the fix for a defect that survived three
    rounds. The turntable pivot used to be derived from `scene_bounds()` while the
    framing sweep was derived from this, and the two disagree: `scene_bounds` is
    the AABB of each mesh's transformed `bound_box` corners, which is a LOOSE
    bound for any rotated object. Round 37 moved the sweep onto vertices to fix
    five infantry deaths and left the render on the box.

    The gap that opened is not cosmetic. On `uvlitetank.w3d` it is 8.975 world
    units in Z: the box bottoms out at -8.85 while the lowest real vertex is at
    +0.12. Two things follow, and both were measured before they were fixed:

      * the render spins about a point 8.975 units below the sweep's, so geometry
        lands `8.975 * cos(40) = 6.875` world units, 22.9 px, off where the sweep
        predicted. `gla_scorpiontank` clipped its turret on the TOP edge at
        facings 0, 1, 2, 30 and 31, predicted exactly before it was looked at;
      * `finish-sprite-sheet.py --anchor origin` builds the sequence `Offset:`
        from `originPx`, the projection of the RENDER pivot, and its docstring
        calls that "the model's ground centre". With a gap it is NOT the ground
        centre, it is D_z below the lowest vertex, so the engine draws the unit
        that far too high and it FLOATS.

    A horizontal gap is worse than a vertical one because it ROTATES with facing,
    so the unit wobbles as it turns: 4.21 px on the gattling cannons, 3.58 px on
    the helixes, 2.77 px on the chinook.

    ONE definition now serves the pivot, the sweep and the anchor, so they cannot
    drift apart again. Do not re-derive any of them from `scene_bounds()`.
    """
    import numpy as np
    depsgraph = bpy.context.evaluated_depsgraph_get()
    chunks = []
    for ob in bpy.context.scene.objects:
        if ob.type != "MESH" or ob.hide_render:
            continue
        evaluated = ob.evaluated_get(depsgraph)
        mesh = evaluated.to_mesh()
        if mesh.vertices:
            raw = np.empty(len(mesh.vertices) * 3, dtype=np.float64)
            mesh.vertices.foreach_get("co", raw)
            local = raw.reshape(-1, 3)
            m = np.array(evaluated.matrix_world.to_4x4())
            world = local @ m[:3, :3].T + m[:3, 3]
            chunks.append(world)
        evaluated.to_mesh_clear()
    if not chunks:
        raise SystemExit("no visible mesh vertices to frame")
    return np.concatenate(chunks)


def turntable_pivot():
    """(cx, cy, cz) the turntable spins about: mid X/Y, LOWEST Z, from vertices.

    Must stay identical to what the framing sweep uses, which is why both call
    `visible_points()`. See its docstring for what happens when they diverge.
    """
    pts = visible_points()
    return (float((pts[:, 0].min() + pts[:, 0].max()) / 2.0),
            float((pts[:, 1].min() + pts[:, 1].max()) / 2.0),
            float(pts[:, 2].min()))


def freeze_action(frame):
    """Hold every object and bone where the embedded action has it at `frame`, visibility included, then remove the action (--freeze-action)."""
    scene = bpy.context.scene
    scene.frame_set(frame)
    bpy.context.view_layer.update()
    saved = []
    for ob in list(scene.objects):
        bones = None
        if ob.type == "ARMATURE":
            bones = {pb.name: (pb.location.copy(), pb.rotation_quaternion.copy(), pb.rotation_euler.copy(), pb.scale.copy()) for pb in ob.pose.bones}
        saved.append((ob, ob.location.copy(), ob.rotation_euler.copy(), ob.rotation_quaternion.copy(), ob.scale.copy(), ob.hide_render, ob.hide_viewport, bones))
    if not any(ob.animation_data or (ob.data is not None and getattr(ob.data, "animation_data", None)) for ob, *_ in saved):
        raise SystemExit("--freeze-action: the model carries no embedded action")
    for ob, *_ in saved:
        ob.animation_data_clear()
        if ob.data is not None and hasattr(ob.data, "animation_data_clear"):
            ob.data.animation_data_clear()
    for ob, loc, eul, quat, scale, hide_r, hide_v, bones in saved:
        ob.location, ob.rotation_euler, ob.rotation_quaternion, ob.scale = loc, eul, quat, scale
        ob.hide_render, ob.hide_viewport = hide_r, hide_v
        for name, (b_loc, b_quat, b_eul, b_scale) in (bones or {}).items():
            pb = ob.pose.bones[name]
            pb.location, pb.rotation_quaternion, pb.rotation_euler, pb.scale = b_loc, b_quat, b_eul, b_scale
    bpy.context.view_layer.update()
    print(f"froze the embedded action at frame {frame} ({len(saved)} object(s))")


def main():
    args = parse_args()
    # Blender resolves relative paths against its own notion of cwd, which is not the
    # shell's: a relative --out landed in <root>\roster\... on the first run here. Pin
    # both to absolute before anything touches the filesystem.
    args.out = os.path.abspath(args.out)
    args.model = os.path.abspath(args.model)
    os.makedirs(args.out, exist_ok=True)

    clear_scene()
    import_w3d(args.model)
    if args.freeze_action is not None:
        if args.animation or args.action_frame is not None:
            raise SystemExit("--freeze-action goes with neither --animation nor --action-frame")
        freeze_action(args.freeze_action)
    # OCCLUDER: the hull the part is bolted to, imported after the part so the part's armature and action stay first in the scene, with its own
    # animation dropped (it must stay at rest while the part's pose is baked).
    occluders = []
    if args.occluder_model:
        _before = set(bpy.data.objects)
        import_w3d(os.path.abspath(args.occluder_model))
        occluders = [o for o in bpy.data.objects if o not in _before]
        for o in occluders:
            if o.type == "ARMATURE":
                # (2026-11-27): --occluder-frame keeps the occluder's own action (a construction fence, whose action also keys mesh visibility); pair
                # it with --action-frame F so the render's scene frame F evaluates it at F
                if args.occluder_frame is not None:
                    print(f"occluder keeps its action, evaluated at the render's --action-frame {args.action_frame}")
                else:
                    o.animation_data_clear()
        if args.occluder_sink:
            for o in occluders:
                if o.parent is None:
                    o.location.z -= args.occluder_sink
            print(f"occluder lowered by {args.occluder_sink}")
        bpy.context.view_layer.update()

    attached_objs = []
    if args.attach_model:
        import mathutils
        arm0 = next(o for o in bpy.context.scene.objects if o.type == "ARMATURE")
        bone0 = next(b for b in arm0.data.bones if b.name.lower() == args.attach_bone.lower())
        head0 = arm0.matrix_world @ bone0.head_local
        _before2 = set(bpy.data.objects)
        import_w3d(os.path.abspath(args.attach_model))
        new2 = [o for o in bpy.data.objects if o not in _before2]
        arm1 = next(o for o in new2 if o.type == "ARMATURE")
        # an add-on with no TURRET01 (Overlord bunker NVOvrlrd_B, propaganda tower NVOvrlrd_S) turns about its own origin
        t1 = next((b for b in arm1.data.bones if b.name.lower() == "turret01"), None)
        c1 = (arm1.matrix_world @ t1.head_local) if t1 else arm1.matrix_world.translation.copy()
        attached_objs = list(new2)
        roots = [o for o in new2 if o.parent is None or o.parent not in new2]
        place = mathutils.Matrix.Translation(head0)
        cen = head0 + c1
        rot = mathutils.Matrix.Translation((cen.x, cen.y, 0.0)) @ mathutils.Matrix.Rotation(math.radians(args.attach_deg), 4, "Z") @ mathutils.Matrix.Translation((-cen.x, -cen.y, 0.0))
        for o in roots:
            o.matrix_world = rot @ place @ o.matrix_world
        bpy.context.view_layer.update()
        print(f"attached {len(new2)} object(s) of {args.attach_model} at {args.attach_bone} {head0.x:.3f},{head0.y:.3f},{head0.z:.3f}, turned {args.attach_deg} degrees about TURRET01")
    # place-model. Each model file is imported ONCE (a second import of the same W3D hangs its meshes on the FIRST armature of that name, so a
    # transform applied to "its" roots lands twice); every placement is a set of unparented copies of the imported meshes at their bind-pose world
    # matrix.
    _placed_src = {}
    for spec in args.place_model:
        import mathutils
        pth, px_, py_, pz_, pdeg = spec.split("|")
        if pth not in _placed_src:
            _before3 = set(bpy.data.objects)
            import_w3d(os.path.abspath(pth))
            new3 = [o for o in bpy.data.objects if o not in _before3]
            for o in new3:
                if o.type == "ARMATURE":
                    o.animation_data_clear()
            bpy.context.view_layer.update()
            _placed_src[pth] = ([(o, o.matrix_world.copy()) for o in new3 if o.type == "MESH"], new3)
        meshes3, _ = _placed_src[pth]
        m = mathutils.Matrix.Translation((float(px_), float(py_), float(pz_))) @ mathutils.Matrix.Rotation(math.radians(float(pdeg)), 4, "Z")
        for o, w0 in meshes3:
            c = o.copy()
            c.parent = None
            bpy.context.scene.collection.objects.link(c)
            c.matrix_world = m @ w0
            attached_objs.append(c)
        print(f"placed {len(meshes3)} mesh copies of {pth} at {px_},{py_},{pz_}, turned {pdeg} degrees")
    for _pth, (_m3, _all3) in _placed_src.items():   # the imported originals sit at the model origin: remove them
        for o in _all3:
            bpy.data.objects.remove(o, do_unlink=True)
    bpy.context.view_layer.update()
    for bi, spec in enumerate(args.beam):   # beam
        import mathutils
        v = [float(t) for t in spec.split(",")]
        p1, p2 = mathutils.Vector(v[0:3]), mathutils.Vector(v[3:6])
        d = p2 - p1
        bpy.ops.mesh.primitive_cylinder_add(vertices=12, radius=v[6], depth=d.length, location=(p1 + p2) / 2)
        ob = bpy.context.active_object
        ob.name = f"BEAM{bi}"
        ob.rotation_mode = "QUATERNION"
        ob.rotation_quaternion = mathutils.Vector((0, 0, 1)).rotation_difference(d.normalized())
        mat = bpy.data.materials.new(f"BEAM{bi}")
        mat.use_nodes = True
        nt = mat.node_tree
        for n in list(nt.nodes):
            nt.nodes.remove(n)
        em = nt.nodes.new("ShaderNodeEmission")
        em.inputs[0].default_value = (v[7], v[8], v[9], 1.0)
        em.inputs[1].default_value = 3.0
        out = nt.nodes.new("ShaderNodeOutputMaterial")
        nt.links.new(em.outputs[0], out.inputs[0])
        ob.data.materials.append(mat)
        attached_objs.append(ob)
        print(f"beam {bi} from {tuple(round(x, 2) for x in p1)} to {tuple(round(x, 2) for x in p2)}")
    bpy.context.view_layer.update()
    # HIDE BEFORE MEASURING. The bounding box drives the camera, and an effect or
    # helper mesh that is never drawn must not be allowed to frame the shot.
    #
    # Two classes of them, and both render as obvious artefacts if kept:
    #   effects   the Crusader ships TURRETFX01, a muzzle flash that draws a
    #             permanent orange flame on all 32 facings.
    #   helpers   every infantry model ships PICKBOX, the mouse-picking collision
    #             box. It is invisible in game and renders as a solid white box
    #             completely covering the soldier. BOX01 on the Hacker is the
    #             same thing under a different name.
    # HOUSECOLOR* meshes are NOT effects and must be kept: they are the
    # team-colour regions, and hiding one silently removes player colour.
    hidden = []
    for ob in bpy.context.scene.objects:
        # (2026-11-27): match without Blender's duplicate suffix (.001): placed and occluder copies of a model (BURNERFX01.001, the stock Raptor's
        # afterburner in door_stock) slipped past fx\d*$ and drew afterburner flames stock hides by default (HideSubObject BurnerFX01 02)
        if ob.type == "MESH" and (re.search(args.hide, re.sub(r"\.\d{3}$", "", ob.name)) or (args.hide_fullname and re.search(args.hide_fullname, ob.name))):
            ob.hide_render = True
            hidden.append(ob.name)
    # (2026-11-24, ): stock HideSubObject hides the named sub-object AND every object on its bone's subtree (W3DModelDraw.cpp doHideShowSubObjs
    # 2354-2364 -> doHideShowBoneSubObjs). The per-object stock list reaches this script as the ^(?:A|B|C)$ group of --hide
    # (batch-render-sprites.hide_regex); hiding only the named mesh left the Marauder's TurretUp01/02 barrels on.
    tree = re.search(r"\^\(\?:([^)]*)\)\$", args.hide or "")
    if tree:
        arm_t = next((o for o in bpy.context.scene.objects if o.type == "ARMATURE"), None)
        tree_hidden = []
        for nm in [n for n in tree.group(1).split("|") if n]:
            bone_t = None
            if arm_t is not None:
                bone_t = next((b for b in arm_t.data.bones if b.name.lower() == nm.lower()), None)
                if bone_t is None:
                    owner = next((o for o in bpy.context.scene.objects if o.type == "MESH" and o.name.split(".")[-1].lower() == nm.lower()
                                  and o.parent_type == "BONE"), None)
                    if owner is not None:
                        bone_t = arm_t.data.bones.get(owner.parent_bone)
            if bone_t is None or bone_t.parent is None:   # never the root: that would hide the whole model
                continue
            sub = {bone_t.name.lower()} | {b.name.lower() for b in bone_t.children_recursive}
            for o in bpy.context.scene.objects:
                if o.type == "MESH" and not o.hide_render and o.parent_type == "BONE" and (o.parent_bone or "").lower() in sub:
                    o.hide_render = True
                    tree_hidden.append(o.name)
        if tree_hidden:
            print(f"hidden {len(tree_hidden)} mesh(es) under stock-hidden sub-objects: {', '.join(tree_hidden)}")
    if hidden:
        print(f"hidden {len(hidden)} effect mesh(es): {', '.join(hidden)}")
    if args.thicken:
        rx_t, factor_t = args.thicken.rsplit(":", 1)
        thick = []
        for ob in bpy.context.scene.objects:
            if ob.type != "MESH" or not re.search(rx_t, re.sub(r"\.\d{3}$", "", ob.name)):
                continue
            lo = [min(v.co[i] for v in ob.data.vertices) for i in range(3)]
            hi = [max(v.co[i] for v in ob.data.vertices) for i in range(3)]
            long = max(range(3), key=lambda i: hi[i] - lo[i])
            for v in ob.data.vertices:
                for i in range(3):
                    if i != long:
                        v.co[i] = (lo[i] + hi[i]) / 2 + (v.co[i] - (lo[i] + hi[i]) / 2) * float(factor_t)
            ob.data.update()
            thick.append("%s (long axis %s, %.2f x %.2f x %.2f)" % (ob.name, "xyz"[long], *(hi[i] - lo[i] for i in range(3))))
        if not thick:
            raise SystemExit("--thicken matched no mesh: " + rx_t)
        print(f"thickened {factor_t}x: {'; '.join(thick)}")
    # (2026-11-27): --hide-untextured hides every mesh (main model, occluder, placed copies) whose materials carry no image texture. The _A4
    # construction sites carry untextured placeholder BOX meshes (UBCmdHQ_A4 BOX06: a white block over the site) that stock never shows, while their
    # textured BOX meshes are real props (crates), so the name rule ^box\d*$ is wrong for them. (2026-11-27): --mesh-report REGEX writes
    # <out>/meshes.json: each matching mesh's world-space vertex bounds and its vertices' ground-level (lowest 10 percent of its height) x,y extent,
    # in model units at rest (before the turntable), for registration checks
    if args.mesh_report:
        import re as _re2
        rx2 = _re2.compile(args.mesh_report)
        bpy.context.view_layer.update()
        rep2 = {}
        for o in bpy.context.scene.objects:
            if o.type != "MESH" or not rx2.search(o.name):
                continue
            dg = bpy.context.evaluated_depsgraph_get()
            ev = o.evaluated_get(dg)
            vs = [ev.matrix_world @ v.co for v in ev.data.vertices]
            if not vs:
                continue
            zs = [v.z for v in vs]
            z0, z1 = min(zs), max(zs)
            low = [v for v in vs if v.z <= z0 + 0.1 * (z1 - z0) + 1e-6]
            rep2[o.name] = {"min": [min(v.x for v in vs), min(v.y for v in vs), z0], "max": [max(v.x for v in vs), max(v.y for v in vs), z1],
                            "groundX": [min(v.x for v in low), max(v.x for v in low)], "groundY": [min(v.y for v in low), max(v.y for v in low)],
                            "hidden": bool(o.hide_render)}
        os.makedirs(args.out, exist_ok=True)
        with open(os.path.join(args.out, "meshes.json"), "w", encoding="utf-8") as fh:
            json.dump(rep2, fh, indent=1)
        print(f"mesh report: {len(rep2)} mesh(es) -> meshes.json")
    if args.hide_untextured:
        untex = []
        for o in bpy.context.scene.objects:
            if o.type != "MESH" or o.hide_render:
                continue
            # 2026-12-24: a mask pass (--only) draws the named part even when it has no texture (retail's plain HOUSECOLOR meshes); hidden here,
            # "--only matched no mesh" left the construction pictures without player color.
            if args.only and o not in occluders and re.search(args.only, o.name):
                continue
            mats = [s.material for s in o.material_slots if s.material]
            has_tex = any(m.use_nodes and any(n.type == "TEX_IMAGE" and n.image for n in m.node_tree.nodes) for m in mats)
            if not has_tex:
                o.hide_render = True
                untex.append(o.name)
        print(f"hidden {len(untex)} untextured mesh(es): {', '.join(untex)}")
    for spec in args.marker:
        if spec.startswith("@"):
            f = spec[1:].split(",")
            arm0 = next((o for o in bpy.context.scene.objects if o.type == "ARMATURE"), None)
            if arm0 is None or f[0] not in arm0.pose.bones:
                raise SystemExit(f"--marker {spec}: no armature bone named {f[0]}")
            bpy.context.view_layer.update()
            hd = arm0.matrix_world @ arm0.pose.bones[f[0]].head
            off = [float(v) for v in f[5:8]] + [0.0, 0.0, 0.0]
            mx, my, mz = hd.x + off[0], hd.y + off[1], hd.z + off[2]
            msize, mr, mg, mb = (float(v) for v in f[1:5])
            print(f"marker bone {f[0]} head {hd.x:.4f},{hd.y:.4f},{hd.z:.4f}")
        else:
            mx, my, mz, msize, mr, mg, mb = (float(v) for v in spec.split(","))
        bpy.ops.mesh.primitive_cube_add(size=msize, location=(mx, my, mz))
        mk = bpy.context.active_object
        mk.name = "MARKER"
        mat = bpy.data.materials.new("MARKERMAT")
        mat.use_nodes = True
        for n in list(mat.node_tree.nodes):
            mat.node_tree.nodes.remove(n)
        em = mat.node_tree.nodes.new("ShaderNodeEmission")
        em.inputs["Color"].default_value = (mr, mg, mb, 1.0)
        em.inputs["Strength"].default_value = 3.0
        out = mat.node_tree.nodes.new("ShaderNodeOutputMaterial")
        mat.node_tree.links.new(em.outputs["Emission"], out.inputs["Surface"])
        mk.data.materials.append(mat)
        print(f"marker at {mx},{my},{mz} size {msize}")
    held_occ = 0
    for ob in occluders:
        if ob.type == "MESH" and not ob.hide_render:
            ob.is_holdout = True
            held_occ += 1
    if occluders:
        print(f"occluder {os.path.basename(args.occluder_model)}: {held_occ} mesh(es) held out")

    # Parent every mesh to one empty at the model's centre, so a single Z rotation
    # turns the whole unit (hull, turret, treads) as one rigid object.
    lo, hi = scene_bounds()
    # `radius` only sets how far back the camera sits, and the camera is
    # ORTHOGRAPHIC, so a loose bound costs nothing here and is the safe side to
    # err on. The PIVOT is a different matter and must come from vertices.
    radius = max(hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2]) / 2.0
    if radius <= 0:
        raise SystemExit("model has zero extent")
    cx, cy, cz = turntable_pivot()
    # BORROWED PIVOT. `turntable_pivot()` is the middle of THIS model's own vertices, so a bolt-on part that is a separate model (the War Factory door
    # ABWARFACT_A8, the Command Center door ABBTCMDHQ_A7) spun about the middle of its own few vertices and landed on the sprite origin instead of in
    # the hull, even though the camera was borrowed. When the borrowed framing file records the hull's `pivot`, the part turns about the HULL's pivot,
    # so it is projected exactly where the hull's own geometry puts it. A framing file written before this existed has no `pivot` and behaves as
    # before.
    if args.frame_from and args.borrow_pivot:
        with open(args.frame_from, encoding="utf-8") as _bh:
            _bf = json.load(_bh)
        if _bf.get("pivot"):
            cx, cy, cz = (float(v) for v in _bf["pivot"])
            print(f"pivot borrowed from {args.frame_from}: {cx:.3f}, {cy:.3f}, {cz:.3f}")

    if args.pivot_xy:
        cx, cy = (float(v) for v in args.pivot_xy.split(","))
        print(f"pivot moved to x,y {cx:.3f}, {cy:.3f} (--pivot-xy)")

    pivot = bpy.data.objects.new("TurntablePivot", None)
    bpy.context.scene.collection.objects.link(pivot)
    pivot.location = (cx, cy, cz)
    # `pivot.matrix_world` is read two lines below to build each child's
    # parent-inverse, and a freshly assigned `location` does NOT reach
    # `matrix_world` until the dependency graph is evaluated. Reading it stale
    # gives an identity inverse, which silently DISPLACES the whole model by the
    # pivot's own offset the moment it is parented. Everything measured before
    # the render then describes a model that is no longer where it will be
    # drawn.
    bpy.context.view_layer.update()
    # Parent every ROOT object of any type, not just meshes. Generals W3D models
    # import as an ARMATURE with each mesh parented to a BONE (parent_type='BONE'),
    # so a "MESH with no parent" filter matches nothing at all and the turntable
    # silently renders 32 identical frames. That is exactly what happened on the
    # first run here.
    roots = [ob for ob in bpy.context.scene.objects
             if ob.parent is None and ob is not pivot]
    for ob in roots:
        ob.parent = pivot
        ob.matrix_parent_inverse = pivot.matrix_world.inverted()
    if not roots:
        raise SystemExit("nothing to rotate: no root objects found after import")
    # And again after re-parenting, so `projected_bounds` measures the scene as
    # it will actually be rendered rather than as it was before the turntable
    # was attached.
    bpy.context.view_layer.update()

    armature = next((o for o in bpy.context.scene.objects if o.type == "ARMATURE"),
                    None)
    print(f"turntable parented {len(roots)} root object(s): "
          f"{', '.join(o.name + ':' + o.type for o in roots)}")

    # Effect and helper meshes are not part of the body sprite. Two classes of
    # them, and both render as obvious artefacts:
    #   effects   the Crusader ships TURRETFX01, a muzzle flash that draws a
    #             permanent orange flame on all 32 facings.
    #   helpers   every infantry model ships PICKBOX, the mouse-picking collision
    #             box. It is invisible in game and renders as a solid white box
    #             completely covering the soldier. BAYONETTE and MUZZLEFX01 sit
    #             beside it on the same bones.
    # HOUSECOLOR* meshes are NOT effects and must be kept: they are the
    # team-colour regions, and hiding one silently removes player colour.

    # FRAMING IS MEASURED HERE, BEFORE ANY BONE SELECTION, AND THAT ORDER IS
    # LOAD-BEARING. `--hide-bone` and `--only-bone` split one model into a body
    # pass and a turret pass; if each measured only what it draws, the two would
    # get different ortho scales and the turret would be drawn at a different
    # size from the hull it sits on. Measured here, both passes share one camera.

    pitch = math.radians(args.pitch)
    # The facing table is needed BEFORE the camera now: framing is measured by
    # rotating the model through exactly the angles that will be rendered, so
    # the frame is guaranteed to fit every one of them and no others.
    frame_angles = facing_angles(args.facings, args.classic)

    # FRAMING IS MEASURED, NOT DERIVED.
    #
    # The analytic bound this used to compute, `hypot(dx, dy)` for the width and
    # `hypot(dx, dy) * sin(p) + dz * cos(p)` for the height, is the right formula
    # for the bounding BOX and it still clipped the Crusader's gun barrel. The
    # box says no point is more than 22.85 units from the turntable centre; the
    # render puts the barrel tip 27.2 out. Rather than keep guessing at why a
    # bounding box under-reports, this rotates the actual VERTICES through the
    # actual facing angles and projects them the way the camera does. It is a
    # measurement, so it cannot be wrong about geometry it can see.
    #
    # Cost is trivial: a few tens of thousands of vertices by 32 angles, done
    # once per render in numpy, against minutes of Cycles per unit.
    # `visible_points` is now module level, so the pivot, the sweep and the anchor
    # all read the same definition. See its docstring.

    def framing_points():
        """Every vertex the render can produce, over every pose it will hold.

        A static model is one snapshot. A posed one is not: a soldier's run
        cycle and death animation put limbs far outside the bind pose, and a
        frame measured from the stance alone cuts them off. So each framing clip
        is imported, sampled, applied, and measured.
        """
        import numpy as np
        base = visible_points()
        base_cx = (base[:, 0].min() + base[:, 0].max()) / 2.0
        base_cy = (base[:, 1].min() + base[:, 1].max()) / 2.0
        base_z = base[:, 2].min()
        base_reach = max(float(np.ptp(base[:, i])) for i in range(3))
        rejected = []
        sets = [base]
        arm = next((o for o in bpy.context.scene.objects
                    if o.type == "ARMATURE"), None)
        clips = [c for c in (args.frame_clips or "").split(",") if c.strip()]
        if arm is not None and clips:
            saved = arm.animation_data.action if arm.animation_data else None
            for clip in clips:
                try:
                    import_animation(clip.strip())
                except Exception as exc:            # noqa: BLE001
                    print(f"note: framing clip {clip!r} not measurable ({exc})")
                    continue
                # MEASURE THROUGH THE BAKE'S OWN POSE PATH, so the sweep and
                # the render cannot disagree about where a pose puts geometry.
                #
                # The sweep used to evaluate poses with `frame_set` on the live
                # action while the bake evaluates via `sample_poses` +
                # `apply_pose` (snapshot the bone transforms, reassign them,
                # keyframe). The two disagreed on death clips that throw the
                # soldier's rifle clear of his body: five USA infantry rendered
                # die1/die2 clipped at the frame edge while the sweep reported
                # everything fitting. Reading poses with `sample_poses` and
                # assigning them exactly as `apply_pose` does makes the two THE
                # SAME PATH, so the disparity cannot exist whatever caused it.
                #
                # The endpoint still has to be added by hand: `sample_poses` is
                # endpoint-exclusive, which is right for a loop whose last frame
                # duplicates its first, and wrong for a death whose LAST pose is
                # the corpse on the ground, the widest in the clip.
                action = arm.animation_data.action if arm.animation_data else None
                if action is None:
                    continue
                poses = [q for q in sample_poses(arm, 8) if q is not None]
                bpy.context.scene.frame_set(int(action.frame_range[1]))
                poses.append({b.name: (tuple(b.location),
                                       tuple(b.rotation_quaternion),
                                       tuple(b.scale))
                              for b in arm.pose.bones})
                for pose in poses:
                    for bone in arm.pose.bones:
                        snap = pose.get(bone.name)
                        if snap is None:
                            continue
                        bone.location = snap[0]
                        bone.rotation_mode = "QUATERNION"
                        bone.rotation_quaternion = snap[1]
                        bone.scale = snap[2]
                    bpy.context.view_layer.update()
                    # KEEP THE POSE WHERE THE CLIP PUT IT. A death that falls
                    # forward lands the corpse a few units from the pivot, the
                    # render draws it there, and every facing sweeps that
                    # displacement in a circle. An earlier version re-centred
                    # each pose before measuring, which erased exactly that
                    # displacement: the sweep then reported die1 fitting while
                    # the render clipped its sprawl at the frame edge.
                    #
                    # What IS rejected is a pose that is not a body at all.
                    # `nicnsc_atde2`/`atde3`, the exploded deaths, stretch the
                    # skinned mesh ~2,000 units between a root bone at the
                    # origin and a body flung across the map; unguarded they
                    # set an ortho scale of 1,790 for a model 20 units across
                    # and every other sequence rendered as a few transparent
                    # pixels. Both failure axes are checked: a pose whose OWN
                    # extent is absurd, and a pose whose CENTRE has left the
                    # neighbourhood of the model.
                    pose_pts = visible_points()
                    reach = max(float(np.ptp(pose_pts[:, i])) for i in range(3))
                    centre_off = math.hypot(
                        (pose_pts[:, 0].min() + pose_pts[:, 0].max()) / 2.0 - base_cx,
                        (pose_pts[:, 1].min() + pose_pts[:, 1].max()) / 2.0 - base_cy)
                    too_wide = reach > base_reach * POSE_SANITY
                    too_far = centre_off > base_reach * POSE_SANITY
                    if too_wide or too_far:
                        rejected.append((clip.strip(), max(reach, centre_off)))
                        continue
                    sets.append(pose_pts)
                # Between clips: bones to rest and stale NLA tracks gone, so the
                # next clip is measured alone, exactly as its own render will be.
                for bone in arm.pose.bones:
                    bone.location = (0.0, 0.0, 0.0)
                    bone.rotation_mode = "QUATERNION"
                    bone.rotation_quaternion = (1.0, 0.0, 0.0, 0.0)
                    bone.scale = (1.0, 1.0, 1.0)
                if arm.animation_data:
                    for track in list(arm.animation_data.nla_tracks):
                        arm.animation_data.nla_tracks.remove(track)
                bpy.context.view_layer.update()
            # Reset: back to frame 1, bones to rest, NLA tracks dropped.
            # Nothing has to be RESTORED here: the render's own clip has not
            # been imported yet, so it is imported cleanly after this returns.
            # The bone reset is NOT redundant: detaching the action leaves the
            # last evaluated pose sitting on the bones.
            bpy.context.scene.frame_set(1)
            for bone in arm.pose.bones:
                bone.location = (0.0, 0.0, 0.0)
                bone.rotation_mode = "QUATERNION"
                bone.rotation_quaternion = (1.0, 0.0, 0.0, 0.0)
                bone.scale = (1.0, 1.0, 1.0)
            if arm.animation_data:
                for track in list(arm.animation_data.nla_tracks):
                    arm.animation_data.nla_tracks.remove(track)
                arm.animation_data.action = None
            bpy.context.view_layer.update()
        if rejected:
            worst = {}
            for name, reach in rejected:
                worst[name] = max(worst.get(name, 0.0), reach)
            print("framing: dropped "
                  + ", ".join(f"{os.path.basename(n)} (reach {r:.0f} vs model "
                              f"{base_reach:.0f})" for n, r in worst.items())
                  + " -- pose extent is not a body; those sequences need review")
        return np.concatenate(sets)

    def projected_bounds(angles_deg):
        import numpy as np
        # THE PIVOT COMES FROM THE UN-POSED MODEL, NOT FROM THE POSES.
        #
        # `main()` places the turntable pivot at the XY centre of the model's
        # visible bind-pose bounds, at its lowest point, and every facing
        # rotates about THAT. Deriving the pivot here from the union of all
        # sampled poses instead gives a different centre the moment a pose is
        # asymmetric, and a sprawled death pose is very asymmetric: the sweep
        # then swept its points around the wrong axis and under-measured the
        # arc. Measured on the Ranger: the sweep reported 27.6 world units of
        # reach where the render produced 32.2, so `die1` and `die2` rendered
        # with the soldier's flying rifle cut off at the frame edge on five USA
        # infantry while the sweep reported everything fitting.
        #
        # `framing_points` must therefore be evaluated FIRST (it leaves the
        # armature at rest), and the pivot read from the un-posed geometry, so
        # the sweep rotates about exactly the axis the render will use.
        # THE SAME CALL THE PIVOT MADE. Writing the mid/min arithmetic out a
        # second time here is exactly how the render and the sweep drifted apart
        # in the first place, so it is not written out a second time.
        px, py, pz = turntable_pivot()
        pts = framing_points()
        rx, ry, rz = pts[:, 0] - px, pts[:, 1] - py, pts[:, 2] - pz
        sin_p, cos_p = math.sin(pitch), math.cos(pitch)
        lo_h = lo_v = float("inf")
        hi_h = hi_v = float("-inf")
        for deg in angles_deg:
            t = math.radians(deg)
            cos_t, sin_t = math.cos(t), math.sin(t)
            # Blender rotates the pivot about +Z by t.
            sx = rx * cos_t - ry * sin_t
            sy = rx * sin_t + ry * cos_t
            up = sy * sin_p + rz * cos_p
            lo_h = min(lo_h, sx.min()); hi_h = max(hi_h, sx.max())
            lo_v = min(lo_v, up.min()); hi_v = max(hi_v, up.max())
        return (px, py, pz), (lo_h, hi_h, lo_v, hi_v)

    # FRAMING A TURNTABLE IS NOT FRAMING A MODEL.
    #
    # This used `ortho_scale = max(dx, dy, dz) * pad` with `pad` 1.15, which is
    # the bound for the model in its REST pose. The turntable spins it about Z,
    # and a footprint dx by dy presents up to `hypot(dx, dy)` across the screen
    # when it turns through the diagonal. For a roughly square footprint that is
    # 1.41x, against 1.15x of margin, so the model runs off the edge of its own
    # frame. Measured after the fact: 83 of 127 rendered image sets had opaque
    # pixels touching the frame border, most of them cut through solid hull.
    #
    # The correct bounds, with screen-up = (0, sin p, cos p) and screen-right = X:
    #   width   the rotated footprint spans at most hypot(dx, dy)
    #   height  a point (x, y, z) lands at y*sin(p) + z*cos(p), so the span is
    #           hypot(dx, dy) * sin(p) + dz * cos(p)
    # Both are worst cases over every yaw, so one camera serves every facing and
    # the frames stay registered to each other, which is the whole point.
    span_x = hi[0] - lo[0]
    span_y = hi[1] - lo[1]
    span_z = hi[2] - lo[2]
    diag = math.hypot(span_x, span_y)
    _, (lo_h, hi_h, lo_v, hi_v) = projected_bounds(
        [yaw + args.yaw_offset for _, yaw in frame_angles])

    # THE RENDER'S OWN ANIMATION IS IMPORTED HERE, AFTER THE FRAMING SWEEP.
    # `--frame-clips` imports other clips to measure how far the model reaches,
    # and importing a clip is destructive: it pushes an NLA track (a stacked NLA
    # then refuses every keyframe the bake needs) and it cannot be undone by
    # re-importing the original, which raises because the action already exists.
    # Measuring FIRST and importing the render's clip LAST means there is nothing
    # to restore, which is the only version of this that works.
    if args.animation:
        if armature is None:
            raise SystemExit("--animation given but the model has no armature")
        action = import_animation(args.animation)
        print(f"animation {action.name}: frames "
              f"{int(action.frame_range[0])}-{int(action.frame_range[1])}, "
              f"sampling {args.anim_frames}")
    elif armature is not None and args.anim_frames > 1:
        # EMBEDDED ACTIONS. A separate clip file is not the only way a model can
        # carry animation. Generals' animated STRUCTURE overlays ship the
        # animation inside the same .w3d: NBWarFact_A2 imports with an action
        # already bound (OBNBWARFACT_A2) and renders as the War Factory's crane,
        # hook and gantry, which is exactly what its `idle-anim1` draws.
        #
        # So refuse only when there is genuinely nothing to sample.
        act = getattr(getattr(armature, "animation_data", None), "action", None)
        if act is None:
            raise SystemExit("--anim-frames needs --animation, and this model "
                             "carries no embedded action to sample")
        # guard (2026-11-27): sampling an embedded action this way silently drew action frames 1..N (Blender 5 refuses the bake's keys and the action
        # plays; its visibility keys are not in the pose snapshots). Fail loudly; render exact frames with --action-frame.
        if not args.allow_embedded_sampling:
            raise SystemExit(f"--anim-frames {args.anim_frames} on the EMBEDDED action {act.name} does not sample it (it draws action frames "
                             f"1..{args.anim_frames}); render each wanted frame with --action-frame F instead "
                             "(--allow-embedded-sampling only to reproduce an old sheet)")
        print(f"embedded action {act.name}: frames "
              f"{int(act.frame_range[0])}-{int(act.frame_range[1])}, "
              f"sampling {args.anim_frames}")

    # BONE-PARENTED SELECTION, for splitting a turret off a hull.
    #
    # `Turret = Turret01` in the retail Draw state names a BONE. W3D imports its
    # meshes with `parent_type='BONE'`, and a tank's barrel is its own mesh hung
    # off the turret bone rather than part of the turret mesh. Selecting by MESH
    # NAME therefore catches only the one mesh that happens to share the bone's
    # name: the body keeps the gun and the turret loses it. Selecting by bone
    # parentage catches the whole assembly, which is what actually rotates.
    def meshes_on_bone(bone_name):
        """Meshes parented to these bones, or any of their children.

        ACCEPTS A COMMA-SEPARATED LIST, because an upgrade state is often more
        than one bone. The Sentry Drone is the case that forced it: AVSENTRY
        carries TURRET01 (the turret) and TURRETUP09 (an add-on), and its
        upgraded `turret` sequence is BOTH together. Asking for TURRETUP09 alone
        rendered a thin sliver, and the sheet came out SMALLER than the base
        turret it was supposed to upgrade.
        """
        arm = next((o for o in bpy.context.scene.objects
                    if o.type == "ARMATURE"), None)
        if arm is None:
            raise SystemExit(f"--*-bone {bone_name!r} but the model has no armature")
        wanted = [w.strip().lower() for w in str(bone_name).split(",") if w.strip()]
        names, roots = set(), []
        for want in wanted:
            root = next((b for b in arm.data.bones if b.name.lower() == want), None)
            if root is None:
                raise SystemExit(
                    f"no bone named {want!r}. Bones: "
                    f"{', '.join(b.name for b in arm.data.bones)}")
            names.add(root.name.lower())
            names.update(b.name.lower() for b in root.children_recursive)
            roots.append(root.name)
        return {o for o in bpy.context.scene.objects
                if o.type == "MESH" and o.parent_type == "BONE"
                and (o.parent_bone or "").lower() in names}, "+".join(roots)

    if args.hide_bone:
        on_bone, root_name = meshes_on_bone(args.hide_bone)
        for ob in on_bone:
            ob.hide_render = True
        print(f"hid {len(on_bone)} mesh(es) on bone {root_name} and its children: "
              f"{', '.join(sorted(o.name for o in on_bone))}")

    if args.only_bone:
        on_bone, root_name = meshes_on_bone(args.only_bone)
        # An effect mesh hangs off the turret bone like anything else
        # (`TURRETFX01` on the Crusader), and `--hide` has already excluded it.
        # Count only what will actually render, or the log claims six meshes and
        # draws five, and an all-effects bone reads as a success that produced
        # nothing.
        on_bone = {o for o in on_bone if not o.hide_render}
        # an add-on attached at a bone of the turret (Overlord FIREPOINT01) rides on the turret: it belongs to the turret pass
        on_bone |= {o for o in attached_objs if o.type == "MESH" and not o.hide_render}
        if not on_bone:
            raise SystemExit(
                f"no VISIBLE mesh is parented to bone {root_name!r} or its "
                f"children; the turret pass would render nothing")
        held = 0
        for ob in bpy.context.scene.objects:
            if ob.type != "MESH" or ob.hide_render or ob in on_bone:
                continue
            ob.is_holdout = True
            held += 1
        print(f"bone pass: rendering {len(on_bone)} mesh(es) on {root_name} "
              f"({', '.join(sorted(o.name for o in on_bone))}), {held} held out")

    if args.rotate_bone and abs(args.rotate_deg) > 1e-9:
        import mathutils
        on_rot, root_rot = meshes_on_bone(args.rotate_bone)
        on_rot |= {o for o in attached_objs if o.type == "MESH"}   # the add-on turns with the turret it is bolted to
        arm_ = next(o for o in bpy.context.scene.objects if o.type == "ARMATURE")
        first = args.rotate_bone.split(",")[0].strip().lower()
        bone_ = next(b for b in arm_.data.bones if b.name.lower() == first)
        head = arm_.matrix_world @ bone_.head_local
        rot_m = mathutils.Matrix.Translation((head.x, head.y, 0.0)) @ mathutils.Matrix.Rotation(math.radians(args.rotate_deg), 4, "Z") @ mathutils.Matrix.Translation((-head.x, -head.y, 0.0))
        for ob in on_rot:
            ob.matrix_world = rot_m @ ob.matrix_world
        bpy.context.view_layer.update()
        print(f"rotated {len(on_rot)} mesh(es) on {root_rot} by {args.rotate_deg} degrees about the bone head x,y {head.x:.3f}, {head.y:.3f}")

    # (2026-11-24) ZHCA TEXTURES. Zero Hour recolours every texture named ZHC* per team (W3DAssetManager::Recolor_Mesh, W3DAssetManager.cpp 919-945);
    # for "ZHCA" (fourth letter A) the ALPHA channel is the house-colour weight: house = (255 - alpha) / 255, blended into the texel, then alpha is
    # forced opaque (Recolor_Texture_One_Time 662-690, remapAlphaTexture32Bit ~570-608). So a ZHCA texture is never transparent in the game.
    # io_mesh_w3d wires every texture's alpha into the BSDF alpha with Alpha Clip, which cut the house-coloured parts out of the infantry (; Tank
    # Hunter and Terrorist the same way). Normal pass: ZHCA materials opaque. Mask pass (--only): a ZHCA mesh is kept, its material draws white where
    # the house weight is at least one half and is a holdout elsewhere; other materials on that mesh are holdouts (they still occlude).
    zhca_obs = set()
    for ob in bpy.context.scene.objects:
        if ob.type != "MESH" or ob.hide_render:
            continue
        for slot in ob.material_slots:
            mat = slot.material
            if not mat or not mat.use_nodes:
                continue
            nt = mat.node_tree
            tex = [n for n in nt.nodes if n.type == "TEX_IMAGE" and n.image
                   and re.match(r"(?i)zhca", os.path.basename(n.image.filepath or n.image.name))]
            if tex:
                zhca_obs.add(ob.name)
                bsdf = nt.nodes.get("Principled BSDF")
                for ln in list(nt.links):
                    if bsdf is not None and ln.to_node == bsdf and ln.to_socket.name == "Alpha":
                        nt.links.remove(ln)
                if bsdf is not None:
                    bsdf.inputs["Alpha"].default_value = 1.0
                    # stock blend: rgb = w * house + (1 - w) * texel, w = 1 - alpha. The render uses a WHITE house reference, so the
                    # house parts keep their shading; finish-sprite-sheet.py maps the masked pixels by luminance onto the 176-191 ramp.
                    inv = nt.nodes.new("ShaderNodeMath")
                    inv.operation = "SUBTRACT"
                    inv.inputs[0].default_value = 1.0
                    nt.links.new(tex[0].outputs["Alpha"], inv.inputs[1])
                    # only where the mask pass marks team colour (weight >= 0.5); below that the texel stays as it is, so the soldier's non-team
                    # pixels keep the accepted brightness (; blending them too lifted Burton's by 8 percent)
                    gate = nt.nodes.new("ShaderNodeMath")
                    gate.operation = "LESS_THAN"
                    gate.inputs[1].default_value = 0.5
                    nt.links.new(tex[0].outputs["Alpha"], gate.inputs[0])
                    fac = nt.nodes.new("ShaderNodeMath")
                    fac.operation = "MULTIPLY"
                    nt.links.new(inv.outputs[0], fac.inputs[0])
                    nt.links.new(gate.outputs[0], fac.inputs[1])
                    mixc = nt.nodes.new("ShaderNodeMix")
                    mixc.data_type = "RGBA"
                    nt.links.new(fac.outputs[0], mixc.inputs["Factor"])
                    nt.links.new(tex[0].outputs["Color"], mixc.inputs[6])
                    mixc.inputs[7].default_value = (1.0, 1.0, 1.0, 1.0)
                    for ln in list(nt.links):
                        if ln.to_node == bsdf and ln.to_socket.name == "Base Color":
                            nt.links.remove(ln)
                    nt.links.new(mixc.outputs[2], bsdf.inputs["Base Color"])
                mat.blend_method = "OPAQUE"
    if zhca_obs:
        print(f"ZHCA house-colour textures (opaque, alpha = house weight): {', '.join(sorted(zhca_obs))}")
    # A2-1 (sweep 2026-11-28) OPAQUE W3D SHADERS IGNORE TEXTURE ALPHA. io_mesh_w3d clips every texture on its alpha (material.blend_method
    # CLIP), but a W3D shader with SrcBlend ONE, DestBlend ZERO and AlphaTest off draws the texel opaque whatever its alpha holds (stock
    # shader state: no blending, no alpha test). AVRaptorAG_D.dds has alpha 0 on every texel, so the damaged King Raptor's whole chassis was
    # clipped away and its sheet drew specks (P1-A2 A2-1). Such materials are made opaque here; alpha-tested and blended ones keep the clip.
    opaque_fixed = set()
    for ob in bpy.context.scene.objects:
        if ob.type != "MESH" or ob.hide_render or ob.name in zhca_obs:
            continue
        for slot in ob.material_slots:
            mat = slot.material
            sh = getattr(mat, "shader", None) if mat else None
            if not mat or not mat.use_nodes or sh is None:
                continue
            if str(sh.src_blend) != "1" or str(sh.dest_blend) != "0" or str(sh.alpha_test) != "0":
                continue
            bsdf = mat.node_tree.nodes.get("Principled BSDF")
            if bsdf is None:
                continue
            for ln in list(mat.node_tree.links):
                if ln.to_node == bsdf and ln.to_socket.name == "Alpha":
                    mat.node_tree.links.remove(ln)
            bsdf.inputs["Alpha"].default_value = 1.0
            mat.blend_method = "OPAQUE"
            # the texel colour must be read raw: with alpha 0 a premultiplied image reads black (first try drew the chassis black)
            for n in mat.node_tree.nodes:
                if n.type == "TEX_IMAGE" and n.image is not None:
                    n.image.alpha_mode = "CHANNEL_PACKED"
            opaque_fixed.add(ob.name)
    if opaque_fixed:
        print(f"opaque W3D shader, texture alpha ignored: {', '.join(sorted(opaque_fixed))}")
    if args.only and zhca_obs:
        for ob in bpy.context.scene.objects:
            if ob.name not in zhca_obs:
                continue
            for slot in ob.material_slots:
                mat = slot.material
                if not mat or not mat.use_nodes:
                    continue
                nt = mat.node_tree
                out = next((n for n in nt.nodes if n.type == "OUTPUT_MATERIAL"), None)
                if out is None:
                    continue
                tex = [n for n in nt.nodes if n.type == "TEX_IMAGE" and n.image
                       and re.match(r"(?i)zhca", os.path.basename(n.image.filepath or n.image.name))]
                hold = nt.nodes.new("ShaderNodeHoldout")
                if tex:
                    lt = nt.nodes.new("ShaderNodeMath")
                    lt.operation = "LESS_THAN"          # alpha < 0.5  <=>  house weight > 0.5
                    lt.inputs[1].default_value = 0.5
                    nt.links.new(tex[0].outputs["Alpha"], lt.inputs[0])
                    em = nt.nodes.new("ShaderNodeEmission")
                    em.inputs["Color"].default_value = (1.0, 1.0, 1.0, 1.0)
                    mix = nt.nodes.new("ShaderNodeMixShader")
                    nt.links.new(lt.outputs[0], mix.inputs[0])
                    nt.links.new(hold.outputs[0], mix.inputs[1])
                    nt.links.new(em.outputs[0], mix.inputs[2])
                    nt.links.new(mix.outputs[0], out.inputs["Surface"])
                else:
                    nt.links.new(hold.outputs[0], out.inputs["Surface"])
                mat.blend_method = "OPAQUE"

    # HOUSECOLOR mask pass. Everything that does not match --only becomes a
    # HOLDOUT rather than being hidden: a holdout still occludes, so a team-colour
    # patch sitting behind the hull is correctly cut out of the mask. Hiding those
    # meshes instead would mark hull pixels as team colour, and the error only
    # shows up in game as a unit that changes colour in the wrong places.
    if args.only:
        kept, held = [], 0
        for ob in bpy.context.scene.objects:
            if ob.type != "MESH" or ob.hide_render:
                continue
            if re.search(args.only, ob.name) or ob.name in zhca_obs:
                kept.append(ob.name)
            else:
                ob.is_holdout = True
                held += 1
        if not kept:
            raise SystemExit(
                f"--only {args.only!r} matched no mesh; nothing would render. "
                f"Meshes present: "
                f"{', '.join(o.name for o in bpy.context.scene.objects if o.type == 'MESH')}")
        print(f"mask pass: rendering {len(kept)} mesh(es) "
              f"({', '.join(kept)}), {held} held out")

    # SINK: stock draws a structure under construction lowered by GeometryHeight x (1 - percent) (W3DModelDraw.cpp 2024-2034, Flags
    # ADJUST_HEIGHT_BY_CONSTRUCTION_PERCENT); the terrain hides what is below ground. --sink Z lowers every root object by Z model units; pair it with
    # --cut-below=0 (the part below ground becomes a holdout) and --frame-from/--borrow-pivot of the idle pass, so the camera stays the idle's while
    # the model goes down.
    if args.sink:
        moved = 0
        for ob in list(bpy.context.scene.objects):
            if ob.parent is None and ob.type not in ("CAMERA", "LIGHT") and ob not in occluders:   # the occluder has --occluder-sink
                ob.location.z -= args.sink
                moved += 1
        bpy.context.view_layer.update()
        print(f"sink {args.sink}: {moved} root object(s) lowered")

    # HEIGHT CUT. --cut-below Z renders only the geometry ABOVE world height Z (model units): every visible mesh is bisected at the plane z = Z; the
    # part above stays visible, the part below becomes a separate HOLDOUT object, so a low wall in front still hides the upper geometry behind it, as
    # in the full render. The result is the building's upper layer (roof, upper walls, arch tops), drawn by the game above the units in the doorway
    # while the full body stays below them.
    if args.cut_below is not None:
        import bmesh
        from mathutils import Vector
        cut, lower = 0, 0
        for ob in list(bpy.context.scene.objects):
            if ob.type != "MESH" or ob.hide_render or ob.is_holdout:
                continue
            inv = ob.matrix_world.inverted()
            co = inv @ Vector((0.0, 0.0, args.cut_below))
            no = (inv.to_3x3().transposed() @ Vector((0.0, 0.0, 1.0))).normalized()
            twin = ob.copy()
            twin.data = ob.data.copy()
            for coll in ob.users_collection:
                coll.objects.link(twin)
            for target, clear_inner, clear_outer in ((ob, True, False), (twin, False, True)):
                bm = bmesh.new()
                bm.from_mesh(target.data)
                geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
                bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=no, clear_inner=clear_inner, clear_outer=clear_outer)
                bm.to_mesh(target.data)
                bm.free()
                target.data.update()
            twin.is_holdout = True
            cut += 1
            lower += len(twin.data.vertices) > 0
        print(f"height cut at z = {args.cut_below}: {cut} mesh(es) split, {lower} lower part(s) held out")

    # GROUND HOLDOUT. A holdout plane at world z = Z, added after the framing, sink and cut, hides it at whatever frame the action is evaluated. The
    # camera looks down at the pitch, so nothing below the plane can occlude anything above it.
    if args.ground_holdout is not None:
        _gm = bpy.data.meshes.new("GroundHoldout")
        _R = 100000.0
        _gm.from_pydata([(-_R, -_R, 0.0), (_R, -_R, 0.0), (_R, _R, 0.0), (-_R, _R, 0.0)], [], [(0, 1, 2, 3)])
        _gm.update()
        _go = bpy.data.objects.new("GroundHoldout", _gm)
        bpy.context.scene.collection.objects.link(_go)
        _go.location = (0.0, 0.0, args.ground_holdout)
        _go.is_holdout = True
        bpy.context.view_layer.update()
        print(f"ground holdout plane at z = {args.ground_holdout}")

    scene = bpy.context.scene
    scene.render.resolution_x = args.size
    scene.render.resolution_y = args.size
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = True          # alpha, so the sprite composites
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"

    # CYCLES by default, deliberately. EEVEE is much faster, but in headless
    # `blender -b` it needs a GPU/OpenGL context it does not always have, and when
    # that is missing it does not fall back: it dies with EXCEPTION_ACCESS_VIOLATION
    # partway through the first render. Observed on this machine, Blender 5.2.1.
    # Cycles renders on CPU and is safe unattended, which matters more than speed for
    # a batch that runs overnight. Pass --engine BLENDER_EEVEE_NEXT to opt back in.
    try:
        scene.render.engine = args.engine
    except TypeError:
        raise SystemExit(f"unknown render engine {args.engine!r}")
    if args.engine == "CYCLES":
        scene.cycles.device = args.device
        scene.cycles.samples = args.samples
        scene.cycles.use_denoising = args.denoise == "on"
        print("RENDER-ON engine=%s device=%s denoise=%s" % (scene.render.engine, scene.cycles.device, args.denoise), flush=True)

    view_w = hi_h - lo_h
    view_h = hi_v - lo_v
    ortho_scale = max(view_w, view_h) * args.ortho_pad

    # AND THE VIEW WAS OFF-CENTRE TOO. The old camera aimed at `lo_z + radius`,
    # which is only the middle of the silhouette when Z happens to be the largest
    # dimension. For a wide flat vehicle it aims high, pushing the unit down into
    # the bottom of the frame, which is why the clipping showed up under the hull
    # and through the barrel rather than symmetrically.
    #
    # The silhouette's measured screen-up span is [lo_v, hi_v] relative to the
    # pivot, so its midpoint is where the camera must aim. Measured, again,
    # rather than assumed to be `span_z * cos(p) / 2`.
    centre_up = (lo_v + hi_v) / 2.0
    centre_h = (lo_h + hi_h) / 2.0

    # BORROWED FRAMING, for rendering a bolt-on attachment that belongs to
    # ANOTHER model's hull. Added 2026-09-19.
    #
    # Everything above frames the model against ITS OWN silhouette, which is
    # right for a unit and wrong for a part. The Overlord's upgrades ship as
    # separate models (NVOvrlrd_B bunker, _G gattling, _S speaker) that bolt
    # onto a hull they do not contain, so framing each to itself gives it its
    # own ortho scale and its own centre. Measured, before this existed:
    #
    #     body / turret   originPx [64.0, 76.58]   (same model, same pivot)
    #     turretbun       originPx [64.0, 68.72]
    #     turretgat       originPx [64.0, 88.41]
    #     turretpro       originPx [64.0, 88.70]
    #
    # Three attachments at three different scales, each centred on itself. They
    # would have drawn the wrong size in the wrong place, and no gate catches
    # that because nothing crashes.
    #
    # `--frame-from` pins this pass to the framing a previous pass recorded, so
    # an attachment is projected exactly as if it were part of that hull.
    # STRICTLY OPT-IN: without the flag the computation above stands unchanged,
    # which is what every existing render depends on.
    if args.frame_from:
        with open(args.frame_from, encoding="utf-8") as handle:
            borrowed = json.load(handle)
        # --canvas-pad N (2026-12-05, thrown sets): the same camera on a canvas N px larger on every side (--size = borrowed size + 2N). The ortho scale grows in
        # proportion, so px per world unit and the centre are unchanged; originPx moves by N. For a body flung beyond the production frame (the angry mob and the
        # worker reached the top edge of the 288 px canvas).
        if args.canvas_pad:
            if borrowed.get("size") + 2 * args.canvas_pad != args.size:
                raise SystemExit(f"--canvas-pad {args.canvas_pad}: borrowed size {borrowed.get('size')} + 2 x pad is not --size {args.size}")
        elif borrowed.get("size") != args.size:
            raise SystemExit(
                f"--frame-from renders at size {borrowed.get('size')} but this "
                f"pass is {args.size}; the projection would not match")
        ortho_scale = float(borrowed["orthoScale"]) * (args.size / float(borrowed["size"]) if args.canvas_pad else 1.0)
        centre_h, centre_up = (float(v) for v in borrowed["centre"])
        print(f"framing borrowed from {args.frame_from}: "
              f"ortho_scale {ortho_scale:.2f}, centre {centre_h:.2f},{centre_up:.2f}")
    # `centre_up` and `centre_h` are offsets FROM THE TURNTABLE PIVOT, because
    # that is what `projected_bounds` measured them against. So they must be added
    # to the pivot, all three components of it.
    #
    # THE Z USED TO READ `lo[2]`, the `scene_bounds()` bound-box floor, while
    # `centre_up` was measured from the VERTEX floor. That mixes two different
    # origins and it is the whole of the pivot-mismatch defect: on
    # `uvlitetank.w3d` the box bottoms out at -8.85 and the lowest vertex at
    # +0.12, so the camera aimed 8.975 * cos(40) = 6.875 world units too LOW and
    # pushed the model up into the top edge. Measured result: `gla_scorpiontank`
    # clipped its turret on the TOP edge at facings 0, 1, 2, 30 and 31.
    #
    # Note a Z-rotation cannot change a point's Z, so the pivot's own Z never
    # moves the geometry; it only matters HERE, through the camera. That is why
    # correcting the pivot alone changed nothing and this line had to change too.
    target = (cx + centre_h,
              cy + centre_up * math.sin(pitch),
              cz + centre_up * math.cos(pitch))

    dist = max(radius, ortho_scale) * 6.0
    cam_data = bpy.data.cameras.new("SpriteCam")
    cam_data.type = "ORTHO"
    cam_data.ortho_scale = ortho_scale
    # Blender's default clip range is 0.1 to 100, in Blender units. W3D models
    # are authored in feet and a large structure pushes the camera well past
    # 100 units away, at which point the far plane cuts the whole model and the
    # render comes out EMPTY with no error at all. Pin both planes around the
    # actual distance instead of inheriting a default that happens to fit small
    # models.
    cam_data.clip_start = max(dist * 0.01, 0.001)
    cam_data.clip_end = dist * 4.0
    cam = bpy.data.objects.new("SpriteCam", cam_data)
    scene.collection.objects.link(cam)
    # Blender's camera looks down -Z at rest. rotation_x = 90deg looks along +Y
    # (horizontal); 90deg - pitch tilts it down by `pitch` from the horizon.
    cam.rotation_euler = (math.radians(90.0) - pitch, 0.0, 0.0)
    cam.location = (target[0],
                    target[1] - dist * math.cos(pitch),
                    target[2] + dist * math.sin(pitch))
    scene.camera = cam

    # WHERE THE ACTOR'S ORIGIN LANDS, in pixels, for the finisher to anchor on.
    #
    # The pivot is the model's ground centre and every facing rotates about it,
    # so it projects to the SAME pixel in every frame. That is the one point a
    # sprite sheet can be anchored to without the unit wobbling as it turns, and
    # it is the point OpenRA draws an actor at.
    #
    # It is written out rather than recomputed downstream because a constant
    # copied between two tools is a defect waiting for the first edit: the
    # `--hide` default was kept in two places here and silently diverged.
    px_per_world = args.size / ortho_scale
    origin_px = (args.size / 2.0 - centre_h * px_per_world,
                 args.size / 2.0 + centre_up * px_per_world)
    print(f"framing: span {span_x:.2f}x{span_y:.2f}x{span_z:.2f}, "
          f"diag {diag:.2f}, ortho_scale {ortho_scale:.2f} "
          f"(was {radius * 2.0 * args.ortho_pad:.2f}), "
          f"origin_px {origin_px[0]:.1f},{origin_px[1]:.1f}")

    # LIGHTING IS NOT A JUDGEMENT CALL. The game ships its own values and this
    # reads them rather than guessing, exactly like the 40 degree camera pitch.
    #
    #   Data/INI/GameData.ini, TerrainObjectsLighting<TimeOfDay>*
    #
    # THREE directional lights and ONE ambient, not the single key plus white
    # ambient this script used first. The old setup washed the model out: a white
    # ambient at strength 0.35 lifted every shadow, and the game's ambient is a
    # dark warm grey at R:56 G:52 B:44, roughly a fifth of that.
    #
    # LightPos is the direction the light TRAVELS, not where the light sits. Its Z
    # is negative for every daytime preset, and a light positioned below the map
    # would make no sense, so the vector points downward from the sun.
    lights, ambient = GAME_LIGHTING[args.time_of_day]
    mathutils = __import__("mathutils")
    for i, (direction, rgb) in enumerate(lights):
        data = bpy.data.lights.new(f"Key{i}", type="SUN")
        data.color = tuple(c / 255.0 for c in rgb)
        # Lambert, exactly: a sun of energy pi through a diffuse BSDF gives
        # albedo * color * cos(theta), which is what the game's fixed-function
        # pipeline computes. Any other energy is a stylistic choice in disguise.
        data.energy = math.pi
        data.angle = 0.0                  # hard directional, no soft shadow edge
        data.use_shadow = False           # the game does not self-shadow these
        ob = bpy.data.objects.new(f"Key{i}", data)
        scene.collection.objects.link(ob)
        vec = mathutils.Vector(direction).normalized()
        ob.rotation_euler = vec.to_track_quat("-Z", "Y").to_euler()

    world = bpy.data.worlds.new("W")
    world.use_nodes = True
    bg = world.node_tree.nodes["Background"]
    bg.inputs[0].default_value = (*(c / 255.0 for c in ambient), 1.0)
    bg.inputs[1].default_value = 1.0
    scene.world = world

    # Generals shades with plain Lambert: no specular, no roughness model, no
    # global illumination. Cycles adds all three by default, and the result reads
    # as a modern render of a 2003 model rather than as the unit.
    flattened = 0
    for mat in bpy.data.materials:
        if not mat.use_nodes:
            continue
        for node in mat.node_tree.nodes:
            if node.type != "BSDF_PRINCIPLED":
                continue
            for key, value in (("Specular IOR Level", 0.0), ("Specular", 0.0),
                               ("Roughness", 1.0), ("Metallic", 0.0),
                               ("Coat Weight", 0.0), ("Sheen Weight", 0.0)):
                if key in node.inputs:
                    node.inputs[key].default_value = value
            flattened += 1
    if flattened:
        print(f"flattened {flattened} material(s) to diffuse")

    if args.top_mask is not None:
        topmat = bpy.data.materials.new("topmask")
        topmat.use_nodes = True
        nt = topmat.node_tree
        nt.nodes.clear()
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        sep = nt.nodes.new("ShaderNodeSeparateXYZ")
        gt = nt.nodes.new("ShaderNodeMath")
        gt.operation = "GREATER_THAN"
        gt.inputs[1].default_value = args.top_mask
        em = nt.nodes.new("ShaderNodeEmission")
        out = nt.nodes.new("ShaderNodeOutputMaterial")
        nt.links.new(geo.outputs["Normal"], sep.inputs[0])
        nt.links.new(sep.outputs["Z"], gt.inputs[0])
        nt.links.new(gt.outputs[0], em.inputs["Color"])
        nt.links.new(em.outputs[0], out.inputs["Surface"])
        for ob in bpy.context.scene.objects:
            if ob.type == "MESH":
                ob.data.materials.clear()
                ob.data.materials.append(topmat)
        print(f"top-mask pass: up-facing surfaces (normal z > {args.top_mask}) white")

    # AgX (the Blender 4.x/5.x default) is a filmic tone map. It desaturates and
    # lifts midtones, which is right for photorealism and wrong for matching a
    # fixed-function game renderer. Standard passes the linear result through.
    # This alone accounts for much of the washed-out look of the first renders.
    try:
        scene.view_settings.view_transform = "Standard"
        scene.view_settings.look = "None"
    except TypeError as exc:              # noqa: BLE001 - name varies by version
        print(f"note: could not set Standard view transform ({exc})")

    # Direct light only. The game has no bounce lighting, so letting Cycles add
    # interreflection would brighten cavities the game renders dark.
    if args.engine == "CYCLES":
        scene.cycles.max_bounces = 1
        scene.cycles.diffuse_bounces = 1
        scene.cycles.glossy_bounces = 0
        scene.cycles.transmission_bounces = 0

    if args.shadow_only:
        if args.shadow_drop_flat is not None:
            import bmesh
            bpy.context.view_layer.update()
            gone = 0
            for ob in list(scene.collection.all_objects):
                if ob.type != "MESH" or ob.hide_render:
                    continue
                world, turn = ob.matrix_world, ob.matrix_world.to_3x3().inverted().transposed()
                ob.data = ob.data.copy()
                bm = bmesh.new()
                bm.from_mesh(ob.data)
                bm.normal_update()
                flat = [f for f in bm.faces if abs((turn @ f.normal).normalized().z) > 0.9 and all((world @ v.co).z <= args.shadow_drop_flat for v in f.verts)]
                bmesh.ops.delete(bm, geom=flat, context="FACES")
                gone += len(flat)
                bm.to_mesh(ob.data)
                bm.free()
            print(f"shadow: {gone} flat face(s) at or below z = {args.shadow_drop_flat} cast nothing")
        if args.shadow_drop_low is not None:          # 12-24: floor slabs, rims and ground sheets of wreck models cast a footprint-sized shadow
            import bmesh
            bpy.context.view_layer.update()
            gone = 0
            for ob in list(scene.collection.all_objects):
                if ob.type != "MESH" or ob.hide_render:
                    continue
                world = ob.matrix_world
                ob.data = ob.data.copy()
                bm = bmesh.new()
                bm.from_mesh(ob.data)
                low = [f for f in bm.faces if all((world @ v.co).z <= args.shadow_drop_low for v in f.verts)]
                bmesh.ops.delete(bm, geom=low, context="FACES")
                gone += len(low)
                bm.to_mesh(ob.data)
                bm.free()
            print(f"shadow: {gone} face(s) wholly at or below z = {args.shadow_drop_low} cast nothing")
        for ob in list(scene.collection.all_objects):
            if ob.type == "MESH":
                ob.visible_camera = False
            elif ob.type == "LIGHT":
                bpy.data.objects.remove(ob, do_unlink=True)
        bg.inputs[1].default_value = 0.0
        _sm = bpy.data.meshes.new("ShadowCatcher")
        _R = 100000.0
        _sm.from_pydata([(-_R, -_R, 0.0), (_R, -_R, 0.0), (_R, _R, 0.0), (-_R, _R, 0.0)], [], [(0, 1, 2, 3)])
        _sm.update()
        _so = bpy.data.objects.new("ShadowCatcher", _sm)
        scene.collection.objects.link(_so)
        _so.is_shadow_catcher = True
        _sun = bpy.data.lights.new("ShadowSun", type="SUN")
        _sun.energy = math.pi
        _sv = [float(v) for v in args.shadow_only.split(",")]
        _sun.angle = math.radians(_sv[3] if len(_sv) > 3 else 6.0)      # the sun's size: a larger one softens the edge
        _sob = bpy.data.objects.new("ShadowSun", _sun)
        scene.collection.objects.link(_sob)
        _sob.rotation_euler = mathutils.Vector(_sv[:3]).normalized().to_track_quat("-Z", "Y").to_euler()
        print(f"shadow only, sun travelling along {args.shadow_only}")

    frames = frame_angles
    print(f"rendering {len(frames)} facings, pitch {args.pitch} deg, "
          f"{'classic' if args.classic else 'uniform'} spacing, {args.size}px, "
          f"engine {args.engine}")

    # Bake the turntable into keyframes and render ONE animation, rather than calling
    # bpy.ops.render.render(write_still=True) in a Python loop. That loop crashes
    # Blender 5.2.1 headless with EXCEPTION_ACCESS_VIOLATION after a handful of
    # frames (reproduced here at frame 5, same fault address under both Cycles and
    # EEVEE), which is why this is written the long way round.
    # CONSTANT interpolation matters: the classic facing angles are deliberately
    # NOT evenly spaced, so any easing between them would render wrong angles.
    # Set the interpolation DEFAULT before inserting, rather than walking the action
    # afterwards. Blender 5.x moved F-Curves under action slots/layers and
    # `action.fcurves` no longer exists, so the old walk raises AttributeError.
    # This preference is honoured at insert time and works on 2.9x through 5.x.
    try:
        bpy.context.preferences.edit.keyframe_new_interpolation_type = "CONSTANT"
    except Exception as exc:                      # noqa: BLE001 - non-fatal
        print(f"note: could not set CONSTANT keyframe default ({exc})")

    # Sample the imported animation clip, if there is one, and BAKE facing and pose
    # together onto one timeline.
    #
    # Frame order is FACING-MAJOR because that is what the engine reads: the frames
    # for facing f start at f * Length, so the sheet is [facing0 poses...,
    # facing1 poses..., ...]. Writing it pose-major produces a unit that cycles
    # through its facings while standing still.
    #
    # It is baked rather than rendered as a loop of animation passes because
    # `bpy.ops.render.render()` called repeatedly crashes Blender 5.2.1 headless.
    # One animation pass over a pre-baked timeline keeps the proven path.
    _range = None
    if args.anim_range:
        try:
            _range = [int(v) for v in str(args.anim_range).split(",")[:2]]
        except ValueError:
            raise SystemExit(f"--anim-range wants LO,HI; got {args.anim_range!r}")
    poses = (sample_poses(armature, args.anim_frames, _range)
             if armature else [None])
    if args.shrink_bone:
        _want = {n.strip().lower() for n in args.shrink_bone.split(",") if n.strip()}
        _have = {b.name.lower() for b in armature.pose.bones} if armature else set()
        if not _want <= _have:
            raise SystemExit(f"--shrink-bone names no bone {sorted(_want - _have)}. Bones: {', '.join(b.name for b in armature.pose.bones)}")
        if not poses or poses[0] is None:
            raise SystemExit("--shrink-bone needs --animation with --anim-frames above 1 (it edits the sampled poses)")
        for _pose in poses:
            for _bn in list(_pose):
                if _bn.lower() in _want:
                    _s = _pose[_bn]
                    _pose[_bn] = (_s[0], _s[1], (0.0001, 0.0001, 0.0001))
        print(f"shrank {len(_want)} bone(s) to a point in {len(poses)} pose(s): {', '.join(sorted(_want))}")
    # (2026-11-27) KNOWN LIMIT: with an EMBEDDED action (an _A4 construction fence, an _A2 crane) Blender 5 refuses the bake's keys ("Could not insert
    # key into FCurve... for slot") and the model's own action plays, so an --anim-frames N render draws action frames 1..N, not N frames spread over
    # the action. Those actions also key mesh VISIBILITY, which bone snapshots cannot carry. Use --action-frame F (one render of action frame F, the
    # action left intact) for exact frames of an embedded action.
    if len(poses) > 1:
        print(f"baking {len(poses)} pose(s) x {len(frames)} facing(s) = "
              f"{len(poses) * len(frames)} frames, facing-major")

    out_frame = 0
    for idx, yaw in frames:
        for pose in poses:
            out_frame += 1
            r0 = yaw + args.yaw_offset
            if args.screen_true_facings:
                # (2026-11-27): OpenRA moves a unit at its facing's UNCOMPRESSED screen angle, but the pitched camera compresses ground angles (a
                # model at ground angle r draws at atan2(sin r sin pitch, cos r)); turn the model so its drawn heading equals the screen angle r0
                # (screen-right is world +x: the camera looks along +y)
                r0 = math.degrees(math.atan2(math.sin(math.radians(r0)) / math.sin(math.radians(args.pitch)), math.cos(math.radians(r0))))
            pivot.rotation_euler = (0.0, 0.0, math.radians(r0))
            pivot.keyframe_insert(data_path="rotation_euler", frame=out_frame)
            if pose is not None:
                apply_pose(armature, pose, out_frame)

    total = out_frame
    # BONE REPORT: for every output frame, the render-pixel position of each armature bone whose name matches --bone-report, plus the pixel position
    # of that bone moved one model unit along world +X, +Y and +Z (so a later 2D pass can place effects such as stock particle systems in this exact
    # camera). Written to <out>/bones.json; frame keys are 0-based like the facing-NNNN.png files.
    if args.bone_report and armature is not None:
        import re as _re
        from bpy_extras.object_utils import world_to_camera_view
        from mathutils import Vector
        rx = _re.compile(args.bone_report)
        rep = {}
        for fr in range(1, total + 1):
            scene.frame_set(fr)
            bpy.context.view_layer.update()
            row = {}
            for pb in armature.pose.bones:
                if not rx.search(pb.name):
                    continue
                w = armature.matrix_world @ pb.head
                pts = []
                for d in (Vector((0, 0, 0)), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))):
                    u = world_to_camera_view(scene, scene.camera, w + d)
                    pts.append([round(u.x * args.size, 3), round((1 - u.y) * args.size, 3), round(u.z, 4)])
                row[pb.name] = pts
            rep[fr - 1] = row
        os.makedirs(args.out, exist_ok=True)
        with open(os.path.join(args.out, "bones.json"), "w", encoding="utf-8") as fh:
            json.dump(rep, fh)
        print(f"bone report: {len(rep)} frame(s), {len(next(iter(rep.values()), {}))} bone(s) -> bones.json")
    # 2026-12-25: --heading-report says where the model's forward line is DRAWN in every frame: the pivot's local +X (drawn straight up at facing 0
    # with --yaw-offset 90) projected through this scene's camera, in degrees counter-clockwise from straight up, the way the engine counts a facing.
    # No pixel changes.
    if args.heading_report:
        try:
            from bpy_extras.object_utils import world_to_camera_view
            from mathutils import Vector
            rep = {}
            for fr in range(1, total + 1):
                scene.frame_set(fr)
                bpy.context.view_layer.update()
                a = world_to_camera_view(scene, scene.camera, pivot.matrix_world @ Vector((0, 0, 0)))
                b = world_to_camera_view(scene, scene.camera, pivot.matrix_world @ Vector((1, 0, 0)))
                rep[fr - 1] = round(math.degrees(math.atan2(-(b.x - a.x), b.y - a.y)) % 360, 2)          # the frame is square: x and y have one scale
            os.makedirs(args.out, exist_ok=True)
            with open(os.path.join(args.out, "heading.json"), "w", encoding="utf-8") as fh:
                json.dump(rep, fh)
            print(f"heading report: {len(rep)} frame(s) -> heading.json")
        except Exception as e:          # a report must never cost the frames
            print(f"heading report FAILED: {e!r}")
    # (2026-11-27): --action-frame F renders the single output frame at scene frame F, so the model's own embedded action (and an occluder kept with
    # --occluder-frame) is evaluated there, visibility keys included; the turntable keys are constant.
    first = 1
    if args.action_frame is not None:
        if total != 1:
            raise SystemExit("--action-frame needs exactly one output frame (one facing, no --anim-frames)")
        first = int(args.action_frame)
    scene.frame_start = first
    scene.frame_end = first + total - 1
    # Blender appends the frame number to this prefix, 1-based.
    scene.render.filepath = os.path.join(args.out, "frame-")
    bpy.ops.render.render(animation=True)

    # Rename to 0-based so the filenames match OpenRA frame indices directly.
    for idx in range(total):
        src = os.path.join(args.out, f"frame-{idx + first:04d}.png")
        dst = os.path.join(args.out, f"facing-{idx:04d}.png")
        if os.path.exists(src):
            if os.path.exists(dst):
                os.remove(dst)
            os.rename(src, dst)

    # The expected count is facings TIMES poses, not facings. An animated sequence
    # bakes every pose of every facing onto one timeline, so a 6-pose run cycle at
    # 8 facings is 48 frames and not 8. This check compared against len(frames)
    # and so failed every animated render AFTER producing all of them correctly.
    made = len([f for f in os.listdir(args.out) if f.startswith("facing-")])
    print(f"done: {made} of {total} frames in {args.out} "
          f"({len(frames)} facings x {len(poses)} pose(s))")
    if made != total:
        raise SystemExit(f"expected {total} frames, got {made}")

    # THE PROJECTION, WRITTEN DOWN, so no downstream tool has to re-derive it.
    #
    # `finish-sprite-sheet.py` needs to know where the actor's origin sits in
    # these frames to anchor a sheet without the unit wobbling, and a turret pass
    # needs to land on exactly the same point as the body pass it belongs to.
    # Both are functions of pitch, ortho scale and render size, and both were on
    # course to be re-implemented from those three constants in a second tool.
    # That is the mistake that cost a re-render once already, when the `--hide`
    # default was maintained in two places and the copies diverged.
    meta = {
        "size": args.size,
        "pitch": args.pitch,
        "facings": len(frames),
        "poses": len(poses),
        "frames": total,
        "classic": bool(args.classic),
        "yawOffset": args.yaw_offset,
        "orthoScale": ortho_scale,
        # The camera aim, as offsets from the turntable pivot. Written so a
        # bolt-on attachment can borrow this hull's exact framing via
        # `--frame-from`; originPx alone is not enough to reconstruct it.
        "centre": [centre_h, centre_up],
        "orthoPad": args.ortho_pad,
        "pxPerWorld": px_per_world,
        "modelSpan": [span_x, span_y, span_z],
        # The pixel every frame is registered to: the turntable pivot, which is
        # the model's ground centre and the point OpenRA draws an actor at.
        "originPx": [origin_px[0], origin_px[1]],
        # the turntable pivot in model space, so a part rendered from another model can turn about the hull's pivot (`--frame-from`)
        "pivot": [cx, cy, cz],
        "model": os.path.basename(args.model),
        "frameFrom": args.frame_from,
        "pass": {"only": args.only, "onlyBone": args.only_bone,
                 "hideBone": args.hide_bone, "hide": args.hide,
                 "animation": os.path.basename(args.animation)
                 if args.animation else None},
    }
    with open(os.path.join(args.out, "render-meta.json"), "w",
              encoding="utf-8") as handle:
        json.dump(meta, handle, indent=1)


if __name__ == "__main__":
    main()
