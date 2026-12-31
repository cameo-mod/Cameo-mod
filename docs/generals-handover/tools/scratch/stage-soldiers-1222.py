"""All soldiers' sheets in the new colors, staged apart. Each installed sheet keeps its outline, cell and player color pixels exactly; every other pixel
takes the nearest color of the soldier palette to the original's own color there: the Nov 24 frames of that sheet, finished at their box and scale
(before any palette), moved to the mean color of the retail texture (one gain per unit, as on the accepted page). Sheets whose frames cover under 90%
of the installed picture stay as today and are named. Writes palette/soldiers/stage/ and soldiers.tsv. Resumable; STOP-soldiers stops it.

    py -I -B tools/scratch/stage-soldiers-1222.py

December 25th: main() only runs when started as a program; loading it for its functions used to run the whole staging again."""
import colorsys
import json
import os
import pathlib
import runpy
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
W = ART / "palette/soldiers"
STAGE = W / "stage"
TRUTH = W / "truth-all"
U = P / "roster/sprites-unified-2026-11-24"
R = runpy.run_path(str(P / "tools/scratch/refinish-239-1222.py"), run_name="refinish")
F = runpy.run_path(str(P / "tools/scratch/palette-fit-finished-1222.py"), run_name="fit")
C = runpy.run_path(str(P / "tools/scratch/soldier-colour-funcs-1222.py"), run_name="colour")
lab, closest = F["lab"], F["closest"]
BITS = R["BITS"]
PAL_FILE = P / "roster/data/generals-palette-239-soldiers.json"
END = time.time() + 3 * 3600


def finish_truth(folder, image, key):
    """the finished picture of one frames folder before matching (cached)."""
    out = TRUTH / key
    fins = list(folder.glob("*.finish.json"))
    if not (folder / "render").is_dir() or not fins:
        return None
    if not out.is_file():
        fin = json.loads(fins[0].read_text(encoding="utf-8"))
        recipe = (folder / "render", fin["box"], fin["scale"], fin.get("anchor", "origin"), image, fin["sequence"],
                  folder / "mask" if (folder / "mask").is_dir() else None, None, [])
        os.environ["FINISH_TRUTH"] = str(out)
        R["finish"](recipe, R["OLD"], R["TMP"] / "soldier-all")
        os.environ.pop("FINISH_TRUTH", None)
    return out if out.is_file() else None


def cells(a, w, h, n):
    cols = max(1, a.shape[1] // w)
    return [a[(k // cols) * h:(k // cols + 1) * h, (k % cols) * w:(k % cols + 1) * w] for k in range(n)]


def shifted(cell, w, h, dx, dy):
    """cell placed centre on centre into w x h, moved by dx, dy."""
    out = np.zeros((h, w, 4), dtype=cell.dtype)
    ch, cw = cell.shape[:2]
    y0, x0 = (h - ch) // 2 + dy, (w - cw) // 2 + dx
    ys, xs = max(0, y0), max(0, x0)
    ye, xe = min(h, y0 + ch), min(w, x0 + cw)
    if ye > ys and xe > xs:
        out[ys:ye, xs:xe] = cell[ys - y0:ye - y0, xs - x0:xe - x0]
    return out


def main():
    STAGE.mkdir(parents=True, exist_ok=True)
    TRUTH.mkdir(parents=True, exist_ok=True)
    pal_data = json.loads((W / "palette-soldiers.json").read_text(encoding="utf-8"))
    PAL_FILE.write_text(json.dumps(pal_data, indent=1), encoding="utf-8")
    pal = np.array(pal_data["palette"], np.float64)
    usable = np.array([i for i in range(1, 256) if not 176 <= i <= 191 and (i < 192 or pal[i].any())])
    ul = lab(pal[usable])
    sheets = json.loads((W / "sheets.json").read_text(encoding="utf-8"))
    table = W / "soldiers.tsv"
    done = {line.split("\t")[0]: line for line in table.read_text(encoding="utf-8").splitlines()} if table.is_file() else {}
    gains = {}
    for image, names in sorted(sheets.items()):
        if image.startswith("generals_"):
            for name in names:
                done[name] = "%s\t%s\tNO FRAMES (not one of the pack's own soldiers)\t\t\t" % (name, image)
            continue
        root = finish_truth(U / image, image, image + ".png")
        gain = np.ones(3)
        if root is not None:
            try:
                meta = json.loads((U / image / "render/render-meta.json").read_text(encoding="utf-8"))
                mdl = next(P.glob("roster/sprites*/_models/%s/%s" % (meta["model"][:-4], meta["model"])))
                t = np.asarray(Image.open(root).convert("RGBA"), np.float64)
                keep = t[..., 3] > 127
                old = np.asarray(Image.open(BITS / (image + ".png")))
                if old.shape == keep.shape:
                    keep &= ~((old >= 176) & (old <= 191))
                gain = C["texture_colour"](mdl).mean(0) / t[..., :3][keep].mean(0)
            except (StopIteration, OSError, ValueError):
                print(image, "no texture read: no color gain", flush=True)
        gains[image] = [round(float(x), 2) for x in gain]
        print(image, "gain", gains[image], len(names), "sheets", flush=True)
        for name in names:
            if (ART / "STOP-soldiers").exists() or time.time() > END:
                raise SystemExit("SOLDIERS-STOPPED")
            if name in done and "NO FRAMES" not in done[name] and (STAGE / name).is_file():
                continue
            suffix = name[len(image) + 1:-4] if name.startswith(image + "-") else ""
            im = Image.open(BITS / name)
            idx = np.asarray(im).copy()
            if idx.ndim != 2:
                done[name] = "%s\t%s\tNO FRAMES (already a full-color sheet)\t\t\t" % (name, image)
                continue
            fw, fh = (int(v) for v in im.info.get("FrameSize", "%d,%d" % im.size).split(","))
            n = int(im.info.get("FrameAmount", "1"))
            old = cells(idx, fw, fh, n)
            found, reason = None, "no render folder %s" % (suffix or "root")
            # every render of this soldier's state on disk (unified Nov 24, physical Nov 14, the first set): the one whose outline fits the installed sheet best
            batches = sorted(ART.glob("src/h/yaw-batch*"), key=lambda b: b.name, reverse=True)      # the installed screen-angle renders
            for k_source, base in enumerate(batches + [U] + sorted(P.glob("roster/sprites-infantry-physical-2026-11-14-p*")) + [P / "roster/sprites"]):
                folder = base / image / suffix if suffix else base / image
                truth = finish_truth(folder, image, "%d-%s" % (k_source, name))
                if truth is None:
                    continue
                t = np.asarray(Image.open(truth).convert("RGBA"))
                tw, th = json.loads(next(folder.glob("*.finish.json")).read_text(encoding="utf-8"))["cell"]     # the truth picture carries no frame size
                tn = (t.shape[1] // tw) * (t.shape[0] // th)
                if tn != n:
                    reason = "frames on disk %d, installed %d" % (tn, n)
                    continue
                src = cells(t, tw, th, n)
                best = max(((dx, dy) for dx in range(-2, 3) for dy in range(-2, 3)),
                           key=lambda d: sum(int(((shifted(s_, fw, fh, *d)[..., 3] > 127) & (o != 0)).sum()) - int(((shifted(s_, fw, fh, *d)[..., 3] > 127) & (o == 0)).sum())
                                             for o, s_ in list(zip(old, src))[::max(1, n // 8)]))
                covered = total = 0
                for o, s_ in zip(old, src):
                    body = (o != 0) & ~((o >= 176) & (o <= 191))
                    covered += int((body & (shifted(s_, fw, fh, *best)[..., 3] > 127)).sum())
                    total += int(body.sum())
                share = covered / max(1, total)
                if found is None or share > found[0]:
                    found = (share, src, best)
                if share >= 0.98:
                    break
            if found is None:
                done[name] = "%s\t%s\tNO FRAMES (%s)\t\t\t" % (name, image, reason)
                continue
            share, src, best = found
            new = idx.copy()
            cols = max(1, idx.shape[1] // fw)
            for k, (o, s_) in enumerate(zip(old, src)):
                placed = shifted(s_, fw, fh, *best)
                use = (o != 0) & ~((o >= 176) & (o <= 191)) & (placed[..., 3] > 127)
                if use.any():
                    rgb = np.clip(placed[..., :3][use].astype(np.float64) * gain, 0, 255)
                    who, _d = closest(lab(rgb), ul)
                    cell = new[(k // cols) * fh:(k // cols + 1) * fh, (k % cols) * fw:(k % cols + 1) * fw]
                    cell[use] = usable[who]
            if share < 0.9:
                done[name] = "%s\t%s\tNO FRAMES (frames cover %.0f%% of the picture)\t%.3f\t\t" % (name, image, 100 * share, share)
                continue
            made = Image.fromarray(new, "P")
            made.putpalette([int(v) for c in pal for v in c])
            info = PngInfo()
            for key in ("FrameSize", "FrameAmount", "Offset"):
                if key in im.info:
                    info.add_text(key, im.info[key])
            made.save(STAGE / name, "PNG", pnginfo=info, transparency=0, optimize=False)
            z = np.asarray(Image.open(STAGE / name))
            trim = (idx >= 176) & (idx <= 191)
            assert ((z == 0) == (idx == 0)).all() and (z[trim] == idx[trim]).all()
            sat = []
            for a in (idx, z):
                body = (a != 0) & ~((a >= 176) & (a <= 191))
                px = pal[a[body]] / 255
                step = max(1, len(px) // 1500)
                sat.append(float(np.mean([colorsys.rgb_to_hsv(*p)[1] for p in px[::step]])) if len(px) else 0)
            done[name] = "%s\t%s\tSTAGED\t%.3f\t%.3f\t%.3f" % (name, image, share, sat[0], sat[1])
            table.write_text("\n".join(done[k] for k in sorted(done)) + "\n", encoding="utf-8")
        table.write_text("\n".join(done[k] for k in sorted(done)) + "\n", encoding="utf-8")
    import collections
    print(collections.Counter(line.split("\t")[2].split(" (")[0] for line in done.values()))
    print("SOLDIERS-DONE")


if __name__ == "__main__":
    main()
