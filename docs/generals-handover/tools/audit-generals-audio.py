#!/usr/bin/env python3
"""W1b: Generals audio parity audit (read-only).

Walks the resolved ruleset and reports every Speech-pool notification a
Generals player can trigger, whether the <prefix><clip>.aud it resolves to
exists in a mounted dir, and which ZH EVA wav covers it.

Surfaces: support powers (NukePower/AirstrikePower/ParatroopersPower/
GrantExternalConditionPower/ProduceActorPower/PlaceBuildingPower/
ClassicAirstrikePower), production queues, and player-level EVA traits on
the shared Player actor.

    py tools/audit-generals-audio.py            # human-readable report
    py tools/audit-generals-audio.py --json     # machine-readable
"""
from __future__ import annotations

import argparse
import json
import pathlib
import re
import sys

ARCHIVE = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Cameo-mod (archive)")
sys.path.insert(0, str(ARCHIVE / "tools" / "audit"))
import miniyaml  # noqa: E402

MOD_YAML = ARCHIVE / "mods" / "cameo" / "mod.yaml"
NOTIF_YAML = ARCHIVE / "mods" / "cameo" / "audio" / "notifications.yaml"
PACK_NOTIF = (ARCHIVE / "mods" / "cameo" / "ContentPacks" / "Generals" / "USA"
              / "yaml" / "notifications.yaml")
ZH_SPEECH_INI = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Generals Extracted\ZeroHour\Data\INI\Speech.ini")
BIG_INDEX = pathlib.Path(__file__).with_name("bigindex-zh-speech.json")

GEN_PREFIXES = ("usa_", "ch_", "gla_")

# trait base names that carry support-power notification fields
POWER_TRAITS = {
    "NukePower", "AirstrikePower", "ClassicAirstrikePower",
    "ParatroopersPower", "ProduceActorPower",
    "GrantExternalConditionPower", "PlaceBuildingPower",
    "IonCannonPower", "ChronoshiftPower", "TeleportPower",
    "DropPodsPower", "GpsPower", "SpawnActorPower",
    "AttackOrderPower", "EMPPulsePower", "SupportPower",
    "PeriodicProducer", "ChronospowerPower", "DetonateWeaponPower",
}
FIELD_RE = re.compile(
    r"(SpeechNotification|Notification|Audio|Sound)$", re.I)
TEXT_RE = re.compile(r"(Text|Flash|Caption|Tooltip|Description)", re.I)


def field_kind(key):
    """speech-id | sound-file | skip"""
    if TEXT_RE.search(key):
        return "skip"
    if FIELD_RE.search(key):
        if key.lower().endswith("sound"):
            return "sound-file"
        return "speech-id"
    return None


def child(n, k):
    if n is None:
        return None
    for c in n.children:
        if c.key.lstrip("-").split("@")[0] == k:
            return c
    return None


def speech_pool():
    """Merged Speech.{Prefixes, Notifications, DisablePrefixes} across yaml."""
    prefixes, notifs, disable = {}, {}, set()
    for f in (NOTIF_YAML, PACK_NOTIF):
        if not f.exists():
            continue
        for top in miniyaml.load(f):
            if top.key.lower() != "speech":
                continue
            p = child(top, "Prefixes")
            if p:
                for c in p.children:
                    prefixes[c.key] = (c.value or "").strip()
            n = child(top, "Notifications")
            if n:
                for c in n.children:
                    notifs[c.key] = [
                        x.strip() for x in (c.value or "").split(",")
                        if x.strip()]
            d = child(top, "DisablePrefixes")
            if d:
                for c in d.children:
                    disable.add((c.value or c.key).strip())
    return prefixes, notifs, disable


def mounted_dirs():
    out = []
    # the pack's own content.yaml adds the late mount `~cameo|bits/generals/eva` (a FileSystem merge, mounted after mod.yaml's); read it the way the
    # engine merges it
    pack = ARCHIVE / "mods" / "cameo" / "ContentPacks" / "Generals" / "USA" / "content.yaml"
    for top in list(miniyaml.load(MOD_YAML)) + (list(miniyaml.load(pack)) if pack.exists() else []):
        if top.key != "FileSystem":
            continue
        sp = child(top, "SystemPackages")
        if sp is None:
            continue
        for c in sp.children:
            key = c.key.lstrip("~")
            if "|" in key:
                pkg, _, rest = key.partition("|")
                if pkg == "cameo" and rest:
                    out.append(ARCHIVE / "mods" / "cameo" / rest)
            else:
                out.append(ARCHIVE / "mods" / "cameo")
    return [d for d in out if d.is_dir()]


def file_index(dirs):
    idx = {}
    for d in dirs:
        for f in d.iterdir():
            if f.is_file():
                idx.setdefault(f.name.lower(), []).append(
                    str(d.relative_to(ARCHIVE / "mods" / "cameo")))
    return idx


def zh_speech_map():
    """EvaUSA_*/EvaChina_*/EvaGLA_* DialogEvent -> wav filename."""
    out = {}
    cur = None
    for line in ZH_SPEECH_INI.read_text(errors="replace").splitlines():
        m = re.match(r"\s*DialogEvent\s+(Eva\w+)", line)
        if m:
            cur = m.group(1)
            continue
        m = re.match(r"\s*Filename\s*=\s*(\S+)", line)
        if m and cur:
            out[cur] = m.group(1).lower()
            cur = None
    return out


def zh_files():
    if BIG_INDEX.exists():
        data = json.loads(BIG_INDEX.read_text())
        return set().union(*[set(v) for v in data.values()])
    return set()


def notif_fields(node):
    """Leaf fields whose key looks audio/notification-bearing."""
    out = []
    for c in node.children:
        if c.value is not None and FIELD_RE.search(c.key):
            out.append((c.key, c.value.strip()))
    return out


def resolve_clip(stem, prefix, disable, idx):
    """Return (candidate, found_in) for one stem under one prefix."""
    if stem in disable:
        cand = f"{stem}.aud"
    else:
        cand = f"{prefix}{stem}.aud"
    hits = idx.get(cand.lower(), [])
    return cand, hits


def status_for_id(nid, prefix, notifs, disable, idx):
    """-> (stems, [per-stem status], overall) for one notification id."""
    if nid not in notifs:
        return [], [], "undeclared-id"
    rows = []
    ok = False
    for stem in notifs[nid]:
        cand, hits = resolve_clip(stem, prefix, disable, idx)
        rows.append((stem, cand, hits))
        ok = ok or bool(hits)
    return notifs[nid], rows, ("ok" if ok else "silent")


def generals_domain(file_str):
    f = file_str.replace("/", "\\")
    return ("ContentPacks\\Generals" in f) or f.endswith("rules\\generals.yaml")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--json", action="store_true")
    args = ap.parse_args()

    prefixes, notifs, disable = speech_pool()
    dirs = mounted_dirs()
    idx = file_index(dirs)
    zh_map = zh_speech_map()
    zh_have = zh_files()

    rs = miniyaml.Ruleset(ARCHIVE)

    report = {"surfaces": [], "coverage": {}, "zh": {}}

    def add(surface, owner, trait, field, nid):
        kind = field_kind(field)
        if kind is None:
            return
        row = {"surface": surface, "owner": owner, "trait": trait,
               "field": field, "id": nid, "kind": kind, "per_prefix": {}}
        if kind == "sound-file":
            hits = idx.get(nid.lower(), [])
            row["per_prefix"] = {p: {"status": "ok" if hits else "silent",
                                     "stems": [{"stem": "-", "file": nid,
                                                "dirs": hits}]}
                                 for p in GEN_PREFIXES}
        else:
            for p in GEN_PREFIXES:
                _, rows, st = status_for_id(nid, p, notifs, disable, idx)
                row["per_prefix"][p] = {
                    "status": st,
                    "stems": [{"stem": s, "file": c, "dirs": h}
                              for s, c, h in rows]}
        report["surfaces"].append(row)

    # --- Player actor: every audio/notification field -------------------
    pr = rs.resolve("Player")
    for trait in pr.children:
        tname = trait.key.lstrip("-").split("@")[0]
        for field, val in notif_fields(trait):
            if val and not val.startswith("!"):
                add("player-eva" if "Queue" not in tname else "queue",
                    "Player", trait.key, field, val)

    # --- every generals-domain actor with a support-power trait ---------
    for name, node in sorted(rs.actors.items()):
        if name.startswith("^") or not generals_domain(node.file or ""):
            continue
        r = rs.resolve(name)
        if r is None:
            continue
        for trait in r.children:
            tname = trait.key.lstrip("-").split("@")[0]
            if tname in POWER_TRAITS:
                for c in trait.children:
                    if c.value is None or not FIELD_RE.search(c.key):
                        continue
                    if TEXT_RE.search(c.key):
                        continue
                    val = c.value.strip()
                    if not val:
                        add("supportpower-blank", name, trait.key,
                            c.key, "NONE")
                    elif not val.startswith("!"):
                        add("supportpower", name, trait.key, c.key, val)

    # --- full coverage matrix: every id touched, per prefix -------------
    used = sorted({r["id"] for r in report["surfaces"]
                   if r["kind"] == "speech-id"})
    for nid in used:
        report["coverage"][nid] = {
            "stems": notifs.get(nid, []),
            "per_prefix": {p: status_for_id(nid, p, notifs, disable, idx)[2]
                           for p in GEN_PREFIXES}}

    # --- ZH source availability for the ids that are silent -------------
    for nid in used:
        rows = report["coverage"][nid]
        if all(s == "ok" for s in rows["per_prefix"].values()):
            continue
        report["zh"][nid] = {
            "zh_dialogevents": {k: v for k, v in zh_map.items()
                                if v in zh_have}}

    if args.json:
        print(json.dumps(report, indent=1))
        return 0

    # ---------------- human-readable ------------------------------------
    print(f"mounted dirs scanned: {len(dirs)}")
    print(f"surfaces: {len(report['surfaces'])} notification fields on "
          f"generals-domain actors\n")
    for r in report["surfaces"]:
        cells = []
        for p in GEN_PREFIXES:
            st = r["per_prefix"][p]
            files = ",".join(s["file"] for s in st["stems"]) or "-"
            mark = st["status"]
            cells.append(f"{p}:{mark}({files})")
        print(f"[{r['surface']:12}] {r['owner']} > {r['trait']} > "
              f"{r['field']} = {r['id']}")
        print(f"      {'  '.join(cells)}")

    print("\n== ids resolving to nothing for at least one prefix ==")
    for nid, c in sorted(report["coverage"].items()):
        bad = {p: s for p, s in c["per_prefix"].items() if s != "ok"}
        if bad:
            print(f"  {nid} -> {c['stems']} : "
                  f"{', '.join(f'{p}={s}' for p, s in bad.items())}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
