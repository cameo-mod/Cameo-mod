"""One-byte palettes for the soldiers. Does every soldier fit one palette? A soldier's colors = every body pixel the original has for that soldier: the
finished true-color pictures stage-soldiers-1222.py cached (palette/soldiers/truth-all), each matched to its installed sheet by outline (at least 90%
covered), times the unit's color gain from that run. The Ranger's colors come from the approved full-color sheets themselves (ranger/full). Fits 238
colors (slots 1-175 and 193-255; 176-191 stay the player ramp, 192 is the shadow) three ways: one palette for all, one a side, one a soldier, and
reports how far each soldier's colors land (CIEDE2000). Writes art-1221/soldier-p8/{colors.npz,palettes.json,fit.tsv}. Reads only. Rewritten the same
day: the first version looked the cache up by render folder, and most of those folders are gone. py -I -B tools/scratch/soldier-palette-1225.py"""
import json
import pathlib
import re
import sys

import numpy as np
import psutil
from PIL import Image

sys.dont_write_bytecode = True
me = psutil.Process()
me.nice(psutil.IDLE_PRIORITY_CLASS)
me.cpu_affinity(list(range(psutil.cpu_count() - 5, psutil.cpu_count())))

P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
OUT = ART / "soldier-p8"
OUT.mkdir(exist_ok=True)
W = ART / "palette/soldiers"
TRUTH = W / "truth-all"
BITS = pathlib.Path((__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>") + '/mods/cameo/bits/generals'))
SLOTS = [i for i in range(1, 256) if not 176 <= i <= 192]


def srgb_to_lab(rgb):
    c = rgb / 255.0
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    m = np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]])
    xyz = c @ m.T / np.array([0.95047, 1.0, 1.08883])
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16 / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], axis=-1)


def de2000(l1, l2):
    """CIEDE2000 between Lab arrays"""
    L1, a1, b1 = l1[..., 0], l1[..., 1], l1[..., 2]
    L2, a2, b2 = l2[..., 0], l2[..., 1], l2[..., 2]
    C1, C2 = np.hypot(a1, b1), np.hypot(a2, b2)
    Cm = (C1 + C2) / 2
    G = 0.5 * (1 - np.sqrt(Cm ** 7 / (Cm ** 7 + 25.0 ** 7)))
    a1p, a2p = (1 + G) * a1, (1 + G) * a2
    C1p, C2p = np.hypot(a1p, b1), np.hypot(a2p, b2)
    h1p, h2p = np.degrees(np.arctan2(b1, a1p)) % 360, np.degrees(np.arctan2(b2, a2p)) % 360
    dL, dC = L2 - L1, C2p - C1p
    dh = h2p - h1p
    dh = np.where(dh > 180, dh - 360, np.where(dh < -180, dh + 360, dh))
    dh = np.where(C1p * C2p == 0, 0, dh)
    dH = 2 * np.sqrt(C1p * C2p) * np.sin(np.radians(dh) / 2)
    Lm, Cpm = (L1 + L2) / 2, (C1p + C2p) / 2
    hs = h1p + h2p
    hm = np.where(C1p * C2p == 0, hs, np.where(np.abs(h1p - h2p) <= 180, hs / 2, np.where(hs < 360, (hs + 360) / 2, (hs - 360) / 2)))
    T = 1 - 0.17 * np.cos(np.radians(hm - 30)) + 0.24 * np.cos(np.radians(2 * hm)) + 0.32 * np.cos(np.radians(3 * hm + 6)) - 0.2 * np.cos(np.radians(4 * hm - 63))
    dth = 30 * np.exp(-((hm - 275) / 25) ** 2)
    RC = 2 * np.sqrt(Cpm ** 7 / (Cpm ** 7 + 25.0 ** 7))
    SL = 1 + 0.015 * (Lm - 50) ** 2 / np.sqrt(20 + (Lm - 50) ** 2)
    SC, SH = 1 + 0.045 * Cpm, 1 + 0.015 * Cpm * T
    RT = -np.sin(np.radians(2 * dth)) * RC
    return np.sqrt((dL / SL) ** 2 + (dC / SC) ** 2 + (dH / SH) ** 2 + RT * (dC / SC) * (dH / SH))


def unpack(keys):
    return np.stack([(keys >> 16) & 255, (keys >> 8) & 255, keys & 255], 1).astype(np.float64)


def pack(rgb):
    rgb = rgb.astype(np.int64)
    return (rgb[:, 0] << 16) | (rgb[:, 1] << 8) | rgb[:, 2]


def cells(a, w, h, n, cols):
    return [a[(k // cols) * h:(k // cols + 1) * h, (k % cols) * w:(k % cols + 1) * w] for k in range(n)]


def shifted(cell, w, h, dx, dy):
    """cell placed centre on centre into w x h, moved by dx, dy (as stage-soldiers-1222.py places it)"""
    out = np.zeros((h, w, 4), dtype=cell.dtype)
    ch, cw = cell.shape[:2]
    y0, x0 = (h - ch) // 2 + dy, (w - cw) // 2 + dx
    ys, xs = max(0, y0), max(0, x0)
    ye, xe = min(h, y0 + ch), min(w, x0 + cw)
    if ye > ys and xe > xs:
        out[ys:ye, xs:xe] = cell[ys - y0:ye - y0, xs - x0:xe - x0]
    return out


def placed(name):
    """(share, the frames of the best cached true-color picture moved onto the installed cells, truth cell (w, h), shift (dx, dy), its cache file) or None; the
    cache key lost its render folder, so the grid is found by trying"""
    im = Image.open(BITS / name)
    idx = np.asarray(im)
    if idx.ndim != 2:
        return None
    fw, fh = (int(v) for v in im.info.get("FrameSize", "%d,%d" % im.size).split(","))
    n = int(im.info.get("FrameAmount", "1"))
    old = cells(idx, fw, fh, n, max(1, idx.shape[1] // fw))
    body = [(o != 0) & ~((o >= 176) & (o <= 191)) for o in old]
    total = sum(int(b.sum()) for b in body)
    best = None
    files = [TRUTH / name] + sorted(TRUTH.glob("*-" + name))
    for f in files:
        if not f.is_file() or re.sub(r"^\d+-", "", f.name) != name:
            continue
        t = np.asarray(Image.open(f).convert("RGBA"))
        th_, tw_ = t.shape[:2]
        grids = [(c, n // c) for c in range(1, n + 1) if n % c == 0 and tw_ % c == 0 and th_ % (n // c) == 0]
        for c, r in grids:
            tw, th = tw_ // c, th_ // r
            if not (0.6 * fw <= tw <= 1.6 * fw and 0.6 * fh <= th <= 1.6 * fh):
                continue
            src = cells(t, tw, th, n, c)
            pick = list(range(0, n, max(1, n // 8)))
            d = max(((dx, dy) for dx in range(-2, 3) for dy in range(-2, 3)),
                    key=lambda d: sum(int(((shifted(src[k], fw, fh, *d)[..., 3] > 127) & (old[k] != 0)).sum())
                                      - int(((shifted(src[k], fw, fh, *d)[..., 3] > 127) & (old[k] == 0)).sum()) for k in pick))
            moved = [shifted(s, fw, fh, *d) for s in src]
            share = sum(int((b & (p[..., 3] > 127)).sum()) for b, p in zip(body, moved)) / max(1, total)
            if best is None or share > best[0]:
                best = (share, moved, (tw, th), d, f)
        if best and best[0] >= 0.98:
            break
    return best


def matched(name):
    """(share, body pixel colors) from placed(), or None"""
    m = placed(name)
    if m is None:
        return None
    im = Image.open(BITS / name)
    idx = np.asarray(im)
    fw, fh = (int(v) for v in im.info.get("FrameSize", "%d,%d" % im.size).split(","))
    old = cells(idx, fw, fh, int(im.info.get("FrameAmount", "1")), max(1, idx.shape[1] // fw))
    return m[0], np.concatenate([p[..., :3][(o != 0) & ~((o >= 176) & (o <= 191)) & (p[..., 3] > 127)] for o, p in zip(old, m[1])])


def approved_ranger():
    pass
    out = []
    for f in sorted((ART / "ranger/full").glob("usa_ranger*.png")):
        a = np.asarray(Image.open(f).convert("RGBA"))
        c = a[a[..., 3] == 255][:, :3]
        out.append(c[~((c[:, 0] == c[:, 2]) & (c[:, 1] == 0) & (c[:, 0] > 0))])
    return np.concatenate(out)


def kmeans(lab, weight, k, seed=1, rounds=25):
    rng = np.random.default_rng(seed)
    lab32, w = lab.astype(np.float32), weight.astype(np.float32)
    centers = lab32[[rng.choice(len(lab), p=weight / weight.sum())]]
    d = ((lab32 - centers[0]) ** 2).sum(1)
    for _ in range(k - 1):                         # k-means++ start
        p = (d * w).astype(np.float64)
        pick = rng.choice(len(lab), p=p / p.sum())
        centers = np.vstack([centers, lab32[pick]])
        d = np.minimum(d, ((lab32 - lab32[pick]) ** 2).sum(1))
    for _ in range(rounds):
        which = np.empty(len(lab), np.int64)
        for s in range(0, len(lab), 4000):
            which[s:s + 4000] = ((lab32[s:s + 4000, None, :] - centers[None]) ** 2).sum(2).argmin(1)
        ws = np.bincount(which, weights=weight, minlength=k)
        new = np.stack([np.bincount(which, weights=weight * lab[:, i], minlength=k) for i in range(3)], 1) / np.maximum(ws, 1e-12)[:, None]
        new = np.where(ws[:, None] > 0, new, centers).astype(np.float32)
        moved = np.abs(new - centers).max()
        centers = new
        if moved < 0.1:
            break
    return which


def fit(group):
    """238 colors for these soldiers, every soldier weighing the same; colors are binned in steps of 4 levels for the fit only"""
    keys = np.concatenate([pack((unpack(k).astype(np.int64) // 4) * 4 + 2) for k, _ in group])
    weight = np.concatenate([c / c.sum() for _, c in group])
    u, inv = np.unique(keys, return_inverse=True)
    w = np.bincount(inv, weights=weight)
    rgb = unpack(u)
    k = min(len(SLOTS), len(u))
    which = kmeans(srgb_to_lab(rgb), w, k)
    ws = np.bincount(which, weights=w, minlength=k)
    pal = np.stack([np.bincount(which, weights=w * rgb[:, i], minlength=k) for i in range(3)], 1) / np.maximum(ws, 1e-12)[:, None]
    return np.unique(pal[ws > 0].round().astype(np.int64), axis=0)


def distances(keys, pal):
    lab, pl = srgb_to_lab(unpack(keys)), srgb_to_lab(pal.astype(np.float64))
    d = np.empty(len(keys))
    for s in range(0, len(keys), 2000):
        d[s:s + 2000] = de2000(lab[s:s + 2000, None, :], pl[None]).min(1)
    return d


def stats(d, c):
    order = np.argsort(d)
    cum = np.cumsum(c[order]) / c.sum()
    at = lambda q: d[order][min(len(d) - 1, int(np.searchsorted(cum, q)))]
    return [(d * c).sum() / c.sum(), at(0.99), at(0.999), d.max(), c[d > 2.3].sum() / c.sum(), c[d > 5].sum() / c.sum()]


def main():
    soldiers = json.loads((OUT / "soldiers.json").read_text(encoding="utf-8"))
    log = (W / "stage.log").read_text(encoding="utf-8", errors="replace")
    gains = {m.group(1): np.array(json.loads(m.group(2))) for m in re.finditer(r"^(\w+) gain (\[[^\]]+\]) \d+ sheets", log, re.M)}
    gains["usa_ranger"] = np.array([0.9, 0.9, 0.87])          # the approved sample's own gain (ranger-full-1224.py)
    stage = json.loads((W / "sheets.json").read_text(encoding="utf-8"))      # the installed names as the cache knows them (hyphens; master writes underscores)
    data, notes = {}, []
    for image in sorted(soldiers):
        own = [s for s in stage.get(image, []) if s.startswith(image + "-") or s.startswith(image + "_") or s == image + ".png"]
        if image == "usa_ranger":
            rgb, used = approved_ranger(), "approved sheets"
        else:
            got, low = [], []
            for name in own:
                m = matched(name)
                if m and m[0] >= 0.9:
                    got.append(m[1])
                else:
                    low.append(name)
            if not got or image not in gains:
                notes.append("%s: no color source (%d sheets)" % (image, len(own)))
                print(notes[-1], flush=True)
                continue
            rgb = np.clip(np.concatenate(got) * gains[image], 0, 255).round()
            used = "%d of %d sheets" % (len(got), len(own))
            if low:
                notes.append("%s: without %s" % (image, " ".join(low)))
        keys, counts = np.unique(pack(rgb), return_counts=True)
        data[image] = (keys, counts.astype(np.float64))
        print("%s: %d pixels, %d colors, %s" % (image, len(rgb), len(keys), used), flush=True)
    np.savez_compressed(OUT / "colors.npz", **{n + ".k": k for n, (k, c) in data.items()}, **{n + ".c": c for n, (k, c) in data.items()})

    palettes = {"all": fit(list(data.values()))}
    for side in ("china", "gla", "usa"):
        palettes[side] = fit([v for n, v in data.items() if n.startswith(side + "_")])
        print("fitted", side, flush=True)
    for image, v in data.items():
        palettes[image] = fit([v])
    (OUT / "palettes.json").write_text(json.dumps({n: p.tolist() for n, p in palettes.items()}), encoding="utf-8")
    head = "soldier\tpixels\tcolors" + "".join("\t%s %s" % (t, c) for t in ("one", "side", "own") for c in ("mean", "99%", "99.9%", "worst", ">2.3", ">5"))
    rows = [head]
    for image, (keys, counts) in data.items():
        line = [image, "%d" % counts.sum(), "%d" % len(keys)]
        for pal in (palettes["all"], palettes[image.split("_")[0]], palettes[image]):
            s = stats(distances(keys, pal), counts)
            line += ["%.2f" % s[0], "%.2f" % s[1], "%.2f" % s[2], "%.1f" % s[3], "%.3f" % s[4], "%.4f" % s[5]]
        rows.append("\t".join(line))
        print(rows[-1], flush=True)
    (OUT / "fit.tsv").write_text("\n".join(rows + notes) + "\n", encoding="utf-8", newline="\n")
    print("\n".join(notes))
    print("colors over all soldiers: %d; peak memory %.0f MB" % (len(np.unique(np.concatenate([k for k, _ in data.values()]))), me.memory_info().peak_wset / 1e6))
    print("PALETTE-DONE")


if __name__ == "__main__":
    main()
