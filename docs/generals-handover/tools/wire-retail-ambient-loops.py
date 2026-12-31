#!/usr/bin/env python3
"""wire-retail-ambient-loops.py - the retail flight and ship loops, wired with the engine's own AmbientSound.

Retail: an object's `SoundAmbient = <event>` (FactionUnit.ini: 56 unit objects, aircraft and naval; none on a building) names an AudioEvent whose
`Sounds` are the loop clips and whose `Volume` is a percent (StealthFighterAmbientLoop: vstelo2a to vstelo2e, Volume 60, Control loop all random).
Cameo: engine/OpenRA.Mods.Common/Traits/Sound/AmbientSound.cs loops when `Interval` is empty or [0] (its default), moves with the actor, mutes under
fog unless AudibleThroughFog, and stops when RequiresCondition turns off.

For each paired Cameo actor of category aircraft or naval whose retail object has a SoundAmbient event with clips in an archive, the tool
writes one node in the faction pack's `ambient_retail.yaml` (registered under `Rules:` in content.yaml, so it merges into the actor):

    AmbientSound@retailloop:
        SoundFiles: <the loop clips as .wav>
        Volume: <retail Volume / 100>
        RequiresCondition: airborne          (aircraft only; a ship plays while it exists)

Clips not in bits/generals are extracted from the audio archives as <clip>.wav.

    py tools/wire-retail-ambient-loops.py --check | --apply | --verify"""
from __future__ import annotations

import argparse
import collections
import importlib.util
import json
import pathlib
import re
import shutil
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


aud = load("aud", "audit-retail-audio.py")
wfs = load("wfs", "wire-weapon-fire-sounds.py")
GEN = aud.MOD / "ContentPacks" / "Generals"
FILE = "ambient_retail.yaml"
KEY = "AmbientSound@retailloop"
MANIFEST = ROOT / "roster" / "data" / "audio-extracted-2026-11-15-ambient.txt"


def volumes():
    out = {}
    for game in ("Generals", "ZeroHour"):
        t = (aud.EXTRACT / game / "Data" / "INI" / "SoundEffects.ini").read_text(encoding="latin-1")
        for m in re.finditer(r"(?ms)^AudioEvent (\S+)\s*\n(.*?)^End", t):
            v = re.search(r"^\s*Volume\s*=\s*(\d+)", m.group(2), re.M)
            if v:
                out[m.group(1)] = int(v.group(1))
    return out


def faction_of(actor):
    return "USA" if actor.startswith(("usa", "susa")) else "China" if actor.startswith(("china", "sch")) else "GLA"


def plan():
    events, objects, _w, _f = aud.retail()
    codes, _c = aud.scan_bigs()
    vol = volumes()
    _s, _v, _cw, _aud, cameo_actors, _wo = aud.cameo()
    amap = json.loads((ROOT / "roster" / "actor-model-map.json").read_text(encoding="utf-8"))["actors"]
    out = []
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors or a.get("category") not in ("aircraft", "naval"):
            continue
        ev = objects[obj]["sounds"].get("SoundAmbient")
        clips = events.get(ev, []) if ev else []
        if not clips or not all(c in codes for c in clips):
            continue
        out.append({"actor": a["actor"], "category": a["category"], "event": ev, "clips": clips,
                    "volume": round(vol.get(ev, 100) / 100, 2), "faction": faction_of(a["actor"])})
    return out


def text_for(todo, fac, files):
    lines = ["# Retail flight and ship loops: the engine's AmbientSound loops when no Interval is set.",
             "# One node per actor under its own key so it does not collide with the AmbientSound nodes the Generals templates already carry."]
    for t in sorted((t for t in todo if t["faction"] == fac), key=lambda t: t["actor"]):
        names = [files[c] for c in t["clips"] if c in files]
        if not names:
            continue
        lines += [f"{t['actor']}:", f"\t{KEY}:", f"\t\tSoundFiles: {', '.join(names)}", f"\t\tVolume: {t['volume']}"]
        if t["category"] == "aircraft":
            lines.append("\t\tRequiresCondition: airborne")
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    todo = plan()
    have = wfs.existing_files()
    idx = wfs.archive_index()
    need, missing = collections.OrderedDict(), set()
    for t in todo:
        for c in t["clips"]:
            if c in have:
                continue
            (need.setdefault(c, []).append(t["actor"]) if c in idx else missing.add(c))
    facs = sorted({t["faction"] for t in todo})
    print(f"{len(todo)} actors ({', '.join(f'{f} {sum(1 for t in todo if t['faction'] == f)}' for f in facs)}); "
          f"{len({c for t in todo for c in t['clips']})} distinct clips, {len(need)} to extract, {len(missing)} in no archive")
    by_event = collections.Counter(t["event"] for t in todo)
    for ev, n in by_event.most_common():
        t = next(x for x in todo if x["event"] == ev)
        print(f"  {ev:34} {n:2} actors, {len(t['clips'])} clips, volume {t['volume']}")
    files = {**{p.stem.lower(): p.name for p in wfs.DEST.glob('*.wav')}}
    ok = True
    for fac in facs:
        vp = GEN / fac / "yaml" / FILE
        want = text_for(todo, fac, files if not need else {**files, **{c: c + ".wav" for c in need}})
        ok &= vp.is_file() and vp.read_text(encoding="utf-8") == want
    cps = {fac: (GEN / fac / "content.yaml").read_text(encoding="utf-8") for fac in facs}
    ok &= all(FILE in cp for cp in cps.values())
    print("in place" if ok and not need else "to do")
    if args.verify:
        return 0 if ok and not need else 1
    if args.check:
        return 0
    if need:
        wfs.SCRATCH.mkdir(parents=True, exist_ok=True)
        by = collections.defaultdict(list)
        for c in need:
            by[idx[c][0]].append(c)
        for arc, cl in by.items():
            subprocess.run([shutil.which("node"), str(HERE / "extract-big.mjs"), str(arc), "--out", str(wfs.SCRATCH), "--filter",
                            r"[\\/](" + "|".join(re.escape(c) for c in cl) + r")\.wav$"], check=True, capture_output=True,
                           creationflags=0x08000000, timeout=900)
        for p in wfs.SCRATCH.rglob("*.wav"):
            if p.stem.lower() in need:
                shutil.copyfile(p, wfs.DEST / (p.stem.lower() + ".wav"))
        shutil.rmtree(wfs.SCRATCH, ignore_errors=True)
    files = {p.stem.lower(): p.name for p in wfs.DEST.glob("*.wav")}
    # a clip that exists only as .aud keeps its .aud name
    for p in wfs.DEST.glob("*.aud"):
        files.setdefault(p.stem.lower(), p.name)
    for fac in facs:
        (GEN / fac / "yaml" / FILE).write_text(text_for(todo, fac, files), encoding="utf-8", newline="")
        cp = GEN / fac / "content.yaml"
        craw = cp.read_text(encoding="utf-8")
        line = f"\tContentPacks|Generals/{fac}/yaml/{FILE}"
        if FILE not in craw:
            nl = "\r\n" if "\r\n" in craw else "\n"
            if re.search(r"(?m)^Rules:", craw):
                craw = re.sub(r"(?m)^(Rules:\r?\n(?:\t[^\r\n]*\r?\n)*)", lambda m: m.group(1) + line + nl, craw, count=1)
            else:
                craw = craw.rstrip("\r\n") + nl + nl + "Rules:" + nl + line + nl
            cp.write_bytes(craw.encode("utf-8"))
    lines = ["Ambient loops wired, 2026-11-15", "",
             f"{len(todo)} actors; {len(need)} clips extracted; not in any archive: {', '.join(sorted(missing)) or 'none'}", ""]
    lines += [f"{c}.wav  {idx[c][0].name}" for c in need]
    lines += ["", "WIRED (actor, event, clips, volume)"] + [f"{t['actor']:34} {t['event']:30} {', '.join(t['clips'])}  {t['volume']}" for t in todo]
    MANIFEST.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("applied; manifest", MANIFEST.relative_to(ROOT))
    return 0


if __name__ == "__main__":
    sys.exit(main())
