"""Each sheet: the original's own color at every installed body pixel (the cached finished picture, times the unit's gain) in the soldier's own 238
colors, player pixels exactly today's, the shadow of soldier-shadow-render-1225.py as index 192 (140 of 255), cells grown 5 px on every side so the
middle, and so every Offset, stays. No shadow on parachute sheets. Offline; nothing staged. Writes art-1221/soldier-onebyte/<image>/ (sheets,
palette.json), numbers.tsv and contact-<image>-{1x,2x}.png. py -I -B tools/scratch/soldier-assemble-1225.py usa|china|gla [image]"""
import importlib.util
import json
import pathlib
import re
import sys

import numpy as np
import psutil
from PIL import Image, ImageDraw, ImageFont
from PIL.PngImagePlugin import PngInfo

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
OUT = ART / "soldier-onebyte"
SHADOWS = ART / "soldier-shadows2"          # the wide-canvas pass (soldier-shadow2-1226.py, 12-26): the first pass cut shadows at the frame border


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


F = load("fit", P / "tools/scratch/soldier-palette-1225.py")          # also sets idle priority on 5 processors
S = load("shadow", P / "tools/scratch/soldier-shadow-render-1225.py")
PAD, DARK = 5, 140
LIVE_BITS = F.BITS
LIGHT = np.array((196, 180, 140), float)
GROUND2 = np.asarray(Image.open(ART / "muzzle/game3/shot-085.png").convert("RGB"), float)[20:200, 20:600].reshape(-1, 3).mean(0).round()
today = np.array(Image.open(F.BITS / "generals-palette.png").getpalette("RGB"), float).reshape(-1, 3)


def lin(c):
    c = c / 255.0
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def srgb(c):
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * np.power(np.clip(c, 0, None), 1 / 2.4) - 0.055) * 255.0


def blue_ramp(pal):
    """PlayerColorPalette's remap of 176-191 for a blue player: the ramp's brightness in the player's hue"""
    r, g, b = lin(np.array((0, 80, 208), float))
    mx, mn = max(r, g, b), min(r, g, b)
    out = pal.copy()
    base = np.array((r, g, b)) / mx
    for i in range(176, 192):
        out[i] = np.clip(srgb(base * float(lin(today[i]).max()) * mx), 0, 255).round()
    return out


def drawn(idx, pal, shadow):
    """idx as the game draws it for a blue player: RGBA"""
    p = blue_ramp(pal)
    out = np.zeros(idx.shape + (4,), np.uint8)
    out[..., :3] = p[idx]
    out[..., 3] = np.where(idx == 0, 0, 255)
    if shadow:
        out[idx == 192] = (0, 0, 0, DARK)
    return out


def over(rgba, ground):
    a = rgba[..., 3:].astype(float) / 255.0
    return (rgba[..., :3] * a + ground * (1 - a)).round()


def recorded_folder(image, state):
    """the finish.json that goes with the frames the shadow was rendered from"""
    if image in S.NEW_SOLDIERS:
        base = ART / "new-soldiers" / ("render-die3" if state == "die3" else "render-wide") / image
        here = base if state in ("stand", "die3") else base / ("shoot" if state == "shoot" else state)
        return here / (image + ".finish.json")
    if state == "die3" and (ART / "die3-three/render-die3" / image).is_dir():      # Pathfinder, Pilot, Burton (12-26)
        return ART / "die3-three/render-die3" / image / "die3a" / (image + ".finish.json")
    if state == "die3":
        return next(ART.glob("die3-src/*/finished/%s_die3.finish.json" % image)) if image not in ("gla_angrymob", "gla_rpgtrooper") else \
            ART / ("die3-src/death-render-main/angrymob" if image == "gla_angrymob" else "die3-src/tunneldefender") / "finished" / (image + "_die3.finish.json")
    if image in S.CUT and state in ("die", "die1", "die2"):
        return next((ART / "cut-death/finished" / image / ("die1" if state == "die" else state)).glob("*.finish.json"))
    frames = S.sources(image, [image + ("" if state == "stand" else "-" + state) + ".png"])[0][1][0][1]
    return next(frames.parent.glob("*.finish.json"))


def shadow_frames(image, state, per_facing):
    """[(alpha picture, its canvas pad)] in sheet order (facing by facing); die3 joins its three clips facing by facing"""
    pads = {tuple(f[:3]): int(f[4]) for f in (l.split("\t") for l in (SHADOWS / "checks2.tsv").read_text(encoding="utf-8").splitlines())}
    alpha = lambda f, k: (Image.open(f).getchannel("A"), pads[(image, state, str(k))])
    if state == "die3" or (SHADOWS / image / (state + "-1")).is_dir():     # one sheet from several clips
        clips = sorted((SHADOWS / image).glob(state + "-[0-9]"), key=lambda d: d.name)
        counts = [len(list(c.glob("facing-*.png"))) // 8 for c in clips]
        if len(clips) != (3 if state == "die3" else 2) or sum(counts) != per_facing:
            return None
        return [alpha(c / ("facing-%04d.png" % (f * n + k)), i) for f in range(8) for i, (c, n) in enumerate(zip(clips, counts)) for k in range(n)]
    files = sorted((SHADOWS / image / state).glob("facing-*.png"))
    if not files or (len(files) % (8 * per_facing) and len(files) != 8 * per_facing):
        return None
    return [alpha(f, 0) for f in files]


def cast(shadow, box, tw, th, q, sx, sy):
    """one wide shadow render cut to the recorded box widened by q sheet pixels, at sheet size"""
    img, c = shadow
    return np.asarray(img.crop((round(box[0] + c - q * sx), round(box[1] + c - q * sy), round(box[2] + c + q * sx), round(box[3] + c + q * sy))).resize((tw + 2 * q, th + 2 * q), Image.BOX))


def build(image, names, gain):
    sheets, keys = [], []
    for name in names:
        im = Image.open(F.BITS / name)
        if np.asarray(im).ndim != 2:
            continue
        m = F.placed(name)
        if m is None or m[0] < 0.9:
            raise SystemExit("%s: no color source (%s)" % (name, m and m[0]))
        state = "stand" if name == image + ".png" else name[len(image) + 1:-4]
        sheets.append((name, state, im, m))
        idx = np.asarray(im)
        fw, fh = (int(v) for v in im.info["FrameSize"].split(","))
        old = F.cells(idx, fw, fh, int(im.info["FrameAmount"]), idx.shape[1] // fw)
        rgb = np.concatenate([p[..., :3][(o != 0) & ~((o >= 176) & (o <= 191)) & (p[..., 3] > 127)] for o, p in zip(old, m[1])])
        keys.append(F.pack(np.clip(rgb * gain, 0, 255).round()))
    u, c = np.unique(np.concatenate(keys), return_counts=True)
    colors = F.fit([(u, c.astype(np.float64))])
    pal = np.zeros((256, 3))
    pal[176:192] = today[176:192]
    slots = np.array(F.SLOTS[:len(colors)])
    pal[slots] = colors
    pl = F.srgb_to_lab(colors.astype(float))
    cache = {}

    def nearest(rgb):
        keys_ = F.pack(rgb)
        uu, inv = np.unique(keys_, return_inverse=True)
        need = np.array([k for k in uu.tolist() if k not in cache], np.int64)
        if len(need):
            d_in = F.srgb_to_lab(F.unpack(need))
            for s in range(0, len(need), 2000):
                best = F.de2000(d_in[s:s + 2000, None, :], pl[None]).argmin(1)
                cache.update(zip(need[s:s + 2000].tolist(), slots[best].tolist()))
        return np.array([cache[k] for k in uu.tolist()], np.uint8)[inv]

    folder = OUT / image
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "palette.json").write_text(json.dumps(pal.astype(int).tolist()), encoding="utf-8")
    made, err, rows = [], [], []
    for name, state, im, m in sheets:
        idx = np.asarray(im)
        fw, fh = (int(v) for v in im.info["FrameSize"].split(","))
        n = int(im.info["FrameAmount"])
        cols = idx.shape[1] // fw
        old = F.cells(idx, fw, fh, n, cols)
        share, moved, (tw, th), (dx, dy), _ = m
        ground = not (state.startswith("parachute") or state.startswith("rappel"))
        shadows = None
        if ground:
            shadows = shadow_frames(image, state, n // 8)
            if shadows is None or len(shadows) != n:
                raise SystemExit("%s: shadow frames missing (%s of %d)" % (name, shadows and len(shadows), n))
            box = json.loads(recorded_folder(image, state).read_text(encoding="utf-8"))["box"]
        pad = PAD if ground else 0
        if ground:                            # as much room as this sheet's longest shadow needs (12-26): measured with room to spare, then none may be outside
            sx, sy, q = (box[2] - box[0]) / tw, (box[3] - box[1]) / th, 90
            for k in range(n):
                a = np.zeros((th + 2 * q, tw + 2 * q, 4), np.uint8)
                a[..., 3] = cast(shadows[k], box, tw, th, q, sx, sy)
                ys, xs = np.nonzero(F.shifted(a, fw + 2 * q, fh + 2 * q, dx, dy)[..., 3] >= 128)
                if len(ys):
                    over = max(q - ys.min(), q - xs.min(), ys.max() - (q + fh - 1), xs.max() - (q + fw - 1))
                    if over >= pad:
                        pad = int(over) + 1              # one clear pixel beyond the longest shadow, so a shadow on an edge means a cut
            assert pad < q - 2, (name, pad)
        nw, nh = fw + 2 * pad, fh + 2 * pad
        out = np.zeros(((idx.shape[0] // fh) * nh, cols * nw), np.uint8)
        holes = edge = 0
        for k in range(n):
            y, x = (k // cols) * nh, (k % cols) * nw
            cell = out[y:y + nh, x:x + nw]
            o = old[k]
            if ground:
                sx, sy = (box[2] - box[0]) / tw, (box[3] - box[1]) / th
                a = np.zeros((th + 2 * pad, tw + 2 * pad, 4), np.uint8)
                a[..., 3] = cast(shadows[k], box, tw, th, pad, sx, sy)
                hit = F.shifted(a, nw, nh, dx, dy)[..., 3] >= 128
                cell[hit] = 192
                edge += int(hit[0].sum() + hit[-1].sum() + hit[:, 0].sum() + hit[:, -1].sum())
            body = (o != 0) & ~((o >= 176) & (o <= 191))
            have = body & (moved[k][..., 3] > 127)
            hole = body & ~have
            here = cell[pad:pad + fh, pad:pad + fw]
            if have.any():
                truth = np.clip(moved[k][..., :3][have] * gain, 0, 255).round()
                here[have] = nearest(truth)
                err.append(F.de2000(F.srgb_to_lab(truth), F.srgb_to_lab(pal[here[have]])))
            if hole.any():
                here[hole] = nearest(today[o[hole]])
                holes += int(hole.sum())
            team = (o >= 176) & (o <= 191)
            here[team] = o[team]
        for k in range(n):
            y, x = (k // cols) * nh, (k % cols) * nw
            assert ((out[y + pad:y + pad + fh, x + pad:x + pad + fw] != 0) & (out[y + pad:y + pad + fh, x + pad:x + pad + fw] != 192) == (old[k] != 0)).all(), name + ": outline changed"
        png = Image.fromarray(out, "P")
        png.putpalette([int(v) for c_ in pal for v in c_])
        info = PngInfo()
        info.add_text("FrameSize", "%d,%d" % (nw, nh))
        info.add_text("FrameAmount", str(n))
        table = bytearray([255] * 256)
        table[0], table[192] = 0, DARK
        png.save(folder / name, "PNG", pnginfo=info, transparency=bytes(table), optimize=False)
        made.append((name, state, old, (fw, fh), F.cells(out, nw, nh, n, cols), (nw, nh), n))
        rows.append("%s\t%d\t%d,%d\t%d,%d\t%.3f\t%d\t%d" % (name, n, fw, fh, nw, nh, share, holes, edge))
    d = np.concatenate(err)
    used = np.concatenate([c[(c != 0) & (c != 192) & ~((c >= 176) & (c <= 191))] for *_h, new, _size, _n in made for c in new])
    rgb = pal[used] / 255.0
    mx, mn = rgb.max(1), rgb.min(1)
    span = np.where(mx > mn, mx - mn, 1)
    hue = np.where(mx == rgb[:, 0], (rgb[:, 1] - rgb[:, 2]) / span, np.where(mx == rgb[:, 1], 2 + (rgb[:, 2] - rgb[:, 0]) / span, 4 + (rgb[:, 0] - rgb[:, 1]) / span)) / 6.0 % 1.0 * 360
    strong = (np.where(mx > 0, (mx - mn) / np.where(mx > 0, mx, 1), 0) > 0.6) & (mx > 0.25)
    red, blue = float((strong & ((hue < 15) | (hue > 345))).mean()), float((strong & (hue > 205) & (hue < 260)).mean())
    total = "%s\t%d colors\tmean %.2f\t99%% %.2f\tworst %.1f\tpast 5: %.2f%%\tred outside player pixels %.1f%%\tblue %.1f%%" % (image, len(colors), d.mean(), np.percentile(d, 99), d.max(), 100 * (d > 5).mean(), 100 * red, 100 * blue)
    return made, pal, total, rows


def contact(image, made, pal, zoom):
    font = ImageFont.truetype("C:/Windows/Fonts/segoeui.ttf", 15)
    bold = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 17)
    W = max(nw for *_a, (nw, nh), _n in made)
    H = max(nh for *_a, (nw, nh), _n in made)
    cw, ch = W * zoom + 6, H * zoom + 6
    left = 140
    old_pal = today
    sheet = Image.new("RGB", (left + 8 * cw + 20, 92 + len(made) * ch), (24, 24, 24))
    d = ImageDraw.Draw(sheet)
    d.text((8, 4), "%s: OLD and NEW, first and last frame of every movement, blue player, %s." % (image, "game size" if zoom == 1 else "enlarged %d times" % zoom), font=bold, fill=(255, 255, 255))
    d.text((8, 28), "Still not perfect: 238 colors for this soldier alone; a few single pixels differ from full color; no shadow in the air.", font=font, fill=(255, 255, 255))
    for i, word in enumerate(("light: OLD", "", "NEW", "", "dark: OLD", "", "NEW", "")):
        if word:
            d.text((left + i * cw + (10 if i >= 4 else 0), 62), word, font=font, fill=(255, 255, 255))
    for r, (name, state, old, (fw, fh), new, (nw, nh), n) in enumerate(made):
        y = 86 + r * ch
        d.text((8, y + H * zoom // 2 - 10), state, font=font, fill=(255, 255, 255))
        per = n // 8
        first, last = 5 * per, 5 * per + per - 1
        for g, ground in enumerate((LIGHT, GROUND2)):
            cells = [drawn(old[first], old_pal, False), drawn(old[last], old_pal, False), drawn(new[first], pal, True), drawn(new[last], pal, True)]
            for i, rgba in enumerate(cells):
                c = np.zeros((H, W, 3)) + ground
                h, w = rgba.shape[:2]
                c[(H - h) // 2:(H - h) // 2 + h, (W - w) // 2:(W - w) // 2 + w] = over(rgba, ground)
                pic = Image.fromarray(c.astype(np.uint8)).resize((W * zoom, H * zoom), Image.NEAREST)
                sheet.paste(pic, (left + (g * 4 + i) * cw + (10 if g else 0), y))
    sheet.save(OUT / ("contact-%s-%dx.png" % (image, zoom)))


def main():
    side = sys.argv[1]
    only = sys.argv[2] if len(sys.argv) > 2 else None
    stage = json.loads((F.W / "sheets.json").read_text(encoding="utf-8"))
    # each soldier's gain with every mesh counted by its area (soldier-gain-1225.py); the December 22nd gains weighted a tiny extra like the whole body
    gains = {line.split("\t")[0]: np.array([float(v) for v in line.split("\t")[2].split()]) for line in (ART / "soldier-p8/gains.tsv").read_text(encoding="utf-8").splitlines()[1:]}
    OUT.mkdir(parents=True, exist_ok=True)
    for image, names in sorted(stage.items()):
        if not (image == side or image.startswith(side + "_")) or image == "usa_ranger" or (only and image != only):    # "yrslav" (the Worker) has no side prefix
            continue
        F.BITS = ART / "new-soldiers/old" if image in S.NEW_SOLDIERS else LIVE_BITS      # the two new ones have no sheets in the game yet
        own = [n for n in names if n.startswith(image + "-") or n.startswith(image + "_") or n == image + ".png"]
        made, pal, total, rows = build(image, own, gains[image])
        for zoom in (1, 2):
            contact(image, made, pal, zoom)
        (OUT / image / "numbers.tsv").write_text("\n".join(["sheet\tframes\told cell\tnew cell\tcovered\tholes\tshadow px on the edge"] + rows + [total]) + "\n", encoding="utf-8", newline="\n")
        print(total, "| sheets", len(made), "| shadow on a cell edge", sum(int(r.split("\t")[-1]) for r in rows), "| holes", sum(int(r.split("\t")[-2]) for r in rows), flush=True)
    print("ASSEMBLE-DONE", side)


if __name__ == "__main__":
    main()
