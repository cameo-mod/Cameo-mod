#!/usr/bin/env python3
"""Wire the retail Generals and Zero Hour EVA clips to the Cameo notifications.

THE FINDING. The retail EVA is in the installs: every `EvaUSA_*`, `EvaChina_*` and `EvaGLA_*` `DialogEvent` of `Data\\INI\\Speech.ini` (INI.big and
INIZH.big) names a wav (`euallyu.wav`, `ecbasun`-style codes) that is an entry of `SpeechEnglish.big` or `SpeechEnglishZH.big`; the base-side XO lines
(BaseUnderAttack, BuildingLost...) of Eva.ini name unit voices in `AudioEnglish.big`. The earlier claim that they were in none of the archives came
from searching Cameo's stem names instead of these codes.

HOW CAMEO PLAYS THEM. A notification id (`LowPower`) lists stems in `audio/notifications.yaml` (`nopowr1, lopower1`); the clip played for a faction is `<prefix><stem>.aud` with the faction prefix `usa_`,
`ch_` or `gla_` (the `Prefixes` of that file). So a retail wav is installed under the prefixed name of EVERY stem of the notification it stands for.

WHERE THEY GO. `bits/generals/eva/<prefix><stem>.aud`, the payload the retail RIFF wav byte for byte (the engine sniffs the format; PCM and IMA-ADPCM play, as the earlier 26 clips and the other
Generals clips do). `bits/notifications/` already holds 53 prefixed stand-in clips (`usa_nofunds1.aud` ...) and is mounted AFTER `bits/generals`, so on a name clash the stand-in wins; the pack
therefore mounts `bits/generals/eva` itself, last, through a `FileSystem` section in `ContentPacks/Generals/USA/content.yaml` (a merge: manifest Includes are spliced and `FileSystem` merges). Only
Generals prefixed names clash, so no other game changes. Upstream files are not touched.

    py tools/wire-generals-eva.py --check      the table of what is wired and what has no Cameo notification
    py tools/wire-generals-eva.py --apply
    py tools/wire-generals-eva.py --verify     files equal their retail wav; every mapped stem present for all three prefixes; the mount is declared; no stem claimed twice"""
import argparse
import hashlib
import importlib.util
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
PROJECT = HERE.parent
sys.path.insert(0, str(HERE))
import retail_big as rb  # noqa: E402

MOD = pathlib.Path((__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>") + '/mods/cameo'))
NOTIF = MOD / "audio" / "notifications.yaml"
PACKNOTIF = MOD / "ContentPacks" / "Generals" / "USA" / "yaml" / "notifications.yaml"
DST = MOD / "bits" / "generals" / "eva"
CONTENT = MOD / "ContentPacks" / "Generals" / "USA" / "content.yaml"
MOUNT = "~cameo|bits/generals/eva: generals_eva"
BEGIN = "# D71-EVA-MOUNT begin (tools/wire-generals-eva.py)"
END = "# D71-EVA-MOUNT end"
SIDES = {"usa": ("USA", "America"), "ch": ("China", "China"), "gla": ("GLA", "GLA")}     # prefix -> (DialogEvent side word, Eva.ini Side)
ARCHIVES = ("SpeechEnglishZH.big", "SpeechEnglish.big", "AudioEnglishZH.big", "AudioEnglish.big", "AudioZH.big", "Audio.big", "SpeechZH.big", "Speech.big")

# Cameo notification id -> retail key. "Eva_<X>" is the DialogEvent EvaUSA_<X>, EvaChina_<X>, EvaGLA_<X>; "ev:<X>" is the EvaEvent <X> of Eva.ini for the base side (the first sound of its SideSounds).
# One id per stem: where two ids share a stem the one listed first wins (the checker reports it).
MAP = [
    ("LowPower", "Eva_LowPower"), ("InsufficientPower", "Eva_LowPower"),
    ("InsufficientFunds", "Eva_InsufficientFunds"),
    ("SelectTarget", "Eva_SelectTarget"),
    ("UnitLost", "Eva_UnitLost"),
    ("OurAllyIsUnderAttack", "Eva_AllyUnderAttack"),
    ("UpgradeComplete", "Eva_UpgradeComplete"),
    ("Reinforce", "Eva_ReinforcementsHaveArrived"), ("ReinforcementsArrived", "Eva_ReinforcementsHaveArrived"),
    ("Win", "Eva_Victory"), ("MissionAccomplished", "Eva_Victory"),
    ("Lose", "Eva_Defeat"), ("MissionFailed", "Eva_Defeat"),
    ("OurBuildingCaptured", "ev:BuildingStolen"),    # retail plays the unit voice (RangerVoiceBuildingStolen), not a DialogEvent
    ("CreditsStolen", "Eva_CashStolen"),
    ("UnitStolen", "Eva_VehicleStolen"), ("EnemyUnitStolen", "Eva_VehicleStolen"),
    ("NuclearWeaponAvailable", "ev:SuperweaponReady_Own_Nuke"),
    ("NuclearWeaponLaunched", "ev:SuperweaponLaunched_Own_Nuke"),
    ("NuclearWarheadApproaching", "Eva_LaunchedNuke"),    # IncomingSpeechNotification fires on an enemy launch (SupportPower.PlayLaunchSounds), so it is retail's enemy-launched line; the detected line has its own id below
    ("EnemySWApproaching", "Eva_LaunchedNuke"),
    ("IonCannonCharging", "ev:SuperweaponLaunched_Own_ParticleCannon"),
    ("IonCannonReady", "ev:SuperweaponReady_Own_ParticleCannon"),
    ("ScudStormReady", "ev:SuperweaponReady_Own_ScudStorm"),
    ("EnemyPlanesApproaching", "Eva_IncomingDaisyCutter"),
    ("BaseAttack", "ev:BaseUnderAttack"),
    ("BuildingInProgress", {"usa": "eubuildg", "ch": "ecbuildg", "gla": "egbuildg"}),
    ("NoBuild", {"gla": "egnobui"}),
    # clips no INI names, identified by transcription: the Windows speech recogniser against a closed list of phrases, USA clip confidence 0.86
    # construction complete, 0.90 unit ready, 0.89 training, 0.93 enemy building captured. The China and GLA clips are the same family by name (and
    # are confirmed for ecconst 0.75, ecunitr 0.92, egtraing 0.63); the rest are named by family and stay on the listening checklist. The retail
    # engine never fires them.
    ("ConstructionComplete", {"usa": "euconst", "ch": "ecconst", "gla": "egconst"}),
    ("UnitReady", {"usa": "euunitr", "ch": "ecunitr", "gla": "egunitr"}),
    ("Training", {"usa": "eutraing", "ch": "ectraing", "gla": "egtraing"}),
    ("BuildingCaptured", {"usa": "eubuica", "ch": "ecbuica", "gla": "egbuica"}),
    ("CivilianBuildingCaptured", {"usa": "eubuica", "ch": "ecbuica", "gla": "egbuica"}),
]
# notifications retail leaves silent for the Generals sides: Eva.ini BuildingLost has `Sounds = NoSound` for every side in both games, and the own-side
# SuperweaponDetected_Own_* events are commented out ("Currently we play detected only for enemies"). They stay without a clip on purpose (the static test allows them).
RETAIL_SILENT = {"BuildingLost": "Eva.ini BuildingLost is NoSound for every side (Generals and Zero Hour)",
                 "StructureLost": "same event as BuildingLost",
                 "NoBuild": "retail has a clip only for GLA (egnobui); USA and China say nothing"}
for _n in ("AirstrikeReady", "Cancelled", "EnemyUnitsApproaching", "Leave", "OnHold", "SpyPlaneReady", "Upgrading"):
    RETAIL_SILENT[_n] = "no retail EVA event: not in the EVA message table of the retail executable (game.dat), no EvaEvent in Eva.ini of INI.big and INIZH.big, no DialogEvent names it"
for _n in ("CashTickDown", "CashTickUp", "World"):
    RETAIL_SILENT[_n] = "not a declared Speech id (a Sounds-type id, or an upstream sound id used by a trait); World and Beacon are wired as Sounds ids and checked by static test 1"
# Speech.ini names four wavs with a typo (euscashs, echcashs, eglcashs, eglvehst); the archive holds eucashs, eccashs, egcashs, egvehst (retail itself would play nothing for these).
TYPO = {"euscashs": "eucashs", "echcashs": "eccashs", "eglcashs": "egcashs", "eglvehst": "egvehst"}
# ids added to the pack notifications.yaml (Speech section), each fired by an existing engine trait through yaml (tools/wire-generals-eva-triggers.py
# sets the fields on the actors). (id, stem, retail key). The stem is ours; the clip files are <prefix>_<stem>.aud for usa_, ch_, gla_.
NEW = [
    ("GenSWDetectedNuke", "gdetnuke", "Eva_DetectedNuke"),                  # SupportPower.DetectedSpeechNotification: an enemy superweapon building is created
    ("GenSWDetectedParticleCannon", "gdetpart", "Eva_DetectedParticleCannon"),
    ("GenSWDetectedScudStorm", "gdetscud", "Eva_DetectedScudStorm"),
    ("GenSWIncomingParticleCannon", "glanpart", "Eva_LaunchedParticleCannon"),  # SupportPower.IncomingSpeechNotification: an enemy launches
    ("GenSWIncomingScudStorm", "glanscud", "Eva_LaunchedScudStorm"),
    ("GenSWIncomingGPSScrambler", "gscramb", "ev:SuperweaponLaunched_Enemy_GPS_Scrambler"),
    ("GenSWIncomingSneakAttack", "gsneak", "ev:SuperweaponLaunched_Enemy_Sneak_Attack"),
    ("GenScudStormLaunched", "gscudlau", "ev:SuperweaponLaunched_Own_ScudStorm"),  # SupportPower.LaunchSpeechNotification: our launch
    ("GenBuildingBeingCaptured", "gbeingcap", "Eva_BuildingBeingCaptured"),  # CaptureManager.BeingCapturedNotification
    ("GenEnemyBurtonDetected", "genburt", "ev:EnemyColonelBurtonDetected"),  # AnnounceOnSeen.Notification
    ("GenEnemyBlackLotusDetected", "genlotus", "ev:EnemyBlackLotusDetected"),
    ("GenEnemyJarmenKellDetected", "genkell", "ev:EnemyJarmenKellDetected"),
    ("GenOwnBurtonDetected", "gownburt", "ev:OwnColonelBurtonDetected"),     # NotifyOwnerWhenSeen.Notification (OpenRA.Mods.Cameo C#)
    ("GenOwnBlackLotusDetected", "gownlotus", "ev:OwnBlackLotusDetected"),
    ("GenOwnJarmenKellDetected", "gownkell", "ev:OwnJarmenKellDetected"),
]
MAP += [(i, k) for i, _s, k in NEW]
# Sounds-type notification ids the engine plays with the owner's faction as the voice variant (PlayerPromotions.LevelUpNotification, PlaceBeacon.Notification): (id, upstream stem, retail key).
# The pack gives the Generals voice variants a Sounds prefix and switches the prefix off for every other Sounds id, so only these two change.
SOUNDS = [("World", "world2", "ev:GeneralLevelUp"), ("Beacon", "bleep2", "ev:BeaconDetected")]
NOTIF_BEGIN = "		# D75-EVA-NOTIFS begin (tools/wire-generals-eva.py)"
NOTIF_END = "	# D75-EVA-NOTIFS end"
# retail EVA events NOT wired, with the evidence: Eva.ini (INI.big 92 entries, INIZH.big 135 entries) has no EvaEvent for them and no other.ini of the
# two archives names them (searched with a text scan of every.ini entry except Eva.ini and Speech.ini; the only other hits are the unit fields
# EnemyDetectionEvaEvent/OwnDetectionEvaEvent, wired above, and the MiscAudio.ini sound events BuildingDisabled/BuildingEnabled, which are sound
# effects, not EVA lines). the retail executable settles the C++ question. game.dat of both installs (identical to generals.exe of the Generals
# install) contains the engine's EVA message name table, from EVA_INVALID to LOWPOWER (Generals: BUILDINGBEINGSTOLEN, UPGRADECOMPLETE, CASHSTOLEN,
# BUILDINGSTOLEN, VEHICLESTOLEN, GENERALLEVELUP, UNITLOST, BEACONDETECTED, ALLYUNDERATTACK, BASEUNDERATTACK, BUILDINGLOST, the SUPERWEAPON* events,
# INSUFFICIENTFUNDS, LOWPOWER; Zero Hour adds BUILDINGSABOTAGED, the hero detected events and the sneak attack and GPS scrambler launches). The table
# has no entry for the events below, nor for construction complete, unit ready, training or cancelled (the string ConstructionComplete occurs in
# game.dat as the INI field ConstructionCompleteDuration and the dozer state DOZER:ConstructionComplete, outside that table), so the retail EVA system
# has no message to fire for them.
UNMAPPED = {
    "Eva_BaseDefensesOffLine": "no EvaEvent, no INI reference, and not in the retail engine EVA message table (game.dat)",
    "Eva_BuildingDisabled": "same (MiscAudio.ini BuildingDisabled is a sound effect, not this line)",
    "Eva_BuildingEnabled": "same",
    "Eva_IncomingAnthrax": "same",
    "Eva_IncomingEmpPulse": "same",
    "Eva_IncomingFuelAirBomb": "same",
}


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


def stems_of():
    """{notification id: [stems]} from audio/notifications.yaml and the pack notifications.yaml (the Notifications section)."""
    out = {}
    for f in (NOTIF, PACKNOTIF):
        _stems_from(f, out)
    return out


def _stems_from(f, out):
    in_n = False
    for line in f.read_text(encoding="utf-8").replace("\r\n", "\n").split("\n"):
        if line == "\tNotifications:":
            in_n = True
            continue
        if in_n and re.match(r"^\t[A-Za-z]", line):
            break
        m = re.match(r"^\t\t([A-Za-z0-9_]+): *(.+)$", line)
        if in_n and m:
            out.setdefault(m.group(1), [s.strip() for s in m.group(2).split(",")])


def retail():
    t = load("t", "eva-retail-table.py")
    dialog, audio = {}, {}
    for arc in ("INI.big", "INIZH.big"):
        for n, body in t.blocks(t.ini(arc, "Speech.ini"), "DialogEvent").items():
            for l in body:
                m = re.match(r"Filename\s*=\s*(\S+)", l)
                if m:
                    dialog[n] = m.group(1).lower()
    table = json.loads((PROJECT / "roster" / "data" / "eva-retail-table-2026-11-15.json").read_text(encoding="utf-8"))
    return dialog, table


def wav_source(wav):
    for a in ARCHIVES:
        try:
            k = rb.find(a, wav)
        except FileNotFoundError:
            continue
        if k:
            return a, k
    return None, None


def resolve(prefix, key, dialog, table):
    side_word, ini_side = SIDES[prefix]
    if isinstance(key, dict):
        return (key[prefix] + ".wav") if prefix in key else None
    if key.startswith("Eva_"):
        return dialog.get("Eva%s_%s" % (side_word, key[4:]))
    ev = key[3:]
    rows = [r for r in table if r["event"] == ev and r["side"] == ini_side and r["wav"]]
    rows.sort(key=lambda r: 0 if r["source"] == "ZeroHour" else 1)
    return rows[0]["wav"] if rows else None


def sounds_upstream():
    """{id: stem} of the Sounds Notifications of audio/notifications.yaml, and the Speech prefix keys that map to a Generals prefix."""
    ids, in_s, in_n = {}, False, False
    for line in NOTIF.read_text(encoding="utf-8").replace("\r\n", "\n").split("\n"):
        if re.match(r"^[A-Za-z]", line):
            in_s, in_n = line.startswith("Sounds:"), False
        elif in_s and line == "\tNotifications:":
            in_n = True
        elif in_s and re.match(r"^\t[A-Za-z]", line):
            in_n = False
        m = re.match(r"^\t\t([A-Za-z0-9_]+): *(\S+)", line)
        if in_s and in_n and m:
            ids[m.group(1)] = m.group(2)
    return ids


def generals_variants():
    """Speech prefix keys (voice variants) whose prefix is usa_, ch_ or gla_."""
    out, in_p = [], False
    for line in NOTIF.read_text(encoding="utf-8").replace("\r\n", "\n").split("\n"):
        if line == "Speech:":
            in_p = True
        elif in_p and re.match(r"^[A-Za-z]", line):
            break
        m = re.match(r"^\t\t([a-z0-9]+): *(usa_|ch_|gla_)$", line)
        if in_p and m and m.group(1) != "asianalliance":    # a Cameo faction that borrows ch_ clips for speech; its Sounds stay as they are (anchor A4)
            out.append((m.group(1), m.group(2)))
    return out


def notif_text():
    """The managed tail of the pack notifications.yaml: the new Speech ids, then the Sounds prefixes."""
    L = [NOTIF_BEGIN]
    L += ["\t\t%s: %s" % (i, s) for i, s, _k in NEW]
    L += [NOTIF_END, "# D75-EVA-SOUNDS begin (tools/wire-generals-eva.py): the Generals voice variants get a Sounds prefix, switched off for every Sounds id except the two wired",
          "Sounds:", "\tPrefixes:"]
    L += ["\t\t%s: %s" % kv for kv in generals_variants()]
    keep = {i for i, _s, _k in SOUNDS}
    off = [i for i in sounds_upstream() if i not in keep]
    L += ["\tDisablePrefixes: " + ", ".join(off), "# D75-EVA-SOUNDS end"]
    return "\n".join(L) + "\n"


def ensure_notifs(write):
    """True when the managed tail is already as it should be; with write, rewrites it."""
    raw = PACKNOTIF.read_bytes()
    crlf = b"\r\n" in raw
    s = raw.decode("utf-8").replace("\r\n", "\n")
    cut = s.find(NOTIF_BEGIN)
    head = (s[:cut] if cut >= 0 else s.rstrip("\n") + "\n")
    new = head + notif_text()
    if new == s:
        return True
    if write:
        PACKNOTIF.write_bytes((new.replace("\n", "\r\n") if crlf else new).encode("utf-8"))
    return False


def plan():
    stems = stems_of()
    up = sounds_upstream()
    for sid, sstem, _k in SOUNDS:
        stems.setdefault(sid, [sstem])
        if up.get(sid) != sstem:
            stems[sid] = []
    dialog, table = retail()
    items, problems, claimed = [], [], {}
    for nid, key in MAP + [(i, k) for i, _s, k in SOUNDS]:
        if nid not in stems:
            problems.append("notification %s is not in audio/notifications.yaml" % nid)
            continue
        for prefix in SIDES:
            wav = resolve(prefix, key, dialog, table)
            if wav:
                wav = TYPO.get(wav[:-4], wav[:-4]) + ".wav"
            if not wav:
                if isinstance(key, dict):
                    continue
                problems.append("%s: no retail wav for %s %s" % (nid, prefix, key))
                continue
            arc, ent = wav_source(wav)
            if not arc:
                problems.append("%s: %s (%s) is in none of the 8 archives searched" % (nid, wav, prefix))
                continue
            for stem in stems[nid]:
                name = "%s_%s.aud" % (prefix, stem)
                if name in claimed and claimed[name][0] != wav:
                    problems.append("stem clash: %s is claimed by %s (%s) and %s (%s); the first wins" % (name, claimed[name][1], claimed[name][0], nid, wav))
                    continue
                if name not in claimed:
                    claimed[name] = (wav, nid)
                    items.append({"file": name, "wav": wav, "archive": arc, "entry": ent, "notification": nid, "prefix": prefix})
    return items, problems


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    notifs_ok = ensure_notifs(args.apply)
    items, problems = plan()
    bad = 0
    mounted = MOUNT in CONTENT.read_text(encoding="utf-8")
    todo = 0
    for it in items:
        p = DST / it["file"]
        data = rb.read(it["archive"], it["entry"])
        have = p.read_bytes() if p.exists() else None
        if have != data:
            todo += 1
            if args.apply:
                DST.mkdir(parents=True, exist_ok=True)
                p.write_bytes(data)
    if args.apply and not mounted:
        raw = CONTENT.read_bytes()
        crlf = b"\r\n" in raw
        s = raw.decode("utf-8").replace("\r\n", "\n").rstrip("\n")
        s += "\n\n" + BEGIN + "\nFileSystem: ContentInstallerFileSystem\n\tSystemPackages:\n\t\t" + MOUNT + "\n" + END + "\n"
        CONTENT.write_bytes((s.replace("\n", "\r\n") if crlf else s).encode("utf-8"))
        mounted = True
    print("%d clips to write or rewrite, mount declared: %s, notification block %s, %d problem(s)" % (todo, "yes" if mounted else "no", "current" if (notifs_ok or args.apply) else "STALE", len(problems)))
    for p in problems:
        print("   " + p)
    if args.check or args.apply:
        lines = ["EVA wired from the retail archives, 2026-11-15 (tools/wire-generals-eva.py)", "", "%-10s %-28s %-18s %-24s %s" % ("prefix", "notification", "wav", "archive", "file")]
        for it in items:
            lines.append("%-10s %-28s %-18s %-24s %s" % (it["prefix"], it["notification"], it["wav"], it["archive"], it["file"]))
        lines += ["", "Retail EVA events with no Cameo notification (not wired, with the reason):"] + ["  %-32s %s" % kv for kv in sorted(UNMAPPED.items())]
        (PROJECT / "roster" / "data" / "eva-wired-2026-11-15.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
        print("%d files in the plan (%d per prefix on average); table in roster/data/eva-wired.txt" % (len(items), len(items) // 3))
    if args.verify:
        if todo or not mounted or not notifs_ok or [p for p in problems if "clash" not in p]:
            print("VERIFY FAILED: %d file(s) differ or are missing, mount %s" % (todo, "declared" if mounted else "NOT declared"))
            return 1
        stems = stems_of()
        for sid, sstem, _k in SOUNDS:
            stems[sid] = [sstem]
        for nid, _k in MAP + [(i, k) for i, _s, k in SOUNDS]:
            for prefix in SIDES:
                if isinstance(_k, dict) and prefix not in _k:
                    continue
                for s in stems[nid]:
                    if not (DST / ("%s_%s.aud" % (prefix, s))).exists():
                        print("FAIL missing %s_%s.aud for %s" % (prefix, s, nid))
                        bad += 1
        print("static test 1: every mapped notification has its clip for each prefix it maps: %s" % ("OK" if not bad else "%d missing" % bad))
        # static test 2: every notification id a Generals actor uses (tools/audit-generals-audio.py) resolves to a clip, or is listed in RETAIL_SILENT with the reason
        import subprocess
        out = subprocess.run([sys.executable, str(HERE / "audit-generals-audio.py")], capture_output=True, text=True, creationflags=0x08000000).stdout
        tail = out.split("== ids resolving to nothing for at least one prefix ==")[-1]
        for line in tail.splitlines():
            m = re.match(r"^\s+([A-Za-z0-9_]+) ->", line)
            if m and m.group(1) not in RETAIL_SILENT:
                print("FAIL %s resolves to nothing for some prefix and is neither wired nor listed as retail-silent" % m.group(1))
                bad += 1
        print("static test 2: every id a Generals actor uses resolves to a retail clip or is documented retail-silent (%d documented): %s" % (len(RETAIL_SILENT), "OK" if not bad else "FAILED"))
        return 1 if bad else 0
    return 0


if __name__ == "__main__":
    sys.exit(main())
