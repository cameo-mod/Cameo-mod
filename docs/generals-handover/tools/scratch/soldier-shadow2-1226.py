"""soldier-shadow2-1226.py. The soldiers' shadow pass again on a wider canvas. The first pass rendered each shadow inside the soldier's own tight picture
frame, which cut the far end of the shadow off at the frame border (the check then looked only at the finished sheet's cell edges). Same camera; the
canvas grows by `pad` pixels on every side (blender_render_facings.py --canvas-pad). THE CHECK IS ON THE RENDER: any shadow pixel on any border of any
frame refuses that canvas, and the next wider one is tried; none left means the state fails. Where the first pass's render of a state exists, the
middle of the wide render must match it. A state not yet proven gets its body control first (as before). Writes
art-1221/soldier-shadows2/<image>/<state>/ and checks2.tsv. py -I -B tools/scratch/soldier-shadow2-1226.py <side> <image> [--pads 0] (--pads: plant a
canvas that is too small and see it refused)"""
import importlib.util
import json
import pathlib
import shutil
import struct
import sys
import time

import numpy as np
from PIL import Image, ImageChops

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("s", P / "tools/scratch/soldier-shadow-render-1225.py")
s = importlib.util.module_from_spec(spec)
spec.loader.exec_module(s)
OUT2 = s.ART / "soldier-shadows2"
PADS = (96, 160, 288, 416)      # measured: the longest shadow reaches 87 px past a 288 px frame; a border touched tries the next


def touching(folder):
    """[(frame, side, pixels)] for every frame whose shadow reaches a border of its own render"""
    bad = []
    for f in sorted(folder.glob("facing-*.png")):
        a = np.asarray(Image.open(f).getchannel("A")) > 127
        for side, line in (("top", a[0]), ("bottom", a[-1]), ("left", a[:, 0]), ("right", a[:, -1])):
            if line.any():
                bad.append((f.name, side, int(line.sum())))
    return bad


def against_first(wide, pad, first):
    """differences between the first pass's shadow and the middle of the wide render that are NOT on the shadow's outline (the outline moves by sampling noise), and the
    shadow pixels compared"""
    off = total = 0
    for f in sorted(first.glob("facing-*.png")):
        b = np.asarray(Image.open(f).getchannel("A")) > 127
        a = np.asarray(Image.open(wide / f.name).getchannel("A"))[pad:pad + b.shape[0], pad:pad + b.shape[1]] > 127
        edge = np.zeros_like(b)
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            edge |= np.roll(np.roll(b, dy, 0), dx, 1) != b
        off += int(((a != b) & ~edge).sum())
        total += int(b.sum())
    return off, total


def no_case(source):
    """the Hacker's thrown case (32 vertices of HCKR_SKIN on the case bones) set to one point in a scratch copy of the model: the picture's own render has none"""
    copy = s.ART / "hacker-model"
    shutil.rmtree(copy, ignore_errors=True)
    shutil.copytree(source.parent, copy)
    b = bytearray(source.read_bytes())
    found = set()
    i = 0
    while i + 8 <= len(b):
        t, n = struct.unpack_from("<II", b, i)
        size = n & 0x7FFFFFFF
        if t == 0:
            state, j = {}, i + 8
            while j + 8 <= i + 8 + size:
                t2, n2 = struct.unpack_from("<II", b, j)
                size2 = n2 & 0x7FFFFFFF
                if t2 == 0x1F:
                    state["name"] = bytes(b[j + 16:j + 32]).split(b"\0")[0].decode("latin-1")
                elif t2 == 0x02:
                    state["verts"] = j + 8
                elif t2 == 0x0E:
                    state["infl"] = (j + 8, size2 // 8)
                j += 8 + size2
            if state.get("name") == "HCKR_SKIN" and "infl" in state:
                start, count = state["infl"]
                for k in range(count):
                    if struct.unpack_from("<H", b, start + 8 * k)[0] in (2, 3):
                        b[state["verts"] + 12 * k:state["verts"] + 12 * k + 12] = bytes(12)
                        found.add(k)
        i += 8 + size
    assert len(found) == 32, len(found)
    (copy / source.name).write_bytes(bytes(b))
    return copy / source.name


def rows(path):
    return {tuple(l.split("\t")[:3]): l.split("\t") for l in path.read_text(encoding="utf-8").splitlines()} if path.is_file() else {}


def append(path, fields):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a", encoding="utf-8", newline="\n") as fh:
        fh.write("\t".join(str(x) for x in fields) + "\n")


def main():
    side, image = sys.argv[1], sys.argv[2]
    pads = (int(sys.argv[sys.argv.index("--pads") + 1]),) if "--pads" in sys.argv else PADS
    planted = "--pads" in sys.argv
    stage = json.loads((s.ART / "palette/soldiers/sheets.json").read_text(encoding="utf-8"))
    own = [n for n in stage[image] if n.startswith(image + "-") or n.startswith(image + "_") or n == image + ".png"]
    checks, checks2 = s.OUT / "checks.tsv", OUT2 / "checks2.tsv"
    proven, done = rows(checks), rows(checks2)
    failed = 0
    wanted = sys.argv[sys.argv.index("--state") + 1] if "--state" in sys.argv else None      # one state only (die3-three: the others are accepted already)
    for state, parts in s.sources(image, own):
        if wanted and state != wanted:
            continue
        for k, (meta, recorded) in enumerate(parts):
            key = (image, state, str(k))
            name = state if len(parts) == 1 else "%s-%d" % (state, k + 1)
            if key in done and not planted:
                continue
            if not meta.is_file():
                s.say("NO RECORD %s %s (%s)" % (image, state, meta))
                continue
            model, extra, started = s.model_of(meta), [], time.time()
            if image == "china_hacker" and state == "die3" and k == 1:
                model = no_case(model)
                extra = ["--model", str(model), "--borrow-pivot"]
            if key in proven and proven[key][4].startswith("EQUAL"):
                rule = "old facing rule" not in proven[key][4]
            else:
                control = s.OUT / "control-body" / image / name
                for rule in (True, False):
                    n = s.blender(meta, model, control, extra, rule)
                    differ = [f.name for f in sorted(control.glob("facing-*.png")) if not (recorded / f.name).is_file()
                              or ImageChops.difference(Image.open(f).convert("RGBA"), Image.open(recorded / f.name).convert("RGBA")).getbbox()]
                    if not differ:
                        break
                append(checks, (image, state, k, n, ("EQUAL" if rule else "EQUAL (old facing rule)") if not differ else "DIFFERS %d" % len(differ), "%.0f" % (time.time() - started)))
                if differ:
                    s.say("%s %s %d: CONTROL DIFFERS in %d frames, no shadow rendered" % (image, state, k, len(differ)))
                    failed += 1
                    continue
                shutil.rmtree(control, ignore_errors=True)
            m = json.loads(meta.read_text(encoding="utf-8"))
            size = m["size"]
            out = OUT2 / ("planted" if planted else "") / image / name
            # a first-pass render that touches no border of its own is complete: taken as it is (not for the Red Guard, rendered wide as the chain's control)
            first = s.OUT / image / name
            frames = list(first.glob("facing-*.png"))
            if not planted and image != "china_redguard" and len(frames) == m["facings"] * m["poses"] and not touching(first):
                shutil.rmtree(out, ignore_errors=True)
                shutil.copytree(first, out)
                append(checks2, (image, state, k, len(frames), 0, "the first pass, no border touched", "%.0f" % (time.time() - started)))
                s.say("%s %s %d: %d frames of the first pass taken, no border touched" % (image, state, k, len(frames)))
                continue
            for pad in pads:
                n = s.blender(meta, model, out, ["--samples", "8", "--shadow-only=" + s.SUN, "--size", str(size + 2 * pad), "--canvas-pad", str(pad)] + extra, rule)
                bad = touching(out)
                if not bad:
                    break
                s.say("%s %s %d: REFUSED canvas +%d: shadow on the border in %d frame sides (worst %d pixels, %s of %s)"
                      % (image, state, k, pad, len(bad), max(x[2] for x in bad), bad[0][1], bad[0][0]))
            if bad:
                failed += 1
                continue
            off, total = against_first(out, pad, first) if len(list(first.glob("facing-*.png"))) == n else (None, None)
            if off is not None and off > 0.002 * max(total, 1):
                s.say("%s %s %d: the middle of the wide render differs from the first pass off the outline in %d of %d shadow pixels: not recorded" % (image, state, k, off, total))
                failed += 1
                continue
            if not planted:
                append(checks2, (image, state, k, n, pad, "-" if off is None else "%d of %d" % (off, total), "%.0f" % (time.time() - started)))
            s.say("%s %s %d: %d frames on canvas +%d, no border touched, against the first pass %s, %.0f s"
                  % (image, state, k, n, pad, "-" if off is None else "%d of %d pixels differ off the outline" % (off, total), time.time() - started))
    s.say("SHADOW2-DONE %s%s" % (image, ", %d states FAILED" % failed if failed else ""))


if __name__ == "__main__":
    main()
