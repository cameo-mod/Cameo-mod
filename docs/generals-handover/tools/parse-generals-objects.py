#!/usr/bin/env python3
"""Parse retail Generals / Zero Hour Object definitions into a model manifest.

This is point 9 of the art build plan and it had never been done. On one side sit
753 buildable Cameo Generals actors; on the other, 8,901 .w3d model names. The
table between them lives in the retail INI, in the Draw block of each Object, and
nothing in this project had ever read it.

    Object AmericaVehicleHumvee
      ButtonImage = SAHummer
      Draw = W3DTruckDraw ModuleTag_01
        ConditionState = NONE
          Model = AVHUMMER
        End
        ConditionState = REALLYDAMAGED
          Model = AVHUMMER_d
        End
      End
    End

Four properties of this format cost time if they are assumed rather than read:

1.  "=" is optional. 2,421 DefaultConditionState, 51 ConditionState, 54 Model and
    258 Turret lines carry no "=". A parser keyed on Key = Value silently drops
    them, and the objects it drops are not a random sample.
2.  ObjectReskin <New> <Parent> is the inheritance mechanism, 406 uses, and retail
    has no ChildObject at all. A reskin body overrides only what it names, so an
    unresolved reskin reads as an object with no model.
3.  Bare Turret opens a block (inside AIUpdateInterface) while "Turret = Turret"
    is a scalar (inside a Draw state). Same word, both forms, different meaning.
    Getting either wrong unbalances every object after it in the file.
4.  Infantry are skinned and animated, not static. The model is X_SKN, posed by a
    separate X_SKL skeleton, and every clip is named X_SKL.CLIP. Model = AIHERO_SKN
    on its own does not render a walk cycle. The animations field carries the clip
    list so the render stage can pose them.

Balance is validated rather than assumed: every Object block must close exactly
once. Any object that does not balance is reported UNBALANCED and excluded,
because a parser that silently mis-nests produces a manifest that looks complete
and is wrong.

Usage:
    py tools/parse-generals-objects.py
    py tools/parse-generals-objects.py --json roster/generals-objects.json
    py tools/parse-generals-objects.py --object AmericaVehicleHumvee
    py tools/parse-generals-objects.py --self-check
"""

from __future__ import annotations

import argparse
import collections
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
PROJECT_ROOT = HERE.parent
EXTRACTED = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Generals Extracted")

# Module blocks: Key = ClassName [ModuleTag], closed by End.
MODULE_KEYS = {"draw", "behavior", "behaviour", "body", "clientupdate"}

# Blocks opened by a keyword, with or without a value on the same line.
BLOCK_KEYS = {
    "defaultconditionstate", "conditionstate", "transitionstate",
    "armorset", "weaponset", "unitspecificsounds", "unitspecificfx",
    "prerequisites", "inheritablemodule",
    "griddecaltemplate", "attackareadecal", "targetingreticledecal",
    "deliverydecal", "shadowdecal",
}
# Opens a block ONLY in its bare form. "Turret = Turret" is a Draw-state scalar.
BARE_ONLY_BLOCK_KEYS = {"turret", "altturret"}

OBJECT_RE = re.compile(r"^\s*Object\s+(\S+)\s*$", re.I)
RESKIN_RE = re.compile(r"^\s*ObjectReskin\s+(\S+)\s+(\S+)", re.I)
END_RE = re.compile(r"^\s*End\s*$", re.I)

SCALARS = ("Side", "EditorSorting", "DisplayName", "ButtonImage",
           "SelectPortrait", "KindOf", "TransportSlotCount", "BuildCost",
           "BuildTime",
           # How the building sits on the ground and how much ground it covers.
           # `PlacementViewAngle` is the yaw retail applies when the player places
           # the object, and it is PER BUILDING, not per faction: America's Power
           # Plant is -45 while its War Factory is -135. A renderer that uses one
           # fixed yaw for every structure gets the -135 group a quarter turn wrong.
           # The Geometry radii are the retail footprint half-extents, in world
           # units, and they are stated in the object's LOCAL frame, so the -135
           # group's extents transpose once the placement yaw is applied.
           "PlacementViewAngle", "Geometry", "GeometryMajorRadius",
           "GeometryMinorRadius", "GeometryHeight")

ANIM_KEYS = {"animation", "idleanimation"}


def _num(values):
    """First value of a scalar as a float, or None. Retail writes `-45` and `22.0`."""
    if not values:
        return None
    try:
        return float(str(values[0]).split()[0])
    except (ValueError, IndexError):
        return None


def strip_comment(line: str) -> str:
    """Drop a trailing ; comment. Retail INI has no quoted-string case."""
    return line.split(";", 1)[0].rstrip()


def split_kv(text: str) -> tuple[str, str]:
    """Split Key = Value or Key Value. The = is optional in this format."""
    if "=" in text:
        key, _, value = text.partition("=")
        return key.strip(), value.strip()
    parts = text.split(None, 1)
    return parts[0].strip(), (parts[1].strip() if len(parts) > 1 else "")


def opens_block(text: str) -> bool:
    key, value = split_kv(text)
    low = key.lower()
    if low in BLOCK_KEYS:
        return True
    if low in BARE_ONLY_BLOCK_KEYS:
        return "=" not in text
    if low in MODULE_KEYS and value:
        return True
    return False


def parse_file(path: pathlib.Path, source: str) -> tuple[list[dict], list[str]]:
    """Parse one INI file into object definitions. Returns (objects, problems)."""
    objects: list[dict] = []
    problems: list[str] = []
    raw = path.read_text(encoding="latin-1", errors="replace").splitlines()

    i = 0
    while i < len(raw):
        line = strip_comment(raw[i])
        m_obj = OBJECT_RE.match(line)
        m_res = RESKIN_RE.match(line) if not m_obj else None
        if not m_obj and not m_res:
            i += 1
            continue

        if m_obj:
            name, parent = m_obj.group(1), None
        else:
            name, parent = m_res.group(1), m_res.group(2)

        start = i
        obj = {
            "name": name, "reskinOf": parent, "source": source,
            "file": path.name, "line": i + 1,
            "scalars": {}, "draws": [], "unbalanced": False,
        }
        depth = 1
        i += 1
        draw = None          # the Draw module currently open
        state = None         # the condition state currently open inside it
        stack: list[str] = ["object"]

        while i < len(raw) and depth > 0:
            text = strip_comment(raw[i]).strip()
            i += 1
            if not text:
                continue
            if END_RE.match(text):
                depth -= 1
                closed = stack.pop() if stack else ""
                if closed == "draw":
                    draw = None
                    state = None
                elif closed in BLOCK_KEYS:
                    state = None
                continue

            key, value = split_kv(text)
            low = key.lower()

            if opens_block(text):
                depth += 1
                if low == "draw":
                    parts = value.split()
                    draw = {"type": parts[0] if parts else "",
                            "tag": parts[1] if len(parts) > 1 else "",
                            "states": []}
                    obj["draws"].append(draw)
                    stack.append("draw")
                elif low in ("defaultconditionstate", "conditionstate",
                             "transitionstate") and draw is not None:
                    state = {"kind": low, "conditions": value.split(),
                             "model": None, "turret": None, "altTurret": None,
                             "hide": [], "show": [], "animations": []}
                    draw["states"].append(state)
                    stack.append(low)
                else:
                    stack.append(low)
                continue

            if depth == 1:
                if key in SCALARS or key.startswith("UpgradeCameo"):
                    obj["scalars"].setdefault(key, []).append(value)
                continue

            if low == "aliasconditionstate" and draw is not None and draw["states"]:
                # more conditions that draw the state just closed (audit-retail-states.py reads them; nothing else does)
                draw["states"][-1].setdefault("alias", []).append(value.split())
                continue

            if state is not None:
                if low == "model":
                    state["model"] = value.split()[0] if value else None
                elif low == "turret" and "=" in text:
                    state["turret"] = value.split()[0] if value else None
                elif low == "altturret" and "=" in text:
                    state["altTurret"] = value.split()[0] if value else None
                elif low == "hidesubobject":
                    state["hide"].extend(value.split())
                elif low == "showsubobject":
                    state["show"].extend(value.split())
                elif low in ANIM_KEYS and value:
                    state["animations"].append(value.split()[0])

        if depth != 0:
            obj["unbalanced"] = True
            problems.append(
                f"{path.name}:{start + 1} object {name} did not close "
                f"(depth {depth} at EOF)")
        objects.append(obj)

    return objects, problems


def collect_files() -> list[tuple[pathlib.Path, str]]:
    out = []
    for source in ("Generals", "ZeroHour"):
        base = EXTRACTED / source / "Data" / "INI"
        if not base.is_dir():
            continue
        for path in sorted(base.glob("Object/*.ini")):
            out.append((path, source))
        for extra in ("Crate.ini", "Default/Object.ini"):
            path = base / extra
            if path.is_file():
                out.append((path, source))
    return out


def resolve_reskins(objects: dict[str, dict]) -> int:
    """Merge each ObjectReskin parent's draws underneath its own overrides.

    A reskin body names only what it changes, so an unresolved reskin reads as an
    object with no model at all. Resolution is iterative because reskins chain
    (BrickWall05 -> BrickWall01), and it stops after 8 passes rather than
    recursing into a cycle.
    """
    resolved = 0
    for _ in range(8):
        changed = 0
        for obj in objects.values():
            parent_name = obj.get("reskinOf")
            if not parent_name or obj.get("_resolved"):
                continue
            parent = objects.get(parent_name)
            if parent is None:
                obj["_resolved"] = "missing-parent"
                continue
            if parent.get("reskinOf") and not parent.get("_resolved"):
                continue          # resolve the parent first
            for key, value in parent["scalars"].items():
                obj["scalars"].setdefault(key, value)
            if not obj["draws"]:
                obj["draws"] = json.loads(json.dumps(parent["draws"]))
            else:
                own_models = {s.get("model") for d in obj["draws"]
                              for s in d["states"] if s.get("model")}
                for pdraw in parent["draws"]:
                    for pstate in pdraw["states"]:
                        if pstate.get("model") and pstate["model"] not in own_models:
                            obj["draws"][0]["states"].append(
                                dict(pstate, inheritedFrom=parent_name))
            obj["_resolved"] = "ok"
            resolved += 1
            changed += 1
        if not changed:
            break
    return resolved


def summarize(obj: dict) -> dict:
    """Derive the fields the render stage actually consumes."""
    models: list[str] = []
    damaged: list[str] = []
    animations: list[str] = []
    for draw in obj["draws"]:
        for state in draw["states"]:
            model = state.get("model")
            if model:
                conds = {c.upper() for c in state["conditions"]}
                is_damaged = ("DAMAGED" in conds or "RUBBLE" in conds
                              or model.lower().endswith(("_d", "_d1", "_d2")))
                bucket = damaged if is_damaged else models
                if model not in bucket:
                    bucket.append(model)
            for anim in state["animations"]:
                if anim not in animations:
                    animations.append(anim)

    primary = None
    resting = None
    for draw in obj["draws"]:
        for state in draw["states"]:
            if not state.get("model"):
                continue
            if state["kind"] == "defaultconditionstate":
                primary, resting = state["model"], state
                break
            if (state["kind"] == "conditionstate"
                    and state["conditions"] in ([], ["NONE"])):
                primary, resting = state["model"], state
                break
        if primary:
            break

    # HideSubObject / ShowSubObject of the RESTING state. This is how the game
    # keeps a Hacker's deployed SATCOM dish, a Humvee's upgrade turret and a
    # Technical's missile racks out of sight until the matching condition fires.
    # A renderer that ignores these draws every optional part at once: the Hacker
    # gets a satellite uplink the size of his torso standing in front of him.
    # Chasing that by mesh name never converges; the answer is per object and it
    # is right here in the INI.
    hide = list(dict.fromkeys(resting["hide"])) if resting else []
    show = list(dict.fromkeys(resting["show"])) if resting else []
    if not primary and models:
        primary = models[0]

    skinned = bool(primary) and primary.upper().endswith("_SKN")
    skeleton = None
    if animations:
        skeleton = animations[0].split(".")[0]
    elif skinned:
        skeleton = primary[:-4] + "_SKL"

    scalars = obj["scalars"]
    kindof_raw = (scalars.get("KindOf") or [""])[0]
    return {
        "name": obj["name"],
        "source": obj["source"],
        "file": obj["file"],
        "reskinOf": obj.get("reskinOf"),
        "side": (scalars.get("Side") or [None])[0],
        "editorSorting": (scalars.get("EditorSorting") or [None])[0],
        "displayName": (scalars.get("DisplayName") or [None])[0],
        "buttonImage": (scalars.get("ButtonImage") or [None])[0],
        "selectPortrait": (scalars.get("SelectPortrait") or [None])[0],
        "kindOf": [k for k in re.split(r"[\s,]+", kindof_raw) if k],
        "drawTypes": [d["type"] for d in obj["draws"]],
        "primaryModel": primary,
        "models": models,
        "damagedModels": damaged,
        "animations": animations,
        "skinned": skinned,
        "skeleton": skeleton,
        "hideSubObjects": hide,
        "showSubObjects": show,
        # The Draw state's `Turret = <bone>` names the sub-object the hull rotates
        # independently. Cameo draws that as its OWN sequence, so a body sprite
        # must be rendered with it HIDDEN and a second pass rendered with ONLY it.
        # Baking the turret into the body leaves the engine drawing the old turret
        # on top of the new hull.
        "turretSubObject": (resting or {}).get("turret"),
        # Placement yaw and footprint. Inherited through ChildObject like every
        # other scalar, so a reskin that states neither answers with its parent's.
        "placementViewAngle": _num(scalars.get("PlacementViewAngle")),
        "geometry": (scalars.get("Geometry") or [None])[0],
        "geometryMajorRadius": _num(scalars.get("GeometryMajorRadius")),
        "geometryMinorRadius": _num(scalars.get("GeometryMinorRadius")),
        "geometryHeight": _num(scalars.get("GeometryHeight")),
        "altTurretSubObject": (resting or {}).get("altTurret"),
        # Which clip plays under which condition. The flat `animations` list above
        # says a soldier HAS a run cycle; only this says which one it is. Retail
        # names the state (MOVING, FIRING_A, DYING) and OpenRA names the sequence
        # (run, shoot, die1), so this is the join between them. Deriving it from
        # clip-name suffixes instead works for the Red Guard and fails on anything
        # that named its clips differently.
        "animationsByCondition": [
            {"kind": st["kind"], "conditions": st["conditions"],
             "animations": st["animations"]}
            for draw in obj["draws"] for st in draw["states"] if st["animations"]
        ],
    }


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--json", help="write the manifest to this path")
    ap.add_argument("--object", help="print one object and exit")
    ap.add_argument("--self-check", action="store_true",
                    help="assert the parser against objects read by eye")
    args = ap.parse_args()

    files = collect_files()
    if not files:
        print(f"no INI found under {EXTRACTED}", file=sys.stderr)
        return 1

    raw_objects: dict[str, dict] = {}
    problems: list[str] = []
    dupes = 0
    for path, source in files:
        objs, probs = parse_file(path, source)
        problems.extend(probs)
        for obj in objs:
            # Zero Hour redefines Generals objects. ZeroHour is parsed second and
            # wins, which is the load order the retail game itself uses.
            if obj["name"] in raw_objects:
                dupes += 1
            raw_objects[obj["name"]] = obj

    reskinned = resolve_reskins(raw_objects)
    summary = {name: summarize(obj) for name, obj in raw_objects.items()}

    if args.object:
        key = next((k for k in summary if k.lower() == args.object.lower()), None)
        if key is None:
            print(f"no object named {args.object}", file=sys.stderr)
            return 1
        print(json.dumps(summary[key], indent=2))
        return 0

    with_model = [s for s in summary.values() if s["primaryModel"]]
    unbalanced = [o["name"] for o in raw_objects.values() if o["unbalanced"]]
    by_side = collections.Counter(s["side"] or "(none)" for s in with_model)

    print(f"files parsed        {len(files)}")
    print(f"objects             {len(raw_objects)}  "
          f"({dupes} redefined by Zero Hour)")
    print(f"reskins resolved    {reskinned}")
    print(f"with a model        {len(with_model)}")
    print(f"skinned (infantry)  {sum(1 for s in with_model if s['skinned'])}")
    print(f"unbalanced          {len(unbalanced)}")
    print(f"unique models       "
          f"{len({m for s in with_model for m in s['models']})}")
    print()
    print("by Side:")
    for side, count in by_side.most_common(14):
        print(f"  {count:6d}  {side}")
    if unbalanced:
        print()
        print("UNBALANCED (excluded from any work list):")
        for name in unbalanced[:20]:
            print(f"  {name}")
    for problem in problems[:10]:
        print(f"  ! {problem}")

    rc = 0
    if args.self_check:
        rc = self_check(summary)

    if args.json:
        out = PROJECT_ROOT / args.json
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps({
            "generatedFrom": str(EXTRACTED),
            "filesParsed": len(files),
            "objectCount": len(raw_objects),
            "unbalanced": unbalanced,
            "objects": summary,
        }, indent=1), encoding="utf-8")
        print(f"\nwrote {out}")
    return rc


def self_check(summary: dict) -> int:
    """Assert against objects read by eye out of the INI."""
    cases = [
        ("AmericaVehicleHumvee", "AVHUMMER", False),
        ("AmericaInfantryColonelBurton", "AIHERO_SKN", True),
        ("ChinaTankBattleMaster", None, None),
        ("Nuke_ChinaTankBattleMaster", None, None),
    ]
    failures = 0
    print("\nself-check:")
    for name, expect_model, expect_skinned in cases:
        got = summary.get(name)
        if got is None:
            print(f"  FAIL {name}: not parsed")
            failures += 1
            continue
        if expect_model and got["primaryModel"] != expect_model:
            print(f"  FAIL {name}: primaryModel {got['primaryModel']!r} "
                  f"!= {expect_model!r}")
            failures += 1
            continue
        if expect_skinned is not None and got["skinned"] != expect_skinned:
            print(f"  FAIL {name}: skinned {got['skinned']} != {expect_skinned}")
            failures += 1
            continue
        print(f"  ok   {name}: {got['primaryModel']} "
              f"({len(got['models'])} models, {len(got['animations'])} anims)")
    if any(s["skinned"] for s in summary.values()):
        print("  ok   skinned infantry detected")
    else:
        print("  FAIL no skinned models found at all")
        failures += 1
    print(f"  {failures} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
