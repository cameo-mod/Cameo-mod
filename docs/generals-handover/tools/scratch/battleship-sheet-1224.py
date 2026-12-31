"""Looks nr 13: the battleship's gun picture is the REAR gun at its own place with the barrel aft. Frame f of the mended sheet = frame f+16 moved back to the centre,
so the barrel points where the gun aims and the gun turns about its own seat."""
import math, pathlib
import numpy as np
from PIL import Image, PngImagePlugin
P = pathlib.Path(__file__).resolve().parents[2]
src = P / "roster/_work/bots-1221/next5/pr1/mods/cameo/bits/generals/usa_battleship_turret.png"
R = 23.43          # px: the rear gun's bone, 93.74 model units behind the ship's middle at 0.25 px a unit
im = Image.open(src)
im.load()
fw, fh = (int(v) for v in im.text["FrameSize"].split(","))
cols = im.width // fw
a = np.asarray(im)
out = np.zeros_like(a)
for f in range(32):
    g = (f + 16) % 32
    t = a[(g // cols) * fh:(g // cols + 1) * fh, (g % cols) * fw:(g % cols + 1) * fw]
    dx = round(R * math.sin(2 * math.pi * f / 32))
    dy = round(R * 0.6428 * math.cos(2 * math.pi * f / 32))
    ys, xs = np.nonzero(t)
    assert (ys + dy).min() >= 0 and (ys + dy).max() < fh and (xs + dx).min() >= 0 and (xs + dx).max() < fw, f
    n = out[(f // cols) * fh:(f // cols + 1) * fh, (f % cols) * fw:(f % cols + 1) * fw]
    n[ys + dy, xs + dx] = t[ys, xs]
r = Image.fromarray(out, "P")
r.putpalette(im.getpalette())
meta = PngImagePlugin.PngInfo()
for k, v in im.text.items():
    meta.add_text(k, v)
dst = P / "roster/_work/art-1221/looks13/generals_battleship_turret_1224.png"
r.save(dst, pnginfo=meta, transparency=im.info.get("transparency", 0))
for f in (0, 4, 8, 12, 16, 20, 24, 28):
    n = out[(f // cols) * fh:(f // cols + 1) * fh, (f % cols) * fw:(f % cols + 1) * fw]
    ys, xs = np.nonzero(n)
    u = (-math.sin(2 * math.pi * f / 32), -math.cos(2 * math.pi * f / 32) * 0.6428)
    proj = (xs - fw / 2) * u[0] + (ys - fh / 2) * u[1]
    k = proj.argmax()
    print("f%2d centre(%+5.1f,%+5.1f) farthest ahead %4.1f px" % (f, (xs.min() + xs.max()) / 2 - fw / 2, (ys.min() + ys.max()) / 2 - fh / 2, proj[k] / math.hypot(*u)))
print("written", dst.name)
