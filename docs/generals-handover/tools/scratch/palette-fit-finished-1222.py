"""Fit the 56 extra palette colors on the finished pixels of every building and vehicle sheet.

A floor per hue first: every hue today's 175 colors serve badly (Lab difference over 8) gets 2 entries, 3 when it covers many pixels, fitted on those pixels
alone, so a rare but visible color (reactor green, door maroon, cable green, dome gold) has its entries whatever its share. The rest are fitted on all pixels.
Reads art-1221/palette/truth/ (finished RGBA before matching); writes roster/data/generals-palette-239.json.

    py -I -B tools/scratch/palette-fit-finished-1222.py"""
import json
import pathlib
import sys

sys.dont_write_bytecode = True
import psutil  # noqa: E402
psutil.Process().nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
import numpy as np  # noqa: E402
from PIL import Image  # noqa: E402

P = pathlib.Path(__file__).resolve().parents[2]
W = P / "roster/_work/art-1221/palette"
BITS = pathlib.Path((__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>") + '/mods/cameo/bits/generals'))
TOTAL, RESERVED = 64, 8
rng = np.random.default_rng(5)


def lab(rgb):
    c = rgb / 255.0
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    xyz = c @ np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]]).T / np.array([0.9505, 1.0, 1.089])
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16 / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], axis=-1)


def closest(a, b):
    """index and Lab distance of the nearest b for each a (both Lab)."""
    idx = np.empty(len(a), dtype=np.int64)
    dist = np.empty(len(a))
    for i in range(0, len(a), 20000):
        x = a[i:i + 20000]
        d = (x * x).sum(1)[:, None] + (b * b).sum(1)[None, :] - 2 * x @ b.T
        idx[i:i + 20000] = d.argmin(1)
        dist[i:i + 20000] = np.sqrt(np.maximum(d[np.arange(len(x)), idx[i:i + 20000]], 0))
    return idx, dist


def kmeans(rgb, fixed_lab, k, rounds=14):
    px = lab(rgb)
    _i, d = closest(px, fixed_lab) if len(fixed_lab) else (None, np.ones(len(px)) * 10)
    p = d ** 2 + 1e-6
    centers = rgb[rng.choice(len(rgb), k, replace=len(rgb) < k, p=p / p.sum())].copy()
    for _ in range(rounds):
        cl = lab(centers)
        who, _d = closest(px, np.concatenate([fixed_lab, cl]) if len(fixed_lab) else cl)
        who = who - len(fixed_lab)
        for j in range(k):
            sel = who == j
            if sel.any():
                centers[j] = rgb[sel].mean(axis=0)
    return np.round(centers)


def main():
    e = json.loads((P / "roster/actor-model-map.json").read_text(encoding="utf-8"))["images"]
    kinds = {x["image"]: x.get("category") for x in (e.values() if isinstance(e, dict) else e)}
    images = sorted(kinds, key=len, reverse=True)
    pixels, sheets = [], 0
    for path in sorted((W / "truth").glob("*.png")):
        image = next((i for i in images if path.stem == i or path.stem.startswith(i + "-")), None)
        if kinds.get(image) not in ("structure", "vehicle"):
            continue
        a = np.asarray(Image.open(path).convert("RGBA"), dtype=np.float64)
        keep = a[..., 3] > 127
        old = np.asarray(Image.open(BITS / path.name))
        if old.shape == keep.shape:
            keep &= ~((old >= 176) & (old <= 191))
        px = a[keep][:, :3]
        if len(px):
            sheets += 1
            pixels.append(px[rng.choice(len(px), min(2500, len(px)), replace=False)])
    px = np.concatenate(pixels)
    d = json.loads((P / "roster/generals-palette.json").read_text(encoding="utf-8"))
    fixed = np.array(d["palette"], dtype=np.float64)[1:176]
    pl, fl = lab(px), lab(fixed)
    _i, today = closest(pl, fl)
    chroma = np.hypot(pl[:, 1], pl[:, 2])
    hue = np.degrees(np.arctan2(pl[:, 2], pl[:, 1])) % 360
    floor = []
    for b in range(12):
        bad = (chroma > 18) & (hue >= 30 * b) & (hue < 30 * b + 30) & (today > 8)
        if bad.sum() >= 60:
            n = 3 if bad.sum() > 1500 else 2
            if 90 <= 30 * b < 150:       # greens: more steps of light and dark
                n += 2
            floor.append(kmeans(px[bad], np.zeros((0, 3)), n))
            print("hue %3d-%3d: %6d badly served pixels -> %d entries" % (30 * b, 30 * b + 30, bad.sum(), n))
    floor = np.concatenate(floor) if floor else np.zeros((0, 3))
    k = TOTAL - RESERVED - len(floor)
    rest = kmeans(px, np.concatenate([fl, lab(floor)]), k)
    extra = np.concatenate([floor, rest]).astype(int)
    out = dict(d, extraFirst=192, extraSlots=len(extra), palette=d["palette"][:192] + extra.tolist() + [[0, 0, 0]] * (64 - len(extra)))
    (P / "roster/data/generals-palette-239.json").write_text(json.dumps(out, indent=1), encoding="utf-8")
    _i, after = closest(pl, np.concatenate([fl, lab(extra.astype(np.float64))]))
    print("fitted on %d sheets, %d pixels; %d floor + %d general entries; pixels over 10: today %.1f%% -> %.1f%%" % (
        sheets, len(px), len(floor), k, 100 * (today > 10).mean(), 100 * (after > 10).mean()))


if __name__ == "__main__":
    main()
