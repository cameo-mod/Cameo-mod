"""The structure of each building without its pad, for the EMP sparks' points: the picture's own camera, only what stands above the ground (--cut-below
4), cut to the picture's box and scale. Writes art-1221/emp/masks/<standing sheet>.png."""
import importlib.util
import json
import os
import pathlib
import subprocess
import sys
import time

import psutil
from PIL import Image

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
OUT = ART / "emp/masks"
BLENDER = __import__("os").environ.get("BLENDER_EXE", "<set this: BLENDER_EXE>")
PAD = 160
me = psutil.Process()
me.cpu_affinity([c for c in range(10, 24) if c < psutil.cpu_count()])
me.nice(psutil.IDLE_PRIORITY_CLASS)
spec = importlib.util.spec_from_file_location("g", P / "tools/scratch/muzzle-game-1224.py")
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)


def model_path(name):
    hits = sorted((P / "roster").glob("sprites*/_models/*/" + name)) + sorted((P / "roster").glob("shadow-*/*/_models/*/" + name)) \
        + sorted((P / "roster").glob("art-probe/*/*/" + name)) + sorted(ART.glob("states/models/*/" + name))
    return hits[0] if hits else None


def wait_free():
    said = False
    while True:
        if (OUT / "STOP").exists():
            raise SystemExit("MASKS-STOPPED")
        if not g.player_playing():
            return
        if not said:
            print(time.strftime("%H:%M:%S"), "waiting: the player is playing", flush=True)
            said = True
        time.sleep(30)


OUT.mkdir(parents=True, exist_ok=True)
rows = json.loads((ART / "shadows-all/buildings.json").read_text(encoding="utf-8"))
env = dict(os.environ, BLENDER_USER_SCRIPTS=__import__("os").environ.get("BLENDER_SCRIPTS", "<set this: BLENDER_SCRIPTS>") % os.environ.get("USERNAME", ""))
done = failed = 0
# two buildings without a shadow record: their a84 camera and the damaged sheet's box (the standing sheet has the same cell)
for name in ("gla_toxinnetwork", "usa_lazrpatriotdefensesystem"):
    d = P / "roster/shadow-2026-11-27/a84" / name
    fin = json.loads((d / "damaged/sheet" / (name + ".finish.json")).read_text(encoding="utf-8"))
    rows.append({"state": "idle", "sheet": name + "_a84_idle.png", "meta": str(d / "camera.json"), "box": fin["box"], "scale": fin["scale"]})
for r in [r for r in rows if r["state"] == "idle"]:
    stem = r["sheet"][:-4].replace("-", "_")
    if (OUT / (stem + ".png")).is_file():
        done += 1
        continue
    meta_file = pathlib.Path(r["meta"]) if "meta" in r else P / r["frames"] / "render-meta.json"
    meta = json.loads(meta_file.read_text(encoding="utf-8"))
    mdl = model_path(meta["model"])
    if mdl is None:
        print("NO MODEL", stem, meta["model"], flush=True)
        failed += 1
        continue
    wait_free()
    out = OUT / "raw" / stem
    out.mkdir(parents=True, exist_ok=True)
    pas = meta.get("pass") or {}
    cmd = [BLENDER, "-b", "-t", "4", "-P", str(P / "tools/blender_render_facings.py"), "--", "--model", str(mdl), "--out", str(out), "--facings", "1", "--pitch", str(meta.get("pitch", 40)),
           "--size", str(meta["size"] + 2 * PAD), "--canvas-pad", str(PAD), "--yaw-offset=%g" % meta["yawOffset"], "--frame-from", str(meta_file),
           "--engine", "CYCLES", "--device", "CPU", "--samples", "4", "--cut-below=4"]
    for key, flag in (("hide", "--hide"), ("only", "--only"), ("animation", "--animation"), ("hideBone", "--hide-bone"), ("onlyBone", "--only-bone")):
        if pas.get(key):
            cmd += [flag, pas[key]]
    res = subprocess.run(cmd, capture_output=True, text=True, timeout=900, env=env, creationflags=subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS)
    frame = out / "facing-0000.png"
    if not frame.is_file():
        print("FAILED", stem, ((res.stdout or "") + (res.stderr or "")).strip().splitlines()[-1][:200], flush=True)
        failed += 1
        continue
    x0, y0, x1, y1 = [v + PAD for v in r["box"]]
    cut = Image.open(frame).convert("RGBA").crop((x0, y0, x1, y1))
    k = r["scale"]
    cut = cut.resize((max(1, round(cut.width * k)), max(1, round(cut.height * k))), Image.LANCZOS)
    cut.save(OUT / (stem + ".png"))
    done += 1
    print(time.strftime("%H:%M:%S"), stem, cut.size, flush=True)
same = OUT / "china_nuclearreactor_a84_idle.png"                     # the advanced plant's standing picture is drawn under this name: same model, same cell
if same.is_file():
    (OUT / "china_nukereactor_a84_idle.png").write_bytes(same.read_bytes())
print("MASKS-DONE made %d failed %d" % (done, failed), flush=True)
