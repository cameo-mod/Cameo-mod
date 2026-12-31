#!/usr/bin/env python3
"""wire-retail-music.py - the 33 Generals gameplay tracks, from the retail Music archives.

FINDING (audit 2026-11-15): Cameo's music.yaml lists the 33 Generals themes (CHI_01 to CHI_11, GLA_01 to GLA_11, USA_01
to USA_11) without an `Extension:`, and the engine's MusicInfo then looks for `<key>.aud` (engine/OpenRA.Game/GameRules/
MusicInfo.cs line 54, default "aud"). No such files exist anywhere in the mod, and the writable music folder the manifest
mounts (^SupportDir|Content/cameo/music) is empty, so none of the 33 tracks can play. The retail files are mp3 and are in
Music.big (50 entries) and MusicZH.big (8): 33 gameplay tracks, 161 MB. The 23 other retail tracks are campaign
(c_*), end (end_*) and silence60, which Cameo does not list and which are not skirmish music.

FIX, all inside the scope fence:
  - extract the 33 mp3 files into bits/generals as CHI_01.mp3 ... (the package `~cameo|bits/generals` is mounted);
  - USA/yaml/music_generals.yaml: the same 33 keys with `Extension: mp3` (a later file merges the key over upstream's
    music.yaml entry, so the display name and volume stay), registered in USA/content.yaml under `Music:`.

    py tools/wire-retail-music.py --check
    py tools/wire-retail-music.py --apply
    py tools/wire-retail-music.py --verify"""
from __future__ import annotations

import argparse
import importlib.util
import pathlib
import re
import shutil
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent
spec = importlib.util.spec_from_file_location("aud", HERE / "audit-retail-audio.py")
aud = importlib.util.module_from_spec(spec)
spec.loader.exec_module(aud)
MOD = aud.MOD
BITS = MOD / "bits" / "generals"
PACK = MOD / "ContentPacks" / "Generals" / "USA"
TRACK = re.compile(r"^(chi|gla|usa)_(\d\d)\.mp3$", re.I)
SCRATCH = HERE / "scratch" / "music-extract"


def upstream_entries():
    txt = (MOD / "music.yaml").read_text(encoding="utf-8")
    sec = txt[txt.index("#Game: C&C Generals"):]
    out = {}
    for m in re.finditer(r"(?m)^((?:CHI|GLA|USA)_\d\d): (.+)$", sec):
        out[m.group(1)] = m.group(2).strip()
    return out


def retail_tracks():
    """{key: (archive path, entry name, size)}"""
    out = {}
    for _tag, folder, name in aud.BIGS:
        if not name.startswith("Music"):
            continue
        p = aud.GAMES / folder / name
        for nm, _o, size in aud.big_entries(p):
            base = nm.rsplit("/", 1)[-1]
            if TRACK.match(base):
                out.setdefault(base[:-4].upper(), (p, nm, size))
    return out


def yaml_text(keys):
    lines = ["# The 33 Generals themes: retail mp3 files in bits/generals.",
             "# upstream music.yaml lists them with no Extension, which the engine reads as .aud; a later file merges the key."]
    for k in keys:
        lines += [f"{k}:", "\tExtension: mp3"]
    return "\n".join(lines) + "\n"


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    up = upstream_entries()
    ret = retail_tracks()
    keys = sorted(k for k in up if k in ret)
    miss = sorted(set(up) - set(ret))
    todo_files = [k for k in keys if not (BITS / f"{k}.mp3").is_file()]
    yp = PACK / "yaml" / "music_generals.yaml"
    ok_yaml = yp.is_file() and yp.read_text(encoding="utf-8") == yaml_text(keys)
    cp = PACK / "content.yaml"
    craw = cp.read_text(encoding="utf-8")
    ok_content = "ContentPacks|Generals/USA/yaml/music_generals.yaml" in craw
    mb = sum(ret[k][2] for k in todo_files) / 1e6
    print(f"upstream lists {len(up)} Generals tracks; retail archives have {len(ret)} of them ({', '.join(miss) or 'none missing'}); "
          f"{len(todo_files)} mp3 to extract ({mb:.0f} MB); music_generals.yaml [{'done' if ok_yaml else 'todo'}]; content.yaml [{'done' if ok_content else 'todo'}]")
    todo = len(todo_files) + (not ok_yaml) + (not ok_content)
    if args.verify:
        return 1 if todo else 0
    if args.check:
        return 0
    if todo_files:
        SCRATCH.mkdir(parents=True, exist_ok=True)
        by = {}
        for k in todo_files:
            by.setdefault(ret[k][0], []).append(k)
        node = shutil.which("node")
        for arc, ks in by.items():
            subprocess.run([node, str(HERE / "extract-big.mjs"), str(arc), "--out", str(SCRATCH), "--filter",
                            r"[\\/](" + "|".join(k.lower() for k in ks) + r")\.mp3$"], check=True, capture_output=True,
                           creationflags=0x08000000, timeout=900)
        for p in SCRATCH.rglob("*.mp3"):
            k = p.stem.upper()
            if k in keys:
                shutil.copyfile(p, BITS / f"{k}.mp3")
        shutil.rmtree(SCRATCH, ignore_errors=True)
    if not ok_yaml:
        yp.write_text(yaml_text(keys), encoding="utf-8", newline="")
    if not ok_content:
        nl = "\r\n" if "\r\n" in craw else "\n"
        craw = craw.rstrip("\r\n") + nl + nl + "Music:" + nl + "\tContentPacks|Generals/USA/yaml/music_generals.yaml" + nl
        cp.write_bytes(craw.encode("utf-8"))
    left = [k for k in keys if not (BITS / f"{k}.mp3").is_file()]
    print("applied" + (f"; NOT extracted: {', '.join(left)}" if left else ""))
    return 1 if left else 0


if __name__ == "__main__":
    sys.exit(main())
