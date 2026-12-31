"""The two new soldiers prepared like the others: their finished sheets (player pixels, outline) under the soldier names, the full-color picture of each
sheet, the color gain with meshes counted by area, and their entries in palette/soldiers/sheets.json. Then soldier-shadow2-1226.py and
soldier-assemble-1225.py treat them as any soldier. Needs soldier-new-two-1226.py's render-wide and render-die3. Re-runnable. py -I -B
tools/scratch/soldier-new-prep-1226.py [image...]"""
import importlib.util
import json
import os
import pathlib
import runpy
import sys

import numpy as np
from PIL import Image
from PIL.PngImagePlugin import PngInfo

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[2]
ART = P / "roster/_work/art-1221"
NEW = ART / "new-soldiers"
OLD = NEW / "old"
spec = importlib.util.spec_from_file_location("st", P / "tools/scratch/stage-soldiers-1222.py")
ST = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ST)
gain_src = (P / "tools/scratch/soldier-gain-1225.py").read_text(encoding="utf-8")
G = {"__file__": str(P / "tools/scratch/soldier-gain-1225.py")}
exec(compile(gain_src.split("\nlog = ")[0], "gain", "exec"), G)            # its mesh weighting, without its own run


def folders(image, state):
    """the render folders whose frames make one sheet, in order"""
    w = NEW / "render-wide" / image
    if state == "die3":
        return [NEW / "render-die3" / image / d for d in ("die3a", "die3b", "die3c")]
    if state in ("stand", "parachute"):
        return [w]
    if state == "shoot" and image == "gla_angrymobmolotov":
        return [w / "windup", w / "shoot"]
    return [w / state]


def truth(folder, image, out):
    fin = json.loads((folder / (image + ".finish.json")).read_text(encoding="utf-8"))
    mask = folder / "mask"
    os.environ["FINISH_TRUTH"] = str(out)
    ST.R["finish"]((folder / "render", fin["box"], fin["scale"], fin.get("anchor", "origin"), image, fin["sequence"], mask if mask.is_dir() else None, None, []),
                   ST.R["OLD"], ST.R["TMP"] / "soldier-new")
    os.environ.pop("FINISH_TRUTH", None)
    if not out.is_file():
        raise SystemExit("no truth picture for " + out.name)
    return out


def joined(files, out, cell=None):
    """sheets of one row each, facing by facing, into one sheet of one row; frames of a facing stay in the order of the files.
    The full-color pictures carry no frame text: their cell size is given"""
    ims = [Image.open(f) for f in files]
    sizes = {cell or im.info["FrameSize"] for im in ims}
    if len(sizes) != 1:
        raise SystemExit("%s: parts of different cell size %s" % (out.name, sizes))
    fw, fh = (int(v) for v in sizes.pop().split(","))
    per = [im.width // fw // 8 for im in ims]
    cells = [im.crop((k * fw, 0, (k + 1) * fw, fh)) for f in range(8) for im, n in zip(ims, per) for k in range(f * n, f * n + n)]
    sheet = Image.new(ims[0].mode, (len(cells) * fw, fh))
    for k, c in enumerate(cells):
        sheet.paste(c, (k * fw, 0))
    info = PngInfo()
    info.add_text("FrameSize", "%d,%d" % (fw, fh))
    info.add_text("FrameAmount", str(len(cells)))
    extra = {}
    if ims[0].mode == "P":
        sheet.putpalette(ims[0].getpalette())
        if "transparency" in ims[0].info:
            extra["transparency"] = ims[0].info["transparency"]
    sheet.save(out, "PNG", pnginfo=info, **extra)


OLD.mkdir(parents=True, exist_ok=True)
(NEW / "parts").mkdir(exist_ok=True)
STATES = ["stand", "run", "shoot", "idle1", "idle2", "cheer", "die1", "die2", "die3", "parachute"]
tsv = ART / "soldier-p8/gains.tsv"
sheets_json = ART / "palette/soldiers/sheets.json"
for image in sys.argv[1:] or ["gla_angrymobmolotov", "gla_stingersoldier"]:
    names = []
    for state in STATES:
        parts = folders(image, state)
        if not all((d / (image + ".finish.json")).is_file() for d in parts):
            if state == "idle2":          # the Stinger soldier may have fewer idle clips
                continue
            raise SystemExit("%s %s: not rendered (%s)" % (image, state, parts))
        name = image + ("" if state == "stand" else "-" + state) + ".png"
        if len(parts) == 1:
            (OLD / name).write_bytes((parts[0] / (image + ".png")).read_bytes())
            truth(parts[0], image, ST.TRUTH / name)
        else:
            joined([d / (image + ".png") for d in parts], OLD / name)
            temps = [truth(d, image, NEW / "parts" / ("%s-%d.png" % (name[:-4], i))) for i, d in enumerate(parts)]
            joined(temps, ST.TRUTH / name, Image.open(OLD / name).info["FrameSize"])
        names.append(name)
    meta = json.loads((NEW / "render-wide" / image / "render/render-meta.json").read_text(encoding="utf-8"))
    model = next((NEW / "render/_models").glob("*/" + meta["model"]))
    mean, parts_ = G["weighted"](model)
    t = np.asarray(Image.open(ST.TRUTH / (image + ".png")).convert("RGBA"), np.float64)
    keep = t[..., 3] > 127
    old = np.asarray(Image.open(OLD / (image + ".png")))
    keep &= ~((old >= 176) & (old <= 191))
    gain = mean / t[..., :3][keep].mean(0)
    print(image, "model", meta["model"], "| gain", [round(float(x), 2) for x in gain], "| sheets", len(names))
    lines = [l for l in tsv.read_text(encoding="utf-8").splitlines() if not l.startswith(image + "\t")]
    lines.append("%s\t-\t%s\t-\t%s" % (image, " ".join("%.2f" % v for v in gain), " ".join("%s %.0f%%" % (n, 100 * s) for n, s in parts_)))
    tsv.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    j = json.loads(sheets_json.read_text(encoding="utf-8"))
    j[image] = sorted(names)
    sheets_json.write_text(json.dumps(j, indent=1), encoding="utf-8")
