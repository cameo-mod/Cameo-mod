"""audit-team-masks.py: the gate against player colour painted beside its trim.

    py -I -B tools/audit-team-masks.py [--tree <mod tree>] --check | --self-check

Two halves. (1) Nothing new can be made that way: finish-sprite-sheet.py refuses a house-colour mask whose camera record differs from its colour render's (--self-check proves the refusal).
(2) The pictures that were made that way cannot come back: their file hashes are in roster/data/team-mask-bad.tsv and --check fails when a sheet of the tree is one of them.
A test on red pixels alone would not do: 193 live sheets have honest red paint (stars, flags, the biohazard suits)."""
import argparse
import hashlib
import json
import pathlib
import runpy
import sys
import tempfile

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parent.parent
LIVE = __import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>")
BAD = P / "roster/data/team-mask-bad.tsv"


def self_check():
    fin = runpy.run_path(str(P / "tools/finish-sprite-sheet.py"), run_name="fin")
    meta = {"pivot": [0.0, 0.0, 0.0], "originPx": [50.0, 60.0], "pxPerWorld": 3.0}
    bad = 0
    with tempfile.TemporaryDirectory() as d:
        a, b = pathlib.Path(d, "render"), pathlib.Path(d, "mask")
        a.mkdir(), b.mkdir()
        (a / "render-meta.json").write_text(json.dumps(meta), encoding="utf-8")
        (b / "render-meta.json").write_text(json.dumps(meta), encoding="utf-8")
        bad += fin["mask_shift"](a, b) != 0
        (b / "render-meta.json").write_text(json.dumps(dict(meta, pivot=[2.0, 0.0, 0.0])), encoding="utf-8")
        bad += not fin["mask_shift"](a, b) > 2
    print("self-check: %d failure(s)" % bad)
    return 1 if bad else 0


def step_warnings(tree, limit=2.5):
    """A critical, damaged or dead picture whose player colour reads more than `limit` steps (of 16) lighter or darker than the same image's healthy one. Warnings only."""
    import numpy as np
    from PIL import Image
    cut = runpy.run_path(str(P / "tools/audit-cut-sheets.py"), run_name="cut")
    files, used = cut["drawn"](tree)
    images = {}
    for f, who in used.items():
        for w in who:
            image, seq = w.split(":", 1)
            images.setdefault(image, {})[seq.lower()] = f

    def step(f):
        a = np.asarray(Image.open(files[f]))
        t = a[(a >= 176) & (a <= 191)] if a.ndim == 2 else a[:0, 0]
        return float(t.mean()) - 176 if len(t) >= 30 else None

    seen, out = set(), []
    for image, seqs in sorted(images.items()):
        healthy = step(seqs["idle"]) if "idle" in seqs else None
        if healthy is None:
            continue
        for seq, f in sorted(seqs.items()):
            if f != seqs["idle"] and f not in seen and any(k in seq for k in ("critical", "damaged", "dead")):
                seen.add(f)
                s = step(f)
                if s is not None and abs(s - healthy) > limit:
                    out.append((f, s, healthy, image))
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--tree", default=LIVE)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--self-check", action="store_true")
    a = ap.parse_args()
    if a.self_check:
        return self_check()
    bad = {}
    for line in BAD.read_text(encoding="utf-8").splitlines():
        if line and not line.startswith("#"):
            h, name = line.split("\t")[:2]
            bad[h] = name
    found = [f.name for f in sorted((pathlib.Path(a.tree) / "mods/cameo/bits/generals").glob("*.png")) if hashlib.sha1(f.read_bytes()).hexdigest() in bad]
    for n in found:
        print("FAIL %s: this picture paints the player colour beside its trim (tools/fix-team-masks-1221.py and its neighbours replace it)" % n)
    warns = step_warnings(a.tree)
    for f, s, healthy, image in warns:
        print("warning %s: player colour at step %.1f, %s healthy is %.1f" % (f, s, image, healthy))
    print("check: %d misplaced picture(s) in the tree; %d warning(s) on brightness" % (len(found), len(warns)))
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main())
