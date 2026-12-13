#!/usr/bin/env python3
"""DET-LINT-01 stage 1: a determinism lint for the mod's C# sources (stdlib only, text-based).

Design: pending/DET_LINT_01_DESIGN_HAIKU.md (review PASS; scope and expiry answers applied).

Rules:
  DL1  mutable static state in bot code: a non-const static field that is not readonly, and any static
       readonly collection or array. Scope: bot decision code (see BOT_SCOPE_*).
  DL2  a World.Players read inside a constructor body. Scope: every Traits/ file.
  DL3  Stopwatch, DateTime, DateTimeOffset or Environment.* (except NewLine) outside CAMEO_DEV_LOGGING. All files.
  DL4  float, double or a float literal in bot decision code, outside CAMEO_DEV_LOGGING. Scope: bot code.
  DL5  OrderBy or OrderByDescending that feeds First, Last, Take(1) or [0] with no ThenBy. Scope: Traits/ files.
  DL6  every GetHashCode() call (the reviewer decides seed or key). All files.

No-new rule: a run fails only on a finding whose key is not in the baseline, on an accepted exemption whose
expiry date has passed (the finding then counts as new), on an accepted exemption without owner, reason or a
valid expiry, and on a malformed inline exemption. Unaudited and fix entries are reported and do not fail.

Keys: rule | repo-relative path | sha1 prefix of the whitespace-normalised line (without any det-lint comment)
| ordinal of that text within the file. Line numbers are not part of the key.

Exemptions:
  Baseline entry: status "accepted", with owner, reason and expires (YYYY-MM-DD).
  Inline, on the finding's line or the line above:
      // det-lint: allow DL3 owner=<name> reason="<one sentence>" expires=YYYY-MM-DD

Modes (run only with the Leader's or Orchestrator's slot word; never during a gate):
  python -I tools/det_lint.py --check
  python -I tools/det_lint.py --write-baseline
  python -I tools/det_lint.py --report
Options: --root <dir> (default: the parent of this file's folder), --baseline <file> (relative to root),
--today YYYY-MM-DD (for expiry tests).

Known limits (stage 1): no parser. Static fields whose initializer contains a parenthesis are not seen by DL1.
DL2 reads constructor bodies only, not field initializers. DL5 sees a chain only when the First/Last/Take(1)/[0]
is in the same statement. "#if" is recognised only as exactly "CAMEO_DEV_LOGGING"; "#elif" and "#else" count as
non-DEV; a file named under OpenRA.Mods.Cameo.Dev/ is wholly DEV.
"""

import argparse
import datetime
import hashlib
import json
import os
import re
import sys

RULES = ("DL1", "DL2", "DL3", "DL4", "DL5", "DL6")
FAIL_STATUSES = ("new", "expired", "expired-inline", "invalid")
BASELINE_RELPATH = os.path.join("tools", "det_lint_baseline.json")
BASELINE_VERSION = 1
SKIP_DIRS = frozenset(("artifacts", "bin", "obj", ".git", "engine", "TestResults", "node_modules", "fixtures"))
DEV_WHOLLY_PREFIXES = ("OpenRA.Mods.Cameo.Dev/",)
BOT_SCOPE_PREFIXES = (
    "OpenRA.Mods.Cameo/Traits/BotModules/",
    "OpenRA.Mods.Cameo/Traits/BotModuleLogic/",
    "OpenRA.Mods.CA/Traits/BotModules/",
    "OpenRA.Mods.CA/Traits/BotModuleLogic/",
)
BOT_SCOPE_FILE_PREFIXES = (
    "OpenRA.Mods.Cameo/Traits/World/Bot",
    "OpenRA.Mods.Cameo/Traits/Player/Bot",
    "OpenRA.Mods.CA/Traits/World/Bot",
    "OpenRA.Mods.CA/Traits/Player/Bot",
)

STATIC_PREFIX = re.compile(r"^\s*(?:(?:public|private|protected|internal)\s+)?static\s+(.*)$")
COLLECTION_TYPE = re.compile(
    r"\b(ConditionalWeakTable|Dictionary|HashSet|List|Queue|Stack|SortedDictionary|SortedSet|LinkedList)\b|\[\]")
CLASS_DECL = re.compile(r"\b(?:class|struct)\s+(\w+)")
CTOR_START = re.compile(r"^\s*(?:(?:public|private|protected|internal)\s+)?([A-Za-z_]\w*)\s*\(")
PLAYERS_READ = re.compile(r"\.Players\b")
WALL_CLOCK = re.compile(r"\b(?:Stopwatch|DateTime|DateTimeOffset)\b|\bEnvironment\.(?!NewLine\b)\w+")
FLOAT_TYPE = re.compile(r"\b(?:float|double)\b")
FLOAT_LIT = re.compile(r"(?<![\w.])\d+\.\d+(?:[eE][-+]?\d+)?[fFdDmM]?\b")
ORDER_BY = re.compile(r"\.(?:OrderBy|OrderByDescending)\s*\(")
THEN_BY = re.compile(r"\.(?:ThenBy|ThenByDescending)\s*\(")
FIRST_SELECT = re.compile(r"\.(?:First|FirstOrDefault|Last|LastOrDefault)\s*\(|\.Take\s*\(\s*1\s*\)|\)\s*\[\s*0\s*\]")
GET_HASH = re.compile(r"\bGetHashCode\s*\(")
INLINE = re.compile(r"//\s*det-lint:\s*allow\s+(DL[1-6])\b(.*)$")
INLINE_STRIP = re.compile(r"//\s*det-lint:.*$")
ATTR = re.compile(r'(owner|reason|expires)=(?:"([^"]*)"|(\S+))')


def parse_date(text):
    """Return the date for a YYYY-MM-DD string, or None."""
    try:
        return datetime.date.fromisoformat(text)
    except (TypeError, ValueError):
        return None


def parse_attrs(text):
    attrs = {}
    for m in ATTR.finditer(text):
        attrs[m.group(1)] = m.group(2) if m.group(2) is not None else m.group(3)
    return attrs


def valid_exemption(attrs):
    """An exemption needs a non-empty owner and reason and a parseable expiry date."""
    if not attrs:
        return False
    return bool(attrs.get("owner")) and bool(attrs.get("reason")) and parse_date(attrs.get("expires", "")) is not None


def in_bot_scope(rel):
    if rel.startswith(BOT_SCOPE_PREFIXES):
        return True
    for prefix in BOT_SCOPE_FILE_PREFIXES:
        if rel.startswith(prefix) and "/" not in rel[len(prefix):]:
            return True
    return False


def in_traits(rel):
    return "/Traits/" in "/" + rel


def _blank_literals_and_comments(text):
    """One string per source line: comments removed, string and char literal contents blanked.

    The line count matches text.split("\\n"), so indexes line up with the raw lines.
    """
    out = []
    cur = []
    state = None  # None, "block", "str", "chr", "verbatim"
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        if c == "\n":
            out.append("".join(cur))
            cur = []
            if state in ("str", "chr"):
                state = None
            i += 1
            continue
        if state is None:
            if c == "/" and text.startswith("//", i):
                end = text.find("\n", i)
                i = n if end < 0 else end
                continue
            if c == "/" and text.startswith("/*", i):
                state = "block"
                i += 2
                continue
            if c == '"':
                state = "verbatim" if i > 0 and text[i - 1] == "@" else "str"
                cur.append('"')
                i += 1
                continue
            if c == "'":
                state = "chr"
                cur.append("'")
                i += 1
                continue
            cur.append(c)
            i += 1
            continue
        if state == "block":
            if text.startswith("*/", i):
                state = None
                i += 2
            else:
                i += 1
            continue
        if state == "verbatim":
            if c == '"':
                if i + 1 < n and text[i + 1] == '"':
                    i += 2
                    continue
                state = None
                cur.append('"')
            i += 1
            continue
        # state is "str" or "chr"
        if c == "\\" and i + 1 < n and text[i + 1] != "\n":
            i += 2
            continue
        if (state == "str" and c == '"') or (state == "chr" and c == "'"):
            state = None
            cur.append(c)
        i += 1
    out.append("".join(cur))
    return out


def preprocess(text):
    """Return (codes, devs): per source line, its code (directives blank) and whether it is inside an active
    CAMEO_DEV_LOGGING branch."""
    raw = _blank_literals_and_comments(text)
    frames = []  # each frame: [is_dev, in_else]
    codes = []
    devs = []
    for line in raw:
        s = line.strip()
        if s.startswith("#"):
            parts = s[1:].split(None, 1)
            head = parts[0] if parts else ""
            rest = parts[1].strip() if len(parts) > 1 else ""
            if head == "if":
                frames.append([rest == "CAMEO_DEV_LOGGING", False])
            elif head in ("elif", "else"):
                if frames:
                    frames[-1] = [False, True]
            elif head == "endif":
                if frames:
                    frames.pop()
            codes.append("")
            devs.append(False)
            continue
        codes.append(line)
        devs.append(any(f[0] and not f[1] for f in frames))
    return codes, devs


def static_field_kind(rest):
    """For the text after 'static ', return ('const'|'readonly'|'mutable', type_text) for a field, else None."""
    if "=>" in rest:
        return None
    head = re.split(r"[=;]", rest, 1)[0]
    if "(" in head or ")" in head:
        return None
    words = head.replace("{", " ").split()
    if len(words) < 2 or words[0] in ("class", "struct", "event", "partial", "enum", "interface", "delegate",
                                      "extern", "unsafe", "implicit", "explicit", "const"):
        return None
    if words[0] == "readonly":
        return ("readonly", " ".join(words[1:-1]))
    return ("mutable", " ".join(words[:-1]))


def dl1_message(code):
    m = STATIC_PREFIX.match(code)
    if not m:
        return None
    field = static_field_kind(m.group(1))
    if field is None:
        return None
    kind, type_text = field
    if kind == "readonly" and not COLLECTION_TYPE.search(type_text):
        return None
    return "mutable static state (%s): %s" % (kind, type_text)


def _ctor_body_range(codes, start):
    """Line range [first, last] of the body of a constructor declared at line start, or None."""
    depth = 0
    body_first = None
    for j in range(start, min(len(codes), start + 400)):
        for ch in codes[j]:
            if ch == ";" and body_first is None:
                return None
            if ch == "{":
                if body_first is None:
                    body_first = j
                depth += 1
            elif ch == "}" and body_first is not None:
                depth -= 1
                if depth == 0:
                    return (body_first, j)
    return None


def chain_feeds_first_without_then(codes, i):
    """True when the OrderBy at line i is followed, in the same statement, by First-like selection and has no ThenBy."""
    m = ORDER_BY.search(codes[i])
    parts = [codes[i][m.start():]]
    j = i + 1
    while j < len(codes) and j < i + 12 and ";" not in parts[-1]:
        parts.append(codes[j])
        j += 1
    chain = "\n".join(parts)
    if THEN_BY.search(chain):
        return False
    return FIRST_SELECT.search(chain) is not None


def finding_text(raw):
    return " ".join(INLINE_STRIP.sub("", raw).split())


def scan_file(rel, text):
    """Scan one file. Return (findings, errors). A finding is a dict with rule, path, line (1-based), message,
    text, key and inline (the validated inline exemption attributes, or None)."""
    raw_lines = text.split("\n")
    codes, devs = preprocess(text)
    if rel.startswith(DEV_WHOLLY_PREFIXES):
        devs = [True] * len(devs)
    errors = []
    exemptions = {}
    for k, raw in enumerate(raw_lines):
        if "det-lint:" not in raw:
            continue
        m = INLINE.search(raw)
        attrs = parse_attrs(m.group(2)) if m else None
        if m is None or not valid_exemption(attrs):
            errors.append("%s:%d: malformed det-lint exemption (needs owner, reason and expires=YYYY-MM-DD)"
                          % (rel, k + 1))
            continue
        exemptions[k] = (m.group(1), attrs)

    hits = []  # (index, rule, message)
    bot = in_bot_scope(rel)
    traits = in_traits(rel)
    class_names = set()
    for code in codes:
        class_names.update(CLASS_DECL.findall(code))

    for i, code in enumerate(codes):
        if not code.strip():
            continue
        if bot:
            msg = dl1_message(code)
            if msg:
                hits.append((i, "DL1", msg))
            if not devs[i] and (FLOAT_TYPE.search(code) or FLOAT_LIT.search(code)):
                hits.append((i, "DL4", "float or double in bot decision code"))
        if not devs[i]:
            clock = WALL_CLOCK.search(code)
            if clock:
                hits.append((i, "DL3", "wall clock or environment read outside CAMEO_DEV_LOGGING: " + clock.group(0)))
        if GET_HASH.search(code):
            hits.append((i, "DL6", "GetHashCode() call: check it is not a seed or a key"))
        if traits and ORDER_BY.search(code) and chain_feeds_first_without_then(codes, i):
            hits.append((i, "DL5", "OrderBy feeds First, Last, Take(1) or [0] with no ThenBy tie-break"))

    if traits:
        for i, code in enumerate(codes):
            m = CTOR_START.match(code)
            if not m or m.group(1) not in class_names:
                continue
            body = _ctor_body_range(codes, i)
            if body is None:
                continue
            for j in range(body[0], body[1] + 1):
                if PLAYERS_READ.search(codes[j]):
                    hits.append((j, "DL2", "World.Players read in the body of the constructor of " + m.group(1)))

    findings = []
    ordinals = {}
    for i, rule, msg in sorted(hits, key=lambda h: (h[0], h[1])):
        text_norm = finding_text(raw_lines[i])
        base = rule + "|" + rel + "|" + hashlib.sha1(text_norm.encode("utf-8")).hexdigest()[:16]
        ordinal = ordinals.get(base, 0)
        ordinals[base] = ordinal + 1
        inline = None
        for k in (i, i - 1):
            ex = exemptions.get(k)
            if ex and ex[0] == rule:
                inline = ex[1]
                break
        findings.append({
            "rule": rule,
            "path": rel,
            "line": i + 1,
            "message": msg,
            "text": text_norm,
            "key": base + "|" + str(ordinal),
            "inline": inline,
        })
    return findings, errors


def iter_cs_files(root):
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = sorted(d for d in dirnames
                             if d not in SKIP_DIRS and not d.endswith((".Test", ".Tests")))
        for name in sorted(filenames):
            if name.endswith(".cs"):
                yield os.path.join(dirpath, name)


def scan_tree(root):
    findings = []
    errors = []
    for full in iter_cs_files(root):
        rel = os.path.relpath(full, root).replace(os.sep, "/")
        with open(full, encoding="utf-8", errors="replace") as fh:
            text = fh.read()
        file_findings, file_errors = scan_file(rel, text)
        findings.extend(file_findings)
        errors.extend(file_errors)
    return findings, errors


def load_baseline(path):
    if not os.path.exists(path):
        return {}
    with open(path, encoding="utf-8") as fh:
        data = json.load(fh)
    return {entry["key"]: entry for entry in data.get("entries", [])}


def classify(finding, entries, today):
    ex = finding["inline"]
    if ex is not None:
        expires = parse_date(ex.get("expires", ""))
        return "inline" if expires is not None and expires >= today else "expired-inline"
    entry = entries.get(finding["key"])
    if entry is None:
        return "new"
    status = entry.get("status")
    if status == "accepted":
        if not valid_exemption(entry):
            return "invalid"
        return "expired" if parse_date(entry["expires"]) < today else "accepted"
    if status in ("fix", "unaudited"):
        return status
    return "invalid"


def write_baseline(path, findings, old):
    entries = {}
    for f in findings:
        if f["inline"] is not None or f["key"] in entries:
            continue
        prev = old.get(f["key"], {})
        entries[f["key"]] = {
            "rule": f["rule"],
            "path": f["path"],
            "key": f["key"],
            "text": f["text"],
            "status": prev.get("status", "unaudited"),
            "owner": prev.get("owner", ""),
            "reason": prev.get("reason", ""),
            "expires": prev.get("expires", ""),
        }
    dropped = sorted(k for k in old if k not in entries)
    data = {
        "version": BASELINE_VERSION,
        "generated_by": "tools/det_lint.py --write-baseline",
        "entries": [entries[k] for k in sorted(entries)],
    }
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as fh:
        json.dump(data, fh, indent=2, sort_keys=True, ensure_ascii=False)
        fh.write("\n")
    return len(entries), dropped


def run_check(findings, errors, entries, today, out):
    counts = {}
    failed = []
    for f in findings:
        status = classify(f, entries, today)
        counts.setdefault(f["rule"], {}).setdefault(status, 0)
        counts[f["rule"]][status] += 1
        if status in FAIL_STATUSES:
            failed.append((f, status))
    stale = [k for k in entries if k not in {f["key"] for f in findings}]
    for f, status in failed:
        out.write("%s:%d: %s %s [%s]\n" % (f["path"], f["line"], f["rule"], f["message"], status))
    for e in errors:
        out.write(e + "\n")
    for rule in RULES:
        row = counts.get(rule, {})
        out.write("%s: %s\n" % (rule, ", ".join("%s=%d" % (k, row[k]) for k in sorted(row)) or "none"))
    out.write("stale baseline entries (fixed or moved): %d\n" % len(stale))
    return 1 if failed or errors else 0


def run_report(findings, entries, today, out):
    out.write("| rule | findings | new | unaudited | accepted | fix | expired | invalid |\n")
    out.write("|---|---|---|---|---|---|---|---|\n")
    for rule in RULES:
        rows = [classify(f, entries, today) for f in findings if f["rule"] == rule]
        out.write("| %s | %d | %d | %d | %d | %d | %d | %d |\n" % (
            rule, len(rows), rows.count("new") + rows.count("expired-inline"), rows.count("unaudited"),
            rows.count("accepted") + rows.count("inline"), rows.count("fix"), rows.count("expired"),
            rows.count("invalid")))


def main(argv=None, out=None):
    out = out or sys.stdout
    ap = argparse.ArgumentParser(description="DET-LINT-01 stage 1 (no-new rule).")
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="fail on new findings (default)")
    mode.add_argument("--write-baseline", action="store_true", help="regenerate the baseline, keeping audit fields")
    mode.add_argument("--report", action="store_true", help="markdown counts per rule")
    ap.add_argument("--root", default=None)
    ap.add_argument("--baseline", default=None)
    ap.add_argument("--today", default=None, help="YYYY-MM-DD, for expiry tests")
    args = ap.parse_args(argv)

    root = os.path.abspath(args.root or os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
    baseline_path = os.path.join(root, args.baseline or BASELINE_RELPATH)
    today = parse_date(args.today) if args.today else datetime.date.today()
    if today is None:
        out.write("bad --today value\n")
        return 2

    findings, errors = scan_tree(root)
    if args.write_baseline:
        old = load_baseline(baseline_path)
        count, dropped = write_baseline(baseline_path, findings, old)
        out.write("baseline entries: %d (dropped %d stale)\n" % (count, len(dropped)))
        return 0
    entries = load_baseline(baseline_path)
    if args.report:
        run_report(findings, entries, today, out)
        return 0
    return run_check(findings, errors, entries, today, out)


if __name__ == "__main__":
    sys.exit(main())
