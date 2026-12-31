#!/usr/bin/env python3
"""wire-retail-impact-sounds.py - retail impact sounds for Generals weapons that play another game's clip.

Audit: 117 retail weapons carry a detonation or impact sound through Weapon.ini `ProjectileDetonationFX` / `DetonationFX` > FXList.ini > an audio
event > clips; of the Cameo actors whose paired weapon has one, all but a few play a clip from another game (the `^Warhead_*` templates carry
`ImpactSounds: kaboom25.aud` and the like).

WHAT IT DOES. For each Cameo weapon paired with a retail weapon (the k-th non-garrison armament of an actor with the k-th
retail weapon slot, the pairing tools/wire-weapon-fire-sounds.py uses) whose retail impact clips are all in an archive and
whose resolved warheads play no retail clip, it writes an override block in the faction's `weapons_retail_impact.yaml`
(registered under `Weapons:` in the pack's content.yaml): every warhead that has `ImpactSounds` gets the retail clips. The
template warheads are exclusive by target type (ground, water, air), so a hit still plays one sound. Clips not in
bits/generals are extracted from the audio archives as <clip>.wav."""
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


fxa = load("fxa", "audit-retail-fx-sounds.py")
wfs = load("wfs", "wire-weapon-fire-sounds.py")
aud = fxa.aud
FILE = "weapons_retail_impact.yaml"
MANIFEST = ROOT / "roster" / "data" / "audio-extracted-2026-11-15-impact.txt"
GEN = aud.MOD / "ContentPacks" / "Generals"
FAC = {"usa": "USA", "china": "China", "gla": "GLA"}


def faction_of(weapon, actor):
    for pat, fac in ((r"^S?USA|^SUSA", "USA"), (r"^S?CH", "China"), (r"^S?GL", "GLA")):
        if re.match(pat, weapon):
            return fac
    return FAC.get(actor.split("_")[0], "USA")


def weapon_blocks():
    """{name: (lines, parents)} over every weapons file, later files win like the engine's merge."""
    out = {}
    files = [aud.MOD / "weapons" / "generals.yaml"] + list(GEN.glob("*/yaml/weapons*.yaml")) + \
            [p for p in (aud.MOD / "weapons").glob("*.yaml") if p.name != "generals.yaml"]
    for p in files:
        if not p.is_file() or p.name == FILE:
            continue
        for name, lines in aud.parse_yaml_blocks(p).items():
            par = [l.strip().split(":", 1)[1].strip() for l in lines if l.startswith("\tInherits") and ":" in l]
            if name not in out:
                out[name] = (lines, par)
    return out


def impact_warheads(name, blocks, depth=0):
    """[(warhead key, [clips])] the weapon resolves to, nearest definition first; one entry per key."""
    seen, out = set(), []

    def walk(n, d):
        if n not in blocks or d > 8:
            return
        lines, par = blocks[n]
        cur = None
        for raw in lines:
            if raw.startswith("\tWarhead") and ":" in raw:
                cur = raw.strip().split(":", 1)[0]
            elif raw.startswith("\t") and not raw.startswith("\t\t"):
                cur = None
            elif cur and raw.strip().startswith("ImpactSounds:") and cur not in seen:
                seen.add(cur)
                out.append((cur, [c.strip().rsplit(".", 1)[0].lower() for c in raw.split(":", 1)[1].split("#")[0].split(",") if c.strip()]))
        for q in par:
            walk(q, d + 1)
    walk(name, 0)
    return out


class Baseline:
    """Hide this tool's own override files and content.yaml lines while the merged rules are read, then put them back."""

    def __enter__(self):
        self.saved = {}
        for fac in FAC.values():
            f = GEN / fac / "yaml" / FILE
            c = GEN / fac / "content.yaml"
            self.saved[fac] = (f.read_bytes() if f.is_file() else None, c.read_bytes())
            if f.is_file():
                f.unlink()
            lines = c.read_bytes().decode("utf-8").splitlines(keepends=True)
            c.write_bytes("".join(l for l in lines if FILE not in l).encode("utf-8"))
        return self

    def __exit__(self, *exc):
        for fac, (fb, cb) in self.saved.items():
            f = GEN / fac / "yaml" / FILE
            if fb is not None:
                f.write_bytes(fb)
            (GEN / fac / "content.yaml").write_bytes(cb)
        return False


def plan():
    global rsx
    with Baseline():
        rsx = wfs.w.miniyaml.Ruleset(wfs.fid.ARCH)
    return plan_inner()


def plan_inner():
    events, objects, _rw, _f = aud.retail()
    fxl, wfx = {}, {}
    for game in ("Generals", "ZeroHour"):
        ini = aud.EXTRACT / game / "Data" / "INI"
        fxl.update(fxa.parse_fxlists((ini / "FXList.ini").read_text(encoding="latin-1")))
        wfx.update(fxa.parse_weapon_fx((ini / "Weapon.ini").read_text(encoding="latin-1")))
    codes, _c = aud.scan_bigs()
    wsnd = {}
    for w, d in wfx.items():
        c = []
        for key in ("ProjectileDetonationFX", "DetonationFX"):
            for e in fxl.get(d.get(key, ""), []):
                c += events.get(e, [])
        if c and all(x in codes for x in c):
            wsnd[w] = list(dict.fromkeys(c))
    _sets, _vo, _cw, _aud, cameo_actors, weapons_of = aud.cameo()
    blocks = weapon_blocks()
    amap = json.loads((ROOT / "roster" / "actor-model-map.json").read_text(encoding="utf-8"))["actors"]
    pairs = collections.defaultdict(set)
    first = {}
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors or a.get("confidence") not in ("EXACT", "STRONG"):
            continue
        rw = objects[obj]["weapons"]
        k = 0
        for wn in weapons_of(a["actor"]):
            if "Garrison" in wn:
                continue
            r = rw[k] if k < len(rw) else None
            k += 1
            if r and r in wsnd:
                pairs[wn].add(r)
                first.setdefault(wn, a["actor"])
    todo = []
    skipped = collections.Counter()
    for wn, rs in sorted(pairs.items()):
        if len(rs) != 1:
            skipped["paired with two retail weapons"] += 1
            continue
        if wn not in blocks or not wn[0].isupper() or wn.startswith("^"):
            skipped["not a plain Generals weapon"] += 1
            continue
        whs = impact_warheads(wn, blocks)
        # keep only warheads the MERGED rules (without this tool's own files) define with a type: an override of a key that
        # exists nowhere merges into a typeless node and the weapon fails to load (boot crash 2026-11-15, 8 such keys)
        node = rsx.resolve_weapon(wn)
        whs = [(k, c) for k, c in whs if node is not None and node.child(k) is not None and node.child(k).value]
        if not whs:
            skipped["no warhead plays an impact sound"] += 1
            continue
        if any(c in codes for _k, cl in whs for c in cl):
            skipped["already plays a retail clip"] += 1
            continue
        r = next(iter(rs))
        todo.append({"weapon": wn, "retail": r, "clips": wsnd[r], "warheads": [k for k, _c in whs],
                     "faction": faction_of(wn, first[wn])})
    return todo, skipped


def text_for(todo, fac, files):
    lines = ["# Retail impact sounds for Generals weapons that played another game's clip.",
             "# Every warhead with ImpactSounds gets the retail clips; the template warheads are exclusive by target type (ground, water, air)."]
    for t in todo:
        if t["faction"] != fac:
            continue
        names = [files[c.lower()] for c in t["clips"] if c.lower() in files]
        if not names:
            continue
        lines.append(f"{t['weapon']}:")
        for k in t["warheads"]:
            lines += [f"\t{k}:", f"\t\tImpactSounds: {', '.join(names)}"]
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    todo, skipped = plan()
    have = wfs.existing_files()
    idx = wfs.archive_index()
    need, missing = collections.OrderedDict(), set()
    for t in todo:
        for c in t["clips"]:
            if c.lower() in have:
                continue
            (need.setdefault(c.lower(), []).append(t["weapon"]) if c.lower() in idx else missing.add(c))
    # an already-wired file means nothing is left to do for those weapons
    facs = sorted({t["faction"] for t in todo})
    existing = {f: (GEN / f / "yaml" / FILE).read_text(encoding="utf-8") if (GEN / f / "yaml" / FILE).is_file() else "" for f in facs}
    print(f"{len(todo)} weapons to wire ({', '.join(f'{f} {sum(1 for t in todo if t['faction'] == f)}' for f in facs)}); "
          f"clips: {len({c for t in todo for c in t['clips']})} distinct, {len(need)} to extract, {len(missing)} in no archive; skipped {dict(skipped)}")
    for t in todo[:60]:
        print(f"  {t['faction']:5} {t['weapon']:34} <- {t['retail']:34} {len(t['clips'])} clips, warheads {','.join(t['warheads'])}")
    if args.verify or args.check:
        return 1 if (args.verify and todo) else 0
    if not todo:
        print("nothing to do")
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
    files = wfs.existing_files()
    for fac in facs:
        (GEN / fac / "yaml" / FILE).write_text(text_for(todo, fac, files), encoding="utf-8", newline="")
        cp = GEN / fac / "content.yaml"
        craw = cp.read_text(encoding="utf-8")
        line = f"\tContentPacks|Generals/{fac}/yaml/{FILE}"
        if line.strip() not in craw:
            nl = "\r\n" if "\r\n" in craw else "\n"
            if re.search(r"(?m)^Weapons:", craw):
                craw = re.sub(r"(?m)^(Weapons:\r?\n(?:\t[^\r\n]*\r?\n)*)", lambda m: m.group(1) + line + nl, craw, count=1)
            else:
                craw = craw.rstrip("\r\n") + nl + nl + "Weapons:" + nl + line + nl
            cp.write_bytes(craw.encode("utf-8"))
    lines = ["Impact sounds extracted and wired, 2026-11-15", "",
             f"{len(todo)} weapons wired; {len(need)} clips extracted into bits/generals; not in any archive: {', '.join(sorted(missing)) or 'none'}", "",
             "EXTRACTED (clip, archive, weapons)"]
    lines += [f"{c}.wav  {idx[c][0].name}  {', '.join(sorted(set(ws)))}" for c, ws in need.items()]
    lines += ["", "WIRED (Cameo weapon, retail weapon, clips)"] + [f"{t['weapon']:34} {t['retail']:34} {', '.join(t['clips'])}" for t in todo]
    MANIFEST.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("applied; manifest", MANIFEST.relative_to(ROOT))
    return 0


if __name__ == "__main__":
    sys.exit(main())
