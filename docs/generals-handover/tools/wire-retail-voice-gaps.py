#!/usr/bin/env python3
"""wire-retail-voice-gaps.py - retail unit voice categories Cameo does not play, wired from the retail archives.

Only the categories Cameo's Voiced trait can play are touched: Select, Move, Attack, Build, CaptureComplete. Fear, Garrison, Enter, Subdue and
ClearBuilding have no engine slot and stay in the audit as "no slot".

Two kinds of fix, both from retail:

  1. REPOINT. An actor whose VoiceSet is AngryMobVoice although its retail object is not an Angry Mob (the Red Guard,
     Minigunner and Tank Hunter squads) gets the set the other actors of the SAME retail object already use, when that
     is exactly one set. Written through fix-fidelity-outliers.set_value, like wire-generals-voices.py.
  2. FILL. A voice set that lacks a category its actors' retail object defines gets that category, with the retail
     sound codes, in the faction pack's `voices_retail.yaml` (an override of one key per set, loaded after the
     upstream audio/generals.yaml and registered in the pack's content.yaml `Voices:` list). Clips that are not in
     bits/generals are extracted from the Speech and Audio archives by tools/extract-big.mjs as <clip>.wav.
     Skipped on purpose: sets that are another game's voices on purpose (names starting RA2, Allies, Custom), and
     Attack for a set whose actors carry no weapon (the Pilot)."""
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
AUDIT = ROOT / "roster" / "data" / "audio-audit-2026-11-15.json"
MANIFEST = ROOT / "roster" / "data" / "audio-extracted-2026-11-15.txt"
SCRATCH = HERE / "scratch" / "voice-extract"
WIRE_CATS = ("Select", "Move", "Attack", "Build", "CaptureComplete", "Feedback")
SKIP_SET = re.compile(r"^(RA2|Allies|Custom)")
FILE = "voices_retail.yaml"
# CHBunkerVoice is the bunker set; the Listening Post is a vehicle-type object whose own retail set, ListeningOutpostVoice, another Cameo actor of the same object already uses.
MANUAL_REPOINT = {"china_listeningpost": ("CHBunkerVoice", "ListeningOutpostVoice")}


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


aud = load("aud", "audit-retail-audio.py")
fx = load("fx", "fix-fidelity-outliers.py")
fx.NODE["voice"] = ("Voiced", "VoiceSet")
GEN = fx.GEN
BITS = aud.MOD / "bits" / "generals"


def faction_of(actor: str) -> str:
    return "USA" if actor.startswith(("usa", "susa")) else "China" if actor.startswith(("china", "sch")) else "GLA"


def plan():
    d = json.loads(AUDIT.read_text(encoding="utf-8"))
    rows = d["rows"]
    armed = {w["actor"] for w in d["weapons"] if w["cameoWeapons"]}
    by_obj = collections.defaultdict(list)
    for r in rows:
        by_obj[r["object"]].append(r)
    repoints, fills = [], collections.OrderedDict()
    for r in rows:
        if r["voiceSet"] == "AngryMobVoice" and not r["object"].startswith("GLAInfantryAngryMob"):
            others = sorted({x["voiceSet"] for x in by_obj[r["object"]] if x["voiceSet"] and x["voiceSet"] != "AngryMobVoice"})
            if len(others) == 1:
                repoints.append((r["actor"], "AngryMobVoice", others[0]))
                continue  # the repoint decides the set; do not also fill the mob set
        s = r["voiceSet"]
        if not s or SKIP_SET.match(s):
            continue
        for cat, v in r["missing"].items():
            if cat not in WIRE_CATS or not v["inArchives"]:
                continue
            if cat == "Attack" and r["actor"] not in armed:
                continue
            fills.setdefault((s, cat), {"codes": v["inArchives"], "actors": [], "faction": faction_of(r["actor"])})["actors"].append(r["actor"])
    for a, (old, new) in MANUAL_REPOINT.items():
        repoints.append((a, old, new))
    for key in [k for k in fills if k[0] in {o for o, _n in MANUAL_REPOINT.values()}]:
        del fills[key]
    return repoints, fills


def have_files():
    return {p.stem.lower() for p in BITS.rglob("*") if p.suffix.lower() in (".aud", ".wav", ".ogg")}


def archive_for(codes):
    """{code: archive path} from the speech and audio archives (English first)."""
    node = shutil.which("node")
    out = {}
    order = ["SpeechEnglishZH.big", "SpeechZH.big", "AudioEnglishZH.big", "AudioZH.big",
             "SpeechEnglish.big", "Speech.big", "AudioEnglish.big", "Audio.big"]
    for tag, folder, name in aud.BIGS:
        pass
    arcs = sorted(((n, aud.GAMES / f / n) for _t, f, n in aud.BIGS), key=lambda t: order.index(t[0]) if t[0] in order else 99)
    for name, path in arcs:
        if not path.is_file() or not node or name.startswith("Music"):
            continue
        txt = subprocess.run([node, str(HERE / "extract-big.mjs"), "--list", str(path), "--filter", r"\.wav$"],
                             capture_output=True, text=True, creationflags=0x08000000, timeout=180).stdout
        for line in txt.splitlines():
            m = re.search(r"([^\\/\s]+)\.wav\s*$", line.strip(), re.I)
            if m and m.group(1).lower() in codes:
                out.setdefault(m.group(1).lower(), path)
    return out


def existing_voices(faction):
    """{set: {category: [codes]}} already in the faction's voices_retail.yaml (earlier batches stay)."""
    out = {}
    vp = GEN / faction / "yaml" / FILE
    if vp.is_file():
        cur = None
        for raw in vp.read_text(encoding="utf-8").splitlines():
            if raw.startswith("#") or not raw.strip():
                continue
            if not raw.startswith("	"):
                cur = raw.rstrip(":")
                out[cur] = {}
            elif raw.startswith("		") and cur:
                k, _, v = raw.strip().partition(":")
                out[cur][k] = [c.strip() for c in v.split(",") if c.strip()]
    return out


def voices_text(fills, faction):
    lines = ["# Retail voice categories Cameo lacked, one key per set.",
             "# Loaded after the upstream audio/generals.yaml; a set of the same name replaces only the keys it states."]
    merged = existing_voices(faction)
    for (s, cat), v in fills.items():
        if v["faction"] == faction:
            merged.setdefault(s, {})[cat] = list(v["codes"])
    for s in sorted(merged):
        lines += [f"{s}:", "	Voices:"] + [f"		{cat}: {', '.join(codes)}" for cat, codes in merged[s].items()]
    return "\n".join(lines) + "\n" if merged else ""


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    repoints, fills = plan()
    have = have_files()
    need = sorted({c for v in fills.values() for c in v["codes"] if c not in have})
    todo = 0
    print(f"REPOINT {len(repoints)}")
    for a, old, new in repoints:
        path = fx.find_file(a)
        raw = path.read_bytes() if path else b""
        s, e, _nl = fx.block_span(raw, a) if path else (0, 0, "")
        done = re.search(rb"(?m)^\t\tVoiceSet: " + new.encode(), raw[s:e]) is not None if path else False
        print(f"  {a:30} {old} -> {new}  [{'done' if done else 'todo'}]")
        todo += not done
        if args.apply and not done and path:
            path.write_bytes(fx.set_value(raw, a, "voice", new))
    print(f"FILL {len(fills)} set categories, {len({c for v in fills.values() for c in v['codes']})} clips, {len(need)} to extract")
    for (s, cat), v in fills.items():
        print(f"  {s:24} {cat:16} {len(v['codes']):2} clips  actors {', '.join(v['actors'][:3])}{'...' if len(v['actors']) > 3 else ''}")
    facs = sorted({v["faction"] for v in fills.values()})
    for fac in facs:
        text = voices_text(fills, fac)
        vp = GEN / fac / "yaml" / FILE
        ok = vp.is_file() and vp.read_text(encoding="utf-8") == text
        cp = GEN / fac / "content.yaml"
        craw = cp.read_text(encoding="utf-8")
        ok_c = f"ContentPacks|Generals/{fac}/yaml/{FILE}" in craw
        print(f"  {fac} {FILE} [{'done' if ok else 'todo'}] content.yaml [{'done' if ok_c else 'todo'}]")
        todo += (not ok) + (not ok_c)
        if args.apply:
            if not ok:
                vp.write_text(text, encoding="utf-8", newline="")
            if not ok_c:
                nl = "\r\n" if "\r\n" in craw else "\n"
                line = f"\tContentPacks|Generals/{fac}/yaml/{FILE}"
                if re.search(r"(?m)^Voices:", craw):
                    craw = re.sub(r"(?m)^(Voices:\r?\n(?:\t[^\r\n]*\r?\n)*)", lambda m: m.group(1) + line + nl, craw, count=1)
                else:
                    craw = craw.rstrip("\r\n") + nl + nl + "Voices:" + nl + line + nl
                cp.write_bytes(craw.encode("utf-8"))
    if args.verify:
        return 1 if todo else 0
    if args.check:
        print(f"{todo} item(s) to do")
        return 0
    if need:
        idx = archive_for(set(need))
        by = collections.defaultdict(list)
        for c in need:
            if c in idx:
                by[idx[c]].append(c)
        SCRATCH.mkdir(parents=True, exist_ok=True)
        for arc, cl in by.items():
            subprocess.run([shutil.which("node"), str(HERE / "extract-big.mjs"), str(arc), "--out", str(SCRATCH), "--filter",
                            r"[\\/](" + "|".join(re.escape(c) for c in cl) + r")\.wav$"], check=True, capture_output=True,
                           creationflags=0x08000000, timeout=900)
        got = []
        for p in SCRATCH.rglob("*.wav"):
            if p.stem.lower() in need:
                shutil.copyfile(p, BITS / (p.stem.lower() + ".wav"))
                got.append((p.stem.lower(), idx[p.stem.lower()].name))
        shutil.rmtree(SCRATCH, ignore_errors=True)
        lines = ["Voice clips extracted and wired, 2026-11-15", "",
                 f"{len(got)} of {len(need)} clips extracted into bits/generals; not found: {', '.join(sorted(set(need) - {g[0] for g in got})) or 'none'}", ""]
        lines += [f"{c}.wav  {a}" for c, a in sorted(got)]
        lines += ["", "WIRED (set, category, clips, actors)"] + [f"{s:24} {cat:16} {', '.join(v['codes'])}  [{', '.join(v['actors'][:4])}]" for (s, cat), v in fills.items()]
        MANIFEST.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print("manifest", MANIFEST.relative_to(ROOT))
    print("applied")
    return 0


if __name__ == "__main__":
    sys.exit(main())
