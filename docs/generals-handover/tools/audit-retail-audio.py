#!/usr/bin/env python3
"""audit-retail-audio.py - READ-ONLY. What retail Generals defines for sound against what Cameo plays today.

Sources, all read in place, nothing is extracted or written except the report:
  retail archives   the eight audio .big files under Game Installation Files (entry counts are printed first)
  retail INI        roster/../Generals Extracted/{Generals,ZeroHour}/Data/INI: Object/*.ini (Voice*, Sound* keys and
                    WeaponSet), Voice.ini, Speech.ini, SoundEffects.ini, MiscAudio.ini (AudioEvent blocks: Sounds =),
                    Weapon.ini (FireSound)
  Cameo today       mods/cameo/audio/generals.yaml (voice sets), ContentPacks/Generals/*/yaml (Voiced: VoiceSet:),
                    weapons/generals.yaml and the pack weapon files (Report:, StartBurstReport:), bits/generals/*.aud
                    (the converted sounds Cameo can play)

Every number in the report is a count over a named file; no class is called silent without the archives searched."""
from __future__ import annotations

import json
import os
import pathlib
import re
import struct
import sys
from collections import defaultdict

HERE = pathlib.Path(__file__).resolve().parent
CAMEO_TRAITS: dict = {}
CAMEO_INH: dict = {}
ROOT = HERE.parent
REF = pathlib.Path(__import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>"))
GAMES = REF / "electronicarts-CnC_Generals_Zero_Hour" / "Game Installation Files"
EXTRACT = REF / "Generals Extracted"
MOD = REF / "Cameo-mod (archive)" / "mods" / "cameo"
if os.environ.get("AUDIT_MOD_DIR"):    # 2026-12-05: audit a scratch tree instead of the live archive (AUDIT_MOD_DIR=<tree>/mods/cameo); unset keeps the live archive
    MOD = pathlib.Path(os.environ["AUDIT_MOD_DIR"])
BIGS = [("Generals", "Command and Conquer Generals", n) for n in
        ("Audio.big", "AudioEnglish.big", "Speech.big", "SpeechEnglish.big", "Music.big")] + \
       [("ZeroHour", "Command & Conquer Generals Zero Hour", n) for n in
        ("AudioZH.big", "AudioEnglishZH.big", "SpeechZH.big", "SpeechEnglishZH.big", "MusicZH.big")]
OUT_TXT = ROOT / "roster" / "data" / "audio-audit-2026-11-15.txt"
OUT_JSON = ROOT / "roster" / "data" / "audio-audit-2026-11-15.json"
AUDIO_INIS = ("Voice.ini", "Speech.ini", "SoundEffects.ini", "MiscAudio.ini")


def big_entries(path: pathlib.Path):
    with open(path, "rb") as f:
        head = f.read(16)
        if head[:4] != b"BIGF":
            return []
        count = struct.unpack(">I", head[8:12])[0]
        out = []
        for _ in range(count):
            off, size = struct.unpack(">II", f.read(8))
            name = bytearray()
            while True:
                c = f.read(1)
                if c in (b"", b"\x00"):
                    break
                name += c
            out.append((name.decode("latin-1").replace("\\", "/"), off, size))
        return out


def scan_bigs():
    """{wav code (lower): [(archive, path)]} and per-archive counts."""
    codes = defaultdict(list)
    counts = []
    for tag, folder, name in BIGS:
        p = GAMES / folder / name
        if not p.is_file():
            counts.append((tag, name, None, 0))
            continue
        ents = big_entries(p)
        n_audio = 0
        for nm, _o, _s in ents:
            low = nm.lower()
            if low.endswith((".wav", ".mp3")):
                n_audio += 1
                codes[low.rsplit("/", 1)[-1].rsplit(".", 1)[0]].append((name, nm))
        counts.append((tag, name, len(ents), n_audio))
    return codes, counts


def strip(line: str) -> str:
    return line.split(";", 1)[0].rstrip()


def parse_events(text: str) -> dict[str, list[str]]:
    """AudioEvent / DialogEvent blocks -> {event: [sound codes]}."""
    out: dict[str, list[str]] = {}
    cur = None
    for raw in text.splitlines():
        line = strip(raw).strip()
        if not line:
            continue
        m = re.match(r"(AudioEvent|DialogEvent|MusicTrack)\s+(\S+)", line)
        if m:
            cur = m.group(2)
            out.setdefault(cur, [])
        elif line == "End":
            cur = None
        elif cur and re.match(r"Sounds\s*=", line):
            out[cur] = [s.lower() for s in line.split("=", 1)[1].split()]
        elif cur and re.match(r"Filename\s*=", line):
            out[cur] = [line.split("=", 1)[1].strip().rsplit(".", 1)[0].lower()]
    return out


def parse_objects(text: str) -> dict[str, dict]:
    """Object blocks -> {name: {'sounds': {key: event}, 'weapons': [names]}}; reskins copy the parent."""
    objs: dict[str, dict] = {}
    cur = None
    for raw in text.splitlines():
        line = strip(raw)
        if not line.strip():
            continue
        m = re.match(r"(Object|ObjectReskin)\s+(\S+)(?:\s+(\S+))?\s*$", line)
        if m and not raw.startswith((" ", "\t")):
            cur = {"sounds": {}, "weapons": [], "reskin": m.group(3)}
            objs[m.group(2)] = cur
            continue
        if cur is None:
            continue
        s = line.strip()
        m2 = re.match(r"((?:Voice|Sound)\w*)\s*=\s*(\S+)", s)
        if m2:
            cur["sounds"][m2.group(1)] = m2.group(2)
        m3 = re.match(r"Weapon\s*=\s*(\w+)\s+(\S+)", s)
        if m3:
            cur["weapons"].append(m3.group(2))
        if not raw.startswith((" ", "\t")) and s == "End":
            cur = None
    for name, o in objs.items():
        p = o["reskin"]
        seen = 0
        while p and p in objs and seen < 5:
            for k, v in objs[p]["sounds"].items():
                o["sounds"].setdefault(k, v)
            o["weapons"] = o["weapons"] or objs[p]["weapons"]
            p = objs[p]["reskin"]
            seen += 1
    return objs


def parse_weapons(text: str) -> dict[str, dict]:
    out: dict[str, dict] = {}
    cur = None
    for raw in text.splitlines():
        line = strip(raw)
        m = re.match(r"Weapon\s+(\S+)\s*$", line)
        if m and not raw.startswith((" ", "\t")):
            cur = out.setdefault(m.group(1), {})
            continue
        if cur is None:
            continue
        s = line.strip()
        m2 = re.match(r"(FireSound|FireSoundLoopTime|FireSoundLoop)\s*=\s*(\S+)", s)
        if m2:
            cur[m2.group(1)] = m2.group(2)
        if not raw.startswith((" ", "\t")) and s == "End":
            cur = None
    return out


def read_all(dirpath: pathlib.Path, pattern: str):
    return "\n".join(p.read_text(encoding="latin-1") for p in sorted(dirpath.glob(pattern)))


def retail():
    events: dict[str, list[str]] = {}
    objects: dict[str, dict] = {}
    weapons: dict[str, dict] = {}
    files = defaultdict(int)
    for game in ("Generals", "ZeroHour"):  # ZeroHour second so it overrides
        ini = EXTRACT / game / "Data" / "INI"
        for fn in AUDIO_INIS:
            p = ini / fn
            if p.is_file():
                ev = parse_events(p.read_text(encoding="latin-1"))
                events.update(ev)
                files[f"{game}/{fn}"] = len(ev)
        objdir = ini / "Object"
        if objdir.is_dir():
            ob = parse_objects(read_all(objdir, "*.ini"))
            objects.update(ob)
            files[f"{game}/Object/*.ini"] = len(ob)
        wp = ini / "Weapon.ini"
        if wp.is_file():
            w = parse_weapons(wp.read_text(encoding="latin-1"))
            weapons.update(w)
            files[f"{game}/Weapon.ini"] = len(w)
    return events, objects, weapons, files


def parse_yaml_blocks(path: pathlib.Path) -> dict[str, list[str]]:
    """{top-level key: [its lines]} for a tab-indented yaml file."""
    out: dict[str, list[str]] = {}
    cur = None
    for raw in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if raw and not raw.startswith(("\t", " ", "#")):
            cur = raw.split(":", 1)[0].strip()
            out[cur] = []
        elif cur is not None:
            out[cur].append(raw)
    return out


def cameo():
    sets: dict[str, dict[str, list[str]]] = {}
    for name, lines in parse_yaml_blocks(MOD / "audio" / "generals.yaml").items():
        cats: dict[str, list[str]] = {}
        in_voices = False
        for raw in lines:
            if raw.startswith("\tVoices:"):
                in_voices = True
                continue
            if raw.startswith("\t") and not raw.startswith("\t\t"):
                in_voices = False
            if in_voices and raw.startswith("\t\t"):
                k, _, v = raw.strip().partition(":")
                cats[k] = [c.strip().lower() for c in v.split("#")[0].split(",") if c.strip()]
        if cats:
            sets[name] = cats
    global CAMEO_TRAITS, CAMEO_INH
    voiced: dict[str, str] = {}
    inherits: dict[str, list[str]] = {}
    CAMEO_TRAITS, CAMEO_INH = {}, inherits
    packfiles = list((MOD / "ContentPacks" / "Generals").glob("*/yaml/*.yaml")) + [MOD / "rules" / "generals.yaml"]
    for p in packfiles:
        if "sequences" in p.name or p.name.startswith("weapons"):   # weapon blocks share unit names (china_empmig, usa_minigunhumvee) and are not actors
            continue
        for actor, lines in parse_yaml_blocks(p).items():
            inh = []
            in_v = False
            for raw in lines:
                s = raw.strip()
                if raw.startswith("\tInherits") and ":" in s:
                    inh.append(s.split(":", 1)[1].strip())
                if raw.startswith("\tVoiced:"):
                    in_v = True
                    continue
                if raw.startswith("\t") and not raw.startswith("\t\t"):
                    in_v = False
                if in_v and s.startswith("VoiceSet:"):
                    voiced[actor] = s.split(":", 1)[1].strip()
            inherits.setdefault(actor, []).extend(inh)
            CAMEO_TRAITS.setdefault(actor, set()).update(
                raw.strip().split(":", 1)[0].split("@")[0] for raw in lines
                if raw.startswith("	") and not raw.startswith("		") and ":" in raw)

    def voice_of(actor, depth=0):
        if actor in voiced:
            return voiced[actor]
        if depth > 6:
            return None
        for p in inherits.get(actor, []):
            v = voice_of(p, depth + 1)
            if v:
                return v
        return None
    for p in (MOD / "ContentPacks" / "Generals").glob("*/yaml/voices*.yaml"):
        for name, lines in parse_yaml_blocks(p).items():
            for raw in lines:
                if raw.startswith("		") and ":" in raw:
                    k, _, v = raw.strip().partition(":")
                    sets.setdefault(name, {})[k] = [c.strip().lower() for c in v.split("#")[0].split(",") if c.strip()]
    wdef: dict[str, tuple[list[str], list[str]]] = {}
    # (2026-11-26): every weapon file the manifest loads (mod.yaml Weapons, uncommented cameo|weapons/... lines, in load order), then the pack weapon
    # files; before this only weapons/generals.yaml was read, so a Report inherited from weapons/weapons.yaml (GLTrooperRPGMissile) read as silent.
    _wl, _inw = [], False
    for _l in (MOD / "mod.yaml").read_text(encoding="utf-8").split("\n"):
        if _l.startswith("Weapons:"):
            _inw = True
            continue
        if _inw and _l[:1] not in ("\t", " ", ""):
            break
        _m = re.match(r"\s*cameo\|(weapons/[\w./-]+\.yaml)", _l)
        if _inw and _m:
            _wl.append(MOD / _m.group(1))
    # 2026-12-05: weapons/generals.yaml is commented out of mod.yaml (line 323), so the engine never loads it; it was force-appended here and its stale Report lines
    # (a second Report line in USAPaladinCannon, the Battlemaster codes) read as if they were live. The Generals weapons the engine loads are
    # ContentPacks/Generals/yaml/weapons_generals.yaml (content.yaml line 37) and the pack files, in that order.
    for p in _wl + sorted((MOD / "ContentPacks" / "Generals" / "yaml").glob("weapons*.yaml")) + list((MOD / "ContentPacks" / "Generals").glob("*/yaml/weapons*.yaml")):
        if p.is_file():
            for wname, lines in parse_yaml_blocks(p).items():
                snd, par = [], []
                for raw in lines:
                    s = raw.strip()
                    if raw.startswith("	Inherits") and ":" in s:
                        par.append(s.split(":", 1)[1].strip())
                    if s.startswith(("Report:", "StartBurstReport:")):
                        snd += [c.strip().lower() for c in s.split(":", 1)[1].split("#")[0].split(",") if c.strip()]
                old_s, old_p = wdef.get(wname, ([], []))
                wdef[wname] = (snd or old_s, par or old_p)

    def wsounds(name, depth=0):
        snd, par = wdef.get(name, ([], []))
        if snd or depth > 6:
            return snd
        for q in par:
            r = wsounds(q, depth + 1)
            if r:
                return r
        return []
    weapons = {n: wsounds(n) for n in wdef}

    # (2026-11-26): the regex read above misses weapons defined or inherited in other packs (CHGuardRifle in RedAlert/Japan, Flamer in
    # weapons/other.yaml). Any weapon still silent here is resolved the way the engine does (the archive's tools/audit/miniyaml.py Ruleset, manifest
    # load order and Inherits), and its Report / StartBurstReport used.
    sys.path.insert(0, str(MOD.parent.parent / "tools" / "audit"))
    import miniyaml as _my
    _R = _my.Ruleset(MOD.parent.parent)

    class _W(dict):
        def get(self, k, d=None):
            v = dict.get(self, k)
            if v:
                return v
            try:
                n = _R.resolve_weapon(k)
            except Exception:   # noqa: BLE001 - an unresolvable name stays silent, as before
                n = None
            if n is None:
                return v if v is not None else d
            snd = [c.strip().lower() for key in ("Report", "StartBurstReport") for c in (n.get(key) or "").split(",") if c.strip()]
            self[k] = snd
            return snd
    weapons = _W(weapons)
    actor_weapons: dict[str, list[str]] = {}
    mob_members: dict[str, list[str]] = {}    # 2026-12-05: a MobSpawnerMaster fires nothing itself (its Armament is the no-sound targeting dummy); its members' weapons are the squad's weapons
    for p in packfiles:
        if "sequences" in p.name:
            continue
        for actor, lines in parse_yaml_blocks(p).items():
            ws, in_arm, in_mob = [], False, False
            for raw in lines:
                if raw.startswith("	MobSpawnerMaster"):
                    in_mob = True
                    continue
                if in_mob and raw.strip().startswith("Actors:"):
                    mob_members[actor] = sorted({m.strip() for m in raw.split(":", 1)[1].split(",") if m.strip()})
                if raw.startswith("	Armament"):
                    in_arm = True
                    continue
                if raw.startswith("	") and not raw.startswith("		"):
                    in_arm = False
                    in_mob = False
                if in_arm and raw.strip().startswith("Weapon:"):
                    ws.append(raw.strip().split(":", 1)[1].split("#", 1)[0].strip())   # drop a trailing comment ("USARangerMG # was USARangerMGGarrison")
            if ws:
                actor_weapons.setdefault(actor, []).extend(ws)

    def weapons_of(actor, depth=0):
        if actor in mob_members and depth <= 6:
            ms = []
            for m in mob_members[actor]:
                for w in weapons_of(m, depth + 1):
                    if w not in ms:
                        ms.append(w)
            if ms:
                return ms
        if actor in actor_weapons:
            return actor_weapons[actor]
        if depth > 6:
            return []
        for q in inherits.get(actor, []):
            r = weapons_of(q, depth + 1)
            if r:
                return r
        return []
    aud = {p.stem.lower() for p in (MOD / "bits" / "generals").glob("*.aud")}
    return sets, voice_of, weapons, aud, set(voiced) | set(inherits), weapons_of


# retail unit-sound key -> the Cameo voice category that plays it
CATEGORY = {"VoiceSelect": "Select", "VoiceSelectBattle": "Select", "VoiceMove": "Move", "VoiceGuard": "Move",
            "VoiceAttack": "Attack", "VoiceAttackAir": "Attack", "VoiceAttackCharge": "Attack",
            "VoiceRapidFire": "Attack", "VoiceCreate": "Build", "VoiceFear": "Feedback", "SoundDie": "Die",
            "VoiceGarrison": "Garrison", "VoiceTaskComplete": "CaptureComplete", "VoiceEnter": "Enter",
            "VoiceEnterHostile": "Enter", "VoiceSubdue": "Subdue", "VoiceClearBuilding": "ClearBuilding",
            "VoiceGetHealed": "Move"}


def main() -> int:
    # (2026-11-26): --date writes audio-audit-<date>.txt/.json beside the 11-15 files (tools/audit-enter-voices.py reads the 11-15 json); no other
    # argument
    import argparse
    global OUT_TXT, OUT_JSON, STAMP
    ap = argparse.ArgumentParser()
    ap.add_argument("--date", default="2026-11-15")
    STAMP = ap.parse_args().date
    OUT_TXT = ROOT / "roster" / "data" / f"audio-audit-{STAMP}.txt"
    OUT_JSON = ROOT / "roster" / "data" / f"audio-audit-{STAMP}.json"
    codes, counts = scan_bigs()
    events, objects, rweapons, rfiles = retail()
    sets, voice_of, cweapons, aud, cameo_actors, weapons_of = cameo()
    amap = json.loads((ROOT / "roster" / "actor-model-map.json").read_text(encoding="utf-8"))["actors"]
    L = [f"audio audit against retail, {STAMP} (tools/audit-retail-audio.py, read-only)", ""]
    L.append("== archives searched (entries = all files, audio = .wav and .mp3 entries)")
    tot = 0
    for tag, name, n, na in counts:
        L.append(f"  {tag:9} {name:22} {'MISSING' if n is None else f'{n:6} entries, {na:6} audio'}")
        tot += na
    L.append(f"  distinct audio codes across all archives: {len(codes)} ({tot} audio entries)")
    L.append("")
    L.append("== retail INI read")
    for k, v in sorted(rfiles.items()):
        L.append(f"  {k:28} {v} blocks")
    L.append(f"  audio events with sounds: {sum(1 for v in events.values() if v)}; objects: {len(objects)}; weapons: {len(rweapons)}")
    L.append("")
    L.append("== Cameo today")
    L.append(f"  voice sets in audio/generals.yaml: {len(sets)}; converted sounds bits/generals/*.aud: {len(aud)}; "
             f"weapon definitions with Report sounds: {sum(1 for v in cweapons.values() if v)}")
    L.append("")

    rows = []
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors:
            continue
        o = objects[obj]
        vs = voice_of(a["actor"])
        have = sets.get(vs, {}) if vs else {}
        ret = {}
        for key, ev in o["sounds"].items():
            cat = CATEGORY.get(key)
            if not cat:
                continue
            snd = events.get(ev, [])
            if snd:
                ret.setdefault(cat, set()).update(snd)
        missing = {}
        for cat, snd in ret.items():
            got = have.get(cat) or (have.get("Action") if cat == "Move" else None)
            if not got:
                avail = sorted(c for c in snd if c in codes)
                missing[cat] = (len(snd), avail, sorted(c for c in snd if c not in codes))
        rows.append({"actor": a["actor"], "category": a.get("category"), "object": obj, "voiceSet": vs,
                     "retail": {k: len(v) for k, v in ret.items()},
                     "cameo": {k: len(v) for k, v in have.items()},
                     "missing": {k: {"retailSounds": n, "inArchives": av, "notInArchives": na} for k, (n, av, na) in missing.items()}})
    by = defaultdict(list)
    for r in rows:
        by[r["category"] or "?"].append(r)
    from collections import Counter
    ret_n, miss_n, cam_n = Counter(), Counter(), Counter()
    for r in rows:
        ret_n.update(r["retail"].keys())
        miss_n.update(r["missing"].keys())
        cam_n.update(r["cameo"].keys())
    L.append(f"== summary over {len(rows)} Cameo actors paired with a retail object: retail voice category -> actors that define it / actors whose Cameo set lacks it")
    wireable = ("Select", "Move", "Attack", "Build", "CaptureComplete", "Feedback", "Enter")
    for k in sorted(ret_n, key=lambda k: -ret_n[k]):
        note = "" if k in wireable else "   no engine slot that separates it (needs C#)"
        L.append(f"  {k:16} retail {ret_n[k]:4}   Cameo lacks {miss_n[k]:4}{note}")
    L.append("  Cameo voice categories in use (actors): " + ", ".join(f"{k} {v}" for k, v in cam_n.most_common()))
    L.append("")
    L.append("== units and buildings: retail voice categories (Select, Move, Attack, Build, Fear, Die ...) against the Cameo voice set")
    for cat, rs in sorted(by.items()):
        no_set = [r for r in rs if not r["voiceSet"]]
        gaps = [r for r in rs if r["missing"]]
        n_cat = sum(len(r["retail"]) for r in rs)
        n_miss = sum(len(r["missing"]) for r in rs)
        L.append(f"-- {cat}: {len(rs)} actors with a retail object; {len(no_set)} have no Cameo VoiceSet; "
                 f"{n_miss} of {n_cat} retail voice categories have no Cameo sounds; {len(gaps)} actors have a gap")
        for r in sorted(rs, key=lambda r: r["actor"]):
            if not r["retail"] and not r["voiceSet"]:
                continue
            if r["missing"] or not r["voiceSet"]:
                ms = "; ".join(f"{k} ({v['retailSounds']} retail, {len(v['inArchives'])} in archives)" for k, v in r["missing"].items())
                L.append(f"   {r['actor']:36} {r['object']:34} set {r['voiceSet'] or 'NONE':22} missing: {ms or 'no voice set'}")
        L.append("")
    # ambient and death sounds
    def has_trait(actor, names, depth=0):
        if CAMEO_TRAITS.get(actor, set()) & set(names):
            return True
        return depth < 6 and any(has_trait(q, names, depth + 1) for q in CAMEO_INH.get(actor, []))
    L.append("== building and unit ambient sounds (retail SoundAmbient*) and death sounds (retail SoundDie) against Cameo traits")
    amb, die = defaultdict(list), defaultdict(list)
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors:
            continue
        sn = objects[obj]["sounds"]
        cat = a.get("category") or "?"
        ev = [sn[k] for k in ("SoundAmbient", "SoundAmbientDamaged", "SoundAmbientReallyDamaged") if k in sn]
        ev = [e for e in ev if events.get(e)]
        if ev:
            amb[cat].append((a["actor"], obj, ev, has_trait(a["actor"], ("AmbientSound",))))
        if sn.get("SoundDie") and events.get(sn["SoundDie"]):
            die[cat].append((a["actor"], obj, has_trait(a["actor"], ("DeathSounds",))))
    for cat in sorted(amb):
        rs = amb[cat]
        gap = [r for r in rs if not r[3]]
        L.append(f"-- ambient {cat}: {len(rs)} actors with a retail ambient loop; {len(rs) - len(gap)} have an AmbientSound trait in Cameo; {len(gap)} have none")
        for actor, obj, ev, _h in sorted(gap)[:60]:
            clips = sorted({c for e in ev for c in events.get(e, [])})
            L.append(f"   {actor:36} {obj:32} {len(clips)} clips ({sum(1 for c in clips if c in codes)} in archives): {', '.join(clips[:3])}")
    for cat in sorted(die):
        rs = die[cat]
        L.append(f"-- death sound {cat}: {len(rs)} actors with a retail SoundDie; {sum(1 for r in rs if r[2])} have a DeathSounds trait in Cameo (the Die voice category is played by DeathSounds.Voice)")
    L.append("")
    # building sounds beyond ambient: damaged, really damaged, destroyed, enter, exit, construction loop
    L.append("== building sounds (retail object keys SoundOnDamaged, SoundOnReallyDamaged, SoundDie, SoundEnter, SoundExit, UnderConstruction) against Cameo traits")
    bkeys = ("SoundOnDamaged", "SoundOnReallyDamaged", "SoundDie", "SoundEnter", "SoundExit", "UnderConstruction")
    cam_trait = {"SoundOnDamaged": ("AnnounceOnDamageState", "AmbientSound"), "SoundOnReallyDamaged": ("AnnounceOnDamageState", "AmbientSound"),
                 "SoundDie": ("DeathSounds", "FireWarheadsOnDeath", "SpawnActorOnDeath"), "SoundEnter": ("Cargo",), "SoundExit": ("Cargo",),
                 "UnderConstruction": ("WithMakeAnimation", "Buildable")}
    tally = defaultdict(lambda: [0, 0, 0])
    for a in amap:
        obj = a.get("object")
        if a.get("category") != "structure" or not obj or obj not in objects or a["actor"] not in cameo_actors:
            continue
        sn = objects[obj]["sounds"]
        for k in bkeys:
            ev = sn.get(k)
            if ev and ev != "NoSound":
                n = len(events.get(ev, []))
                tally[k][0] += 1
                tally[k][1] += int(n > 0 and all(c in codes for c in events.get(ev, [])))
                tally[k][2] += int(has_trait(a["actor"], cam_trait[k]))
    for k in bkeys:
        t = tally[k]
        L.append(f"  {k:22} {t[0]:4} structure actors define it; {t[1]:4} have every clip in an archive; {t[2]:4} have a Cameo trait that could play it ({', '.join(cam_trait[k])}; presence only, not the retail clips)")
    L.append("")
    # weapons: per actor, retail FireSound sounds of its weapons against the Report sounds of its Cameo Armament weapons
    L.append("== weapons: per actor, retail FireSound sounds of the object's WeaponSet against the Report sounds of the Cameo Armament weapons")
    wactors = []
    for a in amap:
        obj = a.get("object")
        if not obj or obj not in objects or a["actor"] not in cameo_actors:
            continue
        rw = objects[obj]["weapons"]
        ret_codes = set()
        for w in rw:
            ev = rweapons.get(w, {}).get("FireSound")
            if ev:
                ret_codes.update(events.get(ev, []))
        cw = weapons_of(a["actor"])
        cam_codes = set()
        for w in cw:
            cam_codes.update(cweapons.get(w, []))
        if ret_codes or cw:
            wactors.append({"actor": a["actor"], "category": a.get("category"), "object": obj, "retailWeapons": rw,
                            "cameoWeapons": cw, "retailSounds": len(ret_codes), "retailInArchives": sorted(c for c in ret_codes if c in codes),
                            "cameoSounds": len(cam_codes)})
    byw = defaultdict(list)
    for r in wactors:
        byw[r["category"] or "?"].append(r)
    for cat, rs in sorted(byw.items()):
        armed = [r for r in rs if r["cameoWeapons"]]
        silent = [r for r in armed if r["retailSounds"] and not r["cameoSounds"]]
        L.append(f"-- {cat}: {len(rs)} actors with retail weapons or Cameo armaments; {len(armed)} have a Cameo weapon; "
                 f"{len(silent)} of those have retail fire sounds but NO Report sound in Cameo")
        for r in sorted(silent, key=lambda r: r["actor"]):
            L.append(f"   {r['actor']:36} retail {','.join(r['retailWeapons'])[:48]:48} {r['retailSounds']} sounds ({len(r['retailInArchives'])} in archives); Cameo {','.join(r['cameoWeapons'])[:40]}")
    L.append("")
    L.append("== the wav codes of every missing category exist in the archives except those listed under notInArchives in the json.")
    OUT_TXT.write_text("\n".join(L) + "\n", encoding="utf-8")
    OUT_JSON.write_text(json.dumps({"archives": counts, "rows": rows, "weapons": wactors}, indent=1), encoding="utf-8")
    print(f"wrote {OUT_TXT}")
    for cat, rs in sorted(by.items()):
        print(f"{cat}: {len(rs)} actors, {sum(1 for r in rs if not r['voiceSet'])} without a voice set, "
              f"{sum(1 for r in rs if r['missing'])} with a gap")
    return 0


if __name__ == "__main__":
    sys.exit(main())
