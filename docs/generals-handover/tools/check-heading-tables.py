"""check-heading-tables.py. Is every 32-heading sheet read by the table it was drawn for? `UseClassicFacings: True` reads a sheet by the nonlinear
classic table, False (the default) linearly; the two differ by about 11 degrees at 45. Run it on every built tree before a cut.

    py -I -B tools/check-heading-tables.py --tree <built tree> [--base <tree to compare with>]

FAILS when: the same picture (by outline) is read by both tables (one of them is wrong); a render record beside the picture's source (roster/sprites*) names another
table than the sequence's flag; or a sequence that reads another file than the base tree shows another heading at the same frame number, or changed the flag.
Exit 0 clean, 1 failures, 2 the trees could not be read. Reads only."""
import argparse
import collections
import hashlib
import json
import os
import pathlib
import sys

import numpy as np
from PIL import Image

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(P / "tools"))
import resolved_cache as rc  # noqa: E402

BASE = P / "roster/_work/logic-1221/base-master-5a585fff"
# engine/OpenRA.Mods.Cnc/Util.cs: the facing (of 1024) below which frame i of a classic sheet is shown
CLASSIC = (20, 56, 88, 132, 156, 184, 212, 240, 268, 296, 324, 352, 384, 416, 452, 488, 532, 568, 604, 644, 668, 696, 724, 752, 780, 808, 836, 864, 896, 928, 964, 1000)
# a picture that was meant to turn half way round, with the reason
HALF_TURNS = {("usa_battleship", "turret"): "fix-battleship-guns-1224: the old gun picture pointed away from the aim"}


def frame_at(facing, classic):
    """the frame of a 32-heading sheet the engine shows for this facing"""
    facing %= 1024
    if classic:
        return next((i for i, below in enumerate(CLASSIC) if facing < below), 0)
    return (facing + 16) // 32 % 32


def pictures(tree):
    return {p.name.lower(): p for p in (tree / "mods/cameo/bits/generals").rglob("*.png")}


def mask_of(im):
    a = np.asarray(im)
    return a != 0 if im.mode == "P" else np.asarray(im.convert("RGBA"))[..., 3] > 127


_outline = {}


def outline(path):
    if path not in _outline:
        with Image.open(path) as im:
            m = mask_of(im)
        _outline[path] = hashlib.sha1(np.packbits(m).tobytes() + repr(m.shape).encode()).hexdigest()
    return _outline[path]


def records():
    """{outline of a finished sheet: (classic or not, the record)} from every render folder under roster/sprites*"""
    out = {}
    for root in sorted(P.glob("roster/sprites*")):
        for base, dirs, files in os.walk(root):
            dirs[:] = [d for d in dirs if d not in ("_models", "mask")]
            if os.path.basename(base) != "render" or "render-meta.json" not in files:
                continue
            folder = pathlib.Path(base).parent
            try:
                meta = json.loads((pathlib.Path(base) / "render-meta.json").read_text(encoding="utf-8"))
            except ValueError:
                continue
            if meta.get("facings") != 32 or "classic" not in meta:
                continue
            for sheet in folder.glob("*.png"):
                if not sheet.name.endswith(".preview.png"):
                    out[outline(sheet)] = (bool(meta["classic"]), (pathlib.Path(base) / "render-meta.json").relative_to(P).as_posix())
    return out


def sequences(tree):
    """{(image, sequence): fields} for the 32-heading sequences that read a Generals picture"""
    seqs = rc.resolved(tree, "sequences")[1]
    out = {}
    for image, node in seqs.items():
        if image.startswith("^"):
            continue
        for q in node.children:
            d = {c.key: str(c.value) for c in q.children}
            if d.get("Facings") in ("32", "-32") and d.get("Filename"):
                out[(image, q.key)] = d
    return out


def frames(path, d, want):
    """the outline of each wanted heading frame, at drawn size, centred"""
    with Image.open(path) as im:
        if "FrameSize" not in im.info:
            return None
        w, h = (int(v) for v in im.info["FrameSize"].split(","))
        rgba = im.convert("RGBA")
    cols = rgba.width // w
    start, length = int(d.get("Start") or 0), int(d.get("Length")) if (d.get("Length") or "").isdigit() else 1
    stride, scale = int(d.get("Stride") or length), float(d.get("Scale") or 1)
    out = []
    for i in want:
        j = start + (i % 32) * stride
        cell = rgba.crop(((j % cols) * w, (j // cols) * h, (j % cols + 1) * w, (j // cols + 1) * h))
        cell = cell.resize((max(1, round(w * scale)), max(1, round(h * scale))), Image.BOX)
        ys, xs = np.nonzero(np.asarray(cell)[..., 3] > 100)
        if not len(ys):
            out.append(None)
            continue
        m = np.zeros((600, 600), bool)
        y, x = ys - int(round(ys.mean())) + 300, xs - int(round(xs.mean())) + 300
        ok = (y >= 0) & (y < 600) & (x >= 0) & (x < 600)
        m[y[ok], x[ok]] = True
        out.append(m)
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tree", required=True)
    ap.add_argument("--base", default=str(BASE))
    a = ap.parse_args()
    tree, base = pathlib.Path(a.tree).resolve(), pathlib.Path(a.base).resolve()
    try:
        here, there = sequences(tree), sequences(base)
        files, old_files = pictures(tree), pictures(base)
    except Exception as e:
        print("cannot read the trees: %s" % e)
        sys.exit(2)
    flag = lambda d: (d.get("UseClassicFacings") or "False").lower() == "true"
    name = lambda d: (d.get("Filename") or "").split("|")[-1].lower()
    bad = []

    read = collections.defaultdict(lambda: collections.defaultdict(list))
    for (image, seq), d in here.items():
        if name(d) in files:
            read[(outline(files[name(d)]), int(d.get("Start") or 0))][flag(d)].append("%s.%s" % (image, seq))
    for (_h, _s), by in read.items():
        if len(by) > 1:
            f = next(name(here[tuple(x.split(".", 1))]) for x in by[True])
            bad.append("TWO TABLES  %s: classic for %s | linear for %s" % (f, ", ".join(sorted(by[True])[:4]), ", ".join(sorted(by[False])[:4])))

    rec = records()
    matched = 0
    for (image, seq), d in sorted(here.items()):
        if name(d) not in files:
            continue
        r = rec.get(outline(files[name(d)]))
        if r:
            matched += 1
            if r[0] != flag(d):
                bad.append("RECORD      %s.%s: the sequence says %s, the render record says classic %s (%s)" % (image, seq, flag(d), r[0], r[1]))

    compared, seen = 0, {}
    headings = (0, 128, 256, 384, 640, 896)          # straight and diagonal facings
    turns = (-64, -32, 0, 32, 64, 512)                # up to two frames either way, and a half turn
    for key, d in sorted(here.items()):
        o = there.get(key)
        if not o or name(d) not in files or name(o) not in old_files:
            continue
        fa, fb = old_files[name(o)], files[name(d)]
        same = fa.read_bytes() == fb.read_bytes()
        # a changed flag on an unchanged picture is right when something else reads that picture the same way, or its render record says so
        agreed = same and (any(x != "%s.%s" % key for x in read.get((outline(fb), int(d.get("Start") or 0)), {}).get(flag(d), []) if x.split(".")[0] != key[0])
                           or rec.get(outline(fb), (None,))[0] == flag(d))
        if flag(o) != flag(d) and same and not agreed:
            bad.append("FLAG        %s.%s: same picture as the base tree, table changed %s -> %s" % (key[0], key[1], flag(o), flag(d)))
        if same:
            continue
        pair = (fa.name, fb.name, flag(o), flag(d), d.get("Start"), o.get("Start"))
        if pair not in seen:
            new = frames(fb, d, [frame_at(h, flag(d)) for h in headings])
            old = [frames(fa, o, [frame_at(h + t, flag(o)) for t in turns]) for h in headings]
            if new is None:
                seen[pair] = None
                continue
            score = np.zeros(len(turns))
            for m, others in zip(new, old):
                if m is None or others is None:
                    continue
                score += [(m & q).sum() / max(1, (m | q).sum()) if q is not None else 0 for q in others]
            best = turns[int(score.argmax())]
            # only a clear winner counts as turned: a round turret looks alike a frame apart
            seen[pair] = best if score.max() > score[turns.index(0)] * 1.03 else 0
            compared += 1
        turned = seen[pair]
        if turned and not (turned == 512 and key in HALF_TURNS):
            bad.append("TURNED      %s.%s: %s (%s) now %s (%s) shows another heading, by %d of 1024" % (key[0], key[1], name(o), flag(o), name(d), flag(d), turned))

    for line in bad:
        print(line)
    print("HEADING TABLES: %d sequences with 32 headings, %d with a render record, %d redrawn pictures compared | %s" % (
        len(here), matched, compared, "%d failures" % len(bad) if bad else "clean"))
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
