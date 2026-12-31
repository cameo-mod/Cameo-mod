"""Full renders of the two soldiers that had no model of their own: the mob's molotov thrower (UIMOB02_SKN, was drawn with the RA2 Terrorist) and the
Stinger Site's soldier (UISmsd_SKN, was drawn with e3). Same camera and size rule as the other soldiers (batch 4b). Writes only
roster/_work/art-1221/new-soldiers/. Nothing in the game or the pack changes.

    py -I -B tools/scratch/soldier-new-two-1226.py <image> ... [--pad 96] [--die3 --pad 144]      (gla_angrymobmolotov, gla_stingersoldier)"""
import importlib.util, json, os, pathlib, sys, time

import psutil

P = pathlib.Path(__file__).resolve().parents[2]
OUT = P / "roster/_work/art-1221/new-soldiers"
OUT.mkdir(parents=True, exist_ok=True)

objects = json.loads((P / "roster/generals-objects.json").read_text(encoding="utf-8"))["objects"]
NEW = {"gla_angrymobmolotov": ("GLAInfantryAngryMobMolotov02", "gla_angrymobmolotov_slave", "Angry Mob molotov thrower"),
       "gla_stingersoldier": ("GLAInfantryStingerSoldier", "gla_stingersite_soldier", "Stinger Site soldier")}
rows = []
for image, (name, actor, label) in NEW.items():
    o = objects[name]
    rows.append({"image": image, "actors": [actor], "category": "infantry", "displayName": label, "facings": 8, "model": o["primaryModel"].upper(),
                 "object": name, "confidence": "CURATED", "score": 120, "skinned": True,
                 "skeleton": o["animations"][0].split(".")[0].upper(), "animations": o["animations"], "damagedModels": []})
(OUT / "map.json").write_text(json.dumps({"images": rows}, indent=1), encoding="utf-8")

# the retail sequence plan, with the molotov's throw: it attacks with weapon B (PREATTACK_B winds up, FIRING_B throws)
plan = json.loads((P / "roster/infantry-sequence-map.json").read_text(encoding="utf-8"))
plan["sequences"]["shoot"] = {"conditions": [["USING_WEAPON_A"], ["FIRING_A"], ["FIRING_B"]], "clip": 0, "frames": 4}
plan["sequences"]["windup"] = {"conditions": [["PREATTACK_B"]], "clip": 0, "frames": 4}
plan["order"] = plan["order"] + ["windup"]
ARGS = list(sys.argv)
if "--force" in sys.argv:
    sys.argv.remove("--force")
DIE3 = "--die3" in sys.argv      # the three clips of the explosion death (flail, fly, bounce) on their own, so their reach does not widen the other sheets' cells
if DIE3:
    sys.argv.remove("--die3")
    clips = {"die3a": [["TRANS_Dying", "TRANS_Flailing"]], "die3b": [["DYING", "EXPLODED_FLAILING"]], "die3c": [["DYING", "EXPLODED_BOUNCING"]]}
    plan = {"sequences": {"stand": plan["sequences"]["stand"], **{k: {"conditions": v, "clip": 0, "frames": 8} for k, v in clips.items()}},
            "order": ["stand", "die3a", "die3b", "die3c"]}
(OUT / "seqmap.json").write_text(json.dumps(plan, indent=1), encoding="utf-8")
(OUT / "res.json").write_text(json.dumps({image: 3.0 for image in NEW}), encoding="utf-8")

# --pad N: the same camera as the first run's stance on a canvas N px larger on every side (falls and throws run past the first canvas)
PAD = 0
if "--pad" in sys.argv:
    i = sys.argv.index("--pad")
    PAD = int(sys.argv[i + 1])
    del sys.argv[i:i + 2]
SUB = ("render-die3" if DIE3 else "render-wide") if PAD else "render"
os.environ.update(GENERALS_ACTOR_MAP=str(OUT / "map.json"), GENERALS_RENDER_OUT=str(OUT / SUB), GENERALS_SCREEN_TRUE="1",
                  GENERALS_LINEAR_FACINGS="1", GENERALS_UNIT_MODEL_PX="1.846", GENERALS_RENDER_RES=str(OUT / "res.json"))

spec = importlib.util.spec_from_file_location("g", P / "tools/scratch/muzzle-game-1224.py")
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)
sys.path.insert(0, str(P / "tools"))
spec = importlib.util.spec_from_file_location("batch", P / "tools/batch-render-sprites.py")
batch = importlib.util.module_from_spec(spec)
spec.loader.exec_module(batch)
batch.SEQ_MAP_JSON = OUT / "seqmap.json"
real_render = batch.render


def render_when_free(*a, **kw):
    pass
    said = None
    while True:
        why = "the player is playing" if g.player_playing() else ("under 8 GB of memory free" if psutil.virtual_memory().available < 8 * 2 ** 30 else None)
        if why is None:
            if PAD:
                a = list(a)
                kw.update(canvas_pad=PAD, frame_from=OUT / "render" / CURRENT[0] / "render/render-meta.json")
                a[4] += 2 * PAD
            return real_render(*a, **kw)
        if why != said:
            print(time.strftime("%H:%M:%S"), "waiting:", why, flush=True)
            said = why
        time.sleep(30)


CURRENT = [None]
FORCE = "--force" in ARGS
batch.render = render_when_free
for image in sys.argv[1:]:
    if image not in NEW:
        raise SystemExit("unknown image " + image)
    print(time.strftime("%H:%M:%S"), "start", image, flush=True)
    CURRENT[0] = image
    sys.argv = ["batch-render-sprites.py", "--category", "infantry", "--all-confidence", "--image", image, "--run"] + (["--force"] if FORCE else [])
    rc = batch.main()
    print(time.strftime("%H:%M:%S"), "done", image, "rc", rc, flush=True)
