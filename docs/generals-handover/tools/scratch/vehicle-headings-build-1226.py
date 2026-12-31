"""Builds the row "vehicles point where they drive": the two construction vehicles, the Radar Van, the Chinook (body, damaged, rotors, ground shadow) and
the Battleship (hull, turret, and the December 24th gun picture cut from the turret by its own rule), and per faction pack the sequences that draw
them with UseClassicFacings: False (rotors and shadow also their new Offsets). Goes up only together with tools/wire-screen-true-parts-1226.py, which
puts the turrets, dish and fire ports where these pictures have them. Writes art-1221/vehicle-headings-row/; tools/fix-vehicle-headings-1226.py
applies it. py -I -B tools/scratch/vehicle-headings-build-1226.py"""
import hashlib
import json
import math
import pathlib
import shutil
import sys

import numpy as np
from PIL import Image, PngImagePlugin

P = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(P / "tools"))
import promotion_model_1221 as m

ART = P / "roster/_work/art-1221"
TREE = P / "roster/_work/logic-1221/merge-view"
BITS = TREE / "mods/cameo/bits/generals"
WORK = ART / "vehicle-headings-row"
NEW = ART / "five-sheets"
GUN = "generals_battleship_turret_1224.png"


def sha(data):
    return hashlib.sha1(data).hexdigest()


def body(name):
    return next(p for p in (NEW / "new" / name[:-4]).glob("*.png") if "preview" not in p.name)


def with_text(src, dst, size, frames):
    im = Image.open(src)
    im.load()
    info = PngImagePlugin.PngInfo()
    info.add_text("FrameSize", size)
    info.add_text("FrameAmount", str(frames))
    im.save(dst, "PNG", pnginfo=info)


def gun_sheet(turret_file, out, angle):
    """tools/scratch/battleship-sheet-1224.py's rule: frame f is frame f+16 moved back by the rear gun's place (23.43 px behind the middle). angle(f): the heading
    the picture of facing f was drawn with, as the engine would place it"""
    im = Image.open(turret_file)
    im.load()
    fw, fh = (int(v) for v in im.text["FrameSize"].split(","))
    cols = im.width // fw
    a = np.asarray(im)
    res = np.zeros_like(a)
    for f in range(32):
        g = (f + 16) % 32
        t = a[(g // cols) * fh:(g // cols + 1) * fh, (g % cols) * fw:(g % cols + 1) * fw]
        dx = round(23.43 * math.sin(angle(f)))
        dy = round(23.43 * 0.6428 * math.cos(angle(f)))
        ys, xs = np.nonzero(t)
        assert (ys + dy).min() >= 0 and (ys + dy).max() < fh and (xs + dx).min() >= 0 and (xs + dx).max() < fw, f
        res[(f // cols) * fh:(f // cols + 1) * fh, (f % cols) * fw:(f % cols + 1) * fw][ys + dy, xs + dx] = t[ys, xs]
    r = Image.fromarray(res, "P")
    r.putpalette(im.getpalette())
    meta = PngImagePlugin.PngInfo()
    for k, v in im.text.items():
        meta.add_text(k, v)
    r.save(out, pnginfo=meta, transparency=im.info.get("transparency", 0))


def drawn(f):
    a = 2 * math.pi * f / 32
    return math.atan2(0.6428 * math.sin(a), math.cos(a))


shutil.rmtree(WORK / "files", ignore_errors=True)
shutil.rmtree(WORK / "sequences", ignore_errors=True)
(WORK / "files").mkdir(parents=True)
(WORK / "sequences").mkdir()
files = WORK / "files"
# control for the gun picture: today's turret sheet through the rule must give today's gun picture
(WORK / "control").mkdir(exist_ok=True)
gun_sheet(BITS / "usa_battleship_turret.png", WORK / "control" / GUN, lambda f: 2 * math.pi * f / 32)
same = np.array_equal(np.asarray(Image.open(WORK / "control" / GUN)), np.asarray(Image.open(BITS / GUN)))
print("control: today's gun picture from today's turret sheet, identical:", same)
if not same:
    raise SystemExit("the rule does not give today's gun picture")

for name in ("chmcv.png", "chmcv_damaged_idle.png", "usa_mobileconstructionvehicle.png", "usa_mobileconstructionvehicle_damaged_idle.png", "gla_radarvan.png",
             "gla_radarvan_damaged_idle.png", "usa_chinook.png", "usa_chinook_damaged_idle.png", "usa_battleship.png", "usa_battleship_turret.png"):
    shutil.copyfile(body(name), files / name)
gun_sheet(files / "usa_battleship_turret.png", files / GUN, drawn)
for tail in ("rotor", "rotor2"):
    for slow in ("", "slow_"):
        with_text(NEW / "rotors/new" / ("usa_chinook_%s.png" % tail), files / ("usa_chinook_%s%s.png" % (slow, tail)), "141,92", 128)
shadow_meta = json.loads((NEW / "shadow/new/usa_chinook-shadow.json").read_text(encoding="utf-8"))
shutil.copyfile(NEW / "shadow/new/usa_chinook-shadow.png", files / "usa_chinook_shadow.png")
OFFSETS = {"usa_chinook_rotor.png": "-0.1478,-22.16", "usa_chinook_rotor2.png": "-0.1478,-22.16", "usa_chinook_slow_rotor.png": "-0.1478,-22.16",
           "usa_chinook_slow_rotor2.png": "-0.1478,-22.16", "usa_chinook_shadow.png": "%s,%s" % tuple(shadow_meta["offset"])}

rows, faction_of = [], {}
for f in sorted(files.glob("*.png")):
    before = BITS / f.name
    for k in ("FrameSize", "FrameAmount"):
        if Image.open(before).info.get(k) and Image.open(f).info.get(k) is None:
            raise SystemExit("%s: the new sheet lacks %s" % (f.name, k))
    was = sha(before.read_bytes())
    if f.name == "usa_chinook_shadow.png":      # the LOOKS request stores it one byte a pixel (same pixels drawn): this row goes on top of either
        was += "|8f6fbf23992a5d91ce7a582e6e7a665561a3c52b"
    rows.append("%s\t%s\t%s" % (f.name, was, sha(f.read_bytes())))
(WORK / "sheets.tsv").write_text("\n".join(rows) + "\n", encoding="utf-8", newline="\n")
names = {f.name for f in files.glob("*.png")}

seq = m.resolved(TREE, "sequences")[1]
text = {}
for image, node in sorted(seq.items()):
    mine = [(q.key, {g.key: g.value for g in q.children}) for q in node.children]
    mine = [(k, d) for k, d in mine if d.get("Filename") in names]
    if not mine:
        continue
    faction = "China" if image.startswith("china") else "GLA" if image.startswith("gla") else "USA"
    block = []
    for key, d in mine:
        lines = []
        if d.get("UseClassicFacings") != "False":
            lines.append("\t\tUseClassicFacings: False")
        if d["Filename"] in OFFSETS:
            lines.append("\t\tOffset: " + OFFSETS[d["Filename"]])
        if lines:
            block += ["\t%s:" % key] + lines
    if block:
        text.setdefault(faction, ["# fix-vehicle-headings-1226: these pictures are drawn at even screen angles"]).extend(["", image + ":"] + block)
for f, lines in text.items():
    (WORK / "sequences" / (f + ".yaml")).write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

after = m.resolved(TREE, "sequences", extra=sorted((WORK / "sequences").glob("*.yaml")))[1]
bad = [(i, q.key) for i, n in after.items() for q in n.children
       if any(g.key == "Filename" and g.value in names for g in q.children) and not any(g.key == "UseClassicFacings" and g.value == "False" for g in q.children)]
print("sheets", len(rows), "| factions", sorted(text), "| sequences still classic:", bad or "none", "| shadow offset", OFFSETS["usa_chinook_shadow.png"])
