#!/usr/bin/env python3
"""install-keep-scale.py - install re-rendered sheets of buildings whose installed node draws at a rescaled Scale, keeping the drawn size.

WHY. Many installed building nodes carry Scale != 1 (the 2026-11-14 physical-scale and building passes multiplied Scale and divided Offset,
installer rescale_node). A fresh render of the same building finishes at Scale 1, so `install-generals-sprites.py --bulk ... --replace` alone would
draw it smaller. This tool, per image in a stage folder:
  1. reads the installed idle Scale and the fresh idle Scale; factor = installed Scale * (installed opaque height / fresh opaque height) / fresh Scale (any render resolution; formerly it compared the
     installed and fresh idle sheet sizes and refuses when they differ by more than 3 percent, which would mean another resolution);
  2. copies the stage to tools/scratch/keep-scale-stage and rewrites every <image>.sequence.yaml there with the installer's own rescale_node
     (Scale times factor, Offset divided by it, so the on-screen anchor stays);
  3. saves a before-state (the faction's managed sequences_rendered.yaml and the image's sheets) under roster/_install-before/<tag>;
  4. runs install-generals-sprites.py --bulk <rewritten stage> --replace --suffix "" (with --check or --apply). Sequences not in the stage carry forward.
Stage only the sequences you mean to replace: <stage>/<image>/<image>.png + .sequence.yaml + .finish.json (+ mask/) and <stage>/<image>/<state>/...
--bulk ignores --image, so the stage must hold only the images to install.

    py tools/install-keep-scale.py --stage DIR --tag 2026-11-17-strategycenter-lid --check | --apply"""
from __future__ import annotations

import argparse
import json
import importlib.util
import pathlib
import re
import shutil
import subprocess
import sys

from PIL import Image

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
MOD = pathlib.Path((__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>") + '/mods/cameo'))
BITS = MOD / "bits" / "generals"
WORK = HERE / "scratch" / "keep-scale-stage"
FACTION = {"usa": "USA", "china": "China", "gla": "GLA"}


def load_installer():
    spec = importlib.util.spec_from_file_location("ins", HERE / "install-generals-sprites.py")
    m = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(m)
    return m


def installed_idle(image, faction):
    text = (MOD / "ContentPacks" / "Generals" / faction / "yaml" / "sequences_rendered.yaml").read_text(encoding="utf-8")
    m = re.search(r"^" + re.escape(image) + r":\n((?:\t.*\n|\n)*)", text, re.M)
    idle = re.search(r"^\tidle:\n((?:\t\t.*\n)*)", m.group(1), re.M) if m else None
    if not idle:
        raise SystemExit(f"{image}: no installed idle in {faction} sequences_rendered.yaml")
    f = dict(re.findall(r"^\t\t(\w+): (.*)$", idle.group(1), re.M))
    return f["Filename"], float(f.get("Scale", "1"))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--stage", required=True)
    ap.add_argument("--tag", required=True)
    ap.add_argument("--shrink", help="JSON file {image: ratio}: an extra factor on top of the keep-size one, for a deliberate size change")
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    args = ap.parse_args()
    ins = load_installer()
    shrink = json.loads(pathlib.Path(args.shrink).read_text(encoding="utf-8")) if args.shrink else {}
    stage = pathlib.Path(args.stage).resolve()
    if WORK.exists():
        shutil.rmtree(WORK)
    shutil.copytree(stage, WORK)
    images = [p.name for p in WORK.iterdir() if p.is_dir() and not p.name.startswith("_")]
    factions = set()
    for image in images:
        faction = FACTION.get(image.split("_")[0]) or {"usarah66": "USA", "susapathfinder": "USA", "yrslav": "GLA"}[image]   # images with no faction prefix
        factions.add(faction)
        fname, inst_scale = installed_idle(image, faction)
        fresh_yaml = WORK / image / f"{image}.sequence.yaml"
        fresh_scale = float(re.search(r"Scale: ([\d.]+)", fresh_yaml.read_text(encoding="utf-8")).group(1))
        # DRAWN SIZE KEPT AT ANY RESOLUTION (2026-11-17, unit resolution sweep): the opaque content height over the whole sheet (all
        # facings and frames in one row) of the installed and the fresh sheet gives k = installed px per fresh px; the new Scale is
        # inst_scale * k, so a sheet rendered 2.8x larger draws at about Scale 1 at the same size on screen (and a same-resolution
        # re-render keeps the installed Scale, as before).
        ia = Image.open(BITS / fname).convert("RGBA").getchannel("A").point(lambda a: 255 if a > 32 else 0).getbbox()
        fa = Image.open(WORK / image / f"{image}.png").convert("RGBA").getchannel("A").point(lambda a: 255 if a > 32 else 0).getbbox()
        k = (ia[3] - ia[1]) / (fa[3] - fa[1])
        factor = inst_scale * k / fresh_scale * float(shrink.get(image, 1.0))
        n = 0
        for y in WORK.joinpath(image).rglob(f"{image}.sequence.yaml"):
            y.write_text(ins.rescale_node(y.read_text(encoding="utf-8"), factor), encoding="utf-8")
            n += 1
        print(f"{image}: installed Scale {inst_scale}, fresh {fresh_scale}, factor {factor:.4f} applied to {n} sequence file(s)")
    if args.apply:
        before = ROOT / "roster" / "_install-before" / args.tag
        before.mkdir(parents=True, exist_ok=True)
        for faction in factions:
            shutil.copyfile(MOD / "ContentPacks" / "Generals" / faction / "yaml" / "sequences_rendered.yaml", before / f"{faction}-sequences_rendered.yaml")
        for image in images:
            for p in BITS.glob(f"{image}*.png"):
                shutil.copyfile(p, before / p.name)
        print(f"before-state: {before}")
    cmd = [sys.executable, str(HERE / "install-generals-sprites.py"), "--bulk", str(WORK), "--replace", "--suffix", "",
           "--apply" if args.apply else "--check"]
    r = subprocess.run(cmd, capture_output=True, text=True, creationflags=0x08000000, timeout=900)
    sys.stdout.write(r.stdout[-3000:])
    sys.stderr.write(r.stderr[-2000:])
    return r.returncode


if __name__ == "__main__":
    raise SystemExit(main())
