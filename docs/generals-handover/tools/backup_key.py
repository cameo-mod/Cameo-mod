"""backup_key.py: the one place the install tools get their backup folder from.

Why: a backup folder named after the tree folder alone ("arch") was shared by every scratch archive (modtest/arch, nuke-rt/arch, the PR clone), and by
a stale rehearsal of an older tool state, so a verify or revert could compare against another tree's or an older run's files. Rules

  folder(root, tree)      root / "<tree folder name>-<8 hex of the sha1 of the resolved full tree path>" : two trees named "arch" never share one
  fresh(bk)               called by --apply once every refusal check has passed (the tree is NOT in the applied state): an existing folder at that key is moved aside, renamed
                          "<name>.stale-<its mtime>", kept; then the folder is created empty. A fresh apply therefore always reverts and verifies against its own backup.
  record(bk, files)       writes bk/backup.sha1: one line `<sha1> <label>` for each {label: path} of the ORIGINAL files, taken right after they are copied into the backup
  restored(bk, files)     after --revert: True when every {label: path} has the recorded sha1 again (the revert is byte-identical to what apply found); returns (ok, text); on True the backup is consumed
  consume(bk)             moves a reverted or self-undone backup aside as <name>.reverted-<stamp> (kept), so a second --revert finds no backup and refuses
  stale_note(bk)          the text a tool prints when it moved an older backup aside

Pure standard library; no subprocess."""
import datetime
import hashlib
import json
import os
import pathlib
import shutil


def sha1(p):
    return hashlib.sha1(pathlib.Path(p).read_bytes()).hexdigest()


def outside(tree, entries):
    """the entries of a backup's path list (added.txt, sheets-added.txt, MANIFEST.tsv, applied.sha1) that resolve outside tree: an absolute entry as written,
a relative one joined to tree (pathlib's tree / "C:/x" is C:/x). A --revert refuses, nothing touched, when this is not empty. 2026-12-10: a copy of
the live row 5 backup listed 28 absolute live paths, and a --revert on a scratch copy deleted them from the live archive."""
    root = pathlib.Path(tree).resolve()
    bad = []
    for e in entries:
        p = pathlib.Path(e)
        q = (p if p.is_absolute() else root / p).resolve()
        if q != root and root not in q.parents:
            bad.append(str(e))
    return bad


def old_folder_note(root, tree):
    """text for a --revert that finds no keyed backup: names the unkeyed folder <root>/<tree folder name> when it exists (backups made before the keys of 2026-12-05; the tools do not read them)"""
    old = pathlib.Path(root) / pathlib.Path(tree).resolve().name
    if old.is_dir():
        return "only the old unkeyed backup folder %s exists (made before the backup keys of 2026-12-05). This tool does not read it; the one-time step tools/adopt-old-backups.py makes it usable" % old
    return ""


def tree_key(tree):
    p = pathlib.Path(tree).resolve()
    h = hashlib.sha1(str(p).replace("\\", "/").lower().encode("utf-8")).hexdigest()[:8]
    return "%s-%s" % (p.name, h)


def folder(root, tree, extra=""):
    return pathlib.Path(root) / (tree_key(tree) + extra)


def fresh(bk):
    bk = pathlib.Path(bk)
    if pending(bk):
        # the backup of an apply that was killed has the only copies of the files that apply found; moving it aside and backing up the half-changed tree would lose them
        print("REFUSED: " + PENDING_TEXT + " (nothing touched)")
        raise SystemExit(2)
    moved = None
    if bk.exists():
        stamp = datetime.datetime.fromtimestamp(bk.stat().st_mtime).strftime("%Y%m%d-%H%M%S")
        moved = bk.with_name("%s.stale-%s" % (bk.name, stamp))
        n = 1
        while moved.exists():
            n += 1
            moved = bk.with_name("%s.stale-%s-%d" % (bk.name, stamp, n))
        bk.rename(moved)
    bk.mkdir(parents=True)
    if moved is not None:
        print("backup: an older backup at this key was moved aside, kept: %s" % moved.name)
    return moved


def record(bk, files):
    pathlib.Path(bk).mkdir(parents=True, exist_ok=True)
    lines = ["%s %s" % (sha1(p), label) for label, p in files.items() if pathlib.Path(p).is_file()]
    (pathlib.Path(bk) / "backup.sha1").write_text("\n".join(lines) + "\n", encoding="utf-8")


def mark_applied(bk, files):
    """after an apply has written every file: the sha1 of each {label: path} as the apply left it (applied.sha1 in the backup folder). A --revert restores whole files, so it must run only on the tree the apply left."""
    lines = ["%s %s" % (sha1(p), label) for label, p in files.items() if pathlib.Path(p).is_file()]
    (pathlib.Path(bk) / "applied.sha1").write_text(chr(10).join(lines) + chr(10), encoding="utf-8")


def applied_state(bk, files, packs):
    """(ok, text) for a --revert, called before it touches anything: refuses when none of the tool's pack files is in the tree (the change is not applied: a backup folder that is still there came from a refused or undone apply),
    when the backup has no applied.sha1, or when a file the revert would overwrite no longer has the sha1 the apply left (another tool or edit changed it since: revert those first, in the reverse order they were applied)."""
    packs = [pathlib.Path(p) for p in packs]
    if not any(p.is_file() for p in packs):
        return False, "not applied: none of %s is in the tree; nothing touched" % ", ".join(p.name for p in packs)
    rec = pathlib.Path(bk) / "applied.sha1"
    if not rec.is_file():
        return False, "the backup has no applied.sha1 (not written by an apply of this tool version); nothing touched"
    want = dict((l.split(" ", 1)[1], l.split(" ", 1)[0]) for l in rec.read_text(encoding="utf-8").splitlines() if " " in l)
    bad = [k for k, p in files.items() if k in want and (not pathlib.Path(p).is_file() or sha1(p) != want[k])]
    if bad:
        return False, "the tree is not in the state the apply left: %s changed since (revert later changes first, in the reverse order they were applied); nothing touched" % ", ".join(bad)
    return True, "applied state confirmed (%d file(s) have the sha1s the apply left)" % len(want)


def revert_guard(bk, files, loose=()):
    """(ok, text) for a tool whose --revert copies whole backed-up files over the tree (an in-place edit of an existing yaml, no pack file of its own). Call
it BEFORE the first copy, with files = {label: path} of every file the revert will overwrite, after an apply that called mark_applied(bk, files) once
its last write stood. It refuses when the backup has no applied.sha1 (an apply by an older tool version: compare by hand), when a label was never
recorded, or when a file no longer has the sha1 the apply left: another row edited it since, and copying the backup over it would silently remove that
row's edit. Revert the later rows first, in the reverse order of the applies."""
    rec = pathlib.Path(bk) / "applied.sha1"
    if not rec.is_file():
        return False, "the backup has no applied.sha1 (not written by an apply of this tool version); nothing touched"
    want = _read(rec)
    orig = _read(pathlib.Path(bk) / "backup.sha1")
    bad, back = [], 0
    for k, p in files.items():
        cur = sha1(p) if pathlib.Path(p).is_file() else None
        if k in want and cur == want[k]:
            continue
        if cur == orig.get(k):
            back += 1    # already as the apply found it (an apply or a revert that was killed part-way): restoring it again changes nothing
            continue
        if k in loose and k not in want and pending(bk):
            back += 1    # a file the tool does not write itself (a git apply): no sha1 on record yet and the apply never finished, so the backup goes back over whatever is there
            continue
        bad.append(k)
    if bad:
        return False, "%s changed since the apply (another row edited it: revert that row first, in the reverse order of the applies); nothing touched" % ", ".join(bad)
    return True, "applied state confirmed (%d file(s) as the apply left them, %d already as the apply found them)" % (len(files) - back, back)


def _read(rec):
    if not pathlib.Path(rec).is_file():
        return {}
    return dict((l.split(" ", 1)[1], l.split(" ", 1)[0]) for l in pathlib.Path(rec).read_text(encoding="utf-8").splitlines() if " " in l)


def begin_apply(bk, intended=None):
    """called by --apply after the backup is recorded and BEFORE its first write to the tree. intended = {label: bytes, or the path of the file whose bytes will be written}.
    Writes applied.sha1 (the sha1 each file will have) and apply.pending. A kill after this point leaves a tree that --revert can put back: revert_guard accepts each file in the state
    the apply meant to leave or in the state it found. end_apply removes the marker once the tool's own checks have passed; while it exists, --verify must not say PASS."""
    bk = pathlib.Path(bk)
    lines = ["%s %s" % (hashlib.sha1(v).hexdigest() if isinstance(v, (bytes, bytearray)) else sha1(v), label) for label, v in (intended or {}).items()]
    (bk / "applied.sha1").write_text(chr(10).join(lines) + chr(10), encoding="utf-8")
    (bk / "apply.pending").write_text("apply started %s; applied.sha1 is what it meant to leave. Run --revert, then --apply again.%s" % (datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"), chr(10)), encoding="utf-8")


def intend(bk, label, data):
    """adds (or replaces) one line of applied.sha1: the sha1 that label is about to have (data = bytes, or the path of a file with those bytes). The line is on disk before the tree write starts."""
    bk = pathlib.Path(bk)
    rec = bk / "applied.sha1"
    lines = [l for l in rec.read_text(encoding="utf-8").splitlines() if " " in l and l.split(" ", 1)[1] != label] if rec.is_file() else []
    lines.append("%s %s" % (hashlib.sha1(data).hexdigest() if isinstance(data, (bytes, bytearray)) else sha1(data), label))
    tmp = bk / "applied.sha1.part"
    tmp.write_text(chr(10).join(lines) + chr(10), encoding="utf-8")
    os.replace(tmp, rec)


def put(bk, label, path, data):
    """one tree write of an apply: intend, then write_atomic. After a kill the file is as the apply found it or has the recorded sha1; revert_guard accepts both."""
    intend(bk, label, data)
    write_atomic(bk, path, data)


def unconfirmed(bk):
    """True for a --verify that must not say PASS: apply.pending exists and the verify is not the apply's own check (the apply sets INSTALL_SELFCHECK for that)."""
    return pending(bk) and not os.environ.get("INSTALL_SELFCHECK")


def pack_write(bk, tree, writes, pinned=()):
    """the tree writes of a pack tool's --apply. writes = [(tree-relative path, bytes)] in write order (new files and edited ones). Every sha1 goes into applied.sha1 first
    (the relative paths are the labels), apply.pending is set, then each file is written with one os.replace. pinned = tree-relative paths of files the tool does not write
    but depends on: their sha1 is recorded too, so a --verify or --revert sees when one changed."""
    tree = pathlib.Path(tree)
    intended = dict(writes)
    intended.update((rel, tree / rel) for rel in pinned)
    # lines (2026-12-07): a write that only ADDS whole lines to a file already in the tree (a registration in a pack's content.yaml) is recorded line by line, so that --revert can take
    # out just those lines when other rows have edited the file since (pack_revert). On disk before apply.pending, through one os.replace.
    added = {}
    for rel, data in writes:
        if (tree / rel).is_file() and isinstance(data, (bytes, bytearray)):
            mine = added_lines((tree / rel).read_bytes(), bytes(data))
            if mine:
                added[rel] = [l.decode("utf-8") for l in mine]
    if added:
        tmp = pathlib.Path(bk) / "added.lines.part"
        tmp.write_text(json.dumps(added, indent=1), encoding="utf-8")
        os.replace(tmp, pathlib.Path(bk) / "added.lines.json")
    begin_apply(bk, intended)
    for rel, data in writes:
        (tree / rel).parent.mkdir(parents=True, exist_ok=True)
        write_atomic(bk, tree / rel, data)


def added_lines(old, new):
    """the lines (bytes, split at LF, so a CRLF line keeps its CR) that new has and old does not, when new is old plus whole lines; None when new changed or lost a line of old"""
    a, b = old.split(b"\n"), new.split(b"\n")
    out, i = [], 0
    for l in b:
        if i < len(a) and l == a[i]:
            i += 1
        else:
            out.append(l)
    return out if i == len(a) else None


def _added(bk):
    f = pathlib.Path(bk) / "added.lines.json"
    try:
        return json.loads(f.read_text(encoding="utf-8")) if f.is_file() else {}
    except ValueError:
        return {}


def line_reverted(bk):
    """the resolved paths of the files whose last --revert took out only this row's own lines (other rows had edited them); read by restored()"""
    f = pathlib.Path(bk) / "line-reverted.json"
    try:
        return json.loads(f.read_text(encoding="utf-8")) if f.is_file() else {}
    except ValueError:
        return {}


def pack_revert(bk, tree, restore, pinned=()):
    """the --revert of a pack tool. restore = {tree-relative path: the backup copy of that file as the apply found it}; every other row of applied.sha1 is a file the apply added,
    except the pinned ones (files the tool depends on and never wrote: checked, left alone). Returns (rc, text). rc 2: refused before anything was touched (no applied.sha1, or a file that is neither as the apply left it nor as the apply found it: another row edited it, revert that
    row first). rc 0: the restore files are written back (one os.replace each) and the added files removed. A killed apply or a killed revert is put back the same way."""
    bk, tree = pathlib.Path(bk), pathlib.Path(tree)
    rec = bk / "applied.sha1"
    if not rec.is_file():
        return 2, "no applied.sha1 (nothing touched)"
    rows = _read(rec)
    off = outside(tree, list(rows) + list(restore))
    if off:
        return 2, "the backup lists %d path(s) outside the tree (%s); nothing touched" % (len(off), off[0])
    added = _added(bk)
    lined = {}
    bad = [rel for rel in restore if rel not in rows or not pathlib.Path(restore[rel]).is_file()]
    for rel, h in rows.items():
        p = tree / rel
        cur = sha1(p) if p.is_file() else None
        found = sha1(restore[rel]) if rel in restore and pathlib.Path(restore[rel]).is_file() else None
        if cur != h and (rel in pinned or cur != found):     # a pinned file was never written by the tool: only the recorded sha1 is right for it
            if cur is not None and rel in restore and rel in added and rel not in pinned and rel not in bad:
                # lines (2026-12-07): a shared registration file that other rows edited since the apply (a later row added its line, or an earlier row took its own out). The apply only
                # added whole lines to it and they are on record: those lines go, everything else in the file stays. A file of the tool's own, or a pinned one, is never handled this way.
                mine = [l.encode("utf-8") for l in added[rel]]
                parts = p.read_bytes().split(b"\n")
                took = 0
                for l in mine:
                    if l in parts:
                        parts.remove(l)
                        took += 1
                lined[rel] = (b"\n".join(parts), took, len(mine))
            else:
                bad.append(rel)
    if bad:
        return 2, "%s changed since the apply (another row edited it: revert that row first, in the reverse order of the applies); nothing touched" % ", ".join(sorted(set(bad)))
    mark = pathlib.Path(bk) / "line-reverted.json"
    if lined:
        tmp = pathlib.Path(bk) / "line-reverted.part"
        tmp.write_text(json.dumps({str((tree / rel).resolve()): [v[1], v[2]] for rel, v in lined.items()}), encoding="utf-8")
        os.replace(tmp, mark)     # on disk before the first write: a revert that is killed and run again still says which files keep other rows' edits
    else:
        mark.unlink(missing_ok=True)
    for rel, src in restore.items():
        write_atomic(bk, tree / rel, lined[rel][0] if rel in lined else src)
    removed = 0
    for rel in rows:
        if rel not in restore and rel not in pinned:
            removed += (tree / rel).is_file()
            (tree / rel).unlink(missing_ok=True)
    return 0, "%d file(s) restored, %d added file(s) removed" % (len(restore) - len(lined), removed) + ("".join("; %s: other rows edited it since the apply, %d of this row's %d own line(s) taken out, the rest stays" % (rel, v[1], v[2]) for rel, v in sorted(lined.items())))


def selfcheck(bk, rc_of_verify):
    """the last step of an --apply: rc_of_verify is a function that runs the tool's own verify and returns 0 for PASS. It runs with INSTALL_SELFCHECK set (apply.pending still exists);
    on 0 the marker is removed, otherwise it stays and --verify keeps saying NOT confirmed until a --revert."""
    os.environ["INSTALL_SELFCHECK"] = "1"
    try:
        rc = rc_of_verify()
    finally:
        os.environ.pop("INSTALL_SELFCHECK", None)
    if rc == 0:
        end_apply(bk)
    else:
        print("the apply is NOT confirmed: its own verify failed, apply.pending stays; run --revert")
    return rc


def only_added(was, now):
    """True when every line of was is in now, in the same order (now may have more lines: registrations of later rows)"""
    it = iter(now)
    return all(any(x == y for y in it) for x in was)


def end_apply(bk):
    (pathlib.Path(bk) / "apply.pending").unlink(missing_ok=True)


def pending(bk):
    return (pathlib.Path(bk) / "apply.pending").is_file()


PENDING_TEXT = "an earlier --apply did not finish (apply.pending in the backup folder): run --revert, then --apply again"


def write_atomic(bk, path, data):
    """writes data (bytes, or the path of a file to copy) to path through a temp file in the backup folder and one os.replace: a kill leaves path as it was or complete, never cut short.
    The backup root and the tree are on one volume in every use so far; on another volume os.replace raises and nothing is written."""
    tmp = pathlib.Path(bk) / (pathlib.Path(path).name + ".part")
    if isinstance(data, (bytes, bytearray)):
        tmp.write_bytes(data)
    else:
        shutil.copyfile(data, tmp)
    os.replace(tmp, path)


def consume(bk):
    """a backup whose apply was reverted (or undone by the tool itself) is moved aside as <name>.reverted-<stamp>, kept: a later --revert on a tree that is not in the applied state then finds no backup
    and refuses, instead of restoring the old files over whatever the tree holds now (found in the cumulative rehearsal of 2026-12-05: a revert after a refused apply restored a stale backup)."""
    bk = pathlib.Path(bk)
    if not bk.exists():
        return None
    stamp = datetime.datetime.now().strftime("%Y%m%d-%H%M%S")
    moved = bk.with_name("%s.reverted-%s" % (bk.name, stamp))
    n = 1
    while moved.exists():
        n += 1
        moved = bk.with_name("%s.reverted-%s-%d" % (bk.name, stamp, n))
    bk.rename(moved)
    return moved


def restored(bk, files, consume_on_ok=True):
    rec = pathlib.Path(bk) / "backup.sha1"
    if not rec.is_file():
        return False, "no backup.sha1 recorded in %s" % pathlib.Path(bk).name
    want = dict((l.split(" ", 1)[1], l.split(" ", 1)[0]) for l in rec.read_text(encoding="utf-8").splitlines() if " " in l)
    kept = line_reverted(bk)     # files whose revert took out only this row's own lines (pack_revert): they are right without being equal to the backup
    shared = [k for k, p in files.items() if str(pathlib.Path(p).resolve()) in kept]
    bad = [k for k, p in files.items() if k in want and k not in shared and (not pathlib.Path(p).is_file() or sha1(p) != want[k])]
    miss = [k for k in want if k not in files]
    ok = not bad and not miss
    msg = "sha1 of %d file(s) equal to the recorded ones: %s%s" % (len(want) - len(shared), ok, ("" if ok else " (differ: %s)" % ", ".join(bad + miss)))
    if shared:
        msg += "; own lines only taken out of %s (other rows edited it since the apply; their edits stay)" % ", ".join(shared)
    if ok and consume_on_ok:
        moved = consume(bk)
        msg += "; backup consumed, kept as %s" % moved.name
    return ok, msg
