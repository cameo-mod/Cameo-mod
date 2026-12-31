"""Builds the EMP sparks row. Writes art-1221/emp-row/: one shared spark sheet made from the original's EXSpark01 (art-1221/emp/exspark01.dds), a merge
file that adds one more warhead to each EMP weapon (same targets, time and range; no line of an existing file changes), and rules that give every
Generals vehicle, aircraft and building the new condition and a few overlays that sit on its own body. py -I -B tools/scratch/emp-row-build-1226.py
Buildings need their structure mask (art-1221/emp/masks/<standing sheet>.png from emp-masks-1226.py, the building without its pad); without it a
building is listed and left out."""
import collections
import json
import math
import pathlib
import shutil
import sys

from PIL import Image, ImageChops
from PIL.PngImagePlugin import PngInfo

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(P / "tools"))
import promotion_model_1221 as m  # noqa: E402

ART = P / "roster/_work/art-1221"
TREE = P / "roster/_work/logic-1221/merge-view"
WORK = ART / "emp-row"
MASKS = ART / "emp/masks"
BITS = TREE / "mods/cameo/bits/generals"
SHEET = "generals_empsparks.png"
IMAGE = "generals_empsparks"
COND = "empsparks"
ON = "empsparks && empdisable && !invulnerability"
# the original's EMP (EMP Pulse, Patriot EMP); hacks, ECM and Microwave show no sparks there
WEAPONS = ["china_emp_bomb", "usa_emp_patriotmissaa", "usa_emp_patriotmissag", "USA_EMP_PatriotAssistAA", "USA_EMP_PatriotAssistAG"]
SIZES, LIGHT, TURN = (12, 20, 26, 28, 30), (1.0, 0.75, 0.5, 0.28, 0.12), (0, 40, 75)
CELL, LOOP, PHASES = 32, 25, 12          # 25 steps of 40 ms: each point flashes once a second, the points out of step
PX = 1024 / 48.0                         # world units per screen pixel
SIN = math.sin(math.radians(40))         # the engine's camera pitch (BodyOrientation)
LARGE = {"china_overlordtank", "china_emperoroverlord", "china_nuclearoverlord", "china_leangoverlordtank", "china_battleship", "usa_battleship", "usa_carrier"}


def make_sheet():
    spark = Image.open(ART / "emp/exspark01.dds").convert("RGB")
    frames = []
    for turn in TURN:
        for size, light in zip(SIZES, LIGHT):
            s = spark.resize((size, size), Image.LANCZOS).rotate(turn, Image.BICUBIC)
            s = s.point(lambda v: int(v * light))
            cell = Image.new("RGB", (CELL, CELL))
            cell.paste(s, ((CELL - size) // 2, (CELL - size) // 2))
            r, g, b = cell.split()
            alpha = ImageChops.lighter(ImageChops.lighter(r, g), b).point(lambda v: 255 if v > 8 else 0)
            frames.append(Image.merge("RGBA", (r, g, b, alpha)))
    frames.append(Image.new("RGBA", (CELL, CELL)))                                  # the dark step
    sheet = Image.new("RGBA", (CELL * len(frames), CELL))
    for k, f in enumerate(frames):
        sheet.paste(f, (k * CELL, 0))
    info = PngInfo()
    info.add_text("FrameSize", "%d,%d" % (CELL, CELL))
    info.add_text("FrameAmount", str(len(frames)))
    sheet.save(WORK / "files" / SHEET, "PNG", pnginfo=info)
    return len(frames) - 1


def sequences(blank):
    out = [IMAGE + ":"]
    for k in range(PHASES):
        phase, turn = (k * LOOP) // PHASES, k % len(TURN)
        frames = [blank] * LOOP
        for i in range(len(SIZES)):
            frames[(phase + i) % LOOP] = turn * len(SIZES) + i
        out += ["\tspark%d:" % (k + 1), "\t\tFilename: " + SHEET, "\t\tLength: %d" % LOOP, "\t\tTick: 40", "\t\tBlendMode: Additive", "\t\tZOffset: 2047",
                "\t\tFrames: " + ", ".join(map(str, frames))]
    return out


def body_frames(seq, image):
    """[(facing in engine units, alpha picture, left, top)] of the standing body, placed as drawn around the actor's middle"""
    node = seq.get(image)
    if node is None:
        return None
    base = {g.key: g.value for c in node.children if c.key == "Defaults" for g in c.children}
    for name in ("idle", "stand"):
        c = next((c for c in node.children if c.key == name), None)
        if c is not None:
            break
    else:
        return None
    v = dict(base)
    v.update({g.key: g.value for g in c.children})
    path = BITS / (v.get("Filename") or "").split("|")[-1]
    if not path.is_file() or path.suffix.lower() != ".png":
        return None
    im = Image.open(path)
    fs = im.text.get("FrameSize")
    if not fs:
        return None
    w, h = (int(x) for x in fs.split(","))
    cols = im.width // w
    facings = abs(int(v.get("Facings", "1"))) or 1
    stride = int(v.get("Stride", v.get("Length", "1")) or 1) if str(v.get("Length", "1")) != "*" else 1
    start = int(v.get("Start", "0"))
    scale = float(v.get("Scale", 1))
    off = [float(x) for x in v.get("Offset", "0,0").split(",")][:2]
    out = []
    for f in range(facings):
        k = start + f * stride
        cell = im.crop(((k % cols) * w, (k // cols) * h, (k % cols + 1) * w, (k // cols + 1) * h)).convert("RGBA").getchannel("A")
        cell = cell.resize((max(1, round(w * scale)), max(1, round(h * scale))), Image.NEAREST)
        out.append((f * 1024 // facings, cell, -cell.width / 2 + off[0] * scale, -cell.height / 2 + off[1] * scale))
    return out


def on_screen(local, facing):
    """where the engine draws an overlay with this body-relative offset, in pixels from the actor's middle"""
    a = facing * 2 * math.pi / 1024
    x, y = local[0] * math.cos(a) + local[1] * math.sin(a), -local[0] * math.sin(a) + local[1] * math.cos(a)
    return y / PX, (-SIN * x - local[2]) / PX


def on_body(frames, local):
    hit = 0
    for facing, alpha, left, top in frames:
        sx, sy = on_screen(local, facing)
        x, y = int(sx - left), int(sy - top)
        hit += 0 <= x < alpha.width and 0 <= y < alpha.height and alpha.getpixel((x, y)) > 128
    return hit / len(frames)


def vehicle_points(frames, count):
    """count points spread over the hull that stay on the drawn body in as many facings as possible"""
    reach = max(max(a.getbbox()[2] - a.getbbox()[0], a.getbbox()[3] - a.getbbox()[1]) for _f, a, _l, _t in frames if a.getbbox()) / 2.0
    grid = [(round(x * PX), round(y * PX), round(z * PX))
            for x in [i * reach / 10 for i in range(-8, 9)] for y in [i * reach / 10 for i in range(-4, 5)] for z in (0, reach * 0.25, reach * 0.45)]
    scored = [(on_body(frames, p), p) for p in grid]
    best = max(s for s, _ in scored)
    good = [p for s, p in scored if s >= min(0.94, best - 0.04)]
    picked = [max(good, key=lambda p: (p[0], p[2]))]                                # the first: far forward
    while len(picked) < count:
        picked.append(max(good, key=lambda p: min(math.hypot(p[0] - q[0], p[1] - q[1]) for q in picked)))
    return picked, min(s for s, p in scored if p in picked)


def standing(seq, image):
    """(sheet name, Scale, Offset) of the standing picture, or None"""
    node = seq.get(image)
    if node is None:
        return None
    v = {g.key: g.value for c in node.children if c.key == "Defaults" for g in c.children}
    c = next((c for c in node.children if c.key == "idle"), None)
    if c is None:
        return None
    v.update({g.key: g.value for g in c.children})
    return (v.get("Filename") or "").split("|")[-1], float(v.get("Scale", 1)), [float(x) for x in v.get("Offset", "0,0").split(",")][:2]


def building_points(mask, count, scale, offset):
    """count points spread over the structure; the mask is the building without its pad, drawn like the standing picture (centred, then Offset, at Scale)"""
    a = Image.open(mask).getchannel("A")
    a = a.resize((max(1, round(a.width * scale)), max(1, round(a.height * scale))), Image.NEAREST)
    left, top = -a.width / 2 + offset[0] * scale, -a.height / 2 + offset[1] * scale
    spots = [(x, y) for y in range(2, a.height - 2, 3) for x in range(2, a.width - 2, 3) if a.getpixel((x, y)) > 200]
    if not spots:
        return []
    picked = [min(spots, key=lambda s: s[1])]
    while len(picked) < count:
        picked.append(max(spots, key=lambda s: min(math.hypot(s[0] - q[0], s[1] - q[1]) for q in picked)))
    out = []
    for x, y in picked:
        sx, sy = x + left, y + top
        out.append((round(-sy * PX / SIN), round(sx * PX), 0))
    return out


def overlays(points):
    lines = ["\tExternalCondition@EMPSPARKS:", "\t\tCondition: " + COND]
    step = max(1, PHASES // len(points))
    for k, p in enumerate(points):
        lines += ["\tWithIdleOverlay@empspark%d:" % (k + 1), "\t\tImage: " + IMAGE, "\t\tSequence: spark%d" % ((k * step) % PHASES + 1),
                  "\t\tOffset: %d,%d,%d" % p, "\t\tIsDecoration: true", "\t\tRequiresCondition: " + ON]
    return lines


def side(name):
    return "China" if name.lower().startswith("china") else "GLA" if name.lower().startswith("gla") else "USA"


def main():
    shutil.rmtree(WORK, ignore_errors=True)
    for d in ("files", "yaml", "sequences", "weapons"):
        (WORK / d).mkdir(parents=True)
    blank = make_sheet()
    (WORK / "sheets.tsv").write_text("%s\t-\t%s\n" % (SHEET, __import__("hashlib").sha1((WORK / "files" / SHEET).read_bytes()).hexdigest()), encoding="utf-8", newline="\n")
    (WORK / "sequences/USA.yaml").write_text("\n".join(["# fix-emp-sparks-1226: the original's EMP sparks, one sheet for every unit"] + sequences(blank)) + "\n", encoding="utf-8", newline="\n")

    before_w, weapons = m.resolved(TREE, "weapons")
    before_r, rules = m.resolved(TREE, "rules")
    seq = m.resolved(TREE, "sequences")[1]
    blocks = collections.defaultdict(list)
    for name in WEAPONS:
        node = weapons[name]
        heads = [c for c in node.children if c.key.startswith("Warhead") and any(g.key == "Condition" and g.value == "empdisable" for g in c.children)]
        lines = [name + ":"]
        for i, head in enumerate(heads):
            lines.append("\tWarhead@empsparks%s: %s" % (i or "", head.value))
            for g in head.children:
                if g.children:
                    raise SystemExit("nested field in %s %s" % (name, g.key))
                lines.append("\t\t%s: %s" % (g.key, COND if g.key == "Condition" else g.value))
        blocks[side(name)] += [""] + lines
    for faction, lines in blocks.items():
        (WORK / "weapons" / (faction + ".yaml")).write_text("\n".join(["# fix-emp-sparks-1226: the EMP weapons also call for sparks"] + lines) + "\n", encoding="utf-8", newline="\n")

    ours = set()
    for f in (TREE / "mods/cameo/ContentPacks/Generals").rglob("*.yaml"):
        for line in f.read_text(encoding="utf-8-sig").splitlines():
            if line and not line[0].isspace() and line.rstrip().endswith(":"):
                ours.add(line.rstrip()[:-1].lower())
    units, left_out, weak, draws = {}, [], [], collections.Counter()
    for actor, node in rules.items():
        if actor.startswith("^") or actor.lower() not in ours:
            continue
        keys = [c.key.split("@")[0] for c in node.children]
        if "WithInfantryBody" in keys or not any(c.key.startswith("ExternalCondition") and any(g.key == "Condition" and g.value == "empdisable" for g in c.children) for c in node.children):
            continue
        render = next((c for c in node.children if c.key.split("@")[0] == "RenderSprites"), None)
        image = next((g.value for g in (render.children if render else []) if g.key == "Image"), None) or actor
        if "Building" in keys:
            footprint = next((g.value for c in node.children if c.key == "Building" for g in c.children if g.key == "Dimensions"), "2,2")
            w, h = (int(v) for v in footprint.split(","))
            count = max(4, min(12, w * h))
            pic = standing(seq, image.lower())
            mask = MASKS / pic[0].replace("-", "_") if pic and pic[0] else None
            points = building_points(mask, count, pic[1], pic[2]) if mask and mask.is_file() else []
            if not points:
                left_out.append((actor, image, "no structure mask"))
                continue
        else:
            frames = body_frames(seq, image.lower())
            if not frames:
                left_out.append((actor, image, "no sheet of ours"))
                continue
            count = 5 if actor.lower() in LARGE else 3
            points, share = vehicle_points(frames, count)
            if share < 0.9:
                weak.append((actor, round(share, 2)))
        units[actor] = points
        draws[len(points)] += 1

    for faction in ("USA", "China", "GLA"):
        lines = ["# fix-emp-sparks-1226: sparks on units disabled by an EMP"]
        for actor, points in sorted(units.items()):
            if side(actor) == faction:
                lines += ["", actor + ":"] + overlays(points)
        (WORK / "yaml" / (faction + ".yaml")).write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

    findings, state = m.resolved(TREE, "rules", extra=sorted((WORK / "yaml").glob("*.yaml")))
    new = [f for f in map(str, findings) if f not in set(map(str, before_r))]
    findings_w, _ = m.resolved(TREE, "weapons", extra=sorted((WORK / "weapons").glob("*.yaml")))
    new += [f for f in map(str, findings_w) if f not in set(map(str, before_w))]
    # an actor that inherits another gets the parent's overlays too: none may end with more than its own set
    for actor, points in units.items():
        n = sum(c.key.startswith("WithIdleOverlay@empspark") for c in state[actor].children)
        if n != len(points):
            new.append("%s: %d overlays for %d points" % (actor, n, len(points)))
    print("units with sparks %d (by points: %s); left out %d; new findings %d" % (len(units), dict(sorted(draws.items())), len(left_out), len(new)))
    for x in new[:8]:
        print("PROBLEM", x)
    print("on the body in under 9 of 10 facings:", weak[:12])
    for why in sorted({w for _a, _i, w in left_out}):
        print(why, len([1 for x in left_out if x[2] == why]), " ".join(a for a, _i, w in left_out if w == why)[:600])
    (WORK / "units.tsv").write_text("\n".join("%s\t%d\t%s" % (a, len(p), " ".join("%d,%d,%d" % q for q in p)) for a, p in sorted(units.items())) + "\n", encoding="utf-8", newline="\n")
    worst = sorted((len(p) for p in units.values()), reverse=True)[:50]
    print("fifty disabled units with the most points draw %d extra sprites a frame (a unit of 3 points: 3)" % sum(worst))


if __name__ == "__main__":
    main()
