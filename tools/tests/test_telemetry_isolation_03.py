"""TELEMETRY-ISOLATION-PIN-01 successor 03: DEV ground truth must never become bot input (the fog rule).

Successor to test_telemetry_isolation_02.py (pinned at 6ad19609; not edited). Change: raw string literals are
matched by DELIMITER COUNT. C# raw strings open with N >= 3 quotes (after k >= 0 dollar signs) and close with
exactly the same N quotes; content may hold shorter quote runs, so a 4-quote literal can hold a 3-quote run.

Offline source scan. It reads .cs files only; no build, no game, no writes.
Bot decision code = every .cs under OpenRA.Mods.Cameo/Traits/BotModules/** (recursive).
Forbidden in that code:
  1. a per-seat field of SeatTelemetry (AiPlayerTelemetry.cs), read by member access `.Field`;
  2. a telemetry type name (SeatTelemetry, SeatSample, AiPlayerTelemetry*);
  3. anything of OpenRA.Mods.Cameo.Dev: its namespace, or a type declared in that folder.
Matching runs on CODE ONLY: comments and string literals are stripped first, so a doc comment that names
a Dev type is not a hit. Interpolation holes inside interpolated strings (plain or raw) stay as code.
A real code reference is always a hit; the allowlist below is for the rare justified exception, and each
entry carries its reason.
"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
TELEMETRY_SRC = ROOT / "OpenRA.Mods.Cameo" / "Traits" / "AiPlayerTelemetry.cs"
BOT_DIR = ROOT / "OpenRA.Mods.Cameo" / "Traits" / "BotModules"
DEV_DIR = ROOT / "OpenRA.Mods.Cameo.Dev"
SEAT_CLASS = "SeatTelemetry"
TELEMETRY_TYPES = ("SeatTelemetry", "SeatSample", "AiPlayerTelemetry", "AiPlayerTelemetryInfo", "AiPlayerTelemetryDev")
DEV_NAMESPACE = "OpenRA.Mods.Cameo.Dev"

# Seat fields whose names are specific to the telemetry seat: a `.Name` in bot code is a violation on its own.
# GENERIC names (.Player, .Team, .Units, ...) are ordinary members of other types, so `.Name` counts only in a file
# that also names a telemetry type. Miss-risk is covered by rule 2 in any file that holds a seat.
GENERIC_SEAT_FIELDS = {"Player", "Seat", "Home", "Team", "Units", "Resources", "BaseBuilder", "Sample"}

# (relative path, token) -> reason. Empty: no justified code exception exists at this commit.
ALLOWLIST: dict[tuple[str, str], str] = {}

# A raw string opens with optional dollar signs and a run of 3 or more quotes.
RAW_OPEN = re.compile(r'(\$*)("{3,})')


def seat_fields(text: str) -> list[str]:
    """Field names of SeatTelemetry, parsed from its declaration lines (methods skipped, tuple types kept)."""
    start = text.index("internal sealed class " + SEAT_CLASS)
    end = text.index("\n\t}\n", start)
    names: list[str] = []
    method = re.compile(r"^(?:public|internal)\s(?:static\s)?[^=;]*?\b\w+\s*\(")
    for line in text[start:end].splitlines():
        t = line.strip()
        if not (t.startswith("public ") or t.startswith("internal ")) or method.match(t) or " class " in t:
            continue
        decl = t.split("=")[0].rstrip(";").strip()
        for mod in ("public ", "internal ", "readonly ", "static "):
            while decl.startswith(mod):
                decl = decl[len(mod):]
        depth, piece = 0, ""
        pieces = []
        for ch in decl:
            if ch in "<(":
                depth += 1
            elif ch in ">)":
                depth -= 1
            if ch == "," and depth == 0:
                pieces.append(piece)
                piece = ""
            else:
                piece += ch
        pieces.append(piece)
        for p in pieces:
            m = re.search(r"(\w+)\s*$", p.strip())
            if m:
                names.append(m.group(1))
    return names


def dev_type_names(dev_dir: pathlib.Path) -> set[str]:
    names: set[str] = set()
    decl = re.compile(r"^\s*(?:public |internal |private |protected )?(?:static |sealed |abstract |partial )*"
                      r"(?:class|struct|enum|interface|record)\s+(\w+)", re.M)
    for p in dev_dir.rglob("*.cs"):
        names.update(decl.findall(p.read_text(encoding="utf-8", errors="replace")))
    return names


def holes(body: str) -> str:
    """Interpolation holes of an interpolated literal, as code text."""
    return " " + " ".join(re.findall(r"\{+([^{}]*)\}+", body)) + " "


def strip_raw(text: str) -> str:
    """Replace every raw string literal, matched by its own quote count.

    The closing delimiter is the first run of EXACTLY the opening count of quotes (not part of a longer run).
    Shorter quote runs inside the body are content. An unterminated literal is left as it is.
    Interpolated raw literals (dollar-prefixed) keep their holes as code; plain raw literals become an empty string.
    """
    out: list[str] = []
    pos = 0
    while True:
        m = RAW_OPEN.search(text, pos)
        if not m:
            out.append(text[pos:])
            break
        n = len(m.group(2))
        close = re.compile(r'(?<!")"{%d}(?!")' % n)
        c = close.search(text, m.end())
        if not c:
            out.append(text[pos:])
            break
        out.append(text[pos:m.start()])
        body = text[m.end():c.start()]
        out.append(holes(body) if m.group(1) else '""')
        pos = c.end()
    return "".join(out)


def code_only(text: str) -> str:
    """Code with comments and string literals removed. Interpolated strings keep their {hole} expressions as code
    (a forbidden member inside $"{seat.Dists}" is still a reference), then all other strings and comments go."""
    def keep_holes(m: re.Match) -> str:
        return holes(m.group(0))
    # Raw literals first, by delimiter count, so a raw literal's quotes are never read as ordinary strings.
    text = strip_raw(text)
    text = re.sub(r'(?:\$@|@\$|\$)"(?:\\.|[^"\\\n])*"', keep_holes, text)
    text = re.sub(r'@?"(?:\\.|[^"\\\n])*"', '""', text)
    text = re.sub(r"/\*.*?\*/", " ", text, flags=re.S)
    return re.sub(r"//[^\n]*", " ", text)


def find_violations(files: dict[str, str], fields: list[str], dev_types: set[str]) -> list[tuple[str, str]]:
    """Returns (relative path, token) for every code hit, before the allowlist."""
    hits: list[tuple[str, str]] = []
    for rel, raw in sorted(files.items()):
        code = code_only(raw)
        has_type = [t for t in TELEMETRY_TYPES if re.search(r"\b" + t + r"\b", code)]
        for t in has_type:
            hits.append((rel, t))
        for f in fields:
            if f in GENERIC_SEAT_FIELDS:
                if has_type and re.search(r"\." + f + r"\b", code):
                    hits.append((rel, "." + f))
            elif re.search(r"\." + f + r"\b", code):
                hits.append((rel, "." + f))
        if DEV_NAMESPACE in code:
            hits.append((rel, DEV_NAMESPACE))
        for d in sorted(dev_types):
            if re.search(r"\b" + re.escape(d) + r"\b", code):
                hits.append((rel, d))
    return hits


def bot_sources(bot_dir: pathlib.Path = BOT_DIR) -> dict[str, str]:
    return {p.relative_to(ROOT).as_posix(): p.read_text(encoding="utf-8", errors="replace")
            for p in sorted(bot_dir.rglob("*.cs"))}


class TelemetryIsolationTests(unittest.TestCase):
    def test_seat_field_parser_sees_every_seat_field(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        for expected in ("Player", "EventSeq", "PowerReady", "Dists", "PreviousDists", "SeamStarts", "QueueHeads"):
            self.assertIn(expected, fields)
        self.assertEqual(len(fields), 26)  # SeatTelemetry field count; a change must update this pin

    def test_planted_seat_field_read_is_caught(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        planted = {"X.cs": "class X { int Y() { return seat.Dists.Count; } }"}
        self.assertIn(("X.cs", ".Dists"), find_violations(planted, fields, set()))

    def test_planted_generic_field_needs_a_telemetry_type(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        no_type = {"Y.cs": "class Y { int Z(Actor a) { return a.Units; } }"}
        with_type = {"Y.cs": "class Y { SeatTelemetry s; int Z() { return s.Units; } }"}
        self.assertEqual(find_violations(no_type, fields, set()), [])
        self.assertIn(("Y.cs", ".Units"), find_violations(with_type, fields, set()))

    def test_planted_interpolated_reference_is_caught(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        interp = {"I.cs": 'class I { string S(SeatTelemetry seat) { return $"count {seat.Dists.Count}"; } }',
                  "J.cs": 'class J { string S(SeatTelemetry seat) { return $@"{seat.PowerReady}"; } }',
                  "K.cs": 'class K { string S(int n) { return $"plain {n} text"; } }'}
        hits = find_violations(interp, fields, set())
        self.assertIn(("I.cs", ".Dists"), hits)
        self.assertIn(("J.cs", ".PowerReady"), hits)
        self.assertNotIn("K.cs", [h[0] for h in hits])

    def test_planted_raw_interpolated_reference_is_caught(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        raw = {"R1.cs": 'class R { string S(SeatTelemetry seat) { return $"""\n  count {seat.Dists.Count}\n  """; } }',
               "R2.cs": 'class R { string S(SeatTelemetry seat) { return $$"""\n  x {{seat.PowerReady}}\n  """; } }'}
        hits = find_violations(raw, fields, set())
        self.assertIn(("R1.cs", ".Dists"), hits)
        self.assertIn(("R2.cs", ".PowerReady"), hits)

    def test_planted_four_quote_raw_with_inner_triple_quotes_is_caught(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        # A 4-quote raw literal may hold """ in its body. The hole after it is code and must be seen.
        raw4 = {"F1.cs": 'class F { string S(SeatTelemetry seat) { return $""""\n  note """ then {seat.Dists.Count}\n  """"; } }',
                "F2.cs": 'class F { string S(SeatTelemetry seat) { return $""""\n  a """\n  b """ {seat.PowerReady}\n  """"; } }'}
        hits = find_violations(raw4, fields, set())
        self.assertIn(("F1.cs", ".Dists"), hits)
        self.assertIn(("F2.cs", ".PowerReady"), hits)

    def test_planted_raw_plain_string_is_not_code(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        plain = {"P.cs": 'class P { string S() { return """ seat.Dists is only text """; } }'}
        self.assertEqual(find_violations(plain, fields, set()), [])

    def test_planted_four_quote_plain_raw_with_inner_triple_quotes_is_not_code(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        plain4 = {"P4.cs": 'class P { string S() { return """"\n  seat.Dists """ text, PowerReady\n  """"; } }'}
        self.assertEqual(find_violations(plain4, fields, set()), [])

    def test_planted_dev_reference_is_caught_but_a_comment_is_not(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        dev = {"Dev.cs": "using OpenRA.Mods.Cameo.Dev; class Z { LearnAllTrainer t; }",
               "Doc.cs": "// the update half lives in OpenRA.Mods.Cameo.Dev and LearnAllTrainer\nclass Doc { }"}
        dev_types = {"LearnAllTrainer"}
        hits = find_violations(dev, fields, dev_types)
        self.assertIn(("Dev.cs", "LearnAllTrainer"), hits)
        self.assertIn(("Dev.cs", DEV_NAMESPACE), hits)
        self.assertEqual(find_violations({"Doc.cs": dev["Doc.cs"]}, fields, dev_types), [])

    def test_bot_decision_code_never_reads_dev_ground_truth(self):
        fields = seat_fields(TELEMETRY_SRC.read_text(encoding="utf-8"))
        dev_types = dev_type_names(DEV_DIR)
        self.assertTrue(dev_types)
        hits = find_violations(bot_sources(), fields, dev_types)
        unallowed = [h for h in hits if h not in ALLOWLIST]
        self.assertEqual(unallowed, [], f"telemetry or Dev references in bot code: {unallowed}")


if __name__ == "__main__":
    unittest.main()
