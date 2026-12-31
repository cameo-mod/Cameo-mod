#!/usr/bin/env python3
"""Reader for the retail BIGF archives of the two installs on this PC (Generals and Zero Hour), used by the EVA wiring and any other tool that needs a
retail file.

The installs: <folder>,
Command & Conquer Generals Zero Hour}. Archive names: Generals `INI.big`, `Audio.big`, `AudioEnglish.big`, `Speech.big`, `SpeechEnglish.big`, `Music.big`; Zero Hour `INIZH.big`, `AudioZH.big`,
`AudioEnglishZH.big`, `SpeechZH.big`, `SpeechEnglishZH.big`, `MusicZH.big`.

    py tools/retail_big.py --list SpeechEnglish.big            entries of an archive (name, size)
    py tools/retail_big.py --count                              entry counts of every archive of both installs
    py tools/retail_big.py --extract INI.big "Data\\INI\\Eva.ini" OUTFILE"""
import argparse
import pathlib
import struct
import sys

BASE = pathlib.Path(__import__("os").environ.get("GENERALS_INSTALLS", "<set this: GENERALS_INSTALLS>"))
INSTALLS = {"G": BASE / "Command and Conquer Generals", "Z": BASE / "Command & Conquer Generals Zero Hour"}
_cache = {}


def archive_path(name: str) -> pathlib.Path:
    for d in INSTALLS.values():
        p = d / name
        if p.exists():
            return p
    raise FileNotFoundError(name)


def index(name: str):
    """{entry name (backslash path): (offset, size)} of an archive, read from its header only."""
    if name in _cache:
        return _cache[name]
    p = archive_path(name)
    with open(p, "rb") as f:
        hdr = f.read(16)
        if hdr[:4] not in (b"BIGF", b"BIG4"):
            raise ValueError("%s is not a BIG archive" % name)
        count = struct.unpack(">I", hdr[8:12])[0]
        out = {}
        for _ in range(count):
            off, size = struct.unpack(">II", f.read(8))
            nm = b""
            while True:
                c = f.read(1)
                if c == b"\0":
                    break
                nm += c
            out[nm.decode("latin1")] = (off, size)
    _cache[name] = out
    return out


def read(name: str, entry: str) -> bytes:
    off, size = index(name)[entry]
    with open(archive_path(name), "rb") as f:
        f.seek(off)
        return f.read(size)


def find(name: str, base_name: str):
    """The entry whose file name (after the last backslash) equals base_name, case-insensitive; None if absent."""
    low = base_name.lower()
    for k in index(name):
        if k.split("\\")[-1].lower() == low:
            return k
    return None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--list")
    ap.add_argument("--count", action="store_true")
    ap.add_argument("--extract", nargs=3, metavar=("ARCHIVE", "ENTRY", "OUT"))
    a = ap.parse_args()
    if a.count:
        for d in INSTALLS.values():
            for p in sorted(d.glob("*.big")):
                try:
                    print("%-32s %-22s %6d entries" % (d.name[-14:], p.name, len(index(p.name))))
                except Exception as e:
                    print(p.name, "ERR", e)
    if a.list:
        for k, (o, s) in sorted(index(a.list).items()):
            print("%8d %s" % (s, k))
    if a.extract:
        arc, ent, out = a.extract
        pathlib.Path(out).write_bytes(read(arc, ent))
        print("wrote", out)
    return 0


if __name__ == "__main__":
    sys.exit(main())
