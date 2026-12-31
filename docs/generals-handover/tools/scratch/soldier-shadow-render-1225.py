"""The soldiers' shadow frames, one side at a time, as ranger-shadow-render-1224.py did the Ranger's. For every sheet on the ground: the body rendered
again with the recorded camera and pose (control: must equal the recorded frames) and the shadow alone under the buildings' sun (down and right, hard
edge). Sources: the November 28th turning renders the installed sheets were made from (yaw-batch4, 4b); the December 21st re-cut die renders (Black
Lotus, Hacker, Angry Mob); the three thrown clips of die3 from die3-src (restore-die3-1225.py). Parachute and rope sheets hang in the air: no ground
shadow. Resumable. Writes art-1221/soldier-shadows/<image>/<state>/ and checks.tsv; control frames are deleted once compared. Stop:
soldier-shadows/STOP. py -I -B tools/scratch/soldier-shadow-render-1225.py usa|china|gla [image]"""
import ctypes
import importlib.util
import json
import os
import pathlib
import shutil
import subprocess
import sys
import time

import psutil
from PIL import Image, ImageChops

sys.dont_write_bytecode = True
me = psutil.Process()
me.nice(psutil.IDLE_PRIORITY_CLASS)
os.environ["RUN_BLENDER_THREADS"] = "3"                                              # four of these run side by side (soldier-pool-1225.py)
os.environ["RUN_BLENDER_PARALLEL"] = "1"                                             # a batch sized for it: Blender peaks at 256 MB (21:02)

P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
OUT = ART / "soldier-shadows"
U = P / "roster/sprites-unified-2026-11-24"
SUN = "0.218,-0.590,-0.777,0"
END = float("inf")
NW = subprocess.CREATE_NO_WINDOW
spec = importlib.util.spec_from_file_location("g", P / "tools/scratch/muzzle-game-1224.py")
g = importlib.util.module_from_spec(spec)
spec.loader.exec_module(g)
CUT = ("china_blacklotus", "china_hacker", "gla_angrymob", "yrslav")


def say(text):
    print("%s %s" % (time.strftime("%H:%M:%S"), text), flush=True)


def stopped():
    if (OUT / "STOP").exists() or time.time() > END:
        raise SystemExit("stopped")


def playing():
    pass
    note = ART / "player-look.json"
    try:
        j = json.loads(note.read_text(encoding="utf-8"))
        if time.time() - j["t"] < 10:
            return j["playing"]
    except (OSError, ValueError, KeyError):
        pass
    answer = g.player_playing()
    if answer:
        g.SEEN.write_text(str(time.time()), encoding="utf-8")        # the ten quiet minutes of wait_turn count from here
    try:
        part = note.with_name("player-look.%d.part" % os.getpid())
        part.write_text(json.dumps({"t": time.time(), "playing": answer}), encoding="utf-8")
        os.replace(part, note)
    except OSError:                  # another job is writing it: the next look reads theirs
        pass
    return answer


def wait_turn():
    pass
    said = None
    while True:
        stopped()
        need = 8
        why = g.player_hold() or ("under %d GB of memory free" % need if psutil.virtual_memory().available < need * 2 ** 30 else None)
        if why is None:
            return
        if why != said:
            say("waiting: " + why)
            said = why
        time.sleep(20)


def kill_tree(pid):
    try:
        top = psutil.Process(pid)
        for p in top.children(recursive=True) + [top]:
            p.kill()
    except psutil.Error:
        pass


def blender(meta_file, model, out, extra, true_facings=True):
    j = json.loads(meta_file.read_text(encoding="utf-8"))
    total = j["facings"] * j["poses"]
    anim = j["pass"].get("animation")
    args = [sys.executable, "-I", "-B", str(P / "tools/run-blender-hidden.py"), "--script", str(P / "tools/blender_render_facings.py"), "--timeout", "1500", "--",
            "--engine", "CYCLES", "--device", "CPU",
            "--model", str(model),"--out", str(out), "--facings", str(j["facings"]), "--size", str(j["size"]), "--yaw-offset", "%g" % j["yawOffset"],
            "--frame-from", str(meta_file), "--hide", j["pass"]["hide"]] + (["--screen-true-facings"] if true_facings else [])
    if anim:
        args += ["--animation", str(model.parent / anim), "--anim-frames", str(j["poses"])]
    args += extra
    while True:
        wait_turn()
        shutil.rmtree(out, ignore_errors=True)
        out.mkdir(parents=True)
        log = OUT / ("blender-last-%s.log" % out.parent.name)          # one a soldier: several run at once
        with log.open("w", encoding="utf-8", errors="replace") as fh:
            proc = subprocess.Popen(args, stdout=fh, stderr=subprocess.STDOUT, creationflags=NW)
            interrupted = False
            start = time.time()
            while proc.poll() is None:
                time.sleep(3)
                if playing() or (OUT / "STOP").exists() or time.time() - start > 1700:
                    kill_tree(proc.pid)
                    interrupted = True
                    break
        if interrupted and playing():
            say("Blender ended for the player's game; this state is rendered again later")
            continue
        stopped()
        n = len(list(out.glob("facing-*.png")))
        if n != total:
            raise SystemExit("render failed: %s has %d of %d frames (log %s)" % (out, n, total, log))
        return n


def model_of(meta_file):
    name = json.loads(meta_file.read_text(encoding="utf-8"))["model"]
    if ART / "new-soldiers" in meta_file.parents:      # their own extraction: an older one of the same model lacks the throw's clips
        return ART / "new-soldiers/render/_models" / name[:-4] / name
    return next(P.glob("roster/sprites*/_models/%s/%s" % (name[:-4], name)))


NEW_SOLDIERS = ("gla_angrymobmolotov", "gla_stingersoldier")


def sources(image, sheet_names):
    """[(state, [(meta file, recorded frames folder), ...])] for the sheets that stand on the ground"""
    out = []
    for name in sheet_names:
        state = name[len(image) + 1:-4] if name != image + ".png" else "stand"
        if state.startswith("parachute") or state.startswith("rappel"):
            continue
        if image in NEW_SOLDIERS:          # the two soldiers rendered 12-26 (soldier-new-two-1226.py); two clips in one sheet are parts of one state
            base = ART / "new-soldiers"
            parts = {"die3": ["render-die3/%s/die3a", "render-die3/%s/die3b", "render-die3/%s/die3c"], "stand": ["render-wide/%s"],
                     "shoot": ["render-wide/%s/windup", "render-wide/%s/shoot"] if image == "gla_angrymobmolotov" else ["render-wide/%s/shoot"]}.get(state, ["render-wide/%s/" + state])
            out.append((state, [(base / (part % image) / "render/render-meta.json", base / (part % image) / "render") for part in parts]))
            continue
        three = ART / "die3-three/render-die3" / image                # Pathfinder, Pilot, Burton (12-26, die3-three-1226.py)
        if state == "die3" and three.is_dir():
            out.append((state, [(three / d / "render/render-meta.json", three / d / "render") for d in ("die3a", "die3b", "die3c")]))
            continue
        if state == "die3":
            found = [f.parents[1] for f in ART.glob("die3-src/*/finished/%s_die3.finish.json" % image)]
            if image == "gla_angrymob":          # the installed take is in the main pack (its coverage is 1.000, angrymob-d's 0.600)
                found = [ART / "die3-src/death-render-main/angrymob"]
            if image == "gla_rpgtrooper":        # three takes were packed; the plain one has the installed frame count
                found = [ART / "die3-src/tunneldefender"]
            clips = sorted(d for d in found[0].iterdir() if d.is_dir() and (d / "render-meta.json").is_file() and not d.name.startswith("joined") and not d.name.endswith("-mask"))
            out.append((state, [(d / "render-meta.json", d) for d in clips]))
            continue
        if image in CUT and state in ("die", "die1", "die2"):
            d = ART / "cut-death/render" / image / ("die1" if state == "die" else state) / "render"
        else:
            # the installed sheets are the November 28th turning renders (yaw-batch4, 4b); copied back by restore-turning-1225.py
            base = next((ART / "src/h" / b for b in ("yaw-batch4", "yaw-batch4b") if (ART / "src/h" / b / image).is_dir()), U)
            d = base / image / ("" if state == "stand" else state) / "render"
            if not (d / "render-meta.json").is_file():
                d = U / image / ("" if state == "stand" else state) / "render"
        out.append((state, [(d / "render-meta.json", d)]))
    return out


def main():
    side = sys.argv[1]
    only = sys.argv[2] if len(sys.argv) > 2 else None
    OUT.mkdir(parents=True, exist_ok=True)
    free = shutil.disk_usage("C:/").free
    say("C: free %.0f GB" % (free / 2 ** 30))
    if free < 200 * 2 ** 30:
        raise SystemExit("under 200 GB free on C:")
    stage = json.loads((ART / "palette/soldiers/sheets.json").read_text(encoding="utf-8"))
    checks = OUT / "checks.tsv"
    done = {tuple(line.split("\t")[:3]) for line in checks.read_text(encoding="utf-8").splitlines()} if checks.is_file() else set()
    for image, names in sorted(stage.items()):
        if not image.startswith(side + "_") or image == "usa_ranger" or (only and image != only):
            continue
        own = [n for n in names if n.startswith(image + "-") or n.startswith(image + "_") or n == image + ".png"]
        for state, parts in sources(image, own):
            for k, (meta, recorded) in enumerate(parts):
                key = (image, state, str(k))
                shadow = OUT / image / (state if len(parts) == 1 else "%s-%d" % (state, k + 1))
                if key in done:
                    continue
                if not meta.is_file():
                    say("NO RECORD %s %s (%s)" % (image, state, meta))
                    continue
                model = model_of(meta)
                started = time.time()
                control = OUT / "control-body" / image / shadow.name
                for true_facings in (True, False):          # older renders (some die3 clips) face the diagonals the old way; the control says which
                    n = blender(meta, model, shadow, ["--samples", "8", "--shadow-only=" + SUN], true_facings)
                    blender(meta, model, control, [], true_facings)
                    differ = [f.name for f in sorted(control.glob("facing-*.png"))
                              if not (recorded / f.name).is_file()
                              or ImageChops.difference(Image.open(f).convert("RGBA"), Image.open(recorded / f.name).convert("RGBA")).getbbox()]
                    if not differ:
                        break
                if not differ:
                    shutil.rmtree(control, ignore_errors=True)        # kept when it differs, to see how
                with checks.open("a", encoding="utf-8", newline="\n") as fh:
                    fh.write("%s\t%s\t%d\t%d\t%s\t%.0f\n" % (image, state, k, n, ("EQUAL" if true_facings else "EQUAL (old facing rule)") if not differ else "DIFFERS %d" % len(differ), time.time() - started))
                say("%s %s %d: %d frames, control %s, %.0f s" % (image, state, k, n, "EQUAL" if not differ else "DIFFERS in %d" % len(differ), time.time() - started))
    say("SHADOWS-DONE " + side)


if __name__ == "__main__":
    main()
