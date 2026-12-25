"""The weapon-by-weapon damage list for the Generals, made by the list maker (make.py) with the same columns and rules."""
import csv, pathlib, shutil, subprocess, sys
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; OUT = H / "out"; W = H / "work"; TREE = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout")); SRC = H.parent / "list"
HELD = {"gla_scudstorm"}   # the same hold as in the sheets: factor 1
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))


def wr(f, rows, cols):
    with open(f, "w", newline="", encoding="utf-8-sig") as h:
        z = csv.DictWriter(h, cols, extrasaction="ignore"); z.writeheader(); z.writerows(rows)


ids = {r["id"].lower() for r in rd(OUT / "words.csv")}
ADD_CHILD = '''def children(w):
    out = []
    for c in w.children:
        if base_(c.key) != "Warhead": continue
        for k in ("Actor", "Actors"):
            for x in str(c.get(k) or "").split(","):
                if x.strip().lower() in lower:
                    for t in rs.resolve(lower[x.strip().lower()]).children:
                        if base_(t.key) == "PeriodicExplosion" and t.get("Weapon"): out.append((str(t.get("Weapon")), f"leaves {x.strip()}"))
'''
# steps, in this order: need (a list with today's entries, to see what is missing), then cells44.py, then careful and complete. No step given: need only.
STEPS = [x for x in sys.argv[1:] if x in ("need", "careful", "complete")] or ["need"]
log = []
for step in STEPS:
    label = "careful" if step == "need" else step
    table = W / ("tables.json" if step == "need" else "tables_full.json"); assert table.exists(), "run weapons44.py need, then cells44.py, first"
    top = W / f"wl_{step}"; d = top / "make"
    if top.exists(): shutil.rmtree(top)
    (d / "frozen").mkdir(parents=True)
    shutil.copy(SRC / "engine_rules.py", d / "engine_rules.py")
    side = (SRC / "side_strength.py").read_text(encoding="utf-8"); cut = "\ngrants = collections.defaultdict(set)\n"; assert side.count(cut) == 1
    (d / "side_strength.py").write_text(side[:side.index(cut)] + "\n", encoding="utf-8")   # only the readers; the strength report after them is not needed here
    for f in ("units.csv", "buildings.csv"):
        rows = rd(W / "inv" / f); wr(d / "frozen" / f, [r for r in rows if r["id"].lower() in ids], list(rows[0]))
    for f in ("upgrades.csv", "three_words.csv", "unit_profile.csv", "weapon_profile.csv", "sides.csv"): shutil.copy(W / "inv" / f, d / "frozen" / f)
    shutil.copy(table, d / "frozen" / "tables.json")
    cols = ["id", "applied", "damage factor", "why not"]
    for src, name in ((f"ground_{label}", "new_numbers"), ("defenses", "new_defenses"), ("aircraft", "new_aircraft")):
        rows = rd(OUT / f"{src}.csv")
        for r in rows:
            if r["id"] in HELD: r["applied"], r["why not"] = "", "held: the game halves its price tag"
        wr(d / "frozen" / f"{name}.csv", rows, cols)
    wr(d / "frozen" / "new_ships.csv", [], cols); (d / "groups_ready").write_text("")
    s = (SRC / "make.py").read_text(encoding="utf-8")
    for old, new in (('base = here.parents[2]; root = base / "master_checkout"', f"root = pathlib.Path(r'{TREE}')"),
                     ("def children(w):\n    out = []\n    for c in w.children:\n", ADD_CHILD + "    for c in w.children:\n"),
                     ('str(c.value) in CHILD:\n', 'str(c.value) in CHILD + ("GeneralsHistoricBonus",):\n')):
        assert s.count(old) == 1, old; s = s.replace(old, new)
    for name in ("pairs", "out"):
        s = s.replace(f"csv.DictWriter(h, list({name}[0]))", f"csv.DictWriter(h, list({name}[0]) if {name} else ['unit id'])")
    (d / "make.py").write_text(s, encoding="utf-8")
    r = subprocess.run([sys.executable, "-B", str(d / "make.py")], cwd=d, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=600,
                       creationflags=subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS)
    log.append(f"--- {label}\n{r.stdout}{r.stderr}")
    if r.returncode: print(log[-1][-3000:]); sys.exit(1)
    rows = rd(top / "weapon_changes_careful.csv")   # the list maker names its file so whichever set it is given
    if step == "need":
        shutil.copy(top / "weapon_changes_careful.csv", top / "need.csv"); print("need:", sum(r["note"].startswith("NO CELL") for r in rows), "rows without an entry", flush=True); continue
    wr(OUT / f"weapon_changes_{label}.csv", rows, list(rows[0]))
    if label == "careful": shutil.copy(top / "explosions_careful.csv", OUT / "explosions.csv")
    print(label, len(rows), "rows |", sum(x["new damage"] != "" for x in rows), "with a new number |", len({x["unit id"] for x in rows}), "units", flush=True)
(OUT / f"weapons_log_{STEPS[-1]}.txt").write_text("\n".join(log), encoding="utf-8")
