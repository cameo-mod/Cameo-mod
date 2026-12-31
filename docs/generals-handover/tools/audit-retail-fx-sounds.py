#!/usr/bin/env python3
"""audit-retail-fx-sounds.py - READ-ONLY. Explosion, impact and destruction sounds: retail against Cameo.

Retail chain: Weapon.ini `FireFX` / `ProjectileDetonationFX` / `DetonationFX` -> FXList.ini `FXList X` > `Sound` > `Name = <audio event>`
-> Voice.ini / SoundEffects.ini `AudioEvent` > `Sounds = <clips>` -> the clip in an audio .big.
Objects: `DeathFX = X` and `FX = INITIAL|MIDPOINT|FINAL X` (the destruction effects) follow the same chain.
Cameo: a weapon plays `ImpactSounds:` on its warheads (usually inherited from a `^Warhead_*` template that carries another
game's clip); an actor plays a death explosion through `FireWarheadsOnDeath` (a weapon) and the husk it spawns.

Counts only; no claim without the archive and the count. Weapons are paired actor by actor, the k-th Cameo armament with the k-th
retail weapon slot, the same pairing tools/wire-weapon-fire-sounds.py uses."""
from __future__ import annotations

import importlib.util
import json
import pathlib
import re
import sys
from collections import Counter, defaultdict

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
OUT = ROOT / "roster" / "data" / "audio-fx-audit-2026-11-15.txt"


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


aud = load("aud", "audit-retail-audio.py")


def parse_fxlists(text):
    """{FXList name: [audio event names]}"""
    out, cur, in_sound = {}, None, False
    for raw in text.splitlines():
        line = aud.strip(raw).strip()
        m = re.match(r"FXList\s+(\S+)", line)
        if m and not raw.startswith((" ", "\t")):
            cur = out.setdefault(m.group(1), [])
            continue
        if cur is None:
            continue
        if line == "Sound":
            in_sound = True
        elif in_sound and line.startswith("Name"):
            cur.append(line.split("=", 1)[1].strip())
        elif line == "End" and in_sound:
            in_sound = False
        elif line == "End" and not raw.startswith((" ", "\t")):
            cur = None
    return out


def parse_weapon_fx(text):
    """{weapon: {key: fxlist}} for FireFX, ProjectileDetonationFX, DetonationFX."""
    out, cur = {}, None
    for raw in text.splitlines():
        line = aud.strip(raw)
        m = re.match(r"Weapon\s+(\S+)\s*$", line)
        if m and not raw.startswith((" ", "\t")):
            cur = out.setdefault(m.group(1), {})
            continue
        if cur is None:
            continue
        m2 = re.match(r"\s*(FireFX|ProjectileDetonationFX|DetonationFX)\s*=\s*(\S+)", line)
        if m2:
            cur[m2.group(1)] = m2.group(2)
        if not raw.startswith((" ", "\t")) and line.strip() == "End":
            cur = None
    return out


def parse_object_fx(text):
    """{object: [fxlist names of DeathFX and FX = <stage> X]}"""
    out, cur = {}, None
    for raw in text.splitlines():
        line = aud.strip(raw)
        m = re.match(r"(Object|ObjectReskin)\s+(\S+)", line)
        if m and not raw.startswith((" ", "\t")):
            cur = out.setdefault(m.group(2), [])
            continue
        if cur is None:
            continue
        s = line.strip()
        m2 = re.match(r"DeathFX\s*=\s*(\S+)", s) or re.match(r"FX\s*=\s*(?:INITIAL|MIDPOINT|FINAL)\s+(\S+)", s)
        if m2:
            cur.append(m2.group(1))
        if not raw.startswith((" ", "\t")) and s == "End":
            cur = None
    return out


def cameo_impacts():
    """{weapon name: [ImpactSounds clips]} with Inherits resolved, over weapons/generals.yaml and the pack weapon files."""
    defs = {}
    files = [aud.MOD / "weapons" / "generals.yaml"] + list((aud.MOD / "ContentPacks" / "Generals").glob("*/yaml/weapons*.yaml"))
    for p in files:
        if not p.is_file():
            continue
        for name, lines in aud.parse_yaml_blocks(p).items():
            snd, par = [], []
            for raw in lines:
                s = raw.strip()
                if raw.startswith("\tInherits") and ":" in s:
                    par.append(s.split(":", 1)[1].strip())
                if s.startswith("ImpactSounds:"):
                    snd += [c.strip().rsplit(".", 1)[0].lower() for c in s.split(":", 1)[1].split("#")[0].split(",") if c.strip()]
            a, b = defs.get(name, ([], []))
            defs[name] = (snd or a, par or b)
    # templates live in other game files too: read every weapons file for names only used as parents
    for p in (aud.MOD / "weapons").glob("*.yaml"):
        if p.name == "generals.yaml":
            continue
        for name, lines in aud.parse_yaml_blocks(p).items():
            if name in defs:
                continue
            snd, par = [], []
            for raw in lines:
                s = raw.strip()
                if raw.startswith("\tInherits") and ":" in s:
                    par.append(s.split(":", 1)[1].strip())
                if s.startswith("ImpactSounds:"):
                    snd += [c.strip().rsplit(".", 1)[0].lower() for c in s.split(":", 1)[1].split("#")[0].split(",") if c.strip()]
            defs[name] = (snd, par)

    def res(n, d=0):
        snd, par = defs.get(n, ([], []))
        if snd or d > 8:
            return snd
        for q in par:
            r = res(q, d + 1)
            if r:
                return r
        return []
    return {n: res(n) for n in defs}


def main() -> int:
    codes, counts = aud.scan_bigs()
    events, objects, rweapons, _files = aud.retail()
    fxl, wfx, ofx = {}, {}, {}
    for game in ("Generals", "ZeroHour"):
        ini = aud.EXTRACT / game / "Data" / "INI"
        if (ini / "FXList.ini").is_file():
            fxl.update(parse_fxlists((ini / "FXList.ini").read_text(encoding="latin-1")))
        if (ini / "Weapon.ini").is_file():
            wfx.update(parse_weapon_fx((ini / "Weapon.ini").read_text(encoding="latin-1")))
        od = ini / "Object"
        if od.is_dir():
            ofx.update(parse_object_fx(aud.read_all(od, "*.ini")))
    sets, voice_of, cweapons, aud_files, cameo_actors, weapons_of = aud.cameo()
    impacts = cameo_impacts()
    retail_all = set(codes)

    def fx_codes(fx):
        out = []
        for e in fxl.get(fx, []):
            out += events.get(e, [])
        return out

    L = ["explosion, impact and destruction sounds against retail, 2026-11-15", ""]
    with_snd = {k: v for k, v in fxl.items() if any(events.get(e) for e in v)}
    L.append(f"== retail FXList.ini (Generals + Zero Hour): {len(fxl)} lists, {len(with_snd)} with at least one sound event that has clips; "
             f"archives searched: {', '.join(n for _t, n, e, _a in counts if e)}")
    wsnd = {}
    for w, d in wfx.items():
        c = []
        for key in ("ProjectileDetonationFX", "DetonationFX"):
            if key in d:
                c += fx_codes(d[key])
        if c:
            wsnd[w] = sorted(set(c))
    L.append(f"== retail weapons with a detonation or impact FX that carries sound: {len(wsnd)} of {len(wfx)}; "
             f"{sum(1 for v in wsnd.values() if all(c in retail_all for c in v))} have every clip in an archive")
    amap = json.loads((ROOT / "roster" / "actor-model-map.json").read_text(encoding="utf-8"))["actors"]
    by = defaultdict(lambda: Counter())
    rows = []
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors:
            continue
        cat = a.get("category") or "?"
        rw = objects[obj]["weapons"]
        cw = weapons_of(a["actor"])
        by[cat]["actors"] += 1
        k = 0
        paired = []
        for wn in cw:
            if "Garrison" in wn:
                continue
            rwn = rw[k] if k < len(rw) else None
            k += 1
            if rwn and rwn in wsnd:
                cam = impacts.get(wn, [])
                foreign = not cam or not any(c in retail_all for c in cam)
                paired.append((wn, rwn, len(wsnd[rwn]), cam, foreign))
        if paired:
            by[cat]["actors with a paired weapon that has a retail impact sound"] += 1
            if any(p[4] for p in paired):
                by[cat]["... whose Cameo impact sound is not a retail clip"] += 1
                rows.append((cat, a["actor"], paired))
        dfx = ofx.get(obj, [])
        dsnd = sorted({c for fx in dfx for c in fx_codes(fx)})
        if dsnd:
            by[cat]["retail destruction FX with sound"] += 1
            traits = aud.CAMEO_TRAITS.get(a["actor"], set())
            has = bool(traits & {"FireWarheadsOnDeath", "Explodes"}) or any(
                (aud.CAMEO_TRAITS.get(q, set()) & {"FireWarheadsOnDeath", "Explodes"}) for q in aud.CAMEO_INH.get(a["actor"], []))
            by[cat]["... Cameo actor has a death explosion trait"] += int(has)
    L.append("")
    L.append("== per class (actors paired with a retail object)")
    for cat in sorted(by):
        c = by[cat]
        L.append(f"-- {cat}: " + "; ".join(f"{k} {v}" for k, v in c.items()))
    L.append("")
    L.append("== actors whose paired weapon has a retail impact sound but Cameo plays a non-retail clip (first 80)")
    for cat, actor, paired in rows[:80]:
        wn, rwn, n, cam, _f = paired[0]
        L.append(f"   {cat:9} {actor:34} cameo {wn[:28]:28} -> retail {rwn[:34]:34} {n} clips; Cameo plays {', '.join(cam[:2]) or 'nothing'}")
    L.append(f"   ({len(rows)} actors in total)")
    OUT.write_text("\n".join(L) + "\n", encoding="utf-8")
    print(f"wrote {OUT}")
    for cat in sorted(by):
        print(cat, dict(by[cat]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
