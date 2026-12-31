"""own_files_1222.py: the write half of Logic's waiting install tools, in one place.

    run(tool, tree, content, mode, generated, copies, regs)      mode: "check", "apply", "verify" or "revert"
    regs: [(section, content.yaml line, the generated file it lists)]; keep: copied files that revert leaves (another pack file names them)

A generated file starts with a seal line, the sha1 of everything after it, so the tool knows its own file on any copy of the tree without a
record kept elsewhere. A copied file (C#) is the tool's own while it equals its source. apply writes nothing over a file that is not its own;
revert removes a file only while it is still its own, and otherwise changes nothing. In content.yaml only the tool's own lines are added and
removed, and every other line keeps the ending it had. verify: exit 0 on the tree (every file its own, every line listed), 1 not there, 2 partly or foreign.
`generated` is a function returning {relative path: text}; it is called only for check and apply."""
import hashlib
import pathlib
import sys

SEAL = b"# own-files "
BOM = b"\xef\xbb\xbf"


def seal(tool, text):
    body = text.replace("\r\n", "\n").replace("\n", "\r\n").encode("utf-8")
    return SEAL + tool.encode() + b" " + hashlib.sha1(body).hexdigest().encode() + b"\r\n" + body


def sealed_by(tool, data):
    head, sep, body = data.partition(b"\r\n")
    return bool(sep) and head == SEAL + tool.encode() + b" " + hashlib.sha1(body).hexdigest().encode()


def _text(line):
    return line.rstrip(b"\r\n").lstrip(BOM)


def _ending(line):
    return line[len(line.rstrip(b"\r\n")):]


def add_line(lines, section, line):
    """lines (with their endings) plus `line` at the end of `section`'s indented block."""
    if any(_text(x) == line for x in lines):
        return lines
    at = next((i for i, x in enumerate(lines) if _text(x).rstrip() == section), None)
    if at is None:
        sys.exit("REFUSED: content.yaml has no %s section" % section.decode())
    # the section ends at the next top-level line, not at the first blank or comment line: a line added before such a gap is read before the files after it
    j = k = at + 1
    while k < len(lines) and (lines[k].startswith((b"\t", b" ", b"#")) or not lines[k].strip()):
        if lines[k].startswith(b"\t") and lines[k].strip():
            j = k + 1
        k += 1
    default = b"\r\n" if any(_ending(x) == b"\r\n" for x in lines) else b"\n"
    lines = list(lines)
    if _ending(lines[j - 1]):
        return lines[:j] + [line + _ending(lines[j - 1])] + lines[j:]
    lines[j - 1] += default
    return lines[:j] + [line] + lines[j:]


def remove_line(lines, line):
    out = []
    for i, x in enumerate(lines):
        if _text(x) != line:
            out.append(x)
        elif i == len(lines) - 1 and not _ending(x) and out:
            out[-1] = out[-1].rstrip(b"\r\n")
    return out


import importlib.util as _ilu
_gs = _ilu.spec_from_file_location("link_guard", pathlib.Path(__file__).resolve().parent / "link_guard.py")
link_guard = _ilu.module_from_spec(_gs)
_gs.loader.exec_module(link_guard)


def run(tool, tree, content, mode, generated=None, copies=None, regs=(), keep=()):
    """Returns "applied", "not applied" or "partly or changed" for check; prints and exits as verify says."""
    tool = pathlib.Path(tool).stem
    tree = pathlib.Path(tree)
    copies = copies or {}
    path = tree / content
    if not path.is_file():
        sys.exit("REFUSED: %s is not a mod tree" % tree)
    lines = path.read_bytes().splitlines(keepends=True)
    made = {}
    if mode in ("check", "apply"):
        made = {rel: seal(tool, text) for rel, text in (generated() if generated else {}).items()}
        made.update(copies)
    rels = sorted(set(copies) | {r[2] for r in regs})
    if mode in ("apply", "revert"):
        link_guard.refuse(tree, [path] + [tree / rel for rel in rels], "write or delete")
    if made and set(made) != set(rels):
        sys.exit("%s: the generated files and the listed files differ: %s / %s" % (tool, sorted(made), rels))
    regs = [(section.encode(), line.encode()) for section, line, _ in regs]

    def is_own(rel, data):
        return data == copies[rel] if rel in copies else sealed_by(tool, data) or data == made.get(rel)

    have = {rel: (tree / rel).read_bytes() for rel in rels if (tree / rel).is_file()}
    foreign = sorted(rel for rel, data in have.items() if not is_own(rel, data))
    listed = sum(any(_text(x) == l for x in lines) for _, l in regs)
    whole = len(have) == len(rels) and not foreign and listed == len(regs)
    state = "applied" if whole else "not applied" if not set(have) - set(keep) and not listed else "partly or changed"

    if mode == "verify":
        print("%s: %s" % (tool, state))
        sys.exit(0 if state == "applied" else 1 if state == "not applied" else 2)
    if foreign:
        sys.exit("REFUSED: %s: %s holds content this tool did not write; nothing changed" % (tool, ", ".join(foreign)))
    if mode == "check":
        stale = sorted(rel for rel, data in have.items() if data != made[rel])
        return state + (" (an older plan in %s)" % ", ".join(stale) if stale else "")
    out = lines
    if mode == "apply":
        for section, line in regs:
            out = add_line(out, section, line)
        for rel, data in made.items():
            (tree / rel).parent.mkdir(parents=True, exist_ok=True)
            _write(tree / rel, data)
    else:
        for _, l in regs:
            out = remove_line(out, l)
    if out != lines:
        _write(path, b"".join(out))
    if mode == "revert":
        for rel in have:
            if rel not in keep:
                (tree / rel).unlink()
    print("%s: %s" % (tool, "applied" if mode == "apply" else "reverted"))
    return state


def _write(path, data):
    tmp = path.with_name(path.name + ".writing")
    tmp.write_bytes(data)
    tmp.replace(path)
