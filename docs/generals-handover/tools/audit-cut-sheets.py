"""audit-cut-sheets.py: pictures that run into the edge of their frame, the gate for them beside audit-damaged-placement.py.

    py -I -B tools/audit-cut-sheets.py [--tree <mod tree>] [--part turret|body] [--strip <png>] [--check] [--self-check]

Every PNG sheet a Generals sequence draws, construction animations (make) left out. A sheet that is only ever drawn as a button picture (every
sequence that names it is one an actor's Buildable, a support power or a cameo override asks for as an icon) is meant to fill its frame and is left
out; one that is also drawn on the map is counted. A frame counts when 2 or more solid pixels (alpha 128 or more) lie on its cell border. A sheet may
still be whole (a crop box exactly round the picture); those are listed by file hash, with the reason, in roster/data/cut-sheet-allow.tsv. --check is
the gate: exit 1 for a sheet with such frames that is not on the list. Without --check it prints counts and the worst sheets; --strip draws the worst
12. --self-check proves the count on made-up pictures."""
import argparse
import collections
import hashlib
import pathlib
import sys

sys.dont_write_bytecode = True
from PIL import Image, ImageDraw

P = pathlib.Path(__file__).resolve().parent.parent
LIVE = __import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>")
ALLOW = P / "roster/data/cut-sheet-allow.tsv"


def border(mask):
    """Solid pixels on the outer row and column of one cell."""
    w, h = mask.size
    px = mask.load()
    return sum(1 for x in range(w) for y in (0, h - 1) if px[x, y]) + sum(1 for y in range(1, h - 1) for x in (0, w - 1) if px[x, y])


def cells(path):
    im = Image.open(path)
    w, h = (int(v) for v in im.info.get("FrameSize", "%d,%d" % im.size).split(","))
    n = int(im.info.get("FrameAmount", "1"))
    cols = max(1, im.width // w)
    a = im.convert("RGBA")
    return [a.crop(((i % cols) * w, (i // cols) * h, (i % cols + 1) * w, (i // cols + 1) * h)) for i in range(n)], (w, h)


def touching(path):
    """[(frame, border pixels)] of the frames that count."""
    frames, _size = cells(path)
    out = []
    for i, f in enumerate(frames):
        k = border(f.getchannel("A").point(lambda v: 255 if v >= 128 else 0))
        if k >= 2:
            out.append((i, k))
    return out


def icon_uses(rs):
    """{(image, sequence), lower case} that something asks for as a button picture: Buildable's Icon (default "icon") on the actor's own image, and a support power's
    Icons on its IconImage (default "icon")."""
    used = set()
    for a in rs.actors:
        if a.startswith("^"):
            continue
        n = rs.resolve(a)
        if n is None:
            continue
        rsn = next((c for c in n.children if c.key == "RenderSprites"), None)
        image = next((c.value for c in rsn.children if c.key == "Image"), None) if rsn is not None else None
        image = (image or a).strip().lower()
        for c in n.children:
            if c.key == "Buildable":
                icon = next((x.value for x in c.children if x.key == "Icon"), None)
                used.add((image, (icon or "icon").strip().lower()))
            icons = next((x for x in c.children if x.key == "Icons"), None)
            if icons is not None:
                picture = next((x.value for x in c.children if x.key == "IconImage"), None)
                for level in icons.children:
                    used.add(((picture or "icon").strip().lower(), (level.value or "").strip().lower()))
    return used


def only_buttons(users, icons):
    """A sheet fills its frame on purpose when every "image:sequence" that names it is a button picture: one that is asked for as an icon, or a sequence called
    "icon" (the engine's default button picture; it is never drawn on the map)."""
    pairs = [tuple(u.lower().split(":", 1)) for u in users]
    return bool(pairs) and all(p in icons or p[1] == "icon" for p in pairs)


def drawn(tree):
    """{sheet file name: {"image:sequence"}} of every PNG a Generals sequence draws, make and button pictures left out."""
    t = pathlib.Path(tree)
    sys.path.insert(0, str(t / "tools" / "audit"))
    import miniyaml
    rs = miniyaml.Ruleset(t)
    files = {f.name.lower(): f for f in (t / "mods/cameo/bits/generals").glob("*.png")}
    used = collections.defaultdict(set)
    for image in rs.sequences:
        if image.startswith("^"):
            continue
        n = rs._resolve_generic(image, rs.sequence_image, (), "seq:")
        d = n.child("Defaults")
        for s in n.children:
            if "make" in s.key.lower() or s.key == "Defaults":       # Defaults is not a sequence; the sequences that inherit its file are counted
                continue
            f = (s.get("Filename") or (d.get("Filename") if d else None) or "").strip().lower()
            if f in files:
                used[f].add("%s:%s" % (image, s.key))
    icons = icon_uses(rs)
    return files, {f: w for f, w in used.items() if not only_buttons(w, icons)}


def allowed():
    if not ALLOW.is_file():
        return {}
    out = {}
    for line in ALLOW.read_text(encoding="utf-8").splitlines():
        if line.strip() and not line.startswith("#"):
            h, name, reason = line.split("\t", 2)
            out[h] = (name, reason)
    return out


def self_check():
    cell = Image.new("L", (10, 10), 0)
    bad = border(cell) != 0
    cell.putpixel((5, 5), 255)
    bad += border(cell) != 0
    cell.putpixel((0, 3), 255)
    cell.putpixel((9, 9), 255)
    bad += border(cell) != 2
    cell.putpixel((4, 0), 255)
    bad += border(cell) != 3
    icons = {("tank", "icon"), ("icon", "cameo_a")}
    bad += not only_buttons({"tank:icon", "icon:cameo_a"}, icons)        # drawn as buttons only: fills its frame on purpose
    bad += not only_buttons({"spare:icon"}, icons)                       # the engine's default button picture
    bad += only_buttons({"tank:icon", "tank:idle"}, icons)               # also on the map: still counted
    bad += only_buttons({"tank:turret"}, icons)
    bad += only_buttons(set(), icons)
    print("self-check: %d failure(s)" % bad)
    return 1 if bad else 0


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--tree", default=LIVE)
    ap.add_argument("--part", choices=("turret", "body"))
    ap.add_argument("--strip")
    ap.add_argument("--out", help="table of every sheet with frames on the border")
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--self-check", action="store_true")
    a = ap.parse_args()
    if a.self_check:
        return self_check()
    files, used = drawn(a.tree)
    if a.part:
        used = {f: w for f, w in used.items() if (any("turret" in x.split(":")[1].lower() for x in w)) == (a.part == "turret")}
    ok = allowed()
    rows = []
    for f in sorted(used):
        t = touching(files[f])
        if t:
            h = hashlib.sha1(files[f].read_bytes()).hexdigest()
            rows.append((f, len(t), len(cells(files[f])[0]), max(k for _i, k in t), h, sorted(used[f])[0], ok.get(h, ("", ""))[1]))
    print("%d sheets drawn; %d have frames on the cell border, %d of them on the allow list" % (len(used), len(rows), sum(1 for r in rows if r[6])))
    if a.out:
        pathlib.Path(a.out).write_text("".join("\t".join(map(str, r)) + "\n" for r in rows), encoding="utf-8")
    open_rows = [r for r in rows if not r[6]]
    if a.check:
        for r in open_rows:
            print("FAIL %s: %d of %d frames run into the cell edge (%s)" % (r[0], r[1], r[2], r[5]))
        print("check: %d sheet(s) not on the list" % len(open_rows))
        return 1 if open_rows else 0
    kinds = collections.Counter(r[5].split(":")[1].replace("damaged-", "damaged ").split()[0] if ":" in r[5] else "?" for r in open_rows)
    print("not on the list, by first sequence: " + ", ".join("%s %d" % kv for kv in kinds.most_common()))
    worst = sorted(open_rows, key=lambda r: (-r[3], -r[1]))[:30]
    for r in worst:
        print("  %-52s %3d of %3d frames, worst %3d px  (%s)" % (r[0], r[1], r[2], r[3], r[5]))
    if a.strip:
        blocks = []
        for r in worst[:12]:
            frames, (w, h) = cells(files[r[0]])
            idx = max(touching(files[r[0]]), key=lambda t: t[1])[0]
            k = max(1, 200 // max(w, h))
            pic = frames[idx].resize((w * k, h * k), Image.NEAREST) if k > 1 else frames[idx]
            block = Image.new("RGBA", (max(pic.width + 2, 330), pic.height + 18), (196, 178, 140, 255))
            ImageDraw.Draw(block).text((2, 2), "%s frame %d: %d px on the border" % (r[0], idx, r[3]), fill=(0, 0, 0, 255))
            ImageDraw.Draw(block).rectangle((0, 16, pic.width + 1, pic.height + 17), outline=(120, 40, 40, 255))
            block.alpha_composite(pic, (1, 17))
            blocks.append(block)
        cw, total = max(b.width for b in blocks), [0, 0]
        page = Image.new("RGBA", (cw * 3, sum(max(b.height for b in blocks[i:i + 3]) for i in range(0, len(blocks), 3))), (196, 178, 140, 255))
        y = 0
        for i in range(0, len(blocks), 3):
            for j, b in enumerate(blocks[i:i + 3]):
                page.alpha_composite(b, (j * cw, y))
            y += max(b.height for b in blocks[i:i + 3])
        page.save(a.strip)
        print(a.strip)
    return 0


if __name__ == "__main__":
    sys.exit(main())
