#!/usr/bin/env python3
"""Per batch, one PNG: before on the left, after on the right, both at the true in-game drawn size (sheet frame pixels times the sequence Scale) at 2x
zoom with nearest-neighbour, labelled with the actor name, and a Ranger (or any --ref actor) beside the row at the same zoom for scale. For animated
things (rotors, doors, flag) --strip N draws N frames per side.

An item is FACTION:ACTOR:SEQUENCE. The before side reads the saved before-state under
roster/_install-before/<tag>/ (its <F>-sequences_rendered.yaml and <F>-sequences.yaml, and any
bits/ file it kept; a sheet the install did not touch is the same file as the current one). The
after side reads the live tree. Read-only on the mod; writes only the PNG. With --before-tag
omitted, only the after side is drawn (new art that had no earlier version).

    --ref ACTOR   scale reference (default usa_ranger, FACTION taken from the first item's USA pack)
    --zoom N      default 2
    --strip N     frames per side for animated sequences (default 1: the first frame)"""
from __future__ import annotations

import argparse
import pathlib
import sys

from PIL import Image, ImageDraw, ImageFont

ROOT = pathlib.Path(__file__).resolve().parent.parent
ARCH = pathlib.Path(__import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
                    r"\Cameo-mod (archive)\mods\cameo")
PACK = ARCH / "ContentPacks" / "Generals"
BITS = ARCH / "bits" / "generals"
BG = (58, 62, 66, 255)
PAD = 14


def parse(path: pathlib.Path) -> dict:
    """{actor: {sequence: {key: value}}} from a sequences yaml (tab indented, no inheritance)."""
    out: dict = {}
    if not path.is_file():
        return out
    actor = seq = None
    for raw in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue
        body = raw.split(" #", 1)[0].rstrip()
        depth = len(body) - len(body.lstrip("\t"))
        key, _, val = body.strip().partition(":")
        if depth == 0:
            actor, seq = key, None
            out.setdefault(actor, {})
        elif depth == 1 and actor:
            seq = key
            out[actor].setdefault(seq, {})
        elif depth == 2 and actor and seq:
            out[actor][seq][key.strip()] = val.strip()
    return out


def load(faction: str, folder: pathlib.Path | None) -> dict:
    """Rendered layer, then the authored file over it field by field."""
    if folder is None:
        rend = parse(PACK / faction / "yaml" / "sequences_rendered.yaml")
        auth = parse(PACK / faction / "yaml" / "sequences.yaml")
    else:
        rend = parse(folder / f"{faction}-sequences_rendered.yaml")
        auth = parse(folder / f"{faction}-sequences.yaml")
        if not auth:
            auth = parse(PACK / faction / "yaml" / "sequences.yaml")
    merged: dict = {}
    for src in (auth, rend):
        for actor, seqs in src.items():
            for name, fields in seqs.items():
                merged.setdefault(actor, {}).setdefault(name, {}).update(fields)
    return merged


def frames_of(png: pathlib.Path):
    im = Image.open(png)
    fs = im.text.get("FrameSize") if hasattr(im, "text") else None
    fw, fh = (int(x) for x in fs.split(",")) if fs else im.size
    return im.convert("RGBA"), fw, fh


def draw_frame(png: pathlib.Path, index: int, scale: float, zoom: int):
    im, fw, fh = frames_of(png)
    cols = max(1, im.width // fw)
    x, y = (index % cols) * fw, (index // cols) * fh
    if y + fh > im.height:
        x = y = 0
    cell = im.crop((x, y, x + fw, y + fh))
    w, h = max(1, round(fw * scale * zoom)), max(1, round(fh * scale * zoom))
    out = cell.resize((w, h), Image.NEAREST)
    bb = out.getchannel("A").getbbox()  # crop to the opaque box: the frame canvas has a large transparent margin
    return out.crop(bb) if bb else out


def widest_facing(png, node):
    """Index of the facing frame with the widest opaque box: the side-on view, so a vehicle reference
    shows its length. Frame 0 of a 32-facing vehicle is the front view and looks half size."""
    im, fw, fh = frames_of(png)
    cols = max(1, im.width // fw)
    start, stride = int(node.get("Start", "0") or 0), int(node.get("Stride", "1") or 1)
    best, best_w = start, -1
    for f in range(int(node.get("Facings", "1") or 1)):
        idx = start + f * stride
        x, y = (idx % cols) * fw, (idx // cols) * fh
        if y + fh > im.height:
            break
        bb = im.crop((x, y, x + fw, y + fh)).getchannel("A").getbbox()
        if bb and bb[2] - bb[0] > best_w:
            best, best_w = idx, bb[2] - bb[0]
    return best


def sprite(faction, actor, seq, folder, zoom, strip, store, profile=False):
    """List of RGBA images for the sequence's first `strip` frames, or (None, note)."""
    node = store.get(actor, {}).get(seq)
    if not node:
        return None, f"{actor}:{seq} not defined"
    fname = node.get("Filename", "")
    if not fname.endswith(".png"):
        return None, f"{fname or 'no file'} is a legacy sheet (not drawn)"
    src = (folder / "bits" / fname) if folder and (folder / "bits" / fname).is_file() else BITS / fname
    if not src.is_file():
        return None, f"{fname} missing"
    scale = float(node.get("Scale", "1") or 1)
    start = int(node.get("Start", "0") or 0)
    length = int(node.get("Length", "1") or 1)
    stride = int(node.get("Stride", "1") or 1)
    n = min(strip, length)
    if n <= 1:
        picks = [widest_facing(src, node)] if profile else [start]
    else:  # evenly spaced through the cycle
        picks = [start + round(i * (length - 1) / (n - 1)) * (stride if node.get("Facings", "1") in ("1", "") else 1)
                 for i in range(n)]
    return [draw_frame(src, p, scale, zoom) for p in picks], f"{fname}  Scale {scale:g}"


def font(size):
    try:
        return ImageFont.load_default(size=size)
    except TypeError:
        return ImageFont.load_default()


def row_strip(images):
    if not images:
        return None
    w = sum(i.width for i in images) + 6 * (len(images) - 1)
    h = max(i.height for i in images)
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    x = 0
    for im in images:
        out.alpha_composite(im, (x, h - im.height))
        x += im.width + 6
    return out


def self_check() -> int:
    """The Humvee reference must come out at its drawn size: frame x its sequence Scale x zoom."""
    store = load("USA", None)
    node = store["usa_humvee"]["idle"]
    scale = float(node["Scale"])
    _im, fw, fh = frames_of(BITS / node["Filename"])
    imgs, note = sprite("USA", "usa_humvee", "idle", None, 1, 1, store, profile=True)
    want = (round(fw * scale), round(fh * scale))
    # references are cropped to their opaque box: it must fit the scaled frame and fill most of its width
    ok = (imgs is not None and imgs[0].size[0] <= want[0] and imgs[0].size[1] <= want[1]
          and imgs[0].size[0] >= 0.8 * want[0] and scale > 1)
    print(f"  {'ok  ' if ok else 'FAIL'} usa_humvee reference {imgs[0].size if imgs else None}, expected within {want} "
          f"(frame {fw}x{fh} x Scale {scale:g}); {note}")
    # a widest-facing frame is at least as wide as frame 0
    a = sprite("USA", "usa_humvee", "idle", None, 1, 1, store, profile=False)[0][0].getchannel("A").getbbox()
    b = imgs[0].getchannel("A").getbbox()
    ok2 = (b[2] - b[0]) >= (a[2] - a[0])
    print(f"  {'ok  ' if ok2 else 'FAIL'} the profile frame is not narrower than frame 0")
    return 0 if ok and ok2 else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--self-check", action="store_true")
    ap.add_argument("--item", action="append", metavar="FACTION:ACTOR:SEQ")
    ap.add_argument("--before-tag", help="folder name under roster/_install-before")
    ap.add_argument("--ref", action="append", help="scale reference actor, repeatable (default usa_ranger)")
    ap.add_argument("--zoom", type=int, default=2)
    ap.add_argument("--strip", type=int, default=1)
    ap.add_argument("--out")
    args = ap.parse_args()
    if args.self_check:
        return self_check()
    if not args.item or not args.out:
        ap.error("--item and --out are required")

    before_dir = (ROOT / "roster" / "_install-before" / args.before_tag) if args.before_tag else None
    if before_dir is not None and not before_dir.is_dir():
        sys.exit(f"no before-state {before_dir}")
    stores = {}
    f_small, f_big = font(13), font(16)

    refs, ref_notes = [], []
    for name in (args.ref or ["usa_ranger"]):
        for seq in ("idle", "stand", "idle1"):
            imgs, note = sprite("USA", name, seq, None, args.zoom, 1, load("USA", None), profile=True)
            if imgs:
                refs.append(imgs[0])
                ref_notes.append(f"{name} {note.split('  ')[-1]}")
                break
    ref_w = sum(r.width for r in refs) + PAD * len(refs)

    rows = []
    for item in args.item:
        try:
            fac, actor, seq = item.split(":")
        except ValueError:
            sys.exit(f"--item wants FACTION:ACTOR:SEQ, got {item!r}")
        for key, folder in (("b", before_dir), ("a", None)):
            stores.setdefault((fac, key), load(fac, folder))
        b = (sprite(fac, actor, seq, before_dir, args.zoom, args.strip, stores[(fac, "b")], profile=True)
             if before_dir else (None, "no before-state"))
        a = sprite(fac, actor, seq, None, args.zoom, args.strip, stores[(fac, "a")], profile=True)
        rows.append((f"{actor}  [{seq}]", row_strip(b[0]), b[1], row_strip(a[0]), a[1]))

    def cell(r):
        return max([(r[1].height if r[1] else 0), (r[3].height if r[3] else 0)]
                   + [x.height for x in refs] + [40])

    col_b = max([(r[1].width if r[1] else 0) for r in rows] + [160])
    col_a = max([(r[3].width if r[3] else 0) for r in rows] + [160])
    width = PAD + col_b + PAD + col_a + PAD + ref_w + PAD
    total = 30 + sum(24 + cell(r) + 22 + PAD for r in rows)
    sheet = Image.new("RGBA", (width, total), BG)
    d = ImageDraw.Draw(sheet)
    names = " + ".join(args.ref or ["usa_ranger"])
    d.text((PAD, 6), f"BEFORE (left)   AFTER (middle)   REFERENCE {names} (right, same zoom {args.zoom}x)",
           fill=(235, 235, 235, 255), font=f_small)
    y = 30
    for r in rows:
        label, bi, bn, ai, an = r
        d.text((PAD, y), label, fill=(255, 214, 120, 255), font=f_big)
        base = y + 24 + cell(r)
        if bi:
            sheet.alpha_composite(bi, (PAD, base - bi.height))
        else:
            d.text((PAD, base - 20), "(none)", fill=(170, 170, 170, 255), font=f_small)
        if ai:
            sheet.alpha_composite(ai, (PAD + col_b + PAD, base - ai.height))
        else:
            d.text((PAD + col_b + PAD, base - 20), "(none)", fill=(170, 170, 170, 255), font=f_small)
        rx = PAD + col_b + PAD + col_a + PAD
        d.text((rx, base + 3), "  |  ".join(ref_notes), fill=(200, 200, 200, 255), font=f_small)
        for ref in refs:
            sheet.alpha_composite(ref, (rx, base - ref.height))
            rx += ref.width + PAD
        d.line((PAD, base, width - PAD, base), fill=(90, 95, 100, 255))
        d.text((PAD, base + 3), bn, fill=(200, 200, 200, 255), font=f_small)
        d.text((PAD + col_b + PAD, base + 3), an, fill=(200, 200, 200, 255), font=f_small)
        y += 24 + cell(r) + 22 + PAD
    out = pathlib.Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    sheet.convert("RGB").save(out)
    print(f"wrote {out}  ({sheet.width}x{sheet.height}, {len(rows)} row(s), zoom {args.zoom}x)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
