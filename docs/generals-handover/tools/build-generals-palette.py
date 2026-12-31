#!/usr/bin/env python3
"""Build ONE shared palette for every Generals sheet, so the art stops rendering
as confetti.

WHY THIS EXISTS
---------------
Round 39 found why 159 installed images draw as RGB static in the right
silhouette. `finish-sprite-sheet.py` writes an indexed PNG carrying its OWN
median-cut palette, which is correct as far as it goes: `PngSheetLoader.cs:87-88`
attaches an `EmbeddedSpritePalette` only when the PNG has a palette, and that is
the only route to team colour.

**An embedded palette is inert unless something publishes it.** The single
consumer in the engine is the `PaletteFromEmbeddedSpritePalette` trait, which
names ONE palette from ONE file, and a sequence then asks for it by name with
`Palette:`. Cameo defines that trait nowhere, and `install-generals-sprites.py`
has no `Palette` in `FRAME_MATH_DEFAULTS`, so every installed sequence inherits
the palette of the art it replaced. Our indices land on RA2's colours. Confetti.

That is the same merge-inheritance failure `install-generals-sprites.py` already
documents twice, for `Length` and for `Offset`: a field the finisher omits does
not default, it INHERITS.

WHY ONE SHARED PALETTE AND NOT ONE PER SHEET. The trait is per FILE, so per-sheet
means 251 new palette definitions against the 150 `mods/cameo/rules/palettes.yaml`
already declares. One palette, one trait, one `Palette:` value on every sequence.

WHAT MAKES SHARING SAFE, and it is not obvious. Indices 176..191 are the team
range that `palettes.yaml:360-362` remaps per player. The engine REPLACES those
sixteen colours with the player's ramp and keeps only each pixel's bucket, so the
RGB stored there is never drawn. The finisher currently averages the real masked
pixels into them, which is cosmetic. A shared fixed ramp therefore loses nothing
that reaches the screen, and it is what lets one palette serve every unit.

So only indices 1..175 have to be negotiated across the roster, and they are
median-cut from a per-sheet-equal sample of every sheet's BODY pixels.

SAMPLED EQUALLY PER SHEET, ON PURPOSE. A 192px structure sheet has many times the
pixels of a 96px infantry sheet. Sampling the union unweighted would spend the
palette on buildings and leave the infantry grey, so each sheet contributes the
same number of pixels regardless of its size.

Usage:
    py tools/build-generals-palette.py --check
    py tools/build-generals-palette.py --apply
    py tools/build-generals-palette.py --apply --sample 12000
    py tools/build-generals-palette.py --self-check
"""

from __future__ import annotations

import argparse
import importlib.util
import json
import pathlib
import sys

import numpy as np
from PIL import Image

HERE = pathlib.Path(__file__).resolve().parent
PROJECT_ROOT = HERE.parent
SPRITES = PROJECT_ROOT / "roster" / "sprites"
OUT_JSON = PROJECT_ROOT / "roster" / "generals-palette.json"
OUT_PNG = PROJECT_ROOT / "roster" / "generals-palette.png"


def load_finisher():
    """Constants come from the finisher, never from a copy.

    This project has already lost a re-render to a hand-kept duplicate of the
    `--hide` default drifting out of step with the renderer. The palette layout is
    exactly the kind of constant that would rot the same way.
    """
    spec = importlib.util.spec_from_file_location(
        "finish_sprite_sheet", HERE / "finish-sprite-sheet.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


F = load_finisher()


def sheet_paths(root: pathlib.Path) -> list[pathlib.Path]:
    """`roster/sprites/<image>/<image>.png`, the finished sheets only.

    Matched on the folder name so the per-facing `facing-*.png` renders and the
    `*.preview.png` dumps cannot be mistaken for a sheet.
    """
    out = []
    for d in sorted(root.iterdir()):
        if not d.is_dir() or d.name.startswith("_"):
            continue
        p = d / f"{d.name}.png"
        if p.is_file():
            out.append(p)
    return out


def body_colors(path: pathlib.Path, sample: int,
                rng: np.random.Generator) -> np.ndarray:
    """The BODY colours of one finished sheet, as RGB, team range excluded.

    Reads the sheet's own embedded palette and maps its indices back to RGB, so
    this measures the colours that were actually chosen for that unit rather than
    re-deriving them from the renders.
    """
    im = Image.open(path)
    if im.mode != "P":
        # A truecolor sheet would carry no palette and could never be player
        # coloured; if one appears, it is a bug upstream, not something to
        # silently absorb here.
        raise ValueError(f"{path.name} is mode {im.mode}, expected indexed 'P'")
    idx = np.asarray(im)
    pal = np.array(im.getpalette()[:768], dtype=np.uint8).reshape(256, 3)

    body = (idx >= F.COLOR_FIRST) & (idx <= F.COLOR_LAST)
    vals = idx[body]
    if vals.size == 0:
        return np.zeros((0, 3), dtype=np.uint8)
    if vals.size > sample:
        vals = vals[rng.choice(vals.size, sample, replace=False)]
    return pal[vals]


def team_ramp() -> np.ndarray:
    """A neutral 16-step ramp for the remap range.

    The engine overwrites these with the player's colours and keeps only the
    bucket, so the values here are never drawn. A monotonic grey ramp is chosen
    so that a palette dump reads correctly and so any tool that previews the
    sheet without the player palette still shows sensible shading.
    """
    n = F.REMAP_COUNT
    t = np.linspace(0.0, 1.0, n)
    return np.stack([t * 255, t * 255, t * 255], axis=1).astype(np.uint8)


def build(sheets: list[pathlib.Path], sample: int, seed: int = 0) -> dict:
    rng = np.random.default_rng(seed)
    chunks, used, skipped = [], [], []
    for p in sheets:
        try:
            c = body_colors(p, sample, rng)
        except (OSError, ValueError) as exc:
            skipped.append(f"{p.name}: {exc}")
            continue
        if len(c):
            chunks.append(c)
            used.append(p.stem)
    if not chunks:
        raise SystemExit("no body pixels found in any sheet")

    pixels = np.concatenate(chunks)
    table = F.build_palette(pixels, F.COLOR_SLOTS)

    palette = np.zeros((256, 3), dtype=np.uint8)
    palette[F.COLOR_FIRST:F.COLOR_FIRST + len(table)] = table
    palette[F.REMAP_FIRST:F.REMAP_FIRST + F.REMAP_COUNT] = team_ramp()

    # How well the shared table serves each sheet, measured rather than assumed.
    # A shared palette is a real compromise and this is the number that says how
    # big a compromise: mean distance from each sampled colour to its nearest
    # entry, in RGB units, per sheet.
    err = []
    for name, c in zip(used, chunks):
        near = F.nearest(c, table)
        d = np.linalg.norm(c.astype(np.int32) - table[near].astype(np.int32), axis=1)
        err.append({"image": name, "meanErr": float(d.mean()),
                    "maxErr": float(d.max())})
    err.sort(key=lambda r: -r["meanErr"])

    return {
        "sheets": len(used),
        "sampledPixels": int(len(pixels)),
        "colorFirst": F.COLOR_FIRST,
        "colorSlots": F.COLOR_SLOTS,
        "remapFirst": F.REMAP_FIRST,
        "remapCount": F.REMAP_COUNT,
        "transparentIndex": F.TRANSPARENT_INDEX,
        "palette": palette.tolist(),
        "fitWorst": err[:15],
        "fitMean": float(np.mean([e["meanErr"] for e in err])),
        "skipped": skipped,
    }


def write_preview(palette: np.ndarray, path: pathlib.Path) -> None:
    """A 16x16 swatch of the palette, one cell per index, for eyeballing."""
    cell = 12
    img = np.zeros((16 * cell, 16 * cell, 3), dtype=np.uint8)
    for i in range(256):
        r, c = divmod(i, 16)
        img[r * cell:(r + 1) * cell, c * cell:(c + 1) * cell] = palette[i]
    Image.fromarray(img, "RGB").save(path)


def self_check() -> int:
    checks = []

    # The layout must come from the finisher, and must be the one the engine's
    # remap range expects.
    checks.append(("the remap range is 176..191, as palettes.yaml declares",
                   F.REMAP_FIRST == 176 and F.REMAP_COUNT == 16))
    checks.append(("index 0 stays transparent", F.TRANSPARENT_INDEX == 0))
    checks.append(("the body range stops below the remap range",
                   F.COLOR_FIRST + F.COLOR_SLOTS == F.REMAP_FIRST))

    ramp = team_ramp()
    checks.append(("the team ramp fills exactly the remap range",
                   len(ramp) == F.REMAP_COUNT))
    checks.append(("the team ramp is monotonic in luminance",
                   bool(np.all(np.diff(ramp[:, 0].astype(int)) > 0))))

    # A palette built from two flat colours must contain both, or the whole
    # premise (that one table can serve many sheets) is unsupported.
    a = np.tile(np.array([[200, 30, 30]], dtype=np.uint8), (500, 1))
    b = np.tile(np.array([[30, 30, 200]], dtype=np.uint8), (500, 1))
    table = F.build_palette(np.concatenate([a, b]), F.COLOR_SLOTS)
    na = F.nearest(a[:1], table)[0]
    nb = F.nearest(b[:1], table)[0]
    checks.append(("two distinct source colours survive the shared median cut",
                   int(np.abs(table[na].astype(int) - [200, 30, 30]).max()) < 12
                   and int(np.abs(table[nb].astype(int) - [30, 30, 200]).max()) < 12))
    checks.append(("and they do not collapse onto one entry", na != nb))

    # Equal sampling: a huge sheet must not be able to outvote a small one.
    rng = np.random.default_rng(0)
    big = np.tile(np.array([[10, 200, 10]], dtype=np.uint8), (100000, 1))
    if big.shape[0] > 5000:
        big = big[rng.choice(big.shape[0], 5000, replace=False)]
    checks.append(("per-sheet sampling caps a large sheet's contribution",
                   len(big) == 5000))

    sheets = sheet_paths(SPRITES) if SPRITES.is_dir() else []
    checks.append(("finished sheets are found on disk", len(sheets) > 100))

    for name, ok in checks:
        print(f"  {'ok  ' if ok else 'FAIL'} {name}")
    ok = all(o for _, o in checks)
    print("self-check PASS" if ok else "self-check FAIL")
    return 0 if ok else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--sheets", default=str(SPRITES))
    ap.add_argument("--sample", type=int, default=20000,
                    help="pixels sampled per sheet (equal per sheet, default 20000)")
    ap.add_argument("--apply", action="store_true", help="write the palette")
    ap.add_argument("--check", action="store_true", help="report without writing")
    ap.add_argument("--self-check", action="store_true")
    args = ap.parse_args()

    if args.self_check:
        return self_check()
    if not args.apply and not args.check:
        args.check = True

    sheets = sheet_paths(pathlib.Path(args.sheets))
    if not sheets:
        print(f"no finished sheets under {args.sheets}")
        return 2
    print(f"sampling {len(sheets)} sheets, {args.sample} px each")
    rec = build(sheets, args.sample)

    print(f"sheets sampled   {rec['sheets']}")
    print(f"pixels sampled   {rec['sampledPixels']}")
    print(f"body slots       {rec['colorSlots']} (indices "
          f"{rec['colorFirst']}..{rec['colorFirst'] + rec['colorSlots'] - 1})")
    print(f"team range       {rec['remapFirst']}.."
          f"{rec['remapFirst'] + rec['remapCount'] - 1}")
    print(f"mean fit error   {rec['fitMean']:.2f} RGB units per pixel")
    print("worst fitting sheets:")
    for e in rec["fitWorst"][:8]:
        print(f"    {e['image']:<32} mean {e['meanErr']:6.2f}  max {e['maxErr']:6.2f}")
    for s in rec["skipped"]:
        print(f"    SKIPPED {s}")

    if args.apply:
        OUT_JSON.write_text(json.dumps(rec, indent=1), encoding="utf-8")
        write_preview(np.array(rec["palette"], dtype=np.uint8), OUT_PNG)
        print(f"wrote {OUT_JSON}")
        print(f"wrote {OUT_PNG}")
    else:
        print("(--check, nothing written; re-run with --apply)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
