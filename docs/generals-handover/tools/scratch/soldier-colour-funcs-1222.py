"""Each soldier's mean color and saturation: the retail texture where the mesh uses it (triangles by area, house-color weight left out), the Nov 24 raw render
(alpha over half, house mask left out) and today's sheet (player color left out). Read only."""
import colorsys, json, pathlib, struct, sys
sys.dont_write_bytecode = True
import numpy as np
from PIL import Image
P = pathlib.Path(__file__).resolve().parents[2]
U = P / "roster/sprites-unified-2026-11-24"
BITS = pathlib.Path((__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>") + '/mods/cameo/bits/generals'))
rng = np.random.default_rng(3)
NAMES = ["usa_ranger", "china_redguard", "gla_rebel", "usa_pathfinder", "china_blacklotus", "gla_jarmenkell"]

def chunks(d, s, e):
    i = s
    while i + 8 <= e:
        t, n = struct.unpack_from("<II", d, i); sub = bool(n & 0x80000000); n &= 0x7fffffff
        yield t, sub, i + 8, n
        i += 8 + n

def mesh_uv(path):
    d = path.read_bytes(); out = []
    def walk(s, e):
        for t, sub, b, n in chunks(d, s, e):
            if t == 0x00:
                m = {"v": None, "tri": None, "uv": None, "tex": []}
                def inner(s2, e2):
                    for t2, sub2, b2, n2 in chunks(d, s2, e2):
                        if t2 == 0x02: m["v"] = np.frombuffer(d, "<f4", n2 // 4, b2).reshape(-1, 3)
                        elif t2 == 0x20: m["tri"] = np.array([struct.unpack_from("<3I", d, b2 + 32 * k) for k in range(n2 // 32)])
                        elif t2 == 0x4A and m["uv"] is None: m["uv"] = np.frombuffer(d, "<f4", n2 // 4, b2).reshape(-1, 2)
                        elif t2 == 0x32: m["tex"].append(d[b2:b2 + n2].split(b"\0")[0].decode("latin1"))
                        elif sub2: inner(b2, b2 + n2)
                inner(b, b + n); out.append(m)
            elif sub: walk(b, b + n)
    walk(0, len(d)); return out

def texture_colour(model):
    px = []
    folder = model.parent
    for m in mesh_uv(model):
        if m["uv"] is None or m["tri"] is None or not m["tex"] or "muzz" in m["tex"][0].lower(): continue
        f = next((x for x in folder.iterdir() if x.stem.lower() == pathlib.Path(m["tex"][0]).stem.lower()), None)
        if f is None: continue
        tex = np.asarray(Image.open(f).convert("RGBA")); h, w = tex.shape[:2]
        v, tri, uv = m["v"], m["tri"], m["uv"]
        a, b, c = v[tri[:, 0]], v[tri[:, 1]], v[tri[:, 2]]
        area = np.linalg.norm(np.cross(b - a, c - a), axis=1) / 2
        k = rng.choice(len(tri), 4000, p=area / area.sum())
        r1, r2 = np.sqrt(rng.random(len(k))), rng.random(len(k))
        t = (1 - r1)[:, None] * uv[tri[k, 0]] + (r1 * (1 - r2))[:, None] * uv[tri[k, 1]] + (r1 * r2)[:, None] * uv[tri[k, 2]]
        x = np.mod((t[:, 0] % 1.0) * w, w).astype(int); y = np.mod((1 - t[:, 1] % 1.0) * h, h).astype(int)
        s = tex[y, x]
        if f.stem.lower().startswith("zhca"): s = s[s[:, 3] > 200]
        px.append(s[:, :3])
    return np.concatenate(px).astype(float)

