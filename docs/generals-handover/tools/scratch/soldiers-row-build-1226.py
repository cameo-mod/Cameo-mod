"""Builds the SOLDIERS row for the #808 tree: the new one-byte soldier sheets and the rules that give each soldier its own palette. Writes
roster/_work/art-1221/soldiers-row/ (sheets.tsv, files/, yaml/); tools/fix-soldiers-1226.py applies it.

    py -I -B tools/scratch/soldiers-row-build-1226.py [soldier ...]      default: every finished folder of soldier-onebyte

A soldier's death types split in two: the ones that draw his own sheets take his palette, burn and toxin (shared sheets) keep "generals". Each block
is checked by resolving the whole tree with it (promotion_model_1221), parents before the actors that inherit them. 12-29: PLAYED below mends the
sequences a match can play that still drew another game's picture with the soldier's own table (garbled shapes; artsound-1228/pictures/sweep.py lists
them). Sequence lines, and a parachute sheet for the five that had none: the standing sheet with the shadow pixels (place 192) cleared."""
import collections, hashlib, json, os, pathlib, shutil, sys

from PIL import Image, PngImagePlugin

P = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(P / "tools"))
import promotion_model_1221 as m

ART = P / "roster/_work/art-1221"
TREE = P / "roster/_work/logic-1221/merge-view"
BITS = TREE / "mods/cameo/bits/generals"
WORK = pathlib.Path(os.environ.get("SOLDIERS1226_WORK") or ART / "soldiers-row")     # die3-three-1226.py builds its row aside and swaps it in once checked
TAG = "rules_soldier_looks_1226.yaml"
RAMP = ", ".join(str(i) for i in range(176, 192))
DEATHS = ("WithFacingDeathAnimation", "WithDeathAnimation")


# one death type, two animations: the Worker's "effect" trait draws the burn and toxin sheets and an RA2 virus death beside the death that draws them
# in the Generals colors. Those three types come off it; electricity stays.
MEND = {"gla_worker": ("WithDeathAnimation@effect", ("RadiationDeath", "PsychicDeath", "TiberiumDeath"))}


# ( sat 4.4 px higher than every other movement of theirs (Offset 0,-11.88 against 0,-7): they hopped up when they stopped. The same number holds for
# the new sheets (cells grown evenly on every side).
OFFSETS = {"gla_rebel": ("stand", "0,-7"), "gla_toxinrebel": ("stand", "0,-7")}


NEVER = "enable-shadows && !enable-shadows"

# picture set -> the sequences to point at its own sheets: "" the standing sheet, "parachute" its parachute sheet
PLAYED = {"gla_angrymob": {"stand2": "", "parachute": "parachute"}, "gla_angrymobmolotov": {"stand2": "", "parachute": "parachute"},
          "gla_stingersoldier": {"parachute": "parachute", "prone-stand2": ""}, "gla_saboteur": {"parachute": "parachute"},
          "gla_rebel": {"parachute": "parachute"}, "gla_toxinrebel": {"parachute": "parachute"}, "gla_rpgtrooper": {"parachute": "parachute"},
          "gla_terrorist": {"shoot": ""}}


def sha(data):
    return hashlib.sha1(data).hexdigest()


def kv(node):
    return {g.key: g.value for g in node.children}


# the two that had no sheets of their own: new image, the converted soldier whose sequence set and death types it takes, the actor, the old death traits
NEW = {"gla_angrymobmolotov": ("gla_angrymob", "gla_angrymobgunman_slave", "gla_angrymobmolotov_slave"),
       "gla_stingersoldier": ("gla_rpgtrooper", "gla_rpgtrooper", "gla_stingersite_soldier")}
# Pathfinder, Pilot and Burton blown up drew Red Alert soldiers; their own three clips are in <soldier>-die3.png once die3-three-1226.py has made it
DIE3 = {"usa_pathfinder": 120, "usa_pilot": 118, "usa_colonelburton": 120}      # Tick: the three clips' time x 1.2 over the poses
STAND_IN = {"deployed": "", "die": "die1", "die4": "die3", "idle3": "idle1", "idle4": "idle1", "stand2": "", "stand-injured": "", "run-injured": "run",
            "shoot-injured": "shoot", "idle": "idle1"}


def new_image(image, sheets, seq, node):
    """the new soldier's sequences: the reference soldier's, each sheet swapped for his own (hold frames kept), sheet offsets from his render"""
    ref = NEW[image][0]
    have = {n: int(Image.open(sheets[n][1]).info["FrameAmount"]) // 8 for n in sheets if sheets[n][0] == image}
    renders = ART / "new-soldiers"
    out = [image + ":"]
    for q in seq[ref].children:
        fields = [(g.key, g.value) for g in q.children]
        d = dict(fields)
        file = d.get("Filename") or ""
        if file.startswith(ref) and file.endswith(".png"):
            state = file[len(ref):-4].lstrip("_").replace("_", "-")
            if image + ("_" + state.replace("-", "_") if state else "") + ".png" not in have:
                state = STAND_IN.get(state, STAND_IN.get(q.key, state))
            name = image + ("_" + state.replace("-", "_") if state else "") + ".png"
            if name not in have:
                raise SystemExit("%s %s: no sheet for %s" % (image, q.key, file))
            per = have[name]
            base = renders / ("render-die3" if state == "die3" else "render-wide") / image
            fin = base if state in ("", "die3", "parachute") else base / state
            offset = json.loads((fin / (image + ".finish.json")).read_text(encoding="utf-8"))["offset"]
            held = [int(x) for x in (d.get("Frames") or "").replace(" ", "").split(",") if x]
            # a hold list names frames of the whole sheet (all eight facings) and its Length and Stride count the list: it stays when the sheet has as many frames
            if held:        # the same beats on his own frames: per facing, frame k of the reference's sheet becomes the frame as far along his
                of = int(Image.open(BITS / file).info["FrameAmount"]) // 8
                if max(held) >= 8 * of:
                    raise SystemExit("%s %s: the hold list ends at frame %d, %s has %d" % (image, q.key, max(held), file, 8 * of))
                d["Frames"] = ", ".join(str(i // of * per + round((i % of) * (per - 1) / max(1, of - 1))) for i in held)
            d.update(Filename=name, Offset="%d,%d" % (round(offset[0]), round(offset[1])))
            if not held:
                d["Length"] = d["Stride"] = str(per)
            if q.key in ("shoot", "shoot-injured", "damaged-shoot") and per == 8:
                d["Tick"] = "150"       # four frames wind up, four throw: the bottle leaves at the weapon's 15-tick delay
            keys = [k for k, _ in fields] + [k for k in ("Stride", "Length") if k not in dict(fields)]
            fields = [(k, d[k]) for k in keys if k in d]
        out.append("\t%s:" % q.key)
        out += ["\t\t%s: %s" % (k, v) if v is not None else "\t\t%s:" % k for k, v in fields]
    # what the actor's own body asks for and the reference soldier has no name for (the Stinger soldier stands on "stand, stand2"): his standing picture again
    have_ = {l[1:-1] for l in out if l.startswith("\t") and not l.startswith("\t\t")}
    asked = [x.strip() for c in node.children if c.key.split("@")[0] == "WithInfantryBody" for g in c.children
             if g.key in ("StandSequences", "IdleSequences", "DefaultAttackSequence", "MoveSequence") and g.value for x in g.value.split(",")]
    at = out.index("\tstand:")
    stand = [l for l in out[at + 1:next((i for i in range(at + 1, len(out)) if not out[i].startswith("\t\t")), len(out))]]
    for name in asked:
        if name not in have_ and name != "parachute":
            out += ["\t%s:" % name] + stand
            have_.add(name)
    return out


def add_parachutes(sheets):
    """a parachute sheet for each PLAYED set that has none: its standing sheet without the ground shadow"""
    out = WORK / "derived"
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True)
    for image, wanted in PLAYED.items():
        name = image + "_parachute.png"
        if wanted.get("parachute") != "parachute" or name in sheets or image + ".png" not in sheets:
            continue
        soldier, source = sheets[image + ".png"]
        im = Image.open(source)
        new = Image.frombytes("P", im.size, im.tobytes().translate(bytes(0 if v == 192 else v for v in range(256))))
        new.putpalette(im.getpalette())
        info = PngImagePlugin.PngInfo()
        for key in ("FrameSize", "FrameAmount"):
            info.add_text(key, im.info[key])
        new.save(out / name, pnginfo=info, transparency=im.info["transparency"])
        sheets[name] = (soldier, out / name)


def played_lines(image, stand, sheets):
    """the PLAYED sequences of a picture set, from its standing sequence's fields; every field is named, so that nothing of the old entry stays"""
    out = []
    for seq_name, state in PLAYED.get(image, {}).items():
        d = dict(stand)
        d.update(Start="0", Facings="8", Length="1", Stride="1", ShadowStart="-1")
        if state == "parachute":
            name = image + "_parachute.png"
            per = str(int(Image.open(sheets[name][1]).info["FrameAmount"]) // 8)
            d.update(Filename=name, Length=per, Stride=per, Tick="120")
        out += ["\t%s:" % seq_name] + ["\t\t%s: %s" % (k, v) for k, v in d.items()]
    return out


def replace_entries(block_lines, add):
    """the sequence entries of `add` take the place of same-named entries in a set's block; the others are appended"""
    names = {l for l in add if l.startswith("\t") and not l.startswith("\t\t")}
    kept, skip = [], False
    for l in block_lines:
        if l.startswith("\t") and not l.startswith("\t\t"):
            skip = l in names
        if not skip:
            kept.append(l)
    return kept + add


def new_block(image, rules, files, sheets):
    ref_image, ref_actor, actor = NEW[image]
    node, ref = rules[actor], rules[ref_actor]
    pal = "generals_" + image
    lines = ["\tRenderSprites:", "\t\tImage: " + image, "\t\tPlayerPalette: generals"]
    bodies = [c.key for c in node.children if c.key.split("@")[0] == "WithInfantryBody"]
    for key in bodies:
        lines += ["\t%s:" % key, "\t\tPalette: " + pal, "\t\tIsPlayerPalette: true"]
    lines += ["\t-%s:" % c.key for c in node.children if c.key.split("@")[0] in DEATHS and c.key != "WithDeathAnimation@effect"]
    # the removed second electricity trait also covered Tesla: the kept one takes it, as the reference soldier's does
    kept = {t.key for c in node.children if c.key == "WithDeathAnimation@effect" for g in c.children if g.key == "DeathTypes" for t in g.children}
    theirs = {t.key: t.value.strip() for c in ref.children if c.key == "WithDeathAnimation@effect" for g in c.children if g.key == "DeathTypes" for t in g.children}
    if set(theirs) - kept:
        lines += ["\tWithDeathAnimation@effect:", "\t\tDeathTypes:"] + ["\t\t\t%s: %s" % (t, theirs[t]) for t in sorted(set(theirs) - kept)]
    main = next(c for c in ref.children if c.key.split("@")[0] == "WithFacingDeathAnimation" and "@shared" not in c.key)
    types = collections.OrderedDict((t.key, t.value.strip()) for c in ref.children if c.key.split("@")[0] == "WithFacingDeathAnimation" and c.key != "WithFacingDeathAnimation@effect"
                                    for g in c.children if g.key == "DeathTypes" for t in g.children)
    own = collections.OrderedDict((k, v) for k, v in types.items() if files.get("die" + v) in sheets)
    shared = collections.OrderedDict((k, v) for k, v in types.items() if k not in own)
    lines += ["\tWithFacingDeathAnimation@soldier_" + image + ":", "\t\tCrushedSequence: die-crushed", "\t\tDeathSequencePalette: " + pal, "\t\tDeathTypes:"]
    lines += ["\t\t\t%s: %s" % kv_ for kv_ in own.items()]
    lines += ["\tWithFacingDeathAnimation@shared_" + image + ":", "\t\tDeathSequencePalette: generals", "\t\tDeathTypes:"] + ["\t\t\t%s: %s" % kv_ for kv_ in shared.items()]
    return lines


def folder_of(soldier):
    pass
    return ART / "soldier-p8/ranger/usa_ranger" if soldier == "usa_ranger" else ART / "soldier-onebyte" / soldier


def drawn_by(trait_fields, files, sheets, own):
    """the soldier whose sheets a body trait draws (the Biohazard Tech drops down ropes with the Ranger's pictures): from the sequence it stands in"""
    name = (trait_fields.get("StandSequences") or "stand").split(",")[0].strip()
    file = files.get(name)
    return sheets[file][0] if file in sheets else own


def sheets_of(soldiers):
    """sheet name in the tree -> (soldier, new file)"""
    out = {}
    for s in soldiers:
        for f in sorted(folder_of(s).glob("*.png")):
            name = f.name.replace("-", "_")
            if not (BITS / name).is_file() and s not in NEW and name not in {d + "_die3.png" for d in DIE3}:
                raise SystemExit("not in the tree: " + name)
            out[name] = (s, f)
    return out


def palette_sheet(soldier, sheets):
    """the soldier's sheets must all carry one table; returns the file the game reads it from"""
    mine = sorted(n for n, (s, _) in sheets.items() if s == soldier)
    tables = set()
    for n in mine:
        im = Image.open(sheets[n][1])
        if im.mode != "P":
            raise SystemExit("not one byte a pixel: " + n)
        tables.add((tuple(im.getpalette() or []), str(im.info.get("transparency"))))
    if len(tables) != 1:
        raise SystemExit("%s: %d different tables in his sheets" % (soldier, len(tables)))
    clear = Image.open(sheets[mine[0]][1]).info.get("transparency")
    if not isinstance(clear, bytes) or clear[0] != 0 or clear[192] != 140:
        raise SystemExit("%s: the table has no clear place 0 and 140-alpha shadow 192" % soldier)
    return min(mine, key=len)


def death_sequences(image, sheets):
    """die3 and die4 of a soldier with his own explosion death, with the corpse hold of fix-infantry-corpse-hold.py (10 s, the last 2 s fading)"""
    name, tick = image + "_die3.png", DIE3[image]
    n = int(Image.open(sheets[name][1]).info["FrameAmount"]) // 8
    fin = json.loads((ART / "die3-three/render-die3" / image / "die3a" / (image + ".finish.json")).read_text(encoding="utf-8"))
    hold, fade = -(-10000 // tick), max(1, round(2000 / tick))
    length = n + hold
    frames = [f * n + i for f in range(8) for i in list(range(n)) + [n - 1] * hold]
    alpha = ["1"] * (length - fade) + [("%.3f" % (1 - (i + 1) / fade)).rstrip("0").rstrip(".") or "0" for i in range(fade)]
    fields = [("Filename", name), ("Start", "0"), ("Length", str(length)), ("Stride", str(length)), ("Facings", "8"), ("Tick", str(tick)), ("Scale", "1"),
              ("Offset", "%d,%d" % (round(fin["offset"][0]), round(fin["offset"][1]))), ("ShadowStart", "-1"), ("ZOffset", "-512"),
              ("Frames", ", ".join(map(str, frames))), ("Alpha", ", ".join(alpha))]
    out = [image + ":"]
    for q in ("die3", "die4"):
        out += ["\t%s:" % q] + ["\t\t%s: %s" % kv_ for kv_ in fields]
    return out


def files_of(seq, image):
    out, default = {}, None
    node = seq[image]
    for s in node.children:
        f = next((g.value for g in s.children if g.key == "Filename"), None)
        if s.key == "Defaults":
            default = f
        out[s.key] = f
    return {k: (v or default or "").split("|")[-1] for k, v in out.items()}


def image_of(actor, node):
    render = next((c for c in node.children if c.key.split("@")[0] == "RenderSprites"), None)
    return (render and kv(render).get("Image")) or actor


def death_list(node, files):
    """[(trait key, type, sequence, palette)] of every death the actor draws"""
    out = []
    for c in node.children:
        if c.key.split("@")[0] not in DEATHS:
            continue
        f = kv(c)
        types = next((g for g in c.children if g.key == "DeathTypes"), None)
        for t in (types.children if types else []):
            for n in t.value.split(","):
                out.append((c.key, t.key, (f.get("DeathSequence") or "die") + n.strip(), f.get("DeathSequencePalette") or "player"))
    return out


def block(actor, soldier, node, files, sheets):
    """the lines that take the actor from its state in `node` to the soldier's own palette; [] when it is already there"""
    pal = "generals_" + soldier
    lines = []
    for c in node.children:
        base, f = c.key.split("@")[0], kv(c)
        body = base == "WithInfantryBody"
        sprite = base == "WithSpriteBody" and files.get(f.get("Sequence") or "idle") in sheets
        want_pal = "generals_" + (drawn_by(f, files, sheets, soldier) if body else soldier)
        if (body or sprite) and (f.get("Palette"), f.get("IsPlayerPalette")) != (want_pal, "true"):
            lines += ["\t%s:" % c.key, "\t\tPalette: " + want_pal, "\t\tIsPlayerPalette: true"]
        if base == "WithShadow" and f.get("RequiresCondition") != NEVER:      # his sheets carry their own shadow; removing the trait would leave its
            lines += ["\t%s:" % c.key, "\t\tRequiresCondition: " + NEVER]           # condition unused (an engine warning), so it is switched off
    old = [c for c in node.children if c.key.split("@")[0] == "WithFacingDeathAnimation"
           and (kv(c).get("DeathSequencePalette") or "").startswith("generals") and c.key != "WithFacingDeathAnimation@effect"]
    types, fields = collections.OrderedDict(), {}
    extra_lines = []
    for c in node.children:            # the explosion death that had no facings moves to the facing trait once the soldier has his own sheet for it
        if soldier in DIE3 and c.key.split("@")[0] == "WithDeathAnimation" and c.key != "WithDeathAnimation@effect" and files.get("die3") == soldier + "_die3.png":
            moved = [t for g in c.children if g.key == "DeathTypes" for t in g.children]
            if moved and all(t.value.strip() in ("3", "4") for t in moved):
                extra_lines.append("\t-%s:" % c.key)
                for t in moved:
                    types[t.key] = t.value.strip()
    for c in old:
        f = kv(c)
        for k, v in f.items():
            if k not in ("DeathTypes", "DeathSequencePalette", "CrushedSequence"):
                fields[k] = v
        if f.get("CrushedSequence"):
            fields["CrushedSequence"] = f["CrushedSequence"]
        for t in next(g for g in c.children if g.key == "DeathTypes").children:
            types[t.key] = t.value.strip()
    if not old:
        return lines
    seqname = lambda n: (fields.get("DeathSequence") or "die") + n
    own = collections.OrderedDict((k, v) for k, v in types.items() if files.get(seqname(v)) in sheets)
    shared = collections.OrderedDict((k, v) for k, v in types.items() if k not in own)
    # one damage carries Incendiary beside ExplosionDeath in 41 weapons: with two traits that would play two deaths. FireDeath, which
    # comes with Incendiary in 751 of the 806 warheads that have it, stays; only the crate nuke has Incendiary alone.
    if "FireDeath" in shared:
        shared.pop("Incendiary", None)
    want = [("WithFacingDeathAnimation@soldier_" + soldier, own, pal)] + ([("WithFacingDeathAnimation@shared_" + soldier, shared, "generals")] if shared else [])
    have = [(c.key, collections.OrderedDict((t.key, t.value.strip()) for t in next(g for g in c.children if g.key == "DeathTypes").children),
             kv(c).get("DeathSequencePalette")) for c in old]
    if have == want and not extra_lines:
        return lines
    lines += extra_lines + ["\t-%s:" % c.key for c in old]
    for name, group, palette in want:
        lines.append("\t%s:" % name)
        for k, v in fields.items():
            if k == "CrushedSequence" and "@shared" in name:
                continue
            lines.append("\t\t%s: %s" % (k, v))
        lines += ["\t\tDeathSequencePalette: " + palette, "\t\tDeathTypes:"] + ["\t\t\t%s: %s" % kvp for kvp in group.items()]
    return lines


def main():
    soldiers = sys.argv[1:] or sorted(d.name for d in (ART / "soldier-onebyte").iterdir()
                                      if d.is_dir() and (d / "palette.json").is_file() and not d.name.endswith("colors")) + ["usa_ranger"]
    sheets = sheets_of(soldiers)
    add_parachutes(sheets)
    before_findings, rules = m.resolved(TREE, "rules")
    seq = m.resolved(TREE, "sequences")[1]

    # who draws the sheets: the soldier whose stand (or first death) sheet the actor's image shows
    actors = {}
    for actor, node in rules.items():
        if actor.startswith("^") or not any(c.key.split("@")[0] == "RenderSprites" for c in node.children):
            continue
        image = image_of(actor, node)
        if image not in seq or not any(c.key.split("@")[0] == "WithInfantryBody" for c in node.children):
            continue
        files = files_of(seq, image)
        for name in ("stand", "die1", "die"):
            if files.get(name) in sheets:
                actors[actor] = (sheets[files[name]][0], image, files)
                break
    print("soldiers", len(soldiers), "sheets", len(sheets), "actors", len(actors))

    # inheritance depth: parents get their block before the children that inherit them
    raw = collections.defaultdict(set)
    for f in (TREE / "mods/cameo/ContentPacks/Generals").rglob("*.yaml"):
        cur = None
        for line in f.read_text(encoding="utf-8-sig").splitlines():
            if line and not line[0].isspace() and line.rstrip().endswith(":"):
                cur = line.rstrip()[:-1]
            elif cur and line.lstrip().startswith("Inherits"):
                raw[cur].add(line.split(":", 1)[1].strip())

    def depth(a, seen=()):
        return 1 + max((depth(p, seen + (a,)) for p in raw.get(a, ()) if p not in seen), default=0)

    faction = {a: ("China" if a.startswith("china") else "GLA" if a.startswith("gla") else "USA") for a in actors}
    newcomers = [s for s in soldiers if s in NEW]
    seqdir = WORK / "sequences"
    shutil.rmtree(seqdir, ignore_errors=True)
    mends = [i for i in OFFSETS if i in soldiers]
    thrown = [s for s in soldiers if s in DIE3 and s + "_die3.png" in sheets]
    if newcomers or mends or thrown:
        seqdir.mkdir(parents=True)
    if thrown:
        text_ = ["# fix-soldiers-1226: Pathfinder's, Pilot's and Colonel Burton's own explosion death"] + [l for s in thrown for l in [""] + death_sequences(s, sheets)]
        (seqdir / "USA.yaml").write_text("\n".join(text_) + "\n", encoding="utf-8", newline="\n")
    played = [i for i in PLAYED if i + ".png" in sheets]
    if played:
        seqdir.mkdir(parents=True, exist_ok=True)
    if newcomers or mends or played:
        text_ = ["# fix-soldiers-1226: the two soldiers that had no sheets of their own, two standing Offsets, and the played sequences that drew other pictures"]
        for s in newcomers:
            block_ = new_image(s, sheets, seq, rules[NEW[s][2]])
            if s in played:
                at = block_.index("\tstand:")
                stand = dict(l.strip().split(": ", 1) for l in block_[at + 1:next((i for i in range(at + 1, len(block_)) if not block_[i].startswith("\t\t")), len(block_))])
                block_ = [block_[0]] + replace_entries(block_[1:], played_lines(s, stand, sheets))
            text_ += [""] + block_
        for i in sorted(set(mends) | (set(played) - set(newcomers))):
            text_ += ["", i + ":"]
            if i in mends:
                text_ += ["\t%s:" % OFFSETS[i][0], "\t\tOffset: " + OFFSETS[i][1]]
            if i in played:
                stand = next(c for c in seq[i].children if c.key == "stand")
                fields = {g.key: (g.value or "").strip() for g in stand.children}
                if i in mends and OFFSETS[i][0] == "stand":
                    fields["Offset"] = OFFSETS[i][1]
                text_ += played_lines(i, fields, sheets)
        (seqdir / "GLA.yaml").write_text("\n".join(text_) + "\n", encoding="utf-8", newline="\n")
    if thrown:          # from here on the three images' die3 and die4 are the new sheets
        seq = m.resolved(TREE, "sequences", extra=sorted(seqdir.glob("*.yaml")))[1]
        for actor, (soldier, image, files) in list(actors.items()):
            actors[actor] = (soldier, image, files_of(seq, image))
    out = WORK / "yaml"
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True)
    head = "# fix-soldiers-1226: every soldier's colors come from his own sheets' table (tools/fix-soldiers-1226.py)\n"
    world = [head, "World:"]
    for s in soldiers:
        sheet = palette_sheet(s, sheets)
        world += ["\tPaletteFromEmbeddedSpritePalette@generals_%s_base:" % s, "\t\tName: generals_%s_base" % s, "\t\tFilename: " + sheet,
                  "\tPlayerColorPalette@generals_%s:" % s, "\t\tBaseName: generals_" + s, "\t\tBasePalette: generals_%s_base" % s,
                  "\t\tRemapIndex: " + RAMP]
    text = {"USA": world, "China": [head], "GLA": [head]}
    paths = {k: out / (k + ".yaml") for k in text}

    def flush():
        for k, lines in text.items():
            paths[k].write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

    levels = collections.defaultdict(list)
    for a in actors:
        levels[depth(a)].append(a)
    for d in sorted(levels):
        flush()
        state = m.resolved(TREE, "rules", extra=list(paths.values()))[1]
        for a in sorted(levels[d]):
            soldier, image, files = actors[a]
            lines = block(a, soldier, state[a], files, sheets)
            if a in MEND:
                trait, gone = MEND[a]
                lines += ["\t%s:" % trait, "\t\tDeathTypes:"] + ["\t\t\t-%s:" % t for t in gone]
            if lines:
                text[faction[a]] += ["", a + ":"] + lines
    for s in newcomers:
        ref_image, ref_actor, actor = NEW[s]
        files = {q.key: next((g.value for g in q.children if g.key == "Filename"), "") for q in m.resolved(TREE, "sequences", extra=sorted(seqdir.glob("*.yaml")))[1][s].children}
        text["GLA"] += ["", actor + ":"] + new_block(s, rules, files, sheets)
    flush()

    # check the whole result against the tree as it was
    findings, state = m.resolved(TREE, "rules", extra=list(paths.values()))
    new = [f for f in map(str, findings) if f not in set(map(str, before_findings))]
    bad = list(new[:10])
    for a, (soldier, image, files) in sorted(actors.items()):
        pal = "generals_" + soldier
        was, now = death_list(rules[a], files), death_list(state[a], files)
        mk, mt = MEND.get(a, (None, ()))
        was = [x for x in was if not (x[0] == mk and x[1] in mt)]
        lost = {("Incendiary", s) for _, t, s, _ in was if t == "Incendiary" and any(x == "FireDeath" for _, x, _, _ in now)}
        if sorted((t, s) for _, t, s, _ in was if (t, s) not in lost) != sorted((t, s) for _, t, s, _ in now):
            bad.append("%s: deaths changed: lost %s, gained %s" % (a, sorted(set((t, s) for _, t, s, _ in was) - set((t, s) for _, t, s, _ in now)),
                                                             sorted(set((t, s) for _, t, s, _ in now) - set((t, s) for _, t, s, _ in was))))
        for key, t, s, p in now:
            mine = files.get(s) in sheets
            if (mine and p != "generals_" + sheets[files[s]][0]) or (not mine and p == pal):
                bad.append("%s: death %s %s (%s) draws %s with palette %s" % (a, t, s, key, files.get(s), p))
        for c in state[a].children:
            base, f = c.key.split("@")[0], kv(c)
            if base == "WithInfantryBody":
                for seq_name in [x.strip() for k in ("StandSequences", "IdleSequences", "DefaultAttackSequence") for x in (f.get(k) or "").split(",") if x.strip()] + ["stand" if not f.get("StandSequences") else ""]:
                    file = files.get(seq_name)
                    if file in sheets and f.get("Palette") != "generals_" + sheets[file][0]:
                        bad.append("%s: %s draws %s with %s" % (a, c.key, file, f.get("Palette")))
            if base == "WithSpriteBody" and files.get(f.get("Sequence") or "idle") in sheets and f.get("Palette") != pal:
                bad.append("%s: %s has palette %s" % (a, c.key, f.get("Palette")))
            if base == "WithShadow" and f.get("RequiresCondition") != NEVER:
                bad.append(a + " still draws a second shadow")
    for a, node in state.items():                       # nobody else may draw these sheets with another table
        if a.startswith("^") or a in actors:
            continue
        image = image_of(a, node)
        if image in seq and any(v in sheets for v in files_of(seq, image).values()):
            print("note: %s uses image %s with a new sheet and has no infantry body" % (a, image))

    if newcomers:
        newseq = m.resolved(TREE, "sequences", extra=sorted(seqdir.glob("*.yaml")))[1]
        for s in newcomers:
            actor, pal = NEW[s][2], "generals_" + s
            files = files_of(newseq, s)
            now = death_list(state[actor], files)
            asked = {t for _, t, _, _ in death_list(rules[actor], {})}
            if asked - {t for _, t, _, _ in now}:
                bad.append("%s: death types without an animation now: %s" % (actor, sorted(asked - {t for _, t, _, _ in now})))
            twice = [t for t, n in collections.Counter(t for _, t, _, _ in now).items() if n > 1]
            if twice:
                bad.append("%s: two animations for %s" % (actor, twice))
            for key, t, q, p in now:
                if q not in files or not files[q]:
                    bad.append("%s: death %s asks for a missing sequence %s" % (actor, t, q))
                elif (files[q] in sheets) != (p == pal) and key != "WithDeathAnimation@effect":
                    bad.append("%s: death %s %s draws %s with %s" % (actor, t, q, files[q], p))
            print(actor, "image", s, "sequences", len(files), "deaths", len(now))

    for a in sorted(set(actors) | {NEW[s][2] for s in newcomers}):
        types = collections.Counter(t for c in state[a].children if c.key.split("@")[0] in DEATHS for g in c.children if g.key == "DeathTypes" for t in [x.key for x in g.children])
        if any(n > 1 for n in types.values()):
            bad.append("%s: still two animations for %s" % (a, [t for t, n in types.items() if n > 1]))

    if mends:
        fixed = m.resolved(TREE, "sequences", extra=sorted(seqdir.glob("*.yaml")))[1]
        for i in mends:
            got = {kv(q).get("Offset", "").replace(" ", "") for q in fixed[i].children if (kv(q).get("Filename") or "").startswith(i) and q.key in ("stand", "run", "shoot", "die1")}
            if got != {OFFSETS[i][1]}:
                bad.append("%s: offsets %s" % (i, sorted(got)))

    ours = set()
    for f in list((TREE / "mods/cameo/ContentPacks/Generals").rglob("*.yaml")) + [TREE / "mods/cameo/rules/generals.yaml"]:
        if f.is_file():
            ours |= {l.rstrip()[:-1] for l in f.read_text(encoding="utf-8-sig").splitlines() if l and l[0] not in " \t^#" and l.rstrip().endswith(":")}
    newseq_all = m.resolved(TREE, "sequences", extra=sorted(seqdir.glob("*.yaml")) if seqdir.is_dir() else [])[1]
    table = ["actor\timage\tbody pictures in the row\tof soldier\tbody pictures not in the row\twhy not"]
    for a in sorted(ours):
        if a not in state or not any(c.key.split("@")[0] == "WithInfantryBody" for c in state[a].children):
            continue
        image = image_of(a, state[a])
        files = files_of(newseq_all, image)
        asked = []
        for c in state[a].children:
            if c.key.split("@")[0] == "WithInfantryBody":
                f = kv(c)
                for k, default in (("StandSequences", "stand"), ("IdleSequences", ""), ("DefaultAttackSequence", ""), ("MoveSequence", "run")):
                    asked += [x.strip() for x in (f.get(k) or default).split(",") if x.strip()]
        asked += [q for _, _, q, _ in death_list(state[a], files)]
        used = [(q, files.get(q) or "-") for q in dict.fromkeys(asked)]
        inside = sorted({f for _, f in used if f in sheets})
        outside = sorted({f for _, f in used if f not in sheets})
        why = []
        for f in outside:
            if f in ("generals_burndeath.png", "generals_toxicdeath.png"):
                why.append(f + " is the shared burn/toxin picture, keeps the Generals table")
            elif f.startswith("generals_flaminginfantry"):
                why.append(f + " is the original's burning soldier, not changed")
            elif f.endswith(".shp") or f == "-":
                why.append(f + " is Cameo's own picture (" + ", ".join(q for q, x in used if x == f)[:40] + ")")
            else:
                why.append(f + " NOT COVERED")
        table.append("%s\t%s\t%d\t%s\t%s\t%s" % (a, image, len(inside), ", ".join(sorted({sheets[f][0] for f in inside})) or "-", ", ".join(outside) or "-", "; ".join(why) or "-"))
    (WORK / "actors-proof.tsv").write_text("\n".join(table) + "\n", encoding="utf-8", newline="\n")
    print("coverage table: %d infantry actors, %d with a picture NOT COVERED, %d without any picture in the row" % (
        len(table) - 1, sum("NOT COVERED" in l for l in table), sum("\t0\t-\t" in l for l in table)))

    rows = []
    shutil.rmtree(WORK / "files", ignore_errors=True)
    (WORK / "files").mkdir(parents=True)
    for name, (s, f) in sorted(sheets.items()):
        shutil.copyfile(f, WORK / "files" / name)
        rows.append("%s\t%s\t%s\t%s" % (name, sha((BITS / name).read_bytes()) if (BITS / name).is_file() else "-", sha(f.read_bytes()), s))
    (WORK / "sheets.tsv").write_text("\n".join(rows) + "\n", encoding="utf-8", newline="\n")
    (WORK / "actors.json").write_text(json.dumps({a: [v[0], v[1], faction[a]] for a, v in sorted(actors.items())}, indent=1), encoding="utf-8")
    for k, p in paths.items():
        print(k, "blocks", sum(1 for l in p.read_text(encoding="utf-8").splitlines() if l and not l[0].isspace() and l.endswith(":")), "lines", len(p.read_text(encoding="utf-8").splitlines()))
    print("PROBLEMS %d" % len(bad))
    for b in bad[:25]:
        print("  ", b[:220])


if __name__ == "__main__":
    main()
