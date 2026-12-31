"""link_guard.py. Test trees are full of folder links into a shared master copy. A tool that writes or deletes in a tree asks here first: a path whose
real place (links resolved) is outside the tree refuses the whole step, before anything is changed."""
import os


def real(path):
    return os.path.normcase(os.path.realpath(str(path)).replace("\\\\?\\", ""))


def inside(root, path):
    r, p = real(root), real(path)
    return p == r or p.startswith(r.rstrip(os.sep) + os.sep)


def refuse(root, paths, what="change"):
    bad = [str(p) for p in paths if not inside(root, p)]
    if bad:
        raise SystemExit("REFUSED: would %s %d path(s) that really lie outside %s, first %s; nothing done" % (what, len(bad), root, bad[0]))


def links_leaving(root):
    """every folder link under root that leads out of it (not walked into)"""
    out = []
    for folder, dirs, _ in os.walk("\\\\?\\" + os.path.abspath(str(root))):
        for d in list(dirs):
            full = os.path.join(folder, d)
            if os.path.isjunction(full) or os.path.islink(full):
                dirs.remove(d)
                if not inside(root, full):
                    out.append(full[4:])
    return out
