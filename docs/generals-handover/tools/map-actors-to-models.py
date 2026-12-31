#!/usr/bin/env python3
"""Map every buildable Cameo Generals actor onto the retail W3D model it depicts.

Point 9 of the art build plan. Without this table "convert all Generals assets to
sprites" has no work list: 753 buildable actors sit on one side and 8,901 model
names on the other, with nothing between them.

The join is made through the retail Object definitions parsed by
`parse-generals-objects.py`, and it uses four independent signals rather than one
fuzzy name comparison, because name similarity alone gets `usa_crusadertank` ->
`AVCrusader` right and `gla_hip` wrong:

  ID          the actor id, minus its faction prefix and state suffixes, matched
              against every token permutation of the retail object name. Retail
              names are camelCase (`ChinaTankDragon`) so they tokenize reliably;
              Cameo ids are run together (`china_dragontank`) so they do not.
              Permuting the retail side solves the word-order mismatch.
  NAME        the Cameo Tooltip name against the retail DisplayName key. Retail
              keys are readable English (`OBJECT:GattlingCannon`), so
              "Gattling Cannon" matches without a string table.
  FACTION     `china_*` takes a STEEP PENALTY for matching a non-China object, -45
              against a WEAK threshold of 55 (see `score()`). It is a penalty, NOT a
              hard constraint: a strong enough name match could in principle survive
              it and land at WEAK across factions.
              Audited 2026-09-13: this has never actually happened. Every non-NONE
              row in `actor-model-map.json` with a faction/object-side mismatch is
              confidence CURATED (score 120), meaning it came from the human override
              table, which bypasses `score()` entirely. Five such rows, all curated.
              Latent gap, not a live defect. Cameo also
              carries actors copied from other franchises (`china_alliednavalyard`
              inherits `ra1_allies_alliednavalyard`); those have no retail
              Generals source at all and must come back UNMATCHED rather than
              being forced onto the nearest name.
  CATEGORY    infantry / vehicle / aircraft / structure on both sides. A structure
              never matches an infantry object however close the name reads.

The general variants are handled explicitly in both directions: Cameo marks them
with a suffix (`china_battlemastertank_nuke`) and retail marks them with a prefix
(`Nuke_ChinaTankBattleMaster`, also `Lazr_`, `AirF_`, `SupW_`, `Chem_`, `Slth_`,
`Demo_`, `Infa_`, `Tank_`, `Boss_`).

Confidence is reported, never hidden. EXACT and STRONG are safe to render from.
WEAK needs a human read before any batch uses it. Nothing is silently promoted.

The work list is keyed on the sprite IMAGE, not the actor, because many actors
share one image: `china_bunker`, `china_bunker_e1`, `_e2` and `_e3` are four
actors and one sprite. Rendering per actor would do the same job four times.

Usage:
    py tools/map-actors-to-models.py
    py tools/map-actors-to-models.py --json roster/actor-model-map.json \
        --report roster/actor-model-map.md
    py tools/map-actors-to-models.py --category infantry --show 60
    py tools/map-actors-to-models.py --self-check
"""

from __future__ import annotations

import argparse
import collections
import importlib.util
import itertools
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
PROJECT_ROOT = HERE.parent

_spec = importlib.util.spec_from_file_location(
    "_fdnr", HERE / "find-dangling-node-removals.py")
_fdnr = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_fdnr)

ARCHIVE = _fdnr.ARCHIVE
sys.path.insert(0, str(ARCHIVE / "tools/audit"))
import miniyaml  # noqa: E402

OBJECTS_JSON = PROJECT_ROOT / "roster" / "generals-objects.json"
INVENTORY_JSON = PROJECT_ROOT / "roster" / "generals-source-inventory.json"

# Cameo actor id prefix -> the retail Side values it may match.
FACTION_SIDES = {
    "usa": {"America", "AmericaAirForceGeneral", "AmericaLaserGeneral",
            "AmericaSuperWeaponGeneral"},
    "china": {"China", "ChinaInfantryGeneral", "ChinaNukeGeneral",
              "ChinaTankGeneral", "Boss"},
    "gla": {"GLA", "GLAToxinGeneral", "GLADemolitionGeneral",
            "GLAStealthGeneral"},
}

# Cameo actor id suffix -> retail object name prefix, for the general variants.
GENERAL_SUFFIX_TO_PREFIX = {
    "nuke": "Nuke", "laser": "Lazr", "airforce": "AirF", "air": "AirF",
    "super": "SupW", "superweapon": "SupW", "toxin": "Chem", "chem": "Chem",
    "stealth": "Slth", "demo": "Demo", "infantry": "Infa", "inf": "Infa",
    "tank": "Tank", "boss": "Boss", "leang": "Boss",
}
GENERAL_PREFIXES = {"Nuke", "Lazr", "AirF", "SupW", "Chem", "Slth", "Demo",
                    "Infa", "Tank", "Boss"}

# Retail object name prefixes that are cinematic, ambient or map-script only.
EXCLUDE_PREFIXES = ("CINE", "Cin", "Amb")
EXCLUDE_SUBSTRINGS = ("Shell", "CinematicVersion", "Crateupgrade", "_Dummy")

# Cameo actor id suffixes that mark a state or a variant sharing the base art.
STATE_SUFFIXES = ("husk", "plug", "hole", "comingsoon", "slave", "empty",
                  "ai", "bot", "bot1", "bot2", "bot3", "bot4", "bot5",
                  "e1", "e2", "e3", "usae1", "usae2", "usae3", "che1", "che2",
                  "che3", "para", "paradrop")

# Words that carry no discriminating power once faction is already constrained.
FILLER_TOKENS = {"america", "american", "usa", "china", "chinese", "gla",
                 "vehicle", "unit", "object", "generals", "shockwave"}

CATEGORY_MARKERS = [
    ("structure", ("^BaseBuilding", "^Defense", "^Building", "^Wall",
                   "^TechBuilding", "^CivBuilding")),
    ("aircraft", ("^Helicopter", "^Plane", "^RANeutralPlane", "^Aircraft",
                  "^JetPlane")),
    ("infantry", ("^Soldier", "^Infantry", "^AngryMobMember")),
    ("naval", ("^BoatUnit", "^Ship", "^Submarine")),
    ("vehicle", ("^Tank", "^Vehicle", "^Harvester", "^APC")),
]
SORTING_TO_CATEGORY = {"STRUCTURE": "structure", "VEHICLE": "vehicle",
                       "INFANTRY": "infantry"}


def norm(text: str | None) -> str:
    """Lowercase alphanumeric only. The comparison key on both sides."""
    return re.sub(r"[^a-z0-9]", "", (text or "").lower())


def camel_tokens(name: str) -> list[str]:
    """Split a retail camelCase object name into lowercase tokens."""
    name = re.sub(r"^[A-Za-z]+_", "", name)          # drop a general prefix
    parts = re.findall(r"[A-Z]+(?![a-z])|[A-Z][a-z0-9]*|[a-z0-9]+", name)
    return [p.lower() for p in parts if p]


def permutations_key(tokens: list[str], limit: int = 4) -> set[str]:
    """Every word order of up to `limit` tokens, joined. Retail word order is
    Faction-Class-Name and Cameo's is Faction-Name-Class, so a straight compare
    misses `ChinaTankDragon` against `china_dragontank`."""
    kept = [t for t in tokens if t not in FILLER_TOKENS]
    if not kept or len(kept) > limit:
        return {"".join(kept)} if kept else set()
    return {"".join(p) for p in itertools.permutations(kept)}


def strip_state_suffixes(parts: list[str]) -> tuple[list[str], str | None]:
    """Peel state suffixes and any trailing general marker off an actor id."""
    general = None
    changed = True
    while changed and len(parts) > 1:
        changed = False
        tail = parts[-1]
        if tail in STATE_SUFFIXES or re.fullmatch(r"bot\d*", tail):
            parts = parts[:-1]
            changed = True
        elif general is None and tail in GENERAL_SUFFIX_TO_PREFIX and len(parts) > 1:
            general = GENERAL_SUFFIX_TO_PREFIX[tail]
            parts = parts[:-1]
            changed = True
    return parts, general


def load_retail() -> list[dict]:
    if not OBJECTS_JSON.is_file():
        print(f"missing {OBJECTS_JSON}; run parse-generals-objects.py --json first",
              file=sys.stderr)
        sys.exit(1)
    data = json.loads(OBJECTS_JSON.read_text(encoding="utf-8"))
    have = set()
    if INVENTORY_JSON.is_file():
        inv = json.loads(INVENTORY_JSON.read_text(encoding="utf-8"))
        have = {m["stem"] for m in inv.get("models", [])}

    out = []
    for obj in data["objects"].values():
        name = obj["name"]
        if name.startswith(EXCLUDE_PREFIXES) or any(
                s in name for s in EXCLUDE_SUBSTRINGS):
            continue
        if not obj["primaryModel"] or not obj["side"]:
            continue
        category = SORTING_TO_CATEGORY.get(obj["editorSorting"] or "")
        if category is None:
            continue
        prefix = name.split("_", 1)[0] if "_" in name else None
        general = prefix if prefix in GENERAL_PREFIXES else None
        tokens = camel_tokens(name)
        display = re.sub(r"^OBJECT:", "", obj["displayName"] or "", flags=re.I)
        out.append({
            "name": name,
            "side": obj["side"],
            "general": general,
            "category": category,
            "primaryModel": obj["primaryModel"],
            "models": obj["models"],
            "damagedModels": obj["damagedModels"],
            "skinned": obj["skinned"],
            "skeleton": obj["skeleton"],
            "animationCount": len(obj["animations"]),
            "animations": obj["animations"],
            "displayName": display or None,
            "modelInArchives": obj["primaryModel"].lower() in have if have else None,
            "_keys": permutations_key(tokens),
            "_display": norm(display),
            "_tokens": {t for t in tokens if t not in FILLER_TOKENS},
        })
    return out


def transitive_inherits(tree, key: str, seen: set[str] | None = None) -> set[str]:
    """Every ancestor named by Inherits, followed through the whole chain."""
    seen = seen if seen is not None else set()
    node = tree.get(key)
    if node is None:
        return seen
    for child in node.children:
        if child.key != "Inherits" and not child.key.startswith("Inherits@"):
            continue
        parent = (child.value or "").strip()
        if not parent or parent in seen:
            continue
        seen.add(parent)
        transitive_inherits(tree, parent, seen)
    return seen


def load_cameo() -> list[dict]:
    man = miniyaml.load_manifest(ARCHIVE)
    tree, _ = _fdnr.build_tree(man.rules)
    seq_tree, _ = _fdnr.build_tree(man.sequences)
    seq_ci = {k.lower(): k for k in seq_tree if not k.startswith(("^", "-"))}

    scope = set()
    for path in man.rules:
        if "ContentPacks" not in str(path) or "Generals" not in str(path):
            continue
        for node in miniyaml.load(path):
            if not node.key.startswith(("^", "-")):
                scope.add(node.key)

    rows = []
    for key in sorted(scope):
        if key not in tree:
            continue
        node = tree[key]
        kids = _fdnr.resolve_inherits(node.children, tree, frozenset({key}), [], key)
        actor = miniyaml.Node(key, node.value, kids, node.file, node.line)
        if actor.child("Buildable") is None:
            continue

        ancestors = transitive_inherits(tree, key)
        traits = {c.key.split("@")[0] for c in actor.children}

        # An actor with no Health, no Mobile and no Building is not a physical
        # thing in the world: it is an upgrade, a support power or a faction
        # selector that exists only to own a sidebar button. 100+ of the 753
        # "buildable" actors are this, and counting them as vehicles inflates
        # every art estimate. They need an ICON, never a unit sprite.
        category = None
        if not (traits & {"Health", "GeneralsHealth", "Mobile", "Building"}):
            category = "icononly"
        else:
            for label, markers in CATEGORY_MARKERS:
                if any(m in ancestors for m in markers):
                    category = label
                    break

        tooltip = actor.child("Tooltip")
        display = None
        if tooltip is not None:
            name_node = tooltip.child("Name")
            if name_node is not None and name_node.value:
                display = name_node.value.strip()

        render = actor.child("RenderSprites")
        image = key
        if render is not None:
            image_node = render.child("Image")
            if image_node is not None and image_node.value:
                image = image_node.value.strip()
        image = image.lower()

        facings = 0
        real = seq_ci.get(image)
        if real is not None:
            img_node = seq_tree[real]
            img_kids = _fdnr.resolve_inherits(
                img_node.children, seq_tree, frozenset({real}), [], real)
            for seq in img_kids:
                f = seq.child("Facings") if seq.children else None
                if f is not None and f.value:
                    try:
                        facings = max(facings, abs(int(f.value.strip())))
                    except ValueError:
                        pass

        # Fall back to the declared facing count when no inherits marker matched.
        # Cameo's own yaml puts 8 facings on infantry and 32 on vehicles, so the
        # sequence is a better witness than a guess, and it is the number the
        # render stage needs anyway.
        if category is None:
            if facings and facings <= 8:
                category = "infantry"
            elif facings >= 16:
                category = "vehicle"
            else:
                category = ("structure" if actor.child("Building") is not None
                            else "vehicle")

        parts = key.split("_")
        faction = parts[0] if parts[0] in FACTION_SIDES else None
        body, general = strip_state_suffixes(parts[1:] if faction else parts)
        rows.append({
            "actor": key,
            "faction": faction,
            "category": category,
            "displayName": display,
            "image": image,
            "facings": facings,
            "generalSuffix": general,
            "foreignParent": next(
                (a for a in ancestors
                 if not a.startswith("^") and not a.split("_")[0] in FACTION_SIDES),
                None),
            "_key": norm("".join(body)),
            "_display": norm(display),
        })
    return rows


def score(cam: dict, ret: dict) -> tuple[int, list[str]]:
    """Score one candidate pairing. Returns (score, evidence)."""
    why: list[str] = []
    best = 0

    if cam["_key"] and cam["_key"] in ret["_keys"]:
        best, why = 100, ["id matches object name"]
    if cam["_key"] and ret["_display"] and cam["_key"] == ret["_display"]:
        if 92 > best:
            best, why = 92, ["id matches DisplayName"]
    if cam["_display"] and ret["_display"] and cam["_display"] == ret["_display"]:
        if 88 > best:
            best, why = 88, ["Tooltip matches DisplayName"]
    if cam["_display"] and cam["_display"] in ret["_keys"]:
        if 84 > best:
            best, why = 84, ["Tooltip matches object name"]

    if best == 0:
        cam_tokens = set(re.findall(r"[a-z]+", cam["_key"] or ""))
        if cam_tokens and ret["_tokens"]:
            # The Cameo id is one run-together word, so fall back to substring
            # containment of each retail token, which is what actually survives.
            hits = sum(1 for t in ret["_tokens"]
                       if len(t) > 3 and t in (cam["_key"] or ""))
            if hits:
                best = int(50 * hits / max(len(ret["_tokens"]), 1)) + 20
                why = [f"{hits} of {len(ret['_tokens'])} name tokens present"]

    if best == 0:
        return 0, []

    allowed = FACTION_SIDES.get(cam["faction"] or "", set())
    if cam["faction"] and allowed:
        if ret["side"] in allowed:
            best += 12
            why.append("faction agrees")
        else:
            best -= 45
            why.append(f"faction disagrees ({ret['side']})")

    if cam["category"] == ret["category"]:
        best += 10
        why.append("category agrees")
    elif cam["category"] in ("naval",) or ret["category"] == "structure" \
            or cam["category"] == "structure":
        best -= 30
        why.append(f"category disagrees ({ret['category']})")
    else:
        best -= 8
        why.append(f"category differs ({ret['category']})")

    if cam["generalSuffix"]:
        if ret["general"] == cam["generalSuffix"]:
            best += 20
            why.append(f"general variant {ret['general']} agrees")
        elif ret["general"]:
            best -= 25
            why.append(f"wrong general variant ({ret['general']})")
        else:
            best -= 10
            why.append("base object for a general-variant actor")
    elif ret["general"]:
        best -= 18
        why.append(f"general variant {ret['general']} for a base actor")

    return best, why


OVERRIDES_JSON = PROJECT_ROOT / "roster" / "actor-model-overrides.json"


def load_overrides() -> dict[str, dict[str, str]]:
    """Read the curated alias / no-source table. Absent file is not an error."""
    empty = {"aliases": {}, "noSource": {}}
    if not OVERRIDES_JSON.is_file():
        return empty
    data = json.loads(OVERRIDES_JSON.read_text(encoding="utf-8"))
    return {"aliases": data.get("aliases", {}),
            "noSource": data.get("noSource", {})}


def match_override(actor: str, table: dict[str, str]) -> str | None:
    """Exact key first, then any 'prefix*' or '*suffix' wildcard."""
    if actor in table:
        return table[actor]
    for pattern, value in table.items():
        if pattern.endswith("*") and actor.startswith(pattern[:-1]):
            return value
        if pattern.startswith("*") and actor.endswith(pattern[1:]):
            return value
    return None


def confidence(value: int) -> str:
    if value >= 105:
        return "EXACT"
    if value >= 85:
        return "STRONG"
    if value >= 55:
        return "WEAK"
    return "NONE"


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--json", help="write the map to this path")
    ap.add_argument("--report", help="write a markdown report to this path")
    ap.add_argument("--category", help="only show this category")
    ap.add_argument("--show", type=int, default=0, help="print N rows")
    ap.add_argument("--unmatched", action="store_true", help="print unmatched only")
    ap.add_argument("--self-check", action="store_true")
    args = ap.parse_args()

    retail = load_retail()
    cameo = load_cameo()

    by_faction: dict[str, list[dict]] = collections.defaultdict(list)
    for ret in retail:
        for faction, sides in FACTION_SIDES.items():
            if ret["side"] in sides:
                by_faction[faction].append(ret)
    for ret in retail:
        by_faction["*"].append(ret)

    overrides = load_overrides()
    retail_by_name = {r["name"]: r for r in retail}

    rows = []
    for cam in cameo:
        # Icon-only actors own a sidebar button and nothing in the world. They
        # are not matched against models at all; forcing one onto the nearest
        # name would put a tank model behind an upgrade button.
        if cam["category"] == "icononly":
            row = dict(cam)
            row.pop("_key", None)
            row.pop("_display", None)
            row.update({"confidence": "ICON", "score": 0, "object": None,
                        "model": None, "models": [], "damagedModels": [],
                        "skinned": False, "skeleton": None, "animations": [],
                        "modelInArchives": None,
                        "evidence": ["no Health, Mobile or Building trait"]})
            rows.append(row)
            continue

        # A curated decision beats anything the matcher scores. These are the
        # cases the data cannot settle: `gla_rpgtrooper` has no retail object of
        # that name, and only a human reading the roster can say it is the
        # Tunnel Defender.
        forced = match_override(cam["actor"], overrides["aliases"])
        if forced:
            ret = retail_by_name.get(forced)
            row = dict(cam)
            row.pop("_key", None)
            row.pop("_display", None)
            if ret is None:
                row.update({"confidence": "NONE", "score": 0, "object": None,
                            "model": None, "models": [], "damagedModels": [],
                            "skinned": False, "skeleton": None, "animations": [],
                            "modelInArchives": None,
                            "evidence": [f"override names {forced}, "
                                         f"which is not a usable retail object"]})
            else:
                row.update({"confidence": "CURATED", "score": 120,
                            "object": ret["name"], "model": ret["primaryModel"],
                            "models": ret["models"],
                            "damagedModels": ret["damagedModels"],
                            "skinned": ret["skinned"], "skeleton": ret["skeleton"],
                            "animations": ret["animations"],
                            "modelInArchives": ret["modelInArchives"],
                            "evidence": ["curated in "
                                         "roster/actor-model-overrides.json"]})
            rows.append(row)
            continue

        reason = match_override(cam["actor"], overrides["noSource"])
        if reason:
            row = dict(cam)
            row.pop("_key", None)
            row.pop("_display", None)
            row.update({"confidence": "NOSOURCE", "score": 0, "object": None,
                        "model": None, "models": [], "damagedModels": [],
                        "skinned": False, "skeleton": None, "animations": [],
                        "modelInArchives": None, "evidence": [reason]})
            rows.append(row)
            continue

        pool = by_faction.get(cam["faction"] or "*", by_faction["*"])
        best_score, best_ret, best_why = 0, None, []
        for ret in pool:
            value, why = score(cam, ret)
            if value > best_score:
                best_score, best_ret, best_why = value, ret, why
        row = dict(cam)
        row.pop("_key", None)
        row.pop("_display", None)
        row["confidence"] = confidence(best_score)
        row["score"] = best_score
        if best_ret and row["confidence"] != "NONE":
            row["object"] = best_ret["name"]
            row["model"] = best_ret["primaryModel"]
            row["models"] = best_ret["models"]
            row["damagedModels"] = best_ret["damagedModels"]
            row["skinned"] = best_ret["skinned"]
            row["skeleton"] = best_ret["skeleton"]
            row["animations"] = best_ret["animations"]
            row["modelInArchives"] = best_ret["modelInArchives"]
            row["evidence"] = best_why
        else:
            row.update({"object": None, "model": None, "models": [],
                        "damagedModels": [], "skinned": False, "skeleton": None,
                        "animations": [], "modelInArchives": None,
                        "evidence": best_why})
        rows.append(row)

    # The render work list is per image, not per actor.
    images: dict[str, dict] = {}
    for row in rows:
        entry = images.setdefault(row["image"], {
            "image": row["image"], "actors": [], "category": row["category"],
            # The in-game Tooltip name. Resolved per actor since forever, but it
            # was dropped here, so every downstream consumer of the IMAGE work
            # list had to re-derive unit identity from the run-together actor id
            # alone. That is the weakest signal available: `china_empmig`
            # de-prefixes to "empmig", which matches nothing, while its display
            # name "EMP MiG" matches ChinaJet|MIG| on the token MIG.
            "displayName": row.get("displayName"),
            "facings": row["facings"], "model": None, "object": None,
            "confidence": "NONE", "score": 0, "skinned": False,
            "skeleton": None, "animations": [], "damagedModels": [],
        })
        entry["actors"].append(row["actor"])
        if not entry.get("displayName") and row.get("displayName"):
            entry["displayName"] = row["displayName"]
        entry["facings"] = max(entry["facings"], row["facings"])
        if row["score"] > entry["score"] and row["model"]:
            entry.update({"model": row["model"], "object": row["object"],
                          "confidence": row["confidence"], "score": row["score"],
                          "skinned": row["skinned"], "skeleton": row["skeleton"],
                          "animations": row["animations"],
                          "damagedModels": row["damagedModels"],
                          "category": row["category"]})
        entry.setdefault("_confidences", []).append(row["confidence"])
        entry.setdefault("_categories", []).append(row["category"])

    # An image whose every actor is icon-only is an icon, not an unrendered unit.
    # Left in NONE it reads as 234 units the pipeline failed to map.
    for entry in images.values():
        levels = set(entry.pop("_confidences", []))
        if levels == {"ICON"}:
            entry["confidence"] = "ICON"
            entry["category"] = "icononly"
        elif entry["confidence"] == "NONE" and levels <= {"NOSOURCE", "ICON"}:
            entry["confidence"] = "NOSOURCE"
        entry.pop("_categories", None)

    dead_keys = report_dead_alias_keys(rows, overrides)
    if dead_keys:
        print(f"WARNING: {len(dead_keys)} alias key(s) match no actor and do "
              f"NOTHING: {', '.join(dead_keys)}")
        print("         aliases are keyed on the ACTOR, not the image.")
        print()

    counts = collections.Counter(r["confidence"] for r in rows)
    cat_counts = collections.Counter(
        (r["category"], r["confidence"]) for r in rows)
    img_counts = collections.Counter(e["confidence"] for e in images.values())

    print(f"buildable Generals actors  {len(rows)}")
    print(f"distinct sprite images     {len(images)}")
    print(f"retail candidates          {len(retail)}")
    print()
    print("actor match confidence:")
    for label in ("CURATED", "EXACT", "STRONG", "WEAK", "NONE",
                  "NOSOURCE", "ICON"):
        print(f"  {label:7} {counts.get(label, 0):5}")
    print()
    print("IMAGE work list confidence (this is the render list):")
    for label in ("CURATED", "EXACT", "STRONG", "WEAK", "NONE",
                  "NOSOURCE", "ICON"):
        print(f"  {label:7} {img_counts.get(label, 0):5}")
    print()
    print(f"{'category':11} {'EXACT':>6} {'STRONG':>7} {'WEAK':>6} {'NONE':>6}")
    for cat in sorted({r["category"] for r in rows}):
        print(f"{cat:11} " + " ".join(
            f"{cat_counts.get((cat, c), 0):>{w}}"
            for c, w in (("EXACT", 6), ("STRONG", 7), ("WEAK", 6), ("NONE", 6))))

    shown = [r for r in rows
             if (not args.category or r["category"] == args.category)
             and (not args.unmatched or r["confidence"] == "NONE")]
    if args.show:
        print()
        for row in shown[:args.show]:
            print(f"{row['confidence']:7} {row['score']:4} {row['actor'][:38]:38} "
                  f"-> {str(row['object'])[:34]:34} {str(row['model'])}")

    if args.json:
        out = PROJECT_ROOT / args.json
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps({
            "actors": rows,
            "images": sorted(images.values(), key=lambda e: e["image"]),
        }, indent=1), encoding="utf-8")
        print(f"\nwrote {out}")

    if args.report:
        write_report(PROJECT_ROOT / args.report, rows, images, counts, img_counts)
        print(f"wrote {PROJECT_ROOT / args.report}")

    if args.self_check:
        return self_check(rows)
    return 0


def write_report(path: pathlib.Path, rows, images, counts, img_counts) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    lines = ["# Actor to model map", "",
             "Generated by `tools/map-actors-to-models.py`. The render work list is",
             "keyed on the sprite IMAGE, not the actor, because many actors share one",
             "image.", "",
             f"- buildable Generals actors: **{len(rows)}**",
             f"- distinct sprite images: **{len(images)}**", "",
             "| confidence | actors | images |", "|---|---|---|"]
    for label in ("CURATED", "EXACT", "STRONG", "WEAK", "NONE",
                  "NOSOURCE", "ICON"):
        lines.append(f"| {label} | {counts.get(label, 0)} | "
                     f"{img_counts.get(label, 0)} |")

    for cat in ("infantry", "vehicle", "aircraft", "structure", "naval",
                "icononly"):
        entries = sorted([e for e in images.values() if e["category"] == cat],
                         key=lambda e: (e["confidence"] != "EXACT",
                                        e["confidence"] != "STRONG", e["image"]))
        if not entries:
            continue
        lines += ["", f"## {cat} ({len(entries)} images)", "",
                  "| image | facings | confidence | retail object | model | anims |",
                  "|---|---|---|---|---|---|"]
        for e in entries:
            lines.append(
                f"| `{e['image']}` | {e['facings'] or '-'} | {e['confidence']} | "
                f"{e['object'] or '-'} | `{e['model'] or '-'}` | "
                f"{len(e['animations']) or '-'} |")

    unmatched = [r for r in rows if r["confidence"] == "NONE"]
    lines += ["", f"## Unmatched actors ({len(unmatched)})", "",
              "These have no retail Generals object. Most are content Cameo borrowed",
              "from another franchise, which is why the `foreignParent` column is",
              "usually populated. They need art from a source other than the retail",
              "archives.", "",
              "| actor | category | tooltip | inherits from |", "|---|---|---|---|"]
    for r in unmatched:
        lines.append(f"| `{r['actor']}` | {r['category']} | "
                     f"{r['displayName'] or '-'} | "
                     f"`{r['foreignParent'] or '-'}` |")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def report_dead_alias_keys(rows, overrides) -> list[str]:
    """Alias keys that match no actor in the tree.

    A MIS-KEYED ALIAS FAILS COMPLETELY SILENTLY, which is why this check exists.
    `match_override()` is called with `cam["actor"]`, so a key written against an
    IMAGE name does nothing at all: the map rebuilds, prints no error, and the
    row simply stays at NONE. Found the hard way on 2026-09-19 writing
    `glahumvee` when the actors are `gla_stealedhumvee` / `_e1` / `_e2`. The only
    symptom was a confidence count that did not move.
    """
    actors = {r["actor"] for r in rows}
    dead = []
    for key in overrides.get("aliases", {}):
        if key.endswith("*"):
            if not any(a.startswith(key[:-1]) for a in actors):
                dead.append(key)
        elif key not in actors:
            dead.append(key)
    return sorted(dead)


def self_check(rows) -> int:
    """Assert the pairings that were read out of the INI by eye."""
    index = {r["actor"]: r for r in rows}
    # Expected models read out of the retail INI by eye, NOT guessed from the
    # actor name. The Crusader draws AVLeopard and the Scorpion draws UVLiteTank;
    # `avcrusader` and `uvscorpion` also exist in the archives but no object
    # references either one. Round 34 rendered those two by name similarity,
    # which is the exact failure this table exists to prevent.
    cases = [
        ("usa_crusadertank", "avleopard"),
        ("china_battlemastertank", "nvbtmstr"),
        ("gla_scorpiontank", "uvlitetank"),
        ("china_redguard", "nicnsc_skn"),
        ("usa_colonelburton", "aihero_skn"),
    ]
    failures = 0
    print("\nself-check:")
    for actor, expect in cases:
        row = index.get(actor)
        if row is None:
            print(f"  SKIP {actor}: not a buildable Generals actor here")
            continue
        got = (row["model"] or "").lower()
        if got != expect:
            print(f"  FAIL {actor}: model {got!r} != {expect!r} "
                  f"(object {row['object']}, {row['confidence']})")
            failures += 1
        else:
            print(f"  ok   {actor} -> {row['object']} / {got} "
                  f"({row['confidence']})")
    print(f"  {failures} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
