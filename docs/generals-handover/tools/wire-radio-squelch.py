"""wire-radio-squelch.py. The radio click Zero Hour puts before and after every air unit voice line. Offline, yaml and new clip files only.

    GENERALS_ARCH=<tree> py -I tools/wire-radio-squelch.py --check | --apply | --verify | --revert | --ab OUTDIR

Retail (ZeroHour/Data/INI/Voice.ini): 63 AudioEvents carry `Attack = gradio1a gradio1b gradio1c gradio1d gradio1e gradio1f` and `Decay = gradio3a gradio3b gradio3c gradio3d gradio3e` (RaptorVoiceSelect 356, MigVoiceSelect 1668,
SpectreGunshipVoiceSelect 5044, ChinookVoiceCombatDrop 580 and so on; AuroraBomberVoiceCreate 637 states Attack twice, the second line, without the commented gradio1g, wins). The game plays one attack clip, then the voice clip, then one
decay clip, picked at random each time. Every one is an air unit: Raptor, King Raptor, Comanche, Chinook, Combat Chinook, Aurora, Fuel Air Aurora, Stealth, Mig, Spectre. No other INI names a gradio clip. (HijackDriver, Voice.ini, has `Attack = ihijweaa`, a single clip of its own: not part of this tool.)
The engine has no such field (SoundInfo.cs: a voice is a list of single clip names), and the 11 gradio clips (Audio.big, RIFF IMA ADPCM, 22050 Hz mono, 0.07 to 0.34 s) are in no pack folder.

What this tool does, all in the Generals files and nothing shipped changed:
  1. For every clip a voice set key lists that is a Sounds clip of one of those events and has a file bits/generals/<clip>.aud, it writes a NEW file bits/generals/<clip>_rq.aud: that clip with one attack clip in front and one
     decay clip behind it, decoded and encoded again in the shipped layout (Westwood .aud, type 99 IMA ADPCM, 22050 Hz, 16 bit mono, 512 byte chunks; the decoder and encoder follow the engine's AudReader and ImaAdpcmReader to the
     bit; a shipped clip decoded and encoded again without an attack is the same file's size and 114 to 120 dB from itself). The shipped <clip>.aud is never opened for writing.
  2. USA/yaml/voices_radio_squelch.yaml, registered as the LAST line of Voices: in USA/content.yaml, states for each voice set key that lists such clips the same list with those clips replaced by <clip>_rq (a key's value is replaced as a whole when a
     set is stated again; a clip without a file, see below, keeps its name). Run it after every other voice tool: a tool that rewrites one of these keys later would take the squelch out again, and --verify says so.
  Picks: the attack and the decay of each clip are drawn with the fixed seed 20261211 from shuffled decks (every attack clip is used before one repeats, likewise the decay clips), over the clip names in order, so clips next to each other
  in a key get different clicks and the whole set varies the way retail's random pick does. One click pair per clip is fixed in the file (retail picks again at every play): that is the one difference to retail.
Clips left alone, with the reason printed by --check: the clips of those events that have no file in bits/generals (the Spectre Gunship, the Fuel Air Aurora, one Aurora upgrade line and the Stealth Fighter "a2" attack set: 33 names), and any clip that is also in a Voice.ini event
without Attack (ambiguous). A key that lists both keeps the missing names as they are.
--check prints the plan, the bytes added and the free space of the tree's drive and writes nothing. --apply refuses when the tool's files are there already, when a source clip is missing or not a type 99 .aud, or when a backup is pending; it backs
content.yaml up (backup_key, rule 24: every intended sha1 and apply.pending on disk before the first tree write, one os.replace per file), writes the new clips, the yaml and content.yaml, and runs its own verify. --verify checks: every new clip equals
the clip the tool bakes now, walks as an .aud (header sizes, chunk headers, decodes to exactly attack + voice + decay samples), the shipped clips are byte for byte what the backup recorded, the yaml is the text this tool writes on the sets as the other files merge them
(the check ignores this tool's own file), the file is registered last, content.yaml equals the backup but for the line. --revert restores content.yaml and removes the new files (also after a killed apply or revert).
--ab OUTDIR writes three pairs of WAV files for a listening test (A: the three clips decoded and joined as retail plays them; B: the baked clip decoded) and a text with the picks and the sample counts; it writes nothing in the tree.
Env hold for the live archive: RADIOSQ_LIVE_HOLD."""
import argparse
import hashlib
import importlib.util
import os
import pathlib
import random
import re
import shutil
import struct
import sys
from array import array

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import backup_key  # noqa: E402
import retail_big as rb  # noqa: E402

P = pathlib.Path(__file__).resolve().parent.parent
_spec = importlib.util.spec_from_file_location("fix_voice_derived_sets_r24", P / "tools/fix-voice-derived-sets-r24.py")
DS = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(DS)
RA = DS.RA
LIVE = RA.LIVE

SEED = 20261211
INI = pathlib.Path((__import__("os").environ.get("GENERALS_INI", "<set this: GENERALS_INI>") + '/ZeroHour/Data/INI/Voice.ini'))
BIGS = ("Audio.big", "AudioEnglish.big", "AudioEnglishZH.big", "AudioZH.big")
BACKUP = P / "roster/_work/radio-squelch-backup"
PACK = "mods/cameo/ContentPacks/Generals/USA"
CONTENT = PACK + "/content.yaml"
YF = PACK + "/yaml/voices_radio_squelch.yaml"
YREL = "Generals/USA/yaml/voices_radio_squelch.yaml"
YLINE = "\tContentPacks|Generals/USA/yaml/voices_radio_squelch.yaml"
BITS = "mods/cameo/bits/generals"
SUFFIX = "_rq"
HDR_Y = ("# The radio click of Zero Hour's air unit voices (Voice.ini Attack = gradio1a-f, Decay = gradio3a-e on 63 events): each clip below is the shipped clip with one attack clip before and one decay clip after it\n"
         "# (new files <clip>_rq.aud in bits/generals; the shipped clips are untouched). tools/wire-radio-squelch.py, 2026-12-11. Run after every other voice tool.\n")

# ---------------------------------------------------------------- IMA ADPCM codec (the engine's decoder; an encoder that picks the nearest value of that decoder)
STEP = [7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408,
        449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845,
        8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767]
ADJ = (-1, -1, -1, -1, 2, 4, 6, 8)


def _dec(nib, idx, cur):
    """the engine's ImaAdpcmReader.DecodeImaAdpcmSample, exactly"""
    b = nib & 7
    s = STEP[idx]
    d = s * b // 4 + s // 8
    cur += -d if nib & 8 else d
    cur = 32767 if cur > 32767 else -32768 if cur < -32768 else cur
    idx += ADJ[b]
    idx = 0 if idx < 0 else 88 if idx > 88 else idx
    return cur, idx


def decode_aud(d):
    """Westwood .aud, type 99 (IMA ADPCM), 16 bit mono, as the engine's AudReader reads it -> (rate, array('h'))"""
    rate, dsize, osize, flags, fmt = struct.unpack("<HIIBB", d[:12])
    if fmt != 99 or flags != 2:
        raise ValueError("not an IMA aud, 16 bit mono: flags %d format %d" % (flags, fmt))
    out = array("h")
    idx = cur = 0
    p = 12
    left = dsize
    base = 0
    while left > 0:
        csz, osz, tag = struct.unpack("<HHI", d[p:p + 8])
        if tag != 0xdeaf:
            raise ValueError("bad chunk header")
        for b in d[p + 8:p + 8 + csz]:
            cur, idx = _dec(b & 15, idx, cur)
            out.append(cur)
            base += 2
            if base < osize:
                cur, idx = _dec(b >> 4, idx, cur)
                out.append(cur)
                base += 2
        p += 8 + csz
        left -= 8 + csz
    return rate, out


def decode_wav(d):
    """RIFF WAVE, IMA ADPCM (0x11) mono, as the engine's WavReader reads it (blocks, the fact chunk count) -> (rate, array('h')); plain PCM 16 mono also read"""
    if d[:4] != b"RIFF" or d[8:12] != b"WAVE":
        raise ValueError("not RIFF WAVE")
    p = 12
    fmt = fact = data = None
    while p + 8 <= len(d):
        cid, sz = d[p:p + 4], struct.unpack("<I", d[p + 4:p + 8])[0]
        body = d[p + 8:p + 8 + sz]
        if cid == b"fmt ":
            fmt = struct.unpack("<HHIIHH", body[:16])
        elif cid == b"fact":
            fact = struct.unpack("<I", body[:4])[0]
        elif cid == b"data":
            data = body
        p += 8 + sz + (sz & 1)
    tag, ch, rate, _, align, bits = fmt
    if ch != 1:
        raise ValueError("expected mono")
    out = array("h")
    if tag == 1:
        if bits != 16:
            raise ValueError("expected 16 bit PCM")
        out.frombytes(data[:len(data) // 2 * 2])
        return rate, out
    if tag != 0x11:
        raise ValueError("format %d not handled" % tag)
    for bs in range(0, len(data) - len(data) % align, align):
        blk = data[bs:bs + align]
        cur = struct.unpack("<h", blk[:2])[0]
        idx = blk[2]
        out.append(cur)
        for b in blk[4:]:
            cur, idx = _dec(b & 15, idx, cur)
            out.append(cur)
            cur, idx = _dec(b >> 4, idx, cur)
            out.append(cur)
    if fact is not None:
        del out[fact:]
    return rate, out


def _enc_one(target, idx, cur):
    """the nibble whose decoded value is nearest the target (tried against the engine's own decode): returns (nibble, cur, idx)"""
    diff = target - cur
    s = STEP[idx]
    sign = 8 if diff < 0 else 0
    m = -diff if diff < 0 else diff
    b0 = ((m - s // 8) * 4 + s // 2) // s if m > s // 8 else 0
    best = None
    b0 = 0 if b0 < 0 else 7 if b0 > 7 else b0
    for b in (b0 - 1, b0, b0 + 1):
        if b < 0 or b > 7:
            continue
        d = s * b // 4 + s // 8
        c = cur + (-d if sign else d)
        c = 32767 if c > 32767 else -32768 if c < -32768 else c
        e = abs(c - target)
        if best is None or e < best[0]:
            best = (e, b, c)
    _, b, c = best
    i = idx + ADJ[b]
    i = 0 if i < 0 else 88 if i > 88 else i
    return sign | b, c, i


def encode_aud(rate, pcm, chunk=512):
    """16 bit mono IMA aud in the layout of the shipped voice clips (chunks of 512 bytes, state carried across chunks, first sample from state 0)"""
    n = len(pcm)
    nib = []
    cur = idx = 0
    for x in pcm:
        c, cur, idx = _enc_one(x, idx, cur)
        nib.append(c)
    if n & 1:
        nib.append(0)
    body = bytes(nib[i] | (nib[i + 1] << 4) for i in range(0, len(nib), 2))
    out = bytearray(struct.pack("<HIIBB", rate, 0, n * 2, 2, 99))
    for i in range(0, len(body), chunk):
        part = body[i:i + chunk]
        osz = len(part) * 4
        out += struct.pack("<HHI", len(part), osz, 0xdeaf) + part
    struct.pack_into("<I", out, 2, len(out) - 12)
    return bytes(out)


def pcm_wav(rate, pcm):
    b = pcm.tobytes()
    return b"RIFF" + struct.pack("<I", 36 + len(b)) + b"WAVEfmt " + struct.pack("<IHHIIHH", 16, 1, 1, rate, rate * 2, 2, 16) + b"data" + struct.pack("<I", len(b)) + b



def sha(b):
    return hashlib.sha1(b).hexdigest()


def tree(write):
    t = os.environ.get("GENERALS_ARCH") or sys.exit("REFUSED: set GENERALS_ARCH")
    t = pathlib.Path(t)
    if write and t.resolve() == LIVE.resolve() and not os.environ.get("RADIOSQ_LIVE_HOLD"):
        sys.exit("REFUSED: this tool never writes the live archive (a live hold sets RADIOSQ_LIVE_HOLD=<hold name>)")
    return t


def bk(t):
    return backup_key.folder(BACKUP, t)


# ---------------------------------------------------------------- retail
def retail_events():
    """{event: {"Sounds": [...], "Attack": [...], "Decay": [...]}} from Voice.ini (a field stated twice in a block: the last wins)"""
    ev, cur = None, None
    out = {}
    for raw in INI.read_text(encoding="latin-1").split("\n"):
        l = raw.split(";")[0].strip()
        m = re.match(r"AudioEvent\s+(\S+)$", l)
        if m:
            ev = m.group(1)
            cur = out.setdefault(ev, {"Sounds": [], "Attack": [], "Decay": []})
            continue
        m = re.match(r"(Sounds|Attack|Decay)\s*=\s*(.*)$", l)
        if m and cur is not None:
            cur[m.group(1)] = m.group(2).split()
    return out


def retail_clip(name):
    for big in BIGS:
        f = rb.find(big, name + ".wav")
        if f:
            return rb.read(big, f)
    return None


def classify():
    """(info, problems): info = {events, wrap {clip: (events)}, ambiguous [clips], attack [names], decay [names]}"""
    ev = retail_events()
    wrap_ev = {k: v for k, v in ev.items() if v["Attack"] and v["Attack"][0].startswith("gradio")}
    bad = []
    att = sorted({tuple(v["Attack"]) for v in wrap_ev.values()})
    dec = sorted({tuple(v["Decay"]) for v in wrap_ev.values()})
    if len(att) != 1 or len(dec) != 1:
        bad.append("the Attack or Decay lists differ between events (%d, %d lists)" % (len(att), len(dec)))
        return None, bad
    wrap = {}
    for k, v in wrap_ev.items():
        for c in v["Sounds"]:
            wrap.setdefault(c, []).append(k)
    other = {c for k, v in ev.items() if k not in wrap_ev for c in v["Sounds"]}
    amb = sorted(c for c in wrap if c in other)
    return {"events": wrap_ev, "wrap": wrap, "ambiguous": amb, "attack": list(att[0]), "decay": list(dec[0])}, bad


def sq_clips(t, info):
    """(sorted clip names that get a baked file, [names with no file], [names ambiguous])"""
    ok, nofile = [], []
    for c in sorted(info["wrap"]):
        if c in info["ambiguous"]:
            continue
        if (t / BITS / (c + ".aud")).is_file():
            ok.append(c)
        else:
            nofile.append(c)
    return ok, nofile


def picks(info):
    """{clip: (attack name, decay name)} for every wrapped clip name of the retail data, from the fixed seed (independent of the pack's state)"""
    names = sorted(info["wrap"])
    out = {}
    for lst, rng, slot in ((info["attack"], random.Random(SEED), 0), (info["decay"], random.Random(SEED + 1), 1)):
        deck = []
        for c in names:
            if not deck:
                deck = list(lst)
                rng.shuffle(deck)
            out.setdefault(c, [None, None])[slot] = deck.pop()
    return {c: tuple(v) for c, v in out.items()}


_cache = {}


def sq_pcm(name):
    if name not in _cache:
        d = retail_clip(name)
        if d is None:
            raise FileNotFoundError("retail clip %s.wav is in none of %s" % (name, ", ".join(BIGS)))
        _cache[name] = decode_wav(d)
    return _cache[name]


def bake(t, clip, pk):
    """(aud bytes, samples (attack, voice, decay), voice pcm)"""
    src = (t / BITS / (clip + ".aud")).read_bytes()
    # a clip another tool installed from the retail archives is a RIFF wav named .aud (the engine reads both); 2026-12-11, found by the stacked offline run (the supplies-depleted Chinook clips)
    rate, v = decode_wav(src) if src[:4] == b"RIFF" else decode_aud(src)
    ra, a = sq_pcm(pk[clip][0])
    rd, d = sq_pcm(pk[clip][1])
    if not (rate == ra == rd == 22050):
        raise ValueError("%s: sample rates %d, %d, %d (22050 expected)" % (clip, ra, rate, rd))
    pcm = array("h", a)
    pcm.extend(v)
    pcm.extend(d)
    return encode_aud(rate, pcm), (len(a), len(v), len(d)), v


# ---------------------------------------------------------------- pack plan
def plan(t, nodes, info):
    """({set: [(key, old codes, new codes)]}, left alone {key text: clips})"""
    ok, nofile = sq_clips(t, info)
    okset = set(ok)
    rows = {}
    left = {}
    for n in nodes.values():
        v = n.child("Voices")
        if v is None:
            continue
        for c in v.children:
            codes = [x.strip() for x in c.value.split(",") if x.strip()] if c.value else []
            if not any(x in info["wrap"] for x in codes):
                continue
            new = [x + SUFFIX if x in okset else x for x in codes]
            rest = [x for x in codes if x in info["wrap"] and x not in okset]
            if rest:
                left["%s %s" % (n.key, c.key)] = rest
            if new != codes:
                rows.setdefault(n.key, []).append((c.key, codes, new))
    return rows, left


def ytext(rows):
    out = [HDR_Y.rstrip("\n")]
    for s, ks in rows.items():
        out.append("%s:\n\tVoices:" % s)
        for k, old, new in ks:
            out.append("\t\t%s: %s" % (k, ", ".join(new)))
    return "\n".join(out) + "\n"


def used(rows):
    return sorted({x[:-len(SUFFIX)] for ks in rows.values() for _, _, new in ks for x in new if x.endswith(SUFFIX)})


def walk_aud(d, nsamp):
    """problems of an .aud against the engine's reader: header sizes, chunk headers, the decoded sample count"""
    bad = []
    if len(d) < 12:
        return ["shorter than the header"]
    rate, dsize, osize, flags, fmt = struct.unpack("<HIIBB", d[:12])
    if (rate, flags, fmt) != (22050, 2, 99):
        bad.append("header rate %d flags %d format %d" % (rate, flags, fmt))
    if dsize != len(d) - 12:
        bad.append("data size %d, file has %d after the header" % (dsize, len(d) - 12))
    if osize != nsamp * 2:
        bad.append("output size %d, expected %d" % (osize, nsamp * 2))
    p = 12
    while p < len(d):
        if p + 8 > len(d):
            bad.append("chunk header cut off")
            break
        csz, osz, tag = struct.unpack("<HHI", d[p:p + 8])
        if tag != 0xdeaf or osz != csz * 4:
            bad.append("chunk at %d: tag %x, sizes %d/%d" % (p, tag, csz, osz))
        p += 8 + csz
    if p != len(d):
        bad.append("chunks end at %d of %d" % (p, len(d)))
    return bad


def snr(a, b):
    num = sum(x * x for x in a)
    den = sum((x - y) ** 2 for x, y in zip(a, b))
    import math
    return 99.0 if den == 0 else 10 * math.log10(num / den) if num else 0.0


def build(t, nodes, info):
    """everything --check, --apply and --verify need: (problems, rows, left, files {rel: bytes}, stats)"""
    bad = []
    rows, left = plan(t, nodes, info)
    pk = picks(info)
    files = {}
    stats = {"src": 0, "new": 0, "snr": [], "n": 0}
    for c in used(rows):
        data, parts, voice = bake(t, c, pk)
        rel = "%s/%s%s.aud" % (BITS, c, SUFFIX)
        files[rel] = data
        sz = (t / BITS / (c + ".aud")).stat().st_size
        stats["src"] += sz
        stats["new"] += len(data)
        stats["n"] += 1
        rate, back = decode_aud(data)
        a, v, d = parts
        if len(back) != a + v + d:
            bad.append("%s: decodes to %d samples, expected %d" % (c, len(back), a + v + d))
        stats["snr"].append((snr(voice, back[a:a + v]), c))
        bad += ["%s: %s" % (c, x) for x in walk_aud(data, a + v + d)]
    return bad, rows, left, files, stats


def free(t):
    return shutil.disk_usage(str(t)).free


def nodes_without_mine(t):
    m, R = RA.rules(t)
    return DS.merged_nodes(t, m, skip=(YREL,)), DS.merged_nodes(t, m)


def cmd_check(t):
    info, bad = classify()
    if info is None:
        print("PROBLEM:", "; ".join(bad))
        return 1
    ok, nofile = sq_clips(t, info)
    print("retail: %d events with Attack/Decay (Voice.ini), %d distinct voice clip names, attack clips %s, decay clips %s" % (len(info["events"]), len(info["wrap"]), " ".join(info["attack"]), " ".join(info["decay"])))
    for n in info["attack"] + info["decay"]:
        d = retail_clip(n)
        print("  %s: %s" % (n, "NOT in the retail archives" if d is None else "%d bytes, %d samples" % (len(d), len(sq_pcm(n)[1]))))
        if d is None:
            bad.append(n + " missing")
    print("clips with a file in bits/generals: %d; without a file (left alone): %d: %s" % (len(ok), len(nofile), " ".join(nofile)))
    print("ambiguous (also in an event without Attack, left alone): %d %s" % (len(info["ambiguous"]), " ".join(info["ambiguous"])))
    mine, theirs = nodes_without_mine(t)
    pb, rows, left, files, st = build(t, mine, info)
    bad += pb
    print("voice set keys rewritten: %d keys in %d sets; clips baked: %d" % (sum(len(v) for v in rows.values()), len(rows), st["n"]))
    for s, ks in rows.items():
        print("  %-28s %s" % (s, ", ".join("%s(%d)" % (k, len(new)) for k, _, new in ks)))
    unl = [c for c in ok if c not in used(rows)]
    ev = {}
    for c in unl:
        ev.setdefault(info["wrap"][c][0], []).append(c)
    print("clips with a file that no voice set key lists in this tree (no change possible; a voice tool that adds the key has to run first): %d, by retail event: %s" % (len(unl), "; ".join("%s %d" % (k, len(v)) for k, v in sorted(ev.items()))))
    for k, v in left.items():
        print("  key %s keeps %d clip name(s) without a file: %s" % (k, len(v), " ".join(v)))
    print("bytes: shipped clips used %d, new files %d, added %d (%.2f MB); %d new files + 1 yaml; free space on the tree's drive %.2f GB" % (st["src"], st["new"], st["new"], st["new"] / 1048576.0, len(files), free(t) / 1e9))
    s = sorted(st["snr"])
    if s:
        print("voice part after the re-encode, SNR against the shipped clip: lowest %.1f dB (%s), median %.1f dB, highest %.1f dB" % (s[0][0], s[0][1], s[len(s) // 2][0], s[-1][0]))
    pk = picks(info)
    print("picks (fixed seed %d), first 12 of %d clips: %s" % (SEED, st["n"], "; ".join("%s=%s+%s" % (c, pk[c][0][-2:], pk[c][1][-2:]) for c in used(rows)[:12])))
    for x in bad:
        print("  PROBLEM:", x)
    if bad:
        return 1
    if not rows:
        print("nothing to change here")
        return 1
    print("would write %d files, the yaml %s (%d lines) and register it last under Voices: in %s" % (len(files), YF, ytext(rows).count("\n"), CONTENT))
    return 0


def cmd_apply(t):
    b = bk(t)
    if backup_key.pending(b):
        print("REFUSED: " + backup_key.PENDING_TEXT + " (nothing touched)")
        return 2
    raw = (t / CONTENT).read_bytes()
    if (t / YF).exists() or YLINE.encode() in raw or any((t / BITS).glob("*" + SUFFIX + ".aud")):
        print("REFUSED: already applied here (nothing touched)")
        return 2
    info, bad = classify()
    if info is None:
        print("REFUSED:", "; ".join(bad), "(nothing touched)")
        return 2
    mine, theirs = nodes_without_mine(t)
    pb, rows, left, files, st = build(t, mine, info)
    bad += pb
    if not rows:
        bad.append("no voice set key lists a squelched clip")
    if bad:
        print("REFUSED:", "; ".join(bad[:6]), "(nothing touched)")
        return 2
    if free(t) < st["new"] * 3 + 50 * 1048576:
        print("REFUSED: %d bytes free on the drive of the tree, %d needed (nothing touched)" % (free(t), st["new"] * 3))
        return 2
    backup_key.fresh(b)
    (b / "files").mkdir(parents=True, exist_ok=True)
    (b / "files" / "content.yaml").write_bytes(raw)
    (b / "files" / "sources.sha1").write_text("".join("%s %s\n" % (sha((t / BITS / (c + ".aud")).read_bytes()), c) for c in used(rows)), encoding="utf-8", newline="\n")
    (b / "files" / "sets-before.txt").write_text("".join(DS.render(mine[s]) for s in rows), encoding="utf-8", newline="\n")
    backup_key.record(b, {"content.yaml": t / CONTENT})
    nl = "\r\n" if b"\r\n" in raw else "\n"
    lines = raw.decode("utf-8").split(nl)
    s, e = RA.block(lines, "Voices:")
    lines.insert(e + 1, YLINE)
    writes = [(rel, files[rel]) for rel in sorted(files)] + [(YF, ytext(rows).encode("utf-8")), (CONTENT, nl.join(lines).encode("utf-8"))]
    backup_key.pack_write(b, t, writes)
    print("applied: %d clips, %s, registered last under Voices:; backup %s" % (len(files), YF, b))
    return backup_key.selfcheck(b, lambda: cmd_verify(t))


def cmd_verify(t):
    b = bk(t)
    bad = []
    if backup_key.unconfirmed(b):
        print("  PROBLEM: NOT confirmed: " + backup_key.PENDING_TEXT)
        bad.append("apply.pending: the apply did not finish its own check")
    if not (t / YF).is_file():
        bad.append("%s is missing" % YF)
    raw = (t / CONTENT).read_bytes()
    nl = "\r\n" if b"\r\n" in raw else "\n"
    lines = raw.decode("utf-8").split(nl)
    s, e = RA.block(lines, "Voices:")
    if YLINE not in lines[s:e + 1]:
        bad.append("%s not registered under Voices:" % YLINE.strip())
    elif lines[e] != YLINE:
        bad.append("%s registered but not the last Voices: line" % YLINE.strip())
    bc = b / "files" / "content.yaml"
    if bc.is_file() and [l for l in lines if l != YLINE] != bc.read_bytes().decode("utf-8").split(nl):
        bad.append("content.yaml differs from the backup by more than the registration line")
    info, cb = classify()
    bad += cb
    if info is not None and not bad:
        mine, theirs = nodes_without_mine(t)
        pb, rows, left, files, st = build(t, mine, info)
        bad += pb
        if (t / YF).is_file() and (t / YF).read_text(encoding="utf-8") != ytext(rows):
            bad.append("%s is not the text this tool writes on the sets as the other files merge them (a voice tool that ran after it?)" % YF)
        for rel, data in files.items():
            p = t / rel
            if not p.is_file():
                bad.append("%s is missing" % rel)
            elif p.read_bytes() != data:
                bad.append("%s is not the clip this tool bakes" % rel)
        have = sorted(x.name for x in (t / BITS).glob("*" + SUFFIX + ".aud"))
        if have != sorted(pathlib.Path(r).name for r in files):
            bad.append("the %s files in bits/generals are not the planned %d (%d found)" % (SUFFIX, len(files), len(have)))
        sh = b / "files" / "sources.sha1"
        if sh.is_file():
            for ln in sh.read_text(encoding="utf-8").split("\n"):
                if ln.strip():
                    h, c = ln.split(" ", 1)
                    p = t / BITS / (c + ".aud")
                    if not p.is_file() or sha(p.read_bytes()) != h:
                        bad.append("shipped clip %s.aud changed (it must not)" % c)
        sb = b / "files" / "sets-before.txt"
        if sb.is_file():
            # the sets as they merge now equal the ones before, key for key, except the rewritten keys
            now = {n.key: n for n in theirs.values()}
            for s0, ks in rows.items():
                node = now.get(s0)
                for k, old, new in ks:
                    if node is None or DS.codes_of(node, k) != new:
                        bad.append("%s %s does not list the squelched clips" % (s0, k))
            if sb.read_text(encoding="utf-8") != "".join(DS.render(mine[s0]) for s0 in rows):
                bad.append("the sets as the other files merge them changed since the apply")
    for x in bad:
        print("  PROBLEM:", x)
    print("PASS" if not bad else "FAIL")
    return 1 if bad else 0


def cmd_revert(t):
    b = bk(t)
    rc, text = backup_key.pack_revert(b, t, {CONTENT: b / "files" / "content.yaml"})   # also the way back after a killed apply or a killed revert
    if rc:
        print("REFUSED: " + text)
        return rc
    ok, text = backup_key.restored(b, {"content.yaml": t / CONTENT})
    if not ok:
        print("FAIL: revert not byte equal;", text)
        return 1
    left = sorted(x.name for x in (t / BITS).glob("*" + SUFFIX + ".aud"))
    if left or (t / YF).exists():
        print("FAIL: files left after the revert:", left[:3], (t / YF).exists())
        return 1
    print("reverted; content.yaml equal to the backup, the new clips and the yaml removed")
    return 0


def cmd_ab(t, out):
    info, bad = classify()
    if info is None:
        print("PROBLEM:", "; ".join(bad))
        return 1
    out = pathlib.Path(out)
    if (t / "mods").resolve() in out.resolve().parents:
        sys.exit("REFUSED: write the listening files outside the tree")
    out.mkdir(parents=True, exist_ok=True)
    pk = picks(info)
    txt = ["Radio squelch listening pairs (tools/wire-radio-squelch.py --ab, fixed seed %d)." % SEED,
           "A = retail order built from the INI rule: attack clip, voice clip, decay clip, each decoded and joined with no gap and written as 16 bit PCM.",
           "B = the baked file bits/generals/<clip>_rq.aud, decoded by the engine's own algorithm and written as 16 bit PCM. The two should sound the same; B has been through one more ADPCM step.", ""]
    for c in ("vrapsea", "vcomata", "vchidra"):
        data, parts, voice = bake(t, c, pk)
        a, v, d = parts
        chain = array("h", sq_pcm(pk[c][0])[1])
        chain.extend(voice)
        chain.extend(sq_pcm(pk[c][1])[1])
        _, back = decode_aud(data)
        (out / ("%s_A_retail-chain.wav" % c)).write_bytes(pcm_wav(22050, chain))
        (out / ("%s_B_baked.wav" % c)).write_bytes(pcm_wav(22050, back))
        txt.append("%s: attack %s (%d samples), voice %d samples, decay %s (%d samples); chain %.3f s; baked file %d bytes (the shipped clip %d bytes); SNR of B against A over the whole chain %.1f dB"
                   % (c, pk[c][0], a, v, pk[c][1], d, len(chain) / 22050.0, len(data), (t / BITS / (c + ".aud")).stat().st_size, snr(chain, back)))
    (out / "AB-README.txt").write_text("\n".join(txt) + "\n", encoding="utf-8", newline="\n")
    print("\n".join(txt))
    print("written to", out)
    return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    for f in ("--check", "--apply", "--verify", "--revert"):
        g.add_argument(f, action="store_true")
    g.add_argument("--ab", metavar="OUTDIR")
    a = ap.parse_args()
    t = tree(a.apply or a.revert)
    print("tree", t)
    if a.ab:
        sys.exit(cmd_ab(t, a.ab))
    sys.exit((cmd_check if a.check else cmd_apply if a.apply else cmd_verify if a.verify else cmd_revert)(t))


if __name__ == "__main__":
    main()
