#!/usr/bin/env python3
"""Wire retail fire sounds to Generals weapons that have none (queue item 24, stage 1).

RETAIL. `Weapon.ini`: `FireSound = <event>`; `SoundEffects.ini`: `AudioEvent <event>` with `Sounds = clipA clipB ...`
(a `;` starts a comment). The clips are `Data/Audio/Sounds/<clip>.wav` inside the installed `.big` archives
(AudioZH, AudioEnglishZH, Audio, AudioEnglish).

CAMEO. A weapon's `Report:` lists clip files (`irebweaa.wav, irebweab.wav`) from `bits/`. 339 of 443 Generals weapons have none.

WHICH WEAPONS. Stage 1 (this tool, scope `--scope voiced`): the weapon is a non-garrison armament of a unit-like actor that has
`Voiced: VoiceSet` (the 331 voiced units), the actor is paired EXACT or STRONG with a retail object, that object's weapon in the same slot (the k-th armament is the k-th of primary, secondary, tertiary)
has a `FireSound` whose event lists clips, the Cameo weapon resolves with no `Report:`, and it is paired with ONE
retail weapon. `--scope all` takes every paired actor.

WHICH CLIPS. A clip already in `bits/` (any `.aud` or `.wav` of that name) is used as it is. A clip that is not is extracted from the archive by
`tools/extract-big.mjs` into `bits/generals/<clip>.wav`. Only clips the wiring uses are extracted.

WHERE IT WRITES. A weapon defined in our own `ContentPacks/Generals/*/yaml/weapons.yaml` gets a `Report:` line in its own block. A weapon
defined upstream gets a merge block (the weapon's name and the one `Report:` line) in the weapons file of the faction named by the
weapon's prefix, between `# D37-AUDIO-OVERRIDES begin` and `end` markers; `check-armor-override-targets.py` (the override gate) checks
those blocks name an upstream weapon.

    py tools/wire-weapon-fire-sounds.py --check [--scope voiced|all]
    py tools/wire-weapon-fire-sounds.py --apply [--scope voiced|all]
    py tools/wire-weapon-fire-sounds.py --verify [--scope voiced|all]"""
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


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


arm = load("arm", "audit-armor-vs-retail.py")
ov = load("ov", "fix-armor-overrides.py")
fid, w = arm.fid, arm.w
INI = pathlib.Path(__import__("os").environ.get("GENERALS_INI", "<set this: GENERALS_INI>"))
INSTALLS = {"zh": pathlib.Path(__import__("os").environ.get("ZERO_HOUR_DIR", "<set this: ZERO_HOUR_DIR>")),
            "gen": pathlib.Path(__import__("os").environ.get("GENERALS_DIR", "<set this: GENERALS_DIR>"))}
ARCHIVES = [("zh", "AudioEnglishZH.big"), ("zh", "AudioZH.big"), ("gen", "AudioEnglish.big"), ("gen", "Audio.big")]
BITS = fid.ARCH / "mods" / "cameo" / "bits"
DEST = BITS / "generals"
MANIFEST = fid.PROJECT / "roster" / "data" / "audio-extracted-2026-11-12.txt"
SCRATCH = HERE / "scratch" / "audio-extract"
BEGIN = "# D37-AUDIO-OVERRIDES begin: retail fire sounds for weapons defined upstream (tools/wire-weapon-fire-sounds.py)"
END = "# D37-AUDIO-OVERRIDES end"


def retail_fire_clips():
    """{retail weapon name: [clip, ...]} through FireSound events."""
    events, fire = {}, {}
    for g in ("Generals", "ZeroHour"):
        t = (INI / g / "Data" / "INI" / "SoundEffects.ini").read_text(encoding="latin-1")
        for m in re.finditer(r"(?ms)^AudioEvent (\S+)\s*\n(.*?)^End", t):
            s = re.search(r"^\s*Sounds\s*=\s*([^\n]*)", m.group(2), re.M)
            if s:
                events[m.group(1)] = [c for c in re.sub(r";.*", "", s.group(1)).split() if c]
        t = (INI / g / "Data" / "INI" / "Weapon.ini").read_text(encoding="latin-1")
        for m in re.finditer(r"(?ms)^Weapon (\S+)\s*\n(.*?)^End", t):
            f = re.search(r"^\s*FireSound\s*=\s*(\S+)", m.group(2), re.M)
            if f:
                fire[m.group(1)] = f.group(1)
    return {wn: events[ev] for wn, ev in fire.items() if events.get(ev)}


def existing_files():
    """{lower stem: file name} for every audio file in bits."""
    out = {}
    for p in BITS.rglob("*"):
        if p.is_file() and p.suffix.lower() in (".aud", ".wav", ".ogg"):
            out.setdefault(p.stem.lower(), p.name)
    return out


def archive_index():
    """{lower clip: (archive path, archive entry name)} from the four archives, first archive wins."""
    idx = {}
    node = shutil.which("node")
    for key, name in ARCHIVES:
        arc = INSTALLS[key] / name
        if not arc.exists() or not node:
            continue
        out = subprocess.run([node, str(HERE / "extract-big.mjs"), "--list", str(arc), "--filter", r"\.wav$"], capture_output=True, text=True,
                             creationflags=0x08000000, timeout=120).stdout
        for line in out.splitlines():
            m = re.search(r"([^\\/\s]+)\.wav\s*$", line.strip(), re.I)
            if m:
                idx.setdefault(m.group(1).lower(), (arc, line.strip().split()[-1]))
    return idx


# Silent weapons that real Generals units fire, paired by hand with the retail weapon whose FireSound they should play. The slot pairing below
# misses them (a unit's secondary weapons, the Dragon Tank's flame family, the Scud). Each pair was read against the retail weapon names.
MANUAL = {
    "CHDragonFlamer": "DragonTankFlameWeapon", "CHDragonFlamerBlue": "DragonTankFlameWeapon", "CHDragonFirestorm": "DragonTankFlameWeapon",
    # 2026-11-15: the same unit, the same weapon, only the name differs.
    "GENAWP": "USAPathfinderSniperRifle", "GENAWPG": "USAPathfinderSniperRifle", "china_guardrifle": "RedguardMachineGun",
    "GLTrooperRPGMissile": "TunnelDefenderRocketWeapon", "GLTrooperRPGMissileG": "TunnelDefenderRocketWeapon",
    "GLTrooperRPGMissileToxin": "TunnelDefenderRocketWeapon", "GLTrooperRPGMissileGToxin": "TunnelDefenderRocketWeapon",
    "GLTrooperBurstRocketx2": "TunnelDefenderRocketWeapon", "GLTrooperBurstRocketx2G": "TunnelDefenderRocketWeapon",
    "GLTrooperBurstRocketx4": "TunnelDefenderRocketWeapon", "GLTrooperBurstRocketx4G": "TunnelDefenderRocketWeapon",
    "GLTunnelWeap": "TunnelNetworkGun", "GLASCUDPOWER": "ScudStormWeapon", "GLASCUDPOWER2": "ScudStormWeapon",
    "GLASCUDPOWER3": "ScudStormWeapon", "SGLASCUDPOWER": "ScudStormWeapon", "CHMIGWeapon": "NapalmMissileWeapon",
    "CHMIGWeaponBlue": "BlackNapalmMissileWeapon", "SUSAEnforcerDroneBeam": "BattleDroneMachineGun",
    "GLRebelToxin": "GLARebelMachineGun", "GLRebelToxinGarrison": "GLARebelMachineGun",
    "CHDragonFirestorm2": "DragonTankFlameWeapon", "CHDragonFirestormB": "DragonTankFlameWeapon", "CHDragonFirestormB2": "DragonTankFlameWeapon",
    "GLAScudLaunch": "SCUDLauncherGunExplosive", "USARangerFlashbang": "RangerFlashBangGrenadeWeapon", "USABurtonKnife": "ColonelBurtonKnifeWeapon",
    "USAMissileDefenderLaser": "MissileDefenderLaserGuidedMissileWeapon",
}


def plan(rs, scope, foreign=False):
    retail = {r["object"]: r for r in json.loads(fid.RETAIL.read_text(encoding="utf-8"))["objects"]}
    clips_of = retail_fire_clips()
    ours = w.own_weapon_files()
    pairs = collections.defaultdict(set)         # cameo weapon -> retail weapon names
    first_actor = {}
    for x in json.loads(fid.MAP.read_text(encoding="utf-8"))["actors"]:
        a, obj = x["actor"], x.get("object")
        if x.get("confidence") not in ("EXACT", "STRONG") or obj not in retail or fid.SKIP.search(a):
            continue
        n = rs.resolve(a)
        if n is None:
            continue
        if scope == "voiced":
            v = n.child("Voiced")
            if v is None or v.child("VoiceSet") is None or not v.child("VoiceSet").value:
                continue
        slots = [(retail[obj].get(k) or {}).get("name") for k in ("weaponPrimaryResolved", "weaponSecondaryResolved", "weaponTertiaryResolved")]
        k = 0
        for c in n.children:
            if c.key.split("@")[0] == "Armament" and "GARRISON" not in c.key.upper() and c.child("Weapon") is not None:
                wn = c.child("Weapon").value.strip()
                rw = slots[k] if k < len(slots) else None      # the k-th armament is the k-th retail weapon slot
                k += 1
                if rw:
                    pairs[wn].add(rw)
                    first_actor.setdefault(wn, a)
    for wn, rw in MANUAL.items():
        pairs[wn] = {rw}                      # the hand pairing replaces whatever the slot pairing found
        first_actor.setdefault(wn, "usa_" if wn.startswith("USA") else "china_" if wn.startswith("CH") else "gla_")
    todo, skipped = [], collections.Counter()
    for wn, rws in sorted(pairs.items()):
        if len(rws) != 1:
            skipped["paired with two retail weapons"] += 1
            continue
        node = rs.resolve_weapon(wn)
        if node is None or "Garrison" in wn or not wn[0].isupper():
            skipped["not a plain weapon"] += 1
            continue
        if node.child("Report") is not None and node.child("Report").value:
            # replace-foreign: a weapon whose Report plays no retail fire clip at all (an inherited RA2 or other-game sound) takes the paired retail
            # weapon's clips instead.
            have = [c.strip().rsplit(".", 1)[0].lower() for c in node.child("Report").value.split(",") if c.strip()]
            retail_all = {c.lower() for cl in clips_of.values() for c in cl}
            if not (foreign and have and not any(c in retail_all for c in have)):
                skipped["already has a fire sound"] += 1
                continue
            skipped["foreign sound replaced"] += 1
        clips = clips_of.get(next(iter(rws)))
        if not clips:
            skipped["retail weapon has no fire clips"] += 1
            continue
        todo.append({"weapon": wn, "retail": next(iter(rws)), "clips": clips, "ours": wn in ours, "faction": ov.faction_of(wn, first_actor[wn] + "x")})
    return todo, skipped


def apply_edits(todo, files):
    per_file = collections.defaultdict(list)
    for r in todo:
        names = [files[c.lower()] for c in r["clips"] if c.lower() in files]
        if not names:
            continue
        line = "Report: " + ", ".join(names)
        if r["ours"]:
            path = w.own_weapon_files()[r["weapon"]]
            raw = path.read_bytes()
            s, e, nl = ov.fv.weapon_span(raw, r["weapon"])
            body = raw[s:e]
            rep = re.search(rb"(?m)^\tReport:[^\r\n]*\r?\n", body)
            add = b"\t" + line.encode() + nl
            body = body[:rep.start()] + add + body[rep.end():] if rep else body.rstrip(b"\r\n") + nl + add + body[len(body.rstrip(b"\r\n")):]
            path.write_bytes(raw[:s] + body + raw[e:])
        else:
            per_file[ov.pack_file(r["faction"])].append((r["weapon"], line))
    for path, blocks in per_file.items():
        raw = path.read_bytes()
        nl = "\r\n" if b"\r\n" in raw else "\n"
        text = raw.decode("utf-8")
        add = "".join("%s:%s\t%s%s" % (wn, nl, line, nl) for wn, line in blocks)
        have = re.search(r"(?m)^" + re.escape(BEGIN) + r"\r?\n", text)
        if have:
            endm = re.search(r"(?m)^" + re.escape(END) + r"\r?\n?", text)
            text = text[:endm.start()] + add + text[endm.start():]
        else:
            text = text.rstrip("\r\n") + nl + nl + BEGIN + nl + add + END + nl
        path.write_bytes(text.encode("utf-8"))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    ap.add_argument("--scope", default="voiced", choices=("voiced", "all"))
    ap.add_argument("--replace-foreign", action="store_true", help="also replace a Report that plays no retail fire clip")
    args = ap.parse_args()
    rs = w.miniyaml.Ruleset(fid.ARCH)
    global MANIFEST
    if args.replace_foreign:  # a separate record: the 2026-11-12 manifest stays as it was
        MANIFEST = fid.PROJECT / "roster" / "data" / "audio-extracted-2026-11-15-weapons.txt"
    todo, skipped = plan(rs, args.scope, args.replace_foreign)
    have = existing_files()
    idx = archive_index()
    need = collections.OrderedDict()
    missing = set()
    for r in todo:
        for c in r["clips"]:
            if c.lower() in have:
                continue
            if c.lower() in idx:
                need.setdefault(c.lower(), []).append(r["weapon"])
            else:
                missing.add(c)
    print("scope %s: %d weapons to wire; clips: %d distinct (%d already in bits, %d to extract, %d not found in any archive); skipped %s" % (
        args.scope, len(todo), len({c.lower() for r in todo for c in r["clips"]}),
        len({c.lower() for r in todo for c in r["clips"] if c.lower() in have}), len(need), len(missing), dict(skipped)))
    if args.verify:
        return 1 if todo else 0
    if args.apply and todo:
        if need:
            SCRATCH.mkdir(parents=True, exist_ok=True)
            by_arc = collections.defaultdict(list)
            for c in need:
                by_arc[idx[c][0]].append(c)
            for arc, cl in by_arc.items():
                subprocess.run([shutil.which("node"), str(HERE / "extract-big.mjs"), str(arc), "--out", str(SCRATCH),
                                "--filter", r"[\\/](" + "|".join(re.escape(c) for c in cl) + r")\.wav$"], check=True, capture_output=True,
                               creationflags=0x08000000, timeout=600)
            for p in SCRATCH.rglob("*.wav"):
                if p.stem.lower() in need:
                    shutil.copyfile(p, DEST / (p.stem.lower() + ".wav"))
            shutil.rmtree(SCRATCH, ignore_errors=True)
        files = existing_files()
        apply_edits(todo, files)
        lines = ["Audio extracted and wired, 2026-11-12", "Written by tools/wire-weapon-fire-sounds.py --apply (scope %s)." % args.scope, "",
                 "%d weapons wired; %d clips extracted into bits/generals; %d clips not found in any archive." % (len(todo), len(need), len(missing)), "",
                 "EXTRACTED (clip, archive, weapons that use it)"]
        lines += ["%-16s %-20s %s" % (c + ".wav", idx[c][0].name, ", ".join(sorted(set(ws)))) for c, ws in need.items()]
        lines += ["", "WIRED (weapon, retail weapon, clips)"] + ["%-30s %-28s %s" % (r["weapon"], r["retail"], ", ".join(r["clips"])) for r in todo]
        if missing:
            lines += ["", "NOT FOUND: " + ", ".join(sorted(missing))]
        MANIFEST.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print("applied; manifest", MANIFEST.relative_to(fid.PROJECT))
    return 0


if __name__ == "__main__":
    sys.exit(main())
