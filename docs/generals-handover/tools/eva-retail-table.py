#!/usr/bin/env python3
"""The retail EVA table: every EvaEvent, its sound for each side, the wav files, and whether each wav is in the installs.

SOURCES (read from the installs by `tools/retail_big.py`, copies in `roster/data/eva-source/`):
  `Data\\INI\\Eva.ini` of `INI.big` (Generals) and `INIZH.big` (Zero Hour): `EvaEvent <name>` blocks, each with `SideSounds` blocks (`Side = America|China|GLA|AmericaAirForceGeneral ...`,
  `Sounds = <event> ...`).
  `Data\\INI\\Speech.ini`: `DialogEvent <name>` with `Filename = <code>.wav`. `Data\\INI\\Voice.ini` and `SoundEffects.ini`: `AudioEvent <name>` with `Sounds = <code> <code> ...`
  (Zero Hour has the base-side XO lines, for example BaseUnderAttack, spoken by a unit voice).
  The wavs: `SpeechEnglish.big` and `SpeechEnglishZH.big` (EVA, 124 and 119 EVA-code clips), `AudioEnglish.big`, `AudioEnglishZH.big`, `Audio.big`, `AudioZH.big`, `Speech.big`, `SpeechZH.big`."""
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
PROJECT = HERE.parent
sys.path.insert(0, str(HERE))
import retail_big as rb  # noqa: E402

ARCHIVES = ("SpeechEnglishZH.big", "SpeechEnglish.big", "AudioEnglishZH.big", "AudioEnglish.big", "AudioZH.big", "Audio.big", "SpeechZH.big", "Speech.big")
SIDES = {"America": "usa", "China": "china", "GLA": "gla"}
OUT = PROJECT / "roster" / "data"


def ini(archive, name):
    k = [e for e in rb.index(archive) if e.lower().endswith("data\\ini\\" + name.lower())]
    return rb.read(archive, k[0]).decode("latin1") if k else ""


def blocks(text, kind):
    """{name: [lines]} for blocks `kind NAME ... End` (the outer End is the last unindented-or-matching one, so nested SideSounds End are kept)."""
    out = {}
    cur = None
    depth = 0
    for raw in text.splitlines():
        line = raw.split(";")[0].rstrip()
        s = line.strip()
        if cur is None:
            m = re.match(r"^" + kind + r"\s+(\S+)", s)
            if m and not raw.startswith((" ", "\t")):
                cur = m.group(1)
                out[cur] = []
                depth = 0
            continue
        if s == "End" and not raw.startswith((" ", "\t")):
            cur = None
            continue
        out[cur].append(s)
    return out


def wav_index():
    idx = {}
    for a in ARCHIVES:
        try:
            for k in rb.index(a):
                idx.setdefault(k.split("\\")[-1].lower(), []).append(a)
        except FileNotFoundError:
            pass
    return idx


def sounds_of(name, dialog, audio):
    """The wav codes an event name stands for."""
    if name in dialog:
        return dialog[name]
    return audio.get(name, [])


def main() -> int:
    dialog, audio = {}, {}
    for arc in ("INI.big", "INIZH.big"):
        speech = ini(arc, "Speech.ini")
        for n, body in blocks(speech, "DialogEvent").items():
            for l in body:
                m = re.match(r"Filename\s*=\s*(\S+)", l)
                if m:
                    dialog[n] = [m.group(1).lower()]
        for f in ("Voice.ini", "SoundEffects.ini", "Speech.ini", "MiscAudio.ini"):
            for n, body in blocks(ini(arc, f), "AudioEvent").items():
                s = []
                for l in body:
                    m = re.match(r"Sounds\s*=\s*(.*)", l)
                    if m:
                        s += [x.lower() + ".wav" for x in m.group(1).split()]
                if s:
                    audio[n] = s
    files = wav_index()
    table = []
    for arc, tag in (("INI.big", "Generals"), ("INIZH.big", "ZeroHour")):
        for ev, body in blocks(ini(arc, "Eva.ini"), "EvaEvent").items():
            cur = None
            for l in body:
                m = re.match(r"Side\s*=\s*(\S+)", l)
                if m:
                    cur = m.group(1)
                m = re.match(r"Sounds\s*=\s*(.*)", l)
                if m and cur:
                    for sn in m.group(1).split():
                        for w in sounds_of(sn, dialog, audio) or [None]:
                            table.append({"source": tag, "event": ev, "side": cur, "sound": sn, "wav": w, "archives": files.get(w, []) if w else []})
    OUT.mkdir(exist_ok=True)
    (OUT / "eva-retail-table-2026-11-15.json").write_text(json.dumps(table, indent=1), encoding="utf-8")
    lines = ["Retail EVA table (Eva.ini of INI.big and INIZH.big, joined to Speech.ini, Voice.ini, SoundEffects.ini, MiscAudio.ini and the wav entries of 8 archives), 2026-11-15",
             "%d rows; %d without a wav name; %d wav names not found in any archive" % (len(table), sum(1 for r in table if not r["wav"]), sum(1 for r in table if r["wav"] and not r["archives"])), "",
             "%-9s %-46s %-26s %-26s %-18s %s" % ("source", "event", "side", "sound", "wav", "archives")]
    for r in table:
        lines.append("%-9s %-46s %-26s %-26s %-18s %s" % (r["source"], r["event"], r["side"], r["sound"], r["wav"] or "-", ",".join(r["archives"]) or ("MISSING" if r["wav"] else "")))
    (OUT / "eva-retail-table-2026-11-15.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(lines[1])
    return 0


if __name__ == "__main__":
    sys.exit(main())
