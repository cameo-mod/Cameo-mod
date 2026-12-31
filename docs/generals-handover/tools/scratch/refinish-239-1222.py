"""Re-finish the Generals building, vehicle and aircraft sheets with the 239-color palette, staged only.

    py -I -B tools/scratch/refinish-239-1222.py --truth [NAME_SUBSTRING ...]   find each sheet's recipe (today's palette must give today's sheet in every pixel that is
                                                                              not player color, same outline) and save the finished picture before matching
                                                                              (palette/truth/); writes palette/recipes.json. No new palette involved.
    py -I -B tools/scratch/refinish-239-1222.py --stage [NAME_SUBSTRING ...]   for each recipe: the control again, then generals-palette-239.json, the installed
                                                                              sheet's player color pixels carried over; palette/stage/ and refinish.tsv.
A sheet keeps at least 90% of today's local contrast against the render, or it is not staged. Every row of refinish.tsv carries the palette's hash; a table that
holds rows of another palette is refused (delete stage/ and refinish.tsv after a refit). PIL only. Resumable. Stop: art-1221/STOP-refinish."""
import contextlib
import hashlib
import io
import json
import os
import pathlib
import runpy
import shutil
import subprocess
import sys
import time

sys.dont_write_bytecode = True
import psutil  # noqa: E402
psutil.Process().nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
import numpy as np  # noqa: E402
from PIL import Image  # noqa: E402
from PIL.PngImagePlugin import PngInfo  # noqa: E402

P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
W = ART / "palette"
STAGE, TMP = W / "stage", W / "tmp"
LIVE = pathlib.Path(__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>"))
BITS = LIVE / "mods/cameo/bits/generals"
OLD, NEW = P / "roster/generals-palette.json", P / "roster/data/generals-palette-239.json"
END = time.time() + 14000


INDEX = json.loads((W / "index.json").read_text(encoding="utf-8"))
FINS = {}
for rel in INDEX["fins"]:
    try:
        d = json.loads((P / rel).read_text(encoding="utf-8"))
        FINS.setdefault(str(d.get("image", "")).lower(), []).append((rel, d))
    except (OSError, ValueError):
        pass
PASSES = ("damaged-idle-top", "critical-idle", "damaged-idle2", "damaged-turret", "damaged-build-door", "damaged-idle", "idle-top", "idle2", "idle", "damaged", "dead", "build-door", "turret2",
          "turret3", "turret4", "turret", "deploy", "damaged-deploy")
FINISHER = runpy.run_path(str(P / "tools/finish-sprite-sheet-239.py"), run_name="finisher")
COUNT = {}


def count(folder):
    if folder not in COUNT:
        COUNT[folder] = len(list((P / folder).glob("facing-*.png")))
    return COUNT[folder]


SIGN = {}


def signature(folder):
    """one mask folder per distinct content."""
    if folder not in SIGN:
        h = hashlib.sha1()
        for f in sorted((P / folder).glob("facing-*.png")):
            h.update(f.read_bytes())
        SIGN[folder] = h.hexdigest()
    return SIGN[folder]


_MAP = json.loads((P / "roster/actor-model-map.json").read_text(encoding="utf-8"))["images"]
KNOWN = sorted({e["image"] for e in (_MAP.values() if isinstance(_MAP, dict) else _MAP)}, key=len, reverse=True)


def split(name):
    stem = name[:-4]
    image = next((i for i in KNOWN if stem == i or stem.startswith(i + "-")), None)
    if image is None:
        image = stem.split("-")[0]
    which = stem[len(image) + 1:]
    return image, which[4:] if which.startswith("a84-") else which


def recipes(name, sources):
    """candidate (frames, box, scale, anchor, image, sequence, mask, meta, extra flags) of one sheet, most likely first, only those that give the installed cell and frame count."""
    image, which = split(name)
    installed = Image.open(BITS / name)
    cell = tuple(int(v) for v in installed.info.get("FrameSize", "%d,%d" % installed.size).split(","))
    frames_wanted = int(installed.info.get("FrameAmount", "1"))
    names = [which] if which else ["", "idle"]
    if which == "damaged":
        names += ["damaged-idle"]
    if which == "critical-idle":
        names += ["critical", ""]
    if which in ("idle", ""):
        names += ["", "idle"]
    part = "/%s/" % image

    def passes(rel):
        tail = rel.split(part, 1)[1].rsplit("/", 1)[0] if part in "/" + rel else None
        if tail is None:
            tail = rel.split(image + "/", 1)[-1].rsplit("/", 1)[0] if ("/" + image + "/") in rel else None
        tail = "" if tail in ("render", "mask", image) else tail
        return tail is not None and (tail in names or (not which and tail == ""))

    src = str(sources[0]).replace("\\", "/")           # the folder a byte copy of the sheet was seen beside, and everything below it
    renders = [r for r in INDEX["renders"] if (r.startswith(src + "/") or (("/%s/" % image) in r and passes(r)) or ("/%s/" % name[:-4]) in r) and count(r) == frames_wanted]
    boxes = []
    near = []
    for f in list((P / src).glob("*.finish.json")) + list((P / src).glob("*/*.finish.json")) if src != "-" else []:
        try:
            near.append((f.relative_to(P).as_posix(), json.loads(f.read_text(encoding="utf-8"))))
        except (OSError, ValueError):
            pass
    for rel, d in near + FINS.get(image, []) + FINS.get(name[:-4], []) + FINS.get("sheet", []):
        if d.get("image") == "sheet" and ("/%s" % image) not in rel and not rel.startswith(src + "/"):
            continue
        box, scale, c = d.get("box"), d.get("scale"), d.get("cell")
        if box and scale and (not c or tuple(c) == cell):
            key = (tuple(box), round(float(scale), 6), d.get("anchor", "origin"), d.get("sequence", "idle"))
            if key not in boxes:
                boxes.append(key)
    seen, out = set(), []
    renders.sort(key=lambda r: (not any(r.startswith(str(s).replace("\\", "/")) for s in sources), r))
    for r in renders:
        sign = signature(r)
        if sign in seen:
            continue
        seen.add(sign)
        for box, scale, anchor, sequence in boxes[:8]:
            out.append((P / r, list(box), scale, anchor, image, sequence, None, None, []))
    return out


def finish(recipe, palette, out):
    frames, box, scale, anchor, image, sequence, mask, meta, flags = recipe
    shutil.rmtree(out, ignore_errors=True)
    argv = ["finish", "--frames", str(frames), "--image", image, "--sequence", sequence, "--out", str(out), "--anchor", anchor, "--scale", "%.6f" % scale,
            "--preview-color", "none", "--allow-edge", "--allow-mask-shift"] + flags
    argv += ["--box=" + ",".join(str(v) for v in box)]
    argv += ["--palette", str(palette)] if palette else ["--own-palette"]      # own: the finished sheet as near the original as 175 colors get
    if mask is not None:
        argv += ["--mask", str(mask)]
    old_argv, sys.argv = sys.argv, argv
    try:
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            FINISHER["main"]()
    except (SystemExit, Exception) as e:          # a recipe that does not fit is simply not the recipe
        if isinstance(e, SystemExit) and e.code in (0, None):
            pass
        else:
            return None
    finally:
        sys.argv = old_argv
    return next((p for p in sorted(out.glob("*.png")) if "preview" not in p.name), None)


def rebuilds(installed, made):
    """today's sheet but for its player color pixels: same size, same outline, every other pixel the same."""
    a, b = np.asarray(Image.open(installed)), np.asarray(Image.open(made))
    if a.shape != b.shape or ((a == 0) != (b == 0)).any():
        return False
    trim = (a >= 176) & (a <= 191)
    return bool((a[~trim] == b[~trim]).all())


def carry(installed, new, out):
    """the new sheet with the installed sheet's player color pixels, saved as the installed one is."""
    a, im = Image.open(installed), Image.open(new)
    x, y = np.asarray(a), np.asarray(im).copy()
    trim = (x >= 176) & (x <= 191)
    y[trim] = x[trim]
    made = Image.fromarray(y, "P")
    made.putpalette(im.getpalette())
    info = PngInfo()
    for key in ("FrameSize", "FrameAmount", "Offset"):
        if key in a.info:
            info.add_text(key, a.info[key])
    made.save(out, "PNG", pnginfo=info, transparency=0, optimize=False)
    z = np.asarray(Image.open(out))
    assert ((z == 0) == (x == 0)).all() and (z[trim] == x[trim]).all() and not ((z >= 176) & (z <= 191) & ~trim).any()
    return 100.0 * float((z != x).sum()) / max(1, int((x != 0).sum()))


def contrast(sheet_path, truth_path, installed):
    """share of the render's local steps of light and dark that the sheet reproduces: sum(step_sheet x step_render) / sum(step_render^2) over neighbor pairs."""
    old = np.asarray(Image.open(installed))
    body = (old != 0) & ~((old >= 176) & (old <= 191))
    lum = lambda a: a[..., 0] * 0.2126 + a[..., 1] * 0.7152 + a[..., 2] * 0.0722
    s = lum(np.asarray(Image.open(sheet_path).convert("RGBA"), dtype=np.float64))
    t = lum(np.asarray(Image.open(truth_path).convert("RGBA"), dtype=np.float64))
    top = bottom = 0.0
    for axis in (0, 1):
        pair = body & np.roll(body, 1, axis)
        ds, dt = (s - np.roll(s, 1, axis))[pair], (t - np.roll(t, 1, axis))[pair]
        top += float((ds * dt).sum())
        bottom += float((dt * dt).sum())
    return top / bottom if bottom else 1.0


def recipe_out(r):
    frames, box, scale, anchor, image, sequence = r[:6]
    return dict(frames=frames.relative_to(P).as_posix(), box=list(box), scale=scale, anchor=anchor, image=image, sequence=sequence)


def recipe_in(d):
    return (P / d["frames"], d["box"], d["scale"], d["anchor"], d["image"], d["sequence"], None, None, [])


def candidates():
    drawn = sorted(f.lower() for f in runpy.run_path(str(P / "tools/audit-cut-sheets.py"), run_name="cut")["drawn"](str(LIVE))[1])
    kinds = {e["image"]: e.get("category") for e in (_MAP.values() if isinstance(_MAP, dict) else _MAP)}
    # soldiers are a later step: only buildings, vehicles and aircraft
    return [n for n in drawn if (BITS / n).is_file() and (BITS / n).read_bytes()[25] == 3 and kinds.get(split(n)[0]) in ("structure", "vehicle", "aircraft")]


def stopped():
    return (ART / "STOP-refinish").exists() or time.time() > END


def truth_pass(only):
    sources = dict(line.split("\t") for line in (ART / "fullcolor/render-sources.tsv").read_text(encoding="utf-8").splitlines())
    book = W / "recipes.json"
    done = json.loads(book.read_text(encoding="utf-8")) if book.is_file() else {}
    (W / "truth").mkdir(parents=True, exist_ok=True)
    todo = [n for n in candidates() if (not only or n in only) and (only or n not in done)]
    print("truth pass: %d sheets to do" % len(todo), flush=True)
    for k, name in enumerate(todo):
        if stopped():
            print("TRUTH-STOPPED")
            return
        found = None
        try:
            for recipe in recipes(name, [sources.get(name, "-")])[:120]:
                os.environ["FINISH_TRUTH"] = str(W / "truth" / name)
                made = finish(recipe, OLD, TMP / "old")
                os.environ.pop("FINISH_TRUTH", None)
                if made is not None and rebuilds(BITS / name, made):
                    found = recipe_out(recipe)
                    break
        except (OSError, KeyError, ValueError) as e:
            print("ERROR", name, repr(e), flush=True)
        if found is None:
            (W / "truth" / name).unlink(missing_ok=True)
        done[name] = found
        book.write_text(json.dumps(done, indent=0), encoding="utf-8")
        if k % 25 == 0:
            print("%d/%d %s %s" % (k + 1, len(todo), name, "recipe" if found else "no frames rebuild it"), flush=True)
    print("recipes: %d, none: %d" % (sum(1 for v in done.values() if v), sum(1 for v in done.values() if not v)))
    print("TRUTH-DONE")


def stage_pass(only):
    book = json.loads((W / "recipes.json").read_text(encoding="utf-8"))
    palette = hashlib.sha1(NEW.read_bytes()).hexdigest()[:12]
    table = W / "refinish.tsv"
    done = {line.split("\t")[0]: line for line in table.read_text(encoding="utf-8").splitlines()} if table.is_file() else {}
    other = {line.split("\t")[1] for line in done.values()} - {palette}
    if other:
        raise SystemExit("REFUSED: refinish.tsv holds rows of palette %s and this is %s: delete stage/ and refinish.tsv after a refit" % (sorted(other), palette))
    STAGE.mkdir(parents=True, exist_ok=True)
    todo = sorted(n for n, r in book.items() if r and (not only or n in only) and (only or n not in done))
    print("stage pass with palette %s: %d sheets" % (palette, len(todo)), flush=True)
    for k, name in enumerate(todo):
        if stopped():
            print("REFINISH-STOPPED")
            return
        recipe = recipe_in(book[name])
        result, detail = "FINISH FAILED", ""
        (STAGE / name).unlink(missing_ok=True)
        try:
            made = finish(recipe, OLD, TMP / "old")
            if made is None or not rebuilds(BITS / name, made):
                result = "CONTROL FAILED (the installed sheet changed?)"
            else:
                new = finish(recipe, NEW, TMP / "new")
                if new is not None:
                    carry(BITS / name, new, TMP / "carried.png")
                    before = contrast(BITS / name, W / "truth" / name, BITS / name)
                    after = contrast(TMP / "carried.png", W / "truth" / name, BITS / name)
                    detail = "%.3f\t%.3f" % (before, after)
                    if after < 0.9 * min(before, 1.0):        # more than the render's own contrast is exaggeration, not something to keep
                        result = "REJECTED: loses contrast"
                        (W / "rejected").mkdir(exist_ok=True)
                        shutil.copyfile(TMP / "carried.png", W / "rejected" / name)
                    else:
                        result = "STAGED"
                        shutil.copyfile(TMP / "carried.png", STAGE / name)
        except (OSError, KeyError, ValueError, AssertionError) as e:
            result = "ERROR %r" % (e,)
        done[name] = "%s\t%s\t%s\t%s" % (name, palette, result, detail)
        table.write_text("\n".join(done[n] for n in sorted(done)) + "\n", encoding="utf-8")
        if only or k % 25 == 0:
            print("%d/%d %s %s %s" % (k + 1, len(todo), name, result, detail.replace("\t", " -> ")), flush=True)
    import collections
    print(collections.Counter(line.split("\t")[2] for line in done.values()))
    print("REFINISH-DONE")


def main():
    mode, only = sys.argv[1], sys.argv[2:]
    TMP.mkdir(parents=True, exist_ok=True)
    {"--truth": truth_pass, "--stage": stage_pass}[mode](only)


if __name__ == "__main__":
    main()
