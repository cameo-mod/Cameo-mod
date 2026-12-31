"""fix-voice-derived-sets.py. Nothing live, yaml only.

    GENERALS_ARCH=<tree> py -I tools/fix-voice-derived-sets.py --check | --apply [--engine] | --verify [--engine] | --revert

FOUND. Four cases where the clips are converted in bits/generals: PRCSupplyVoice (China Supply Center, Select bsucsela) also serves the four USA
supply centers, whose retail event SupplyCenterUSASelect is bsuasela. New set USASupplyCenterVoice, copy of PRCSupplyVoice with Select bsuasela;
usa_supplycenter and its three Shockwave variants use it. CHGatlingCannonVoice (Select bgatsela) also serves three Patriot actors, retail
PatriotBatterySelect is bpatsela. New set USAPatriotVoice, copy with Select bpatsela; usa_emppatriot, usa_patriotmissilesystem,
usa_shockwaveemppatriot use it. RedGuardVoice also serves the Minigunner actors, retail RedMinigunnerVoice has three more Attack clips (iremata to c),
two more Select clips (iremsea, iremsec) and its own Create clip (iremseb). New set RedMinigunnerVoice, copy of RedGuardVoice with Attack and Select
as they are plus those clips and Build iremseb; china_minigunner, china_minigunnersquad, china_leangminigunner use it. CHPropagandaCenterVoice (Select
bprosela) is also the set of china_nuclearresearchplant, retail NuclearReactorSelect is bnursela, which the set CHNuclearReactorVoice already has. No
new set: china_nuclearresearchplant is pointed at CHNuclearReactorVoice. The new sets copy every property of the source set as it merges
(DefaultVariant:.wav for the building sets, VolumeModifier, every key), so only the listed keys differ.

CHANGE. Two new pack files in USA/yaml: voices_derived_sets.yaml (the three new sets), registered as the last line of Voices: in USA/content.yaml; rules_voice_derived_sets.yaml (`<actor>: Voiced: VoiceSet: <set>` for 11 actors), registered as the
last line of Rules:. No clip file is added.

LEFT OUT (named, not dropped): the Radar Truck (mapped to the Toxin Truck at confidence WEAK), the Battleship (clips vshi* are not converted: a clip extraction is a separate step), the King Raptor and the Avenger (two retail
events each), AssaultTroopCrawler (a STRONG guess only).

WHAT STAYS DIFFERENT FROM RETAIL. A set is a copy: a later change to the source set's other keys has to be made on the copy too. The Minigunner's retail Move, Capture, Feedback and Die lists are not compared here (the audit
shows MATCH for them) and stay the Red Guard's.

--check (read only, no engine call) prints each source set, the new keys, the actors with their set now, and the file test. --apply backs up USA/content.yaml and, with --engine, the resolved rules of the 11 actors and the control
actors (roster/_work/voice-derived-backup/<tree>-<hash>, tools/backup_key.py), writes, registers, verifies. --verify: both files are the staged text and registered, content.yaml differs from the backup by those two lines
only; the new sets hold the source's keys with the listed differences and the sources are unchanged; with --engine every listed actor's resolved rules differ from before in exactly the VoiceSet line and every control actor resolves
unchanged. The merged sets are read with this tool's loader (miniyaml, audio/generals.yaml then the pack Voices files, later key wins), not by the engine. --revert refuses (rc 2) when a file changed since the apply and restores content.yaml
byte for byte. Never writes the live archive unless VOICEDERIVED_LIVE_HOLD is set."""
import argparse
import collections
import hashlib
import json
import os
import pathlib
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import backup_key  # noqa: E402
import importlib.util  # noqa: E402

P = pathlib.Path(__file__).resolve().parent.parent
_spec = importlib.util.spec_from_file_location("fix_repair_actors", P / "tools/fix-repair-actors.py")
RA = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(RA)

LIVE = RA.LIVE
BACKUP = P / "roster/_work/voice-derived-r24-backup"
CONTENT = RA.CONTENT
VOICE_REL = "mods/cameo/ContentPacks/Generals/USA/yaml/voices_derived_sets.yaml"
RULES_REL = "mods/cameo/ContentPacks/Generals/USA/yaml/rules_voice_derived_sets.yaml"
VLINE = "\tContentPacks|Generals/USA/yaml/voices_derived_sets.yaml"
RLINE = "\tContentPacks|Generals/USA/yaml/rules_voice_derived_sets.yaml"
# (new set or None, source set, {key: ("add", codes) | ("set", codes)}, actors, set the actors end up with)
PLAN = (
    ("USASupplyCenterVoice", "PRCSupplyVoice", {"Select": ("set", ("bsuasela",))},
     ("usa_supplycenter", "usa_shockwavesupplycenter", "usa_shockwavesupplycenter_air", "usa_shockwavesupplycenter_armor")),
    ("USAPatriotVoice", "CHGatlingCannonVoice", {"Select": ("set", ("bpatsela",))},
     ("usa_emppatriot", "usa_patriotmissilesystem", "usa_shockwaveemppatriot")),
    ("RedMinigunnerVoice", "RedGuardVoice", {"Attack": ("add", ("iremata", "irematb", "irematc")), "Select": ("add", ("iremsea", "iremsec")), "Build": ("set", ("iremseb",))},
     ("china_minigunner", "china_minigunnersquad", "china_leangminigunner")),
    (None, "CHPropagandaCenterVoice", {}, ("china_nuclearresearchplant",)),
)
REPOINT = {"china_nuclearresearchplant": "CHNuclearReactorVoice"}
CONTROLS = ("china_supplycenter", "usa_patriotmissile", "china_redguard", "china_advancednuclearplant", "usa_ranger", "usa_warfactory")
HDR_V = ("# tools/fix-voice-derived-sets.py, 2026-12-06. Sets derived from sets that served actors of two retail objects; each copies every property and key of its source as it merged, with the keys listed\n"
         "# in the tool changed to the retail clips (bsuasela, bpatsela, iremata to c, iremsea, iremsec, iremseb). The clips are converted in bits/generals.\n")
HDR_R = "# tools/fix-voice-derived-sets.py, 2026-12-06. The actors take the retail object's voice set (voices_derived_sets.yaml; china_nuclearresearchplant takes the existing CHNuclearReactorVoice).\n"


def sha(b):
    return hashlib.sha1(b).hexdigest()


def tree(write):
    t = os.environ.get("GENERALS_ARCH") or sys.exit("REFUSED: set GENERALS_ARCH")
    t = pathlib.Path(t)
    if write and t.resolve() == LIVE.resolve() and not os.environ.get("VOICEDERIVED_LIVE_HOLD"):
        sys.exit("REFUSED: this tool never writes the live archive (a live hold sets VOICEDERIVED_LIVE_HOLD=<hold name>)")
    return t


def merged_nodes(t, m, skip=()):
    """{set: Node} of the voice sets as they merge (audio/generals.yaml, then the Generals packs' Voices files)"""
    mod = t / "mods/cameo"
    files = [mod / "audio/generals.yaml"]
    for fac in ("GLA", "China", "USA"):
        sec = None
        for ln in (mod / "ContentPacks/Generals" / fac / "content.yaml").read_text(encoding="utf-8").split("\n"):
            if ln.rstrip().endswith(":") and not ln.startswith("\t"):
                sec = ln.strip()
            elif sec == "Voices:" and ln.strip().startswith("ContentPacks|"):
                rel = ln.strip().split("|", 1)[1]
                if rel not in skip and (mod / "ContentPacks" / rel).is_file():
                    files.append(mod / "ContentPacks" / rel)
    out = {}
    for f in files:
        for n in m.load(f):
            if n.key.startswith("-"):
                continue
            if n.key in out:
                idx = {c.key: c for c in out[n.key].children}
                if n.value:
                    out[n.key].value = n.value
                m._merge_into(out[n.key].children, idx, n.children)
            else:
                out[n.key] = n.deep_copy()
    return out


def codes_of(node, key):
    v = node.child("Voices")
    c = v.child(key) if v else None
    return [x.strip() for x in c.value.split(",") if x.strip()] if c and c.value else None


def render(node):
    out = ["%s:" % node.key]

    def walk(n, d):
        for c in n.children:
            out.append("%s%s:%s" % ("\t" * d, c.key, (" " + c.value) if c.value else ""))
            walk(c, d + 1)
    walk(node, 1)
    return "\n".join(out) + "\n"


def derive(m, nodes):
    """({new set: (text, expected {key: codes})}, problems)"""
    res, bad = {}, []
    for new, src, ch, actors in PLAN:
        if new is None:
            continue
        s = nodes.get(src)
        if s is None:
            bad.append("source set %s not found" % src)
            continue
        d = s.deep_copy()
        d.key = new
        v = d.child("Voices")
        exp = {}
        for key, (how, codes) in ch.items():
            old = codes_of(s, key)
            if old is None:
                bad.append("%s has no %s key" % (src, key))
                continue
            final = list(codes) if how == "set" else old + [c for c in codes if c not in old]
            v.child(key).value = ", ".join(final)
            exp[key] = final
        res[new] = (render(d), exp)
    return res, bad


def files_ok(t, codes):
    d = t / "mods/cameo/bits/generals"
    return all(next((x for x in d.glob(c + ".*") if x.suffix.lower() in (".aud", ".wav", ".mp3")), None) for c in codes)


def voice_text(res):
    return HDR_V + "".join(res[new][0] + "\n" for new, _, _, _ in PLAN if new)


def rules_text():
    s = HDR_R
    for new, src, ch, actors in PLAN:
        for a in actors:
            s += "%s:\n\tVoiced:\n\t\tVoiceSet: %s\n" % (a, new or REPOINT[a])
    return s


def actor_sets(t, R):
    out = {}
    for new, src, ch, actors in PLAN:
        for a in actors:
            r = R.resolve(a)
            v = r.child("Voiced") if r else None
            out[a] = v.get("VoiceSet") if v else None
    return out


def cmd_check(t):
    m, R = RA.rules(t)
    nodes = merged_nodes(t, m)
    res, bad = derive(m, nodes)
    cur = actor_sets(t, R)
    for new, src, ch, actors in PLAN:
        print("%s <- %s" % (new or "(repoint only)", src))
        for k, (how, codes) in ch.items():
            print("   %s %s %s; old list %s; files present %s" % (k, how, ", ".join(codes), ", ".join(codes_of(nodes[src], k) or []), files_ok(t, codes)))
            bad += [] if files_ok(t, codes) else ["clip file missing for %s" % ", ".join(codes)]
        for a in actors:
            print("   actor %-34s VoiceSet now %s, after %s" % (a, cur[a], new or REPOINT[a]))
            if cur[a] != src:
                bad.append("%s has VoiceSet %s, not %s" % (a, cur[a], src))
    t_ = nodes.get("CHNuclearReactorVoice")
    if not t_ or codes_of(t_, "Select") != ["bnursela"]:
        bad.append("CHNuclearReactorVoice Select is not bnursela")
    for x in bad:
        print("  PROBLEM:", x)
    if bad:
        return 1
    print("would write", VOICE_REL)
    print(voice_text(res))
    print("would write", RULES_REL, "(%d actors)" % sum(len(a) for _, _, _, a in PLAN))
    return 0


def cmd_apply(t, eng):
    b = backup_key.folder(BACKUP, t)
    if backup_key.pending(b):
        print("REFUSED: " + backup_key.PENDING_TEXT + " (nothing touched)")
        return 2
    raw = (t / CONTENT).read_bytes()
    if (t / VOICE_REL).exists() or (t / RULES_REL).exists() or VLINE.encode() in raw or RLINE.encode() in raw:
        print("REFUSED: already applied here (nothing touched)")
        return 2
    m, R = RA.rules(t)
    nodes = merged_nodes(t, m)
    res, bad = derive(m, nodes)
    cur = actor_sets(t, R)
    for new, src, ch, actors in PLAN:
        for a in actors:
            if cur[a] != src:
                bad.append("%s has VoiceSet %s, not %s" % (a, cur[a], src))
        for k, (how, codes) in ch.items():
            if not files_ok(t, codes):
                bad.append("clip file missing for %s" % ", ".join(codes))
    if bad:
        print("REFUSED:", "; ".join(bad), "(nothing touched)")
        return 2
    listed = [a for _, _, _, acts in PLAN for a in acts]
    ctrl = [x for x in CONTROLS if R.resolve(x) is not None and x not in listed]
    before = RA.engine_all(t, listed + ctrl) if eng else {}
    backup_key.fresh(b)
    (b / "files").mkdir(parents=True, exist_ok=True)
    (b / "files" / "USA.content.yaml").write_bytes(raw)
    (b / "files" / "sets-before.txt").write_text("\n".join(sorted(nodes)) + "\n", encoding="utf-8")
    (b / "files" / "sets-before-lists.json").write_text(json.dumps({k: {c.key: c.value for c in (n.child("Voices").children if n.child("Voices") else [])} for k, n in nodes.items()}, sort_keys=True), encoding="utf-8")
    for a, txt in before.items():
        (b / "files" / (a + ".resolved-before.txt")).write_text(txt, encoding="utf-8", newline="\n")
    (b / "files" / "controls.txt").write_text("\n".join(ctrl) + "\n", encoding="utf-8", newline="\n")
    backup_key.record(b, {"USA.content.yaml": t / CONTENT})
    vt, rt = voice_text(res).encode("utf-8"), rules_text().encode("utf-8")
    nl = "\r\n" if b"\r\n" in raw else "\n"
    lines = raw.decode("utf-8").split(nl)
    s, e = RA.block(lines, "Voices:")
    lines.insert(e + 1, VLINE)
    s, e = RA.block(lines, "Rules:")
    lines.insert(e + 1, RLINE)
    # rule 24: every intended sha1 and apply.pending are on disk before the first tree write; each write is one os.replace; the revert accepts every
    # kill state
    backup_key.pack_write(b, t, [(VOICE_REL, vt), (RULES_REL, rt), (CONTENT, nl.join(lines).encode("utf-8"))])
    print("applied: %s and %s written, registered last under Voices: and Rules:; backup %s" % (VOICE_REL, RULES_REL, b))
    return backup_key.selfcheck(b, lambda: cmd_verify(t, eng))


def cmd_verify(t, eng):
    b = backup_key.folder(BACKUP, t)
    bad = []
    if backup_key.unconfirmed(b):
        print("  PROBLEM: NOT confirmed: " + backup_key.PENDING_TEXT)
        bad.append("apply.pending: the apply did not finish its own check")
    bc = b / "files" / "USA.content.yaml"
    for rel in (VOICE_REL, RULES_REL):
        if not (t / rel).is_file():
            bad.append("%s is missing" % rel)
    nlr = (t / CONTENT).read_bytes()
    nl = "\r\n" if b"\r\n" in nlr else "\n"
    lines = nlr.decode("utf-8").split(nl)
    s, e = RA.block(lines, "Voices:")
    if VLINE not in lines[s:e + 1]:
        bad.append("USA/content.yaml does not register voices_derived_sets.yaml under Voices:")
    s, e = RA.block(lines, "Rules:")
    if RLINE not in lines[s:e + 1]:
        bad.append("USA/content.yaml does not register rules_voice_derived_sets.yaml under Rules:")
    if bc.is_file() and [l for l in lines if l not in (VLINE, RLINE)] != bc.read_bytes().decode("utf-8").split(nl):
        bad.append("USA/content.yaml differs from the backup by more than the two registration lines")
    nsets = 0
    if not bad and (b / "files" / "sets-before-lists.json").is_file():
        m, R = RA.rules(t)
        before = json.loads((b / "files" / "sets-before-lists.json").read_text(encoding="utf-8"))
        nodes = merged_nodes(t, m)
        # the pack files are the text this tool writes for the backed-up lists
        mb = merged_nodes(t, m, skip=("Generals/USA/yaml/voices_derived_sets.yaml",))
        res, pb = derive(m, mb)
        bad += pb
        if (t / VOICE_REL).read_text(encoding="utf-8") != voice_text(res):
            bad.append("voices_derived_sets.yaml is not the text this tool writes")
        if (t / RULES_REL).read_text(encoding="utf-8") != rules_text():
            bad.append("rules_voice_derived_sets.yaml is not the text this tool writes")
        for new, (txt, exp) in res.items():
            n = nodes.get(new)
            src = next(s_ for n_, s_, _, _ in PLAN if n_ == new)
            if n is None:
                bad.append("%s is not in the merged sets" % new)
                continue
            for k, vv in exp.items():
                if codes_of(n, k) != vv:
                    bad.append("%s %s is %s, expected %s" % (new, k, codes_of(n, k), vv))
            for c in nodes[src].child("Voices").children:
                if c.key not in exp and (n.child("Voices").child(c.key) is None or n.child("Voices").child(c.key).value != c.value):
                    bad.append("%s %s differs from the source" % (new, c.key))
            if [(c.key, c.value) for c in n.children if c.key != "Voices"] != [(c.key, c.value) for c in nodes[src].children if c.key != "Voices"]:
                bad.append("%s properties differ from %s" % (new, src))
            nsets += 1
        for k, lst in before.items():
            now = {c.key: c.value for c in (nodes[k].child("Voices").children if nodes[k].child("Voices") else [])}
            if now != lst:
                bad.append("source set %s changed (it must not)" % k)
        for a, sname in actor_sets(t, R).items():
            want = next((n_ or REPOINT[a]) for n_, _, _, acts in PLAN if a in acts)
            if sname != want:
                bad.append("%s: merged VoiceSet is %s, expected %s" % (a, sname, want))
    ctrl = [x for x in (b / "files" / "controls.txt").read_text(encoding="utf-8").split("\n") if x] if (b / "files" / "controls.txt").is_file() else []
    nchg = nsame = 0
    if eng and not bad and bc.is_file():
        listed = [a for _, _, _, acts in PLAN for a in acts]
        after = RA.engine_all(t, listed + ctrl)
        for a in listed + ctrl:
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
            cb, ca = collections.Counter(bef), collections.Counter(aft)
            rem, add = list((cb - ca).elements()), list((ca - cb).elements())
            want = next((n_ or REPOINT[a]) for n_, _, _, acts in PLAN if a in acts)
            src = next(s_ for _, s_, _, acts in PLAN if a in acts)
            if len(bef) != len(aft) or rem != ["\tVoiceSet: %s" % src] or add != ["\tVoiceSet: %s" % want]:
                bad.append("%s: resolved rules differ in more than the VoiceSet line (removed %s, added %s)" % (a, rem[:3], add[:3]))
            else:
                nchg += 1
        print("engine: %d actors differ from before in exactly the VoiceSet line; %d control actors identical (%s)" % (nchg, nsame, ", ".join(ctrl)))
    if nsets:
        print("merged sets: %d new sets hold the source's keys with the listed differences; the source sets are unchanged" % nsets)
    for x in bad:
        print("  PROBLEM:", x)
    print("PASS" if not bad else "FAIL")
    return 1 if bad else 0


def cmd_revert(t):
    b = backup_key.folder(BACKUP, t)
    rc, text = backup_key.pack_revert(b, t, {CONTENT: b / "files" / "USA.content.yaml"})   # also the way back after a killed apply or a killed revert
    if rc:
        print("REFUSED: " + text)
        return rc
    ok, text = backup_key.restored(b, {"USA.content.yaml": t / CONTENT})
    if not ok or (t / VOICE_REL).exists() or (t / RULES_REL).exists():
        print("FAIL: revert not byte equal;", text)
        return 1
    print("reverted; USA/content.yaml equals the backup, the two pack files are removed")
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
