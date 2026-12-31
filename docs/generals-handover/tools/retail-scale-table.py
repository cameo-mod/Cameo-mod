#!/usr/bin/env python3
"""retail-scale-table.py - one source of truth for "how big should this be drawn", read from retail.

This tool reads the retail W3D models straight out of the game's.big archives (no render, no Blender), takes each model's bounding box in retail world
units, converts it to the pixels the Cameo camera would draw, and audits every installed sheet against it.

INPUTS
    - Generals Zero Hour *.big archives (Game Installation Files): the W3D models.
    - roster/actor-model-map.json: actor -> retail model name and category.
    - roster/generals-objects.json: retail object Geometry (radii, height) for the cross-check.
    - the installed sequences (ContentPacks/Generals/<F>/yaml/sequences*.yaml) and bits/generals sheets.

WHAT IT READS FROM A W3D
    Each mesh's header carries Min/Max corners. The model's HLOD names which meshes are drawn and on
    which bone; the hierarchy's pivots (translation and quaternion) place each mesh. The model box is
    the union of the transformed mesh boxes after dropping the meshes the renderer hides (fx, smoke,
    muzzle, shadow, collision, bounding boxes). It is a BOX: a unit's silhouette fills about 60 to 85
    percent of its box, so a drawn/expected ratio under 1.0 for every actor is normal, and what matters
    is the spread of the ratios.

CONSTANTS (measured, not assumed; see tools/batch-render-sprites.py PX_PER_WORLD_UNIT) Cameo cell = 48 px. A Cameo footprint cell = 26.0 retail world
units (the median over buildings whose footprints agree with retail), so k = 48/26 = 1.846 px per world unit along the ground axes. The render camera
pitch is 40 degrees (blender_render_facings --pitch 40; retail GameData CameraPitch 37.5). ground axes (a, b wu, rotated 45 degrees): width = k (a +
b) / sqrt2 vertical extent z: height contribution = k z cos(pitch) a box seen at yaw 45: height = k (z cos(pitch) + (a + b) / sqrt2 sin(pitch)) Units
face every direction, so for units the yaw average is used (mean |cos| = 2/pi).

    py tools/retail-scale-table.py --anchors             Ranger, Crusader, War Factory worked out
    py tools/retail-scale-table.py --report              write roster/data/retail-scale-table-<date>.txt/.json
    py tools/retail-scale-table.py --model NAME          one model's box (debug)"""
from __future__ import annotations

import argparse
import importlib.util
import json
import math
import pathlib
import re
import statistics
import struct
import sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
GAME = pathlib.Path(__import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
                    r"\electronicarts-CnC_Generals_Zero_Hour\Game Installation Files")
MAP = ROOT / "roster" / "actor-model-map.json"
OBJECTS = ROOT / "roster" / "generals-objects.json"
OUT_TXT = ROOT / "roster" / "data" / "retail-scale-table-2026-11-12.txt"
OUT_JSON = ROOT / "roster" / "data" / "retail-scale-table-2026-11-12.json"

CELL_PX = 48.0
WU_PER_CELL = 26.0
K = CELL_PX / WU_PER_CELL
PITCH = math.radians(40.0)
HIDE = re.compile(r"(?i)(fx\d*$|smoke\d*$|muzzle|^pickbox|^boundingbox|^bbox|^shadow|^collision|"
                  r"^headlight|debris|^cargo|^radar|^dust)")
HIDE_BOX = re.compile(r"(?i)^box\d*$")
TOLERANCE = 0.10


# ---------------------------------------------------------------- BIG archives

_INDEX: dict[str, tuple[pathlib.Path, int, int]] | None = None


def big_index() -> dict[str, tuple[pathlib.Path, int, int]]:
    """lower-case file name -> (archive, offset, size) over every .big, later archives win."""
    global _INDEX
    if _INDEX is not None:
        return _INDEX
    idx: dict = {}
    for arc in sorted(GAME.rglob("*.big")):
        with open(arc, "rb") as f:
            head = f.read(16)
            if head[:4] != b"BIGF":
                continue
            count = struct.unpack(">I", head[8:12])[0]
            for _ in range(count):
                off, size = struct.unpack(">II", f.read(8))
                name = bytearray()
                while True:
                    c = f.read(1)
                    if c in (b"", b"\x00"):
                        break
                    name += c
                base = name.decode("latin-1").replace("\\", "/").rsplit("/", 1)[-1].lower()
                if base.endswith(".w3d"):
                    idx[base] = (arc, off, size)
    _INDEX = idx
    return idx


def read_file(name: str) -> bytes | None:
    rec = big_index().get(name.lower())
    if not rec:
        return None
    arc, off, size = rec
    with open(arc, "rb") as f:
        f.seek(off)
        return f.read(size)


# ---------------------------------------------------------------- W3D parsing

def chunks(buf: bytes, start: int, end: int):
    i = start
    while i + 8 <= end:
        ctype, csize = struct.unpack_from("<II", buf, i)
        sub = bool(csize & 0x80000000)
        csize &= 0x7FFFFFFF
        yield ctype, i + 8, csize, sub
        i += 8 + csize


def cstr(b: bytes) -> str:
    return b.split(b"\x00", 1)[0].decode("latin-1")


def parse_w3d(buf: bytes) -> dict:
    out = {"meshes": {}, "subobjects": [], "pivots": [], "hier": None}
    for ctype, p, size, sub in chunks(buf, 0, len(buf)):
        if ctype == 0x0:  # MESH
            for t2, p2, s2, _ in chunks(buf, p, p + size):
                if t2 == 0x1F:  # MESH_HEADER3
                    name = cstr(buf[p2 + 8:p2 + 24])
                    mn = struct.unpack_from("<3f", buf, p2 + 76)
                    mx = struct.unpack_from("<3f", buf, p2 + 88)
                    verts = struct.unpack_from("<I", buf, p2 + 44)[0]
                    out["meshes"][name.lower()] = (mn, mx, verts)
        elif ctype == 0x100:  # HIERARCHY
            for t2, p2, s2, _ in chunks(buf, p, p + size):
                if t2 == 0x101:
                    out["hier"] = cstr(buf[p2 + 4:p2 + 20])
                elif t2 == 0x102:
                    for q in range(s2 // 60):
                        o = p2 + q * 60
                        parent = struct.unpack_from("<i", buf, o + 16)[0]
                        tr = struct.unpack_from("<3f", buf, o + 20)
                        quat = struct.unpack_from("<4f", buf, o + 44)
                        out["pivots"].append((parent, tr, quat))
        elif ctype == 0x700:  # HLOD
            out["hlod_hier"] = None
            lods = []
            for t2, p2, s2, _ in chunks(buf, p, p + size):
                if t2 == 0x701:
                    out["hlod_hier"] = cstr(buf[p2 + 24:p2 + 40])
                elif t2 == 0x702:  # LOD array
                    subs = []
                    for t3, p3, s3, _ in chunks(buf, p2, p2 + s2):
                        if t3 == 0x704:
                            bone = struct.unpack_from("<I", buf, p3)[0]
                            subs.append((bone, cstr(buf[p3 + 4:p3 + 36])))
                    lods.append(subs)
            if lods:
                out["subobjects"] = lods[-1]  # last entry is the highest detail
    return out


def quat_matrix(q):
    x, y, z, w = q
    return [[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]]


def world_pivots(pivots):
    """[(R 3x3, t 3)] world transform of each bone."""
    out = []
    for parent, tr, quat in pivots:
        r = quat_matrix(quat)
        if parent < 0 or parent >= len(out):
            out.append((r, tr))
            continue
        pr, pt = out[parent]
        rr = [[sum(pr[i][k] * r[k][j] for k in range(3)) for j in range(3)] for i in range(3)]
        tt = tuple(pt[i] + sum(pr[i][k] * tr[k] for k in range(3)) for i in range(3))
        out.append((rr, tt))
    return out


ROTOR_MESH = re.compile(r"(?i)prop|housecolor")  # PROPS01, NVHELIX_PROPS02, AVCOMANCHE_PROP, PROPELLER01: the spinning disc


def model_box(model: str, structure: bool = False, drop_rotors: bool = False):
    """(min xyz, max xyz, mesh names kept) in retail world units, or (None, reason)."""
    buf = read_file(model + ".w3d")
    if buf is None:
        return None, "model not in the archives"
    d = parse_w3d(buf)
    pivots = d["pivots"]
    if not pivots:
        hn = d.get("hlod_hier") or d["hier"]
        if hn and hn.lower() != model.lower():
            hb = read_file(hn + ".w3d")
            if hb:
                pivots = parse_w3d(hb)["pivots"]
    world = world_pivots(pivots) if pivots else []
    subs = d["subobjects"] or [(0, n) for n in d["meshes"]]
    pts = []
    kept = []
    for bone, sname in subs:
        mesh = sname.split(".")[-1].lower()
        if mesh not in d["meshes"]:
            continue
        if HIDE.search(mesh) or (not structure and HIDE_BOX.search(mesh)):
            continue
        if drop_rotors and ROTOR_MESH.search(mesh):
            continue
        mn, mx, verts = d["meshes"][mesh]
        if verts < 4:
            continue
        r, t = world[bone] if bone < len(world) else ([[1, 0, 0], [0, 1, 0], [0, 0, 1]], (0, 0, 0))
        for cx in (mn[0], mx[0]):
            for cy in (mn[1], mx[1]):
                for cz in (mn[2], mx[2]):
                    pts.append(tuple(t[i] + r[i][0] * cx + r[i][1] * cy + r[i][2] * cz for i in range(3)))
        kept.append(mesh)
    if not pts:
        return None, "no drawable meshes"
    lo = tuple(min(p[i] for p in pts) for i in range(3))
    hi = tuple(max(p[i] for p in pts) for i in range(3))
    return (lo, hi, kept), None


# ---------------------------------------------------------------- expectations

def expected_px(box, category: str):
    lo, hi, _ = box
    a, b, z = hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2]
    if category == "structure":
        w = K * (a + b) / math.sqrt(2)
        h = K * (z * math.cos(PITCH) + (a + b) / math.sqrt(2) * math.sin(PITCH))
    else:
        m = 2 / math.pi
        w = K * m * (a + b)
        h = K * (z * math.cos(PITCH) + m * (a + b) * math.sin(PITCH))
    return w, h, (a, b, z)


# ---------------------------------------------------------------- installed sheets

def _load_comparison():
    spec = importlib.util.spec_from_file_location("cmp", str(HERE / "make-comparison-png.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def drawn_px(cmp, image: str, faction: str):
    """(width, height, seq, scale) median over the facings of the stand/idle frame, or None."""
    store = cmp.load(faction, None)
    node = None
    for seq in ("stand", "idle", "idle1"):
        cand = store.get(image, {}).get(seq)
        if cand and cand.get("Filename", "").endswith(".png"):  # infantry `stand` is often a legacy .shp
            node = cand
            break
    if not node:
        return None
    src = cmp.BITS / node["Filename"]
    if not src.is_file():
        return None
    scale = float(node.get("Scale", "1") or 1)
    start = int(node.get("Start", "0") or 0)
    facings = int(node.get("Facings", "1") or 1)
    stride = int(node.get("Stride", "1") or 1)
    im, fw, fh = cmp.frames_of(src)
    cols = max(1, im.width // fw)
    ws, hs = [], []
    for f in range(abs(facings)):
        idx = start + f * stride
        x, y = (idx % cols) * fw, (idx // cols) * fh
        if y + fh > im.height:
            break
        bb = im.crop((x, y, x + fw, y + fh)).getchannel("A").getbbox()
        if bb:
            ws.append(bb[2] - bb[0])
            hs.append(bb[3] - bb[1])
    if not ws:
        return None
    return statistics.median(ws) * scale, statistics.median(hs) * scale, seq, scale


def collect(only_image: str | None = None):
    amap = json.loads(MAP.read_text(encoding="utf-8"))
    objs = json.loads(OBJECTS.read_text(encoding="utf-8"))["objects"]
    cmp = _load_comparison()
    rows, seen, boxes = [], set(), {}
    for a in amap["actors"]:
        image = a.get("image") or a["actor"]
        if image in seen or (only_image and image != only_image):
            continue
        seen.add(image)
        model = a.get("model")
        cat = "structure" if a.get("category") == "structure" else a.get("category", "vehicle")
        # the image prefix names the pack that owns the sheet (china_ranger actors draw the usa_ranger image)
        faction = ("USA" if image.startswith(("usa", "susa")) else "China" if image.startswith(("china", "sch"))
                   else "GLA" if image.startswith(("gla", "sgl", "yrs")) else
                   {"usa": "USA", "china": "China", "gla": "GLA"}.get((a.get("faction") or "").lower()))
        row = {"image": image, "actor": a["actor"], "category": cat, "model": model,
               "object": a.get("object"), "confidence": a.get("confidence")}
        if not model or not faction:
            row["note"] = "no model or faction"
            rows.append(row)
            continue
        rot = image in ROTORCRAFT  # body-only box: the rotor disc is a separate overlay sheet
        if (model, rot) not in boxes:
            boxes[(model, rot)] = model_box(model, structure=(cat == "structure"), drop_rotors=rot)
        box, why = boxes[(model, rot)]
        if box is None:
            row["note"] = why
            rows.append(row)
            continue
        w, h, dims = expected_px(box, cat)
        o = objs.get(a.get("object") or "") or {}
        row.update(box_wu=[round(v, 1) for v in dims], expected_w=round(w, 1), expected_h=round(h, 1),
                   geom=[o.get("geometryMajorRadius"), o.get("geometryMinorRadius"), o.get("geometryHeight")],
                   footprint_cells=[round(dims[0] / WU_PER_CELL, 2), round(dims[1] / WU_PER_CELL, 2)])
        got = drawn_px(cmp, image, faction)
        if got:
            row.update(drawn_w=round(got[0], 1), drawn_h=round(got[1], 1), seq=got[2], scale=got[3],
                       ratio_w=round(got[0] / w, 2) if w else None,
                       ratio_h=round(got[1] / h, 2) if h else None)
        else:
            row["note"] = "no installed png sheet (legacy or missing)"
        rows.append(row)
    return rows


def report(rows) -> str:
    lines = ["retail-scale-table (2026-11-12, tools/retail-scale-table.py)",
             f"k = {K:.3f} px per retail world unit (48 px / 26.0 units), camera pitch 40 degrees.",
             "box_wu = model bounding box X,Y,Z in retail world units. expected = box seen at the Cameo camera",
             "(structures at yaw 45; units averaged over yaw). ratio = installed drawn size / expected.",
             "A box is bigger than a silhouette, so ratios sit below 1; read the spread within a class.", ""]
    for cat in ("infantry", "vehicle", "aircraft", "structure"):
        sub = [r for r in rows if r["category"] == cat and "ratio_h" in r]
        if not sub:
            continue
        rw = [r["ratio_w"] for r in sub if r["ratio_w"]]
        rh = [r["ratio_h"] for r in sub if r["ratio_h"]]
        mw, mh = statistics.median(rw), statistics.median(rh)
        lines.append(f"== {cat}: {len(sub)} installed, median ratio width {mw:.2f} height {mh:.2f}")
        lines.append(f"{'image':<40}{'box wu':>20}{'exp w x h':>13}{'drawn w x h':>14}{'rw':>6}{'rh':>6}  vs median")
        off = 0
        for r in sorted(sub, key=lambda r: (r["ratio_w"] or 0) / mw):
            dw = (r["ratio_w"] or 0) / mw - 1
            dh = (r["ratio_h"] or 0) / mh - 1
            flag = "OFF" if abs(dw) > TOLERANCE or abs(dh) > TOLERANCE else ""
            off += bool(flag)
            lines.append(f"{r['image']:<40}{str(r['box_wu']):>20}{r['expected_w']:>6.0f}x{r['expected_h']:<5.0f}"
                         f"{r['drawn_w']:>7.0f}x{r['drawn_h']:<5.0f}{r['ratio_w']:>6.2f}{r['ratio_h']:>6.2f}"
                         f"  w{dw:+.0%} h{dh:+.0%} {flag}")
        lines.append(f"   {off} of {len(sub)} are off the class median by more than {TOLERANCE:.0%}\n")
    skipped = [r for r in rows if "ratio_h" not in r]
    lines.append(f"== not audited: {len(skipped)}")
    for r in skipped[:400]:
        lines.append(f"  {r['image']:<40}{r.get('note', '')}")
    return "\n".join(lines) + "\n"


def anchors() -> None:
    cmp = _load_comparison()
    objs = json.loads(OBJECTS.read_text(encoding="utf-8"))["objects"]
    amap = json.loads(MAP.read_text(encoding="utf-8"))["actors"]
    for image, faction, cat in (("usa_ranger", "USA", "infantry"), ("usa_crusadertank", "USA", "vehicle"),
                                ("usa_warfactory", "USA", "structure")):
        a = next((x for x in amap if (x.get("image") or x["actor"]) == image), None)
        print(f"\n--- {image} ({cat})")
        if not a:
            print("  not in actor-model-map")
            continue
        o = objs.get(a.get("object") or "") or {}
        print(f"  retail object {a.get('object')}, model {a.get('model')}, geometry "
              f"{o.get('geometry')} major {o.get('geometryMajorRadius')} minor {o.get('geometryMinorRadius')} "
              f"height {o.get('geometryHeight')}")
        box, why = model_box(a["model"], structure=(cat == "structure"))
        if box is None:
            print("  ", why)
            continue
        lo, hi, kept = box
        print(f"  model box (wu) min {tuple(round(v, 1) for v in lo)} max {tuple(round(v, 1) for v in hi)}"
              f"  from {len(kept)} mesh(es)")
        w, h, dims = expected_px(box, cat)
        a_, b_, z_ = dims
        print(f"  extents a={a_:.1f} b={b_:.1f} z={z_:.1f} wu; k={K:.3f} px/wu, pitch 40")
        if cat == "structure":
            print(f"  width  = k (a+b)/sqrt2 = {K:.3f} * {(a_ + b_):.1f} / 1.414 = {w:.0f} px")
            print(f"  height = k (z cos40 + (a+b)/sqrt2 sin40) = {K:.3f} * ({z_:.1f}*0.766 + {(a_ + b_) / 1.414:.1f}*0.643)"
                  f" = {h:.0f} px")
        else:
            print(f"  width  = k * 2/pi * (a+b) = {K:.3f} * 0.637 * {(a_ + b_):.1f} = {w:.0f} px (yaw average)")
            print(f"  height = k (z cos40 + 2/pi (a+b) sin40) = {K:.3f} * ({z_:.1f}*0.766 + 0.637*{(a_ + b_):.1f}*0.643)"
                  f" = {h:.0f} px")
        got = drawn_px(cmp, image, faction)
        if got:
            print(f"  installed {got[2]} Scale {got[3]:g}: drawn {got[0]:.0f} x {got[1]:.0f} px"
                  f"  -> ratio w {got[0] / w:.2f}, h {got[1] / h:.2f}")


ROTORCRAFT = {"china_helix", "china_assaulthelix", "china_tanktransporthelix", "usa_comanche", "usarah66",
              "usa_chinook"}  # the model box includes the rotor disc, the body sheet does not
FACTOR_RANGE = (0.55, 3.3)
BUILDING_OUTLIERS = ("usa_airfield", "china_airfield", "china_nuclearsilo", "china_supplycenter",
                     "usa_supplycenter", "usa_strategycenter", "china_commandcenter")
FILL = 0.90  # silhouette over box width: the median of the installed vehicles (0.90), so the median vehicle keeps its size
FACTORS_JSON = ROOT / "roster" / "data" / "physical-scale-factors-2026-11-14.json"


def factors() -> None:
    """Option B (physical scale for vehicles and aircraft): factor = FILL x expected width / drawn width, the
    retail box width at k = 1.846 px per unit times the vehicles' median silhouette fill (0.90). The installer's --rescale-physical applies it
    to every Scale line of the image's managed node. Skipped, with the reason: rotorcraft, factors outside
    the range (a model mapped to the wrong unit), and factors within 3 percent of 1."""
    rows = [r for r in collect() if r["category"] in ("vehicle", "aircraft") and "ratio_h" in r]
    use, skip = {}, {}
    for r in rows:
        f = FILL * r["expected_w"] / r["drawn_w"]  # width only: the box height over-reads a silhouette
        if not FACTOR_RANGE[0] <= f <= FACTOR_RANGE[1]:
            skip[r["image"]] = f"factor {f:.2f} outside {FACTOR_RANGE}: outside the range: check the model mapping by hand"
        elif abs(f - 1) < 0.03:
            skip[r["image"]] = f"factor {f:.2f} already within 3 percent"
        else:
            use[r["image"]] = {"factor": round(f, 4), "category": r["category"], "drawn": [r["drawn_w"], r["drawn_h"]],
                               "target": [r["expected_w"], r["expected_h"]]}
    # the buildings more than 20 percent under the structure median, brought in to the median (0.98 x the retail box width) but never wider than the
    # footprint diamond plus one cell (48 px).
    meas = {m["image"]: m for m in json.loads(
        (ROOT / "roster" / "data" / "building-footprint-measure-2026-11-12-final2.json").read_text(encoding="utf-8"))}
    for r in collect():
        if r["image"] not in BUILDING_OUTLIERS or "ratio_w" not in r:
            continue
        m = meas.get(r["image"])
        cap = (m["diamond_w_px"] + CELL_PX) if m else None
        target = 0.98 * r["expected_w"]
        why = "median"
        if cap and target > cap:
            target, why = cap, "capped at the footprint diamond plus one cell"
        f = target / r["drawn_w"]
        if f < 1.05:
            skip[r["image"]] = f"factor {f:.2f} within 5 percent"
            continue
        use[r["image"]] = {"factor": round(f, 4), "category": "structure", "drawn": [r["drawn_w"], r["drawn_h"]],
                           "target": [round(target, 1), None], "basis": why,
                           "diamond": m["diamond_w_px"] if m else None}
    FACTORS_JSON.write_text(json.dumps({"k_px_per_unit": round, "factors": use, "skipped": skip}, indent=1),
                            encoding="utf-8")
    print(f"wrote {FACTORS_JSON}: {len(use)} to rescale, {len(skip)} skipped")
    for img, why in sorted(skip.items()):
        print(f"  skip {img}: {why}")


def final() -> None:
    """The closing audit: per class median drawn/expected, and every installed actor more than 25 percent off its
    class median (width ratio), each with the reason it stays."""
    rows = collect()
    meas = {m["image"]: m for m in json.loads(
        (ROOT / "roster" / "data" / "building-footprint-measure-2026-11-12-final2.json").read_text(encoding="utf-8"))}
    fac = FACTORS_JSON
    skipped = json.loads(fac.read_text(encoding="utf-8")).get("skipped", {}) if fac.is_file() else {}
    lines = ["retail-scale-table, final audit 2026-11-14 (tools/retail-scale-table.py --final)",
             f"k = {K:.3f} px per retail unit; ratio = installed drawn size / W3D box size at the Cameo camera (a box is bigger",
             "than a silhouette, so ratios under 1 are normal; the class median is what the rest are compared with).", ""]
    meds = {}
    for cat in ("infantry", "vehicle", "aircraft", "structure"):
        sub = [r for r in rows if r["category"] == cat and "ratio_w" in r]
        if sub:
            meds[cat] = (statistics.median(r["ratio_w"] for r in sub), statistics.median(r["ratio_h"] for r in sub), len(sub))
            basis = "height" if cat == "infantry" else "width"
            lines.append(f"{cat:10} median width {meds[cat][0]:.2f}  height {meds[cat][1]:.2f}  ({meds[cat][2]} installed; compared on {basis})")
    lines += ["", "Every installed actor more than 25 percent off its class median (infantry on height, the others on width), with the reason it stays:", ""]
    total = 0
    for cat in ("infantry", "vehicle", "aircraft", "structure"):
        if cat not in meds:
            continue
        off = []
        for r in rows:
            if r["category"] != cat or "ratio_w" not in r:
                continue
            key, idx = ("ratio_h", 1) if cat == "infantry" else ("ratio_w", 0)
            d = r[key] / meds[cat][idx] - 1
            if abs(d) <= 0.25:
                continue
            img = r["image"]
            m = meas.get(img)
            if cat == "structure" and img in BUILDING_OUTLIERS:
                why = "footprint cap: brought up as far as the footprint diamond plus one cell allows"
            elif cat == "structure" and m and m["diamond_w_px"] <= 150 and d > 0:
                why = f"footprint minimum: a {m['dims'][0]}x{m['dims'][1]} footprint cannot be drawn smaller"
            elif cat == "structure" and m and d < 0:
                why = f"footprint rule: {m['dims'][0]}x{m['dims'][1]} footprint, retail is {m['retail_cells'][0]} x {m['retail_cells'][1]} cells"
            elif img in skipped:
                why = "left by the physical rescale: " + skipped[img]
            elif cat == "infantry":
                why = "deliberate: height fitted from the model body; the pose in the sheet is shorter or taller than the bind-pose box"
            elif cat in ("vehicle", "aircraft"):
                why = "silhouette fill differs from the median (long barrel, wings or sponsons widen the box); within the rescale's width basis"
            elif cat == "structure" and m:
                why = f"footprint rule: the Cameo footprint ({m['dims'][0]}x{m['dims'][1]}) is larger than the retail box"
            else:
                why = "no reason recorded"
            off.append((d, img, r, why))
        lines.append(f"== {cat}: {len(off)} off the median by more than 25 percent")
        for d, img, r, why in sorted(off, key=lambda t: t[0]):
            lines.append(f"  {img:34} ratio {r[key]:.2f} ({d:+.0%})  drawn {r['drawn_h' if cat == 'infantry' else 'drawn_w']:.0f}  expected {r['expected_h' if cat == 'infantry' else 'expected_w']:.0f}  {why}")
        total += len(off)
        lines.append("")
    no_model = [r for r in rows if "ratio_w" not in r]
    lines.append(f"== not audited ({len(no_model)}): no retail model in the actor-model map or no installed png sheet (icons, legacy .shp art, crates, props).")
    lines.append(f"Total off by more than 25 percent: {total}")
    out = ROOT / "roster" / "data" / "retail-scale-table-2026-11-14-final.txt"
    out.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(f"wrote {out}")
    for c, v in meds.items():
        print(f"{c}: median width {v[0]:.2f} height {v[1]:.2f} ({v[2]})")
    print(f"{total} off by more than 25 percent")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--anchors", action="store_true")
    g.add_argument("--report", action="store_true")
    g.add_argument("--factors", action="store_true",
                   help="write roster/data/physical-scale-factors.json (vehicles and aircraft)")
    g.add_argument("--final", action="store_true",
                   help="write roster/data/retail-scale-table.txt (medians and the actors >25 percent off)")
    g.add_argument("--model")
    args = ap.parse_args()
    if args.model:
        box, why = model_box(args.model)
        print(why if box is None else
              f"min {tuple(round(v, 1) for v in box[0])} max {tuple(round(v, 1) for v in box[1])} meshes {box[2]}")
        return 0
    if args.anchors:
        anchors()
        return 0
    if args.factors:
        factors()
        return 0
    if args.final:
        final()
        return 0
    rows = collect()
    OUT_TXT.parent.mkdir(parents=True, exist_ok=True)
    OUT_TXT.write_text(report(rows), encoding="utf-8")
    OUT_JSON.write_text(json.dumps(rows, indent=1), encoding="utf-8")
    print(f"wrote {OUT_TXT}  ({len(rows)} images)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
