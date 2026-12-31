"""Each soldier's color gain with every mesh counted by its area. The December 22nd step (soldier-colour-funcs-1222.py) gave each mesh the same weight
whatever its size, so a small gray extra (Colonel Burton's Z_InfXtras, area 9 against the body's 251) counted as half the soldier. Same sampling, same
house-color rule; only the weighting differs. Writes art-1221/soldier-p8/gains.tsv. py -I -B tools/scratch/soldier-gain-1225.py"""
import json, pathlib, re, runpy, sys
import numpy as np
from PIL import Image
sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
C = runpy.run_path(str(P / "tools/scratch/soldier-colour-funcs-1222.py"), run_name="colour")
U = P / "roster/sprites-unified-2026-11-24"


def weighted(model):
    rng = np.random.default_rng(3)
    parts = []
    for m in C["mesh_uv"](model):
        if m["uv"] is None or m["tri"] is None or not m["tex"] or "muzz" in m["tex"][0].lower():
            continue
        f = next((x for x in model.parent.iterdir() if x.stem.lower() == pathlib.Path(m["tex"][0]).stem.lower()), None)
        if f is None:
            continue
        tex = np.asarray(Image.open(f).convert("RGBA"))
        h, w = tex.shape[:2]
        v, tri, uv = m["v"], m["tri"], m["uv"]
        a, b, c = v[tri[:, 0]], v[tri[:, 1]], v[tri[:, 2]]
        area = np.linalg.norm(np.cross(b - a, c - a), axis=1) / 2
        k = rng.choice(len(tri), 4000, p=area / area.sum())
        r1, r2 = np.sqrt(rng.random(len(k))), rng.random(len(k))
        t = (1 - r1)[:, None] * uv[tri[k, 0]] + (r1 * (1 - r2))[:, None] * uv[tri[k, 1]] + (r1 * r2)[:, None] * uv[tri[k, 2]]
        x = np.mod((t[:, 0] % 1.0) * w, w).astype(int)
        y = np.mod((1 - t[:, 1] % 1.0) * h, h).astype(int)
        s = tex[y, x]
        if f.stem.lower().startswith("zhca"):
            s = s[s[:, 3] > 200]
        if len(s):
            parts.append((s[:, :3].astype(float).mean(0), float(area.sum()), f.stem))
    total = sum(a for _m, a, _n in parts)
    return sum(m * a for m, a, _n in parts) / total, [(n, a / total) for _m, a, n in parts]


log = (ART / "palette/soldiers/stage.log").read_text(encoding="utf-8", errors="replace")
old = {m.group(1): np.array(json.loads(m.group(2))) for m in re.finditer(r"^(\w+) gain (\[[^\]]+\]) \d+ sheets", log, re.M)}
rows = ["soldier\tgain used (equal mesh weight)\tgain by area\tlargest channel change\tmeshes (share of area)"]
for unit in sorted(old):
    meta = json.loads((U / unit / "render/render-meta.json").read_text(encoding="utf-8"))
    mdl = next(P.glob("roster/sprites*/_models/%s/%s" % (meta["model"][:-4], meta["model"])))
    mean, parts = weighted(mdl)
    # the same render mean the stage used: its gain was texture mean / render mean
    eq = C["texture_colour"].__globals__
    eq["rng"] = np.random.default_rng(3)
    render = C["texture_colour"](mdl).mean(0) / old[unit]
    new = mean / render
    rows.append("%s\t%s\t%s\t%.0f%%\t%s" % (unit, " ".join("%.2f" % v for v in old[unit]), " ".join("%.2f" % v for v in new), 100 * np.abs(new / old[unit] - 1).max(),
                                            " ".join("%s %.0f%%" % (n, 100 * s) for n, s in parts)))
(ART / "soldier-p8/gains.tsv").write_text("\n".join(rows) + "\n", encoding="utf-8", newline="\n")
print("\n".join(rows))
