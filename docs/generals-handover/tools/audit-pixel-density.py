#!/usr/bin/env python3
"""audit-pixel-density.py - READ-ONLY. Screen pixels per source pixel for every sprite image, Generals pack and upstream franchises.

The engine draws a sheet pixel at `Scale` screen px (SpriteRenderer.DrawSprite), so an image's density is the Scale of the sequence the body draws
(idle, else stand, else the first), Defaults included. Grouped by the content pack (or rules file family) the sequence file belongs to.

    py tools/audit-pixel-density.py --check"""
import collections, pathlib, statistics, sys
ARCH = pathlib.Path(__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>"))
sys.path.insert(0, str(ARCH / "tools" / "audit"))
import miniyaml  # noqa: E402
OUT = pathlib.Path(__file__).resolve().parent.parent / "roster" / "data" / "pixel-density-2026-11-17.txt"


def group_of(path):
    s = pathlib.Path(path).as_posix()
    if "ContentPacks/" in s:
        parts = s.split("ContentPacks/")[1].split("/")
        return parts[0] + ("/" + parts[1] if parts[0] in ("RedAlert2Mod", "Generals") and len(parts) > 2 else "")
    return "core:" + pathlib.Path(s).stem


def main():
    rs = miniyaml.Ruleset(str(ARCH))
    rows = collections.defaultdict(list)
    gen = []
    for p in rs.manifest.sequences:
        g = group_of(p)
        for top in miniyaml.load(p):
            if top.key.startswith(("^", "-")):
                continue
            node = rs._resolve_generic(top.key, rs.sequence_image, (), "s:")
            if not node:
                continue
            d = node.child("Defaults")
            seq = node.child("idle") or node.child("stand") or next((c for c in node.children if c.key not in ("Defaults",) and not c.key.startswith("Inherits")), None)
            if seq is None:
                continue
            fn = seq.get("Filename") or (d.get("Filename") if d else None) or ""
            if fn.endswith((".tem", ".des", ".sno", ".int", ".tmp")) or "invisible" in fn:
                continue
            sc = seq.get("Scale") or (d.get("Scale") if d else None) or "1"
            try:
                sc = float(sc)
            except ValueError:
                continue
            rows[g].append(sc)
            if g.startswith("Generals"):
                gen.append((top.key, fn, sc))
    lines = ["Pixel density: screen px per source px (the Scale of the body sequence), 2026-11-17 (tools/audit-pixel-density.py). Read-only.", "",
             f"{'group':38} {'images':>6} {'median':>7} {'q1':>6} {'q3':>6} {'>1.5':>6} {'>2':>5}"]
    for g, v in sorted(rows.items(), key=lambda x: (-len(x[1]), x[0])):
        if len(v) < 3:
            continue
        q = statistics.quantiles(v, n=4) if len(v) > 3 else [min(v), statistics.median(v), max(v)]
        lines.append(f"{g:38} {len(v):6} {statistics.median(v):7.3f} {q[0]:6.3f} {q[2]:6.3f} {sum(1 for x in v if x > 1.5):6} {sum(1 for x in v if x > 2):5}")
    lines += ["", "GENERALS IMAGES (image, body sheet, Scale), highest first"]
    lines += [f"   {s:6.3f}  {k:40} {f}" for k, f, s in sorted(gen, key=lambda x: -x[2])]
    OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("\n".join(lines[:40]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
