"""fix-repair-actors.py. Nothing live.

    GENERALS_ARCH=<tree> py -I tools/fix-repair-actors.py --check | --apply [--engine] | --verify [--engine] | --revert

WHAT. A Generals vehicle cannot be sent to a repair building today. The engine accepts the Repair order only when the target's name is in the
vehicle's Repairable RepairActors (Repairable.cs CanRepairAt), and the shared ^Repairable template (rules/defaults.yaml) lists only Red Alert,
Tiberian Dawn and later games' depots; no Generals file names a Generals building. The order is dropped without a message.

RETAIL RULE: an ally's building of KindOf REPAIR_PAD repairs any VEHICLE that can move (aircraft need a FS_AIRFIELD instead). In Zero Hour the
REPAIR_PAD buildings are AmericaWarFactory, ChinaWarFactory, GLAArmsDealer (and the general variants) and the neutral TechRepairPad
(FactionBuilding.ini 24948, 27767, 25822; TechBuildings.ini 639). So every vehicle lists all three faction buildings the pack has: usa_warfactory,
china_weaponsfactory, gla_weaponsdealer. TechRepairPad is not in the pack and is not added.

EXTENSION OF RETAIL, NOT RETAIL: china_leangweaponsfactory, china_shockwaveweaponsfactory, gla_shockwaveweaponsdealer and usa_shockwavewarfactory are
not Zero Hour objects; they are the same building class for the same factions and inherit RepairsUnits, so without them every Shockwave-faction
vehicle would have nowhere to repair. They are listed and marked as such in the pack file.

HOW. One new Rules pack file, USA/yaml/rules_repair_actors.yaml, registered as the LAST line of Rules: in USA/content.yaml (mod.yaml includes the
Generals packs in the order GLA, China, USA, so USA's files load after every other Generals file; the first rehearsal, with the file in
China/content.yaml, left 20 USA vehicles on the old list in the engine and in the merged rules). For each Generals vehicle it writes `<actor>:
Repairable: RepairActors: <the seven names>`. The actor list is generated at apply time, never typed: every top-level actor of the three Generals
packs whose merged rules have a Repairable trait still carrying the shared ^Repairable list (infantry carry `RepairActors: hosp` and are left alone),
no Aircraft trait, and not in EXCLUDE below. HpPerStep, the RepairsUnits rate on the buildings and every other line stay as they are.

EXCLUDE. usa_chinook: the pack models it as Mobile + Hovers (no Aircraft trait), retail's Chinook is KindOf AIRCRAFT and repairs at an airfield (ActionManager.cpp 181 to 191). Airfield repair and the retail five-at-once
dock (NumberApproachPositions = 5) are named open items, not built.

--check (read only, no engine call) prints the actors found, the ones left out and why, the text it would write and, per vehicle, today's and the new RepairActors, the HpPerStep that the engine will use and the heal time
that follows from it (steps x (Interval + 1) ticks from 75 percent missing, against retail's 150 frames for any vehicle; information, not a failure). --apply backs up USA/content.yaml and, with --engine, the resolved
rules of every listed actor and of the control actors (roster/_work/repair-actors-backup/<tree>-<hash>, tools/backup_key.py), writes, registers, verifies. --verify: the pack file is the staged text, registered last,
content.yaml differs from the backup by that line only; with --engine every listed actor's resolved rules differ from before in exactly the RepairActors line (now the seven names) and every control actor (an aircraft, a building,
an infantry unit, a hospital-repaired infantry unit, a base-game vehicle, the excluded Chinook) resolves unchanged. --revert refuses (rc 2, nothing touched) when a file changed since the apply and restores content.yaml byte
for byte. Never writes the live archive unless REPAIRACTORS_LIVE_HOLD is set. The only subprocess is the engine's own --resolved-rules (hidden, below normal priority)."""
import argparse
import concurrent.futures
import hashlib
import importlib.util
import math
import os
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import backup_key  # noqa: E402

P = pathlib.Path(__file__).resolve().parent.parent
LIVE = pathlib.Path(__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>"))
BACKUP = P / "roster/_work/repair-actors-backup"
CONTENT = "mods/cameo/ContentPacks/Generals/USA/content.yaml"
PACKREL = "mods/cameo/ContentPacks/Generals/USA/yaml/rules_repair_actors.yaml"
LINE = "\tContentPacks|Generals/USA/yaml/rules_repair_actors.yaml"
FACTIONS = ("USA", "GLA", "China")
RETAIL = ("usa_warfactory", "china_weaponsfactory", "gla_weaponsdealer")
EXTENSION = ("china_leangweaponsfactory", "china_shockwaveweaponsfactory", "gla_shockwaveweaponsdealer", "usa_shockwavewarfactory")
NAMES = ", ".join(RETAIL + EXTENSION)
EXCLUDE = {"usa_chinook": "retail KindOf AIRCRAFT: repairs at an airfield (ActionManager.cpp 181 to 191), the pack gives it Mobile + Hovers and no Aircraft trait"}
CONTROLS = ("china_aurora", "usa_warfactory", "usa_ranger", "china_blacklotus", "usa_chinook")
RETAIL_TICKS = 150
WORKERS = 4
HDR = ("# tools/fix-repair-actors.py, 2026-12-06. Generals vehicles could not be sent to a repair building: the shared ^Repairable list names only other games' depots, so the engine dropped the Repair order.\n"
       "# Retail (ActionManager.cpp canGetRepairedAt 146 to 206): an allied building of KindOf REPAIR_PAD repairs any vehicle; Zero Hour's are AmericaWarFactory, ChinaWarFactory and GLAArmsDealer (FactionBuilding.ini\n"
       "# 24948, 27767, 25822) and the neutral TechRepairPad, which the pack does not have. Retail: usa_warfactory, china_weaponsfactory, gla_weaponsdealer (the first three names of every line below).\n"
       "# EXTENSION OF RETAIL, NOT RETAIL: china_leangweaponsfactory, china_shockwaveweaponsfactory, gla_shockwaveweaponsdealer, usa_shockwavewarfactory (the last four names of every line below).\n"
       "# They are not Zero Hour objects; they are the same building class for the same factions and inherit RepairsUnits. Aircraft and infantry are not listed. HpPerStep is not touched.\n")


def sha(b):
    return hashlib.sha1(b).hexdigest()


def tree(write):
    t = os.environ.get("GENERALS_ARCH") or sys.exit("REFUSED: set GENERALS_ARCH")
    t = pathlib.Path(t)
    if write and t.resolve() == LIVE.resolve() and not os.environ.get("REPAIRACTORS_LIVE_HOLD"):
        sys.exit("REFUSED: this tool never writes the live archive (a live hold sets REPAIRACTORS_LIVE_HOLD=<hold name>)")
    return t


def engine(t, actor):
    r = subprocess.run(["dotnet", "OpenRA.Utility.dll", "cameo", "--resolved-rules", actor], cwd=t / "engine" / "bin", capture_output=True, text=True, timeout=600,
                       env={**os.environ, "ENGINE_DIR": "..", "MOD_SEARCH_PATHS": "../../mods,../mods"}, stdin=subprocess.DEVNULL,
                       creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0) | 0x4000)
    return r.stdout.replace("\r\n", "\n")


def engine_all(t, actors):
    with concurrent.futures.ThreadPoolExecutor(max_workers=WORKERS) as ex:
        return dict(zip(actors, ex.map(lambda a: engine(t, a), actors)))


def repair_line(text):
    """(index, line) of the RepairActors line inside the Repairable block of a resolved-rules text"""
    on = False
    for i, ln in enumerate(text.split("\n")):
        if ln.rstrip() == "Repairable:":
            on = True
        elif on and ln.startswith("\t") and ln.strip().startswith("RepairActors:"):
            return i, ln.split(":", 1)[1].strip()
        elif on and not ln.startswith("\t"):
            on = False
    return None, None


def rules(t):
    spec = importlib.util.spec_from_file_location("miniyaml", t / "tools/audit/miniyaml.py")
    m = importlib.util.module_from_spec(spec)
    sys.modules["miniyaml"] = m
    spec.loader.exec_module(m)
    return m, m.Ruleset(t)


def generals_keys(t, m):
    names = []
    for fac in FACTIONS:
        sec = None
        for ln in (t / "mods/cameo/ContentPacks/Generals" / fac / "content.yaml").read_text(encoding="utf-8").split("\n"):
            if ln.rstrip().endswith(":") and not ln.startswith("\t"):
                sec = ln.strip()
            elif sec == "Rules:" and ln.strip().startswith("ContentPacks|"):
                f = t / "mods/cameo/ContentPacks" / ln.strip().split("|", 1)[1]
                names += [n.key for n in m.load(f) if not n.key.startswith(("^", "-"))]
    return list(dict.fromkeys(names))


def enumerate_actors(t):
    """(actors, left_out {name: reason}, info {name: dict}) from the merged rules of the tree as it is now"""
    m, R = rules(t)
    dflt = R.actor("^Repairable")
    dflt = R.resolve("^Repairable") or dflt
    base = dflt.child("Repairable").get("RepairActors") if dflt and dflt.child("Repairable") else None
    if not base or "ra1_allies_alliedservicedepot" not in base:
        sys.exit("REFUSED: could not read the shared ^Repairable RepairActors list from the merged rules (nothing touched)")
    keys = generals_keys(t, m)
    actors, out, info = [], {}, {}
    for k in keys:
        r = R.resolve(k)
        if r is None or r.child("Repairable") is None:
            continue
        ra = r.child("Repairable").get("RepairActors")
        if ra != base:
            out[k] = "RepairActors is %s (not the shared list)" % (ra if ra is None or len(ra) < 40 else ra[:37] + "...")
            continue
        if any(c.key.split("@")[0] == "Aircraft" for c in r.children):
            out[k] = "Aircraft trait (repairs at an airfield)"
            continue
        if k in EXCLUDE:
            out[k] = EXCLUDE[k]
            continue
        hn = r.child("GeneralsHealth") or r.child("Health")
        hp = hn.get("HP") if hn else None
        step = r.child("Repairable").get("HpPerStep")
        info[k] = {"hp": int(hp) if hp and hp.lstrip("-").isdigit() else None, "step": int(step) if step and step.lstrip("-").isdigit() else None}
        actors.append(k)
    actors.sort()
    return actors, out, info, R


def building_rate(R):
    """RepairsUnits HpPerStep and Interval of the three retail buildings as merged (they carry the same values)"""
    rates = set()
    for b in RETAIL:
        r = R.resolve(b)
        ru = r.child("RepairsUnits") if r else None
        rates.add((ru.get("HpPerStep") if ru else None, ru.get("Interval") if ru else None))
    return rates


def pack_text(actors):
    s = HDR
    for a in actors:
        s += "%s:\n\tRepairable:\n\t\tRepairActors: %s\n" % (a, NAMES)
    return s


def block(lines, header):
    s = next(i for i, l in enumerate(lines) if l.rstrip() == header)
    e = s
    for j in range(s + 1, len(lines)):
        if lines[j].startswith("\t"):
            e = j
        elif lines[j].strip() == "":
            continue
        else:
            break
    return s, e


def heal_row(a, i, rates):
    hp, step = i["hp"], i["step"]
    if not rates or len(rates) != 1:
        return "buildings differ: %s" % sorted(map(str, rates))
    bstep, bint = next(iter(rates))
    use = step if step and step > 0 else int(bstep)
    interval = int(bint)
    if not hp:
        return "HP not read"
    steps = math.ceil(0.75 * hp / use)
    ticks = steps * (interval + 1)
    off = 100.0 * (ticks - RETAIL_TICKS) / RETAIL_TICKS
    return "HP %d, step %d (%s), %d steps x %d = %d ticks, %+.0f%% vs retail %d%s" % (hp, use, "own" if step and step > 0 else "building", steps, interval + 1, ticks, off, RETAIL_TICKS, "  <-- over 10% off" if abs(off) > 10 else "")


def cmd_check(t):
    actors, out, info, R = enumerate_actors(t)
    rates = building_rate(R)
    print("%d Generals vehicles would get the seven-name RepairActors line" % len(actors))
    print("left out (%d with a Repairable trait):" % len(out))
    cnt = {}
    for k, why in sorted(out.items()):
        cnt.setdefault(why, []).append(k)
    for why, ks in sorted(cnt.items()):
        print("  %3d  %s%s" % (len(ks), why, "  [%s]" % ", ".join(ks) if len(ks) <= 4 else ""))
    print("RepairsUnits on the three retail buildings (HpPerStep, Interval):", sorted(map(str, rates)))
    print("today: RepairActors is the shared list of 18 other-game depots; after: %s" % NAMES)
    print("per vehicle (from the merged rules; the engine's own number is read at apply with --engine):")
    over = 0
    for a in actors:
        row = heal_row(a, info[a], rates)
        over += "over 10%" in row
        print("  %-36s %s" % (a, row))
    print("%d of %d vehicles heal more than 10 percent away from retail's %d ticks" % (over, len(actors), RETAIL_TICKS))
    print("would write", PACKREL)
    print(pack_text(actors))
    print("would register as the last line of Rules: in %s: %s" % (CONTENT, LINE.strip()))
    return 0


def control_names(t, R, actors):
    c = [x for x in CONTROLS if R.resolve(x) is not None and x not in actors]
    return c


def cmd_apply(t, eng):
    b = backup_key.folder(BACKUP, t)
    if (t / PACKREL).exists() or LINE.encode() in (t / CONTENT).read_bytes():
        print("REFUSED: already applied here (nothing touched)")
        return 2
    actors, out, info, R = enumerate_actors(t)
    if not actors:
        print("REFUSED: no vehicle found (nothing touched)")
        return 2
    ctrl = control_names(t, R, actors)
    before = engine_all(t, actors + ctrl) if eng else {}
    if eng:
        for a in actors:
            if repair_line(before[a])[1] is None:
                print("REFUSED: %s has no resolved RepairActors (nothing touched)" % a)
                return 2
    raw = (t / CONTENT).read_bytes()
    backup_key.fresh(b)
    (b / "files").mkdir(parents=True, exist_ok=True)
    (b / "files" / "USA.content.yaml").write_bytes(raw)
    for a, txt in before.items():
        (b / "files" / (a + ".resolved-before.txt")).write_text(txt, encoding="utf-8", newline="\n")
    (b / "files" / "controls.txt").write_text("\n".join(ctrl) + "\n", encoding="utf-8", newline="\n")
    backup_key.record(b, {"USA.content.yaml": t / CONTENT})
    text = pack_text(actors).encode("utf-8")
    (t / PACKREL).write_bytes(text)
    nl = "\r\n" if b"\r\n" in raw else "\n"
    lines = raw.decode("utf-8").split(nl)
    s, e = block(lines, "Rules:")
    lines.insert(e + 1, LINE)
    (t / CONTENT).write_bytes(nl.join(lines).encode("utf-8"))
    (b / "applied.sha1").write_text("%s %s\n%s %s\n" % (sha((t / CONTENT).read_bytes()), CONTENT, sha(text), PACKREL), encoding="utf-8")
    print("applied: %s written (%d vehicles) and registered last under Rules:; backup %s" % (PACKREL, len(actors), b))
    return cmd_verify(t, eng)


def cmd_verify(t, eng):
    b = backup_key.folder(BACKUP, t)
    bad = []
    pf = t / PACKREL
    bc = b / "files" / "USA.content.yaml"
    actors = []
    if not pf.is_file():
        bad.append("%s is missing" % PACKREL)
    else:
        txt = pf.read_text(encoding="utf-8")
        actors = [ln[:-1] for ln in txt.split("\n") if ln and not ln.startswith(("#", "\t", " ")) and ln.endswith(":")]
        if txt != pack_text(actors):
            bad.append("the pack file is not the text this tool writes for its own actor list")
    nlr = (t / CONTENT).read_bytes()
    nl = "\r\n" if b"\r\n" in nlr else "\n"
    lines = nlr.decode("utf-8").split(nl)
    s, e = block(lines, "Rules:")
    if lines[e] != LINE:
        bad.append("the last Rules: line of USA/content.yaml is not the registration of the pack file")
    if bc.is_file() and [l for l in lines if l != LINE] != bc.read_bytes().decode("utf-8").split(nl):
        bad.append("USA/content.yaml differs from the backup by more than the registration line")
    if actors:
        _, R = rules(t)
        for a in actors:
            r = R.resolve(a)
            ra = r.child("Repairable").get("RepairActors") if r and r.child("Repairable") else None
            if ra != NAMES:
                bad.append("%s: merged RepairActors is %s" % (a, ra))
    ctrl = [x for x in (b / "files" / "controls.txt").read_text(encoding="utf-8").split("\n") if x] if (b / "files" / "controls.txt").is_file() else []
    nchg = nsame = 0
    if eng and bc.is_file() and actors:
        after = engine_all(t, actors + ctrl)
        for a in actors + ctrl:
            bf = b / "files" / (a + ".resolved-before.txt")
            if not bf.is_file():
                bad.append("%s: no engine text from before the apply (the apply ran without --engine)" % a)
                continue
            bef, aft = bf.read_text(encoding="utf-8").split("\n"), after[a].split("\n")
            if a in ctrl:
                if bef != aft:
                    bad.append("%s (control) resolved rules changed (they must not)" % a)
                else:
                    nsame += 1
                continue
            diff = [(i, x, y) for i, (x, y) in enumerate(zip(bef, aft)) if x != y]
            ri, rv = repair_line(after[a])
            if len(bef) != len(aft) or len(diff) != 1 or diff[0][0] != ri or rv != NAMES:
                bad.append("%s: resolved rules differ from before in %d lines (length %d to %d), RepairActors now %s" % (a, len(diff), len(bef), len(aft), rv))
            else:
                nchg += 1
        print("engine: %d vehicles differ from before in exactly the RepairActors line (now the seven names); %d control actors identical (%s)" % (nchg, nsame, ", ".join(ctrl)))
    for x in bad:
        print("  PROBLEM:", x)
    print("PASS" if not bad else "FAIL")
    return 1 if bad else 0


def cmd_revert(t):
    b = backup_key.folder(BACKUP, t)
    ap = b / "applied.sha1"
    if not ap.is_file():
        print("REFUSED: no applied.sha1 (nothing touched)")
        return 2
    for ln in ap.read_text(encoding="utf-8").splitlines():
        h, r = ln.split(" ", 1)
        if not (t / r).is_file() or sha((t / r).read_bytes()) != h:
            print("REFUSED: %s changed since the apply (nothing touched)" % r)
            return 2
    (t / CONTENT).write_bytes((b / "files" / "USA.content.yaml").read_bytes())
    (t / PACKREL).unlink()
    ok, text = backup_key.restored(b, {"USA.content.yaml": t / CONTENT})
    if not ok:
        print("FAIL: revert not byte equal;", text)
        return 1
    print("reverted; USA/content.yaml equals the backup, the pack file is removed")
    return 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    for f in ("--check", "--apply", "--verify", "--revert"):
        g.add_argument(f, action="store_true")
    ap.add_argument("--engine", action="store_true")
    a = ap.parse_args()
    t = tree(a.apply or a.revert)
    print("tree", t)
    sys.exit(cmd_check(t) if a.check else cmd_apply(t, a.engine) if a.apply else cmd_verify(t, a.engine) if a.verify else cmd_revert(t))


if __name__ == "__main__":
    main()
