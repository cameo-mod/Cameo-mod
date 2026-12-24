"""LEARN_COUNCIL step 1, the Parse rule (fleet pending/LEARN_COUNCIL_01_DESIGN_02.md section 8; Orchestrator: "Versions are additive only. A newer version is read
for the known keys, unknown keys are kept as-is (not dropped on re-save), and the result is never an empty table.").

PR-1 every key of a v1 file resolves byte-identically under the step-1 reader.
PR-2 a file with Version: 3 plus unknown keys loads a table byte-identical to the same file at Version 1 without them.
PR-3 parse then write keeps the unknown keys byte-identical, and the version stays 3.
PR-4 strict parse at the same version still refuses an unknown key (the fitter refuses with exit 6 and leaves the bytes untouched).
PR-5 promote_learn_all.py refuses a candidate that drops an opaque key.
The C# half (LearnAllSnapshot.Parse / TryParse, LearnAllLoader, LearnAllSnapshotWriter) is OpenRA.Mods.Cameo.Test/LearnAllParseRuleTest.cs, on the same texts."""
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
sys.path.insert(0, HERE)
import fit_learn_all as f  # noqa: E402
import promote_learn_all as p  # noqa: E402
from fitter_receipt import promotion_args, receipt_for  # noqa: E402

KNOB = "wave_role.frontline"

# A strict-valid v1 snapshot in the writer's own order (Version, LastSeq, Games, Applied, then the knobs sorted).
V1 = ("BotLearnAll:\n\tVersion: 1\n\tLastSeq: 7\n\tGames:\n\t\tg1: 7\n\tApplied:\n\t\tg1|any|" + KNOB + ":\n\t\tg1|rush|" + KNOB + ":\n"
      "\tKnob@any__" + KNOB + ":\n\t\tGlobal: 1200\n\t\tOwn@gdi: 900\n\t\tEnemy@allies: 700\n\t\tEnemy@nod: 1500\n\t\tStyle@boom: 1100\n"
      "\tKnob@rush__" + KNOB + ":\n\t\tGlobal: 1300\n")

# The unknown entries of a (hypothetical) version 3: two knob children of the "any" knob and four top-level entries, one of them nested two levels deep.
# Each block is already in ordinal key order, so the canonical v3 text below is exactly what the writer emits.
KNOB_EXTRA = "\t\tMapW@f01: 950\n\t\tMapW@f02: 1040\n"
TOP_EXTRA = ("\tChampion: A4\n"
             "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n"
             "\tFeatureContract: 0123456789abcdef\n"
             "\tResponse@rush__" + KNOB + ":\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n")
STYLE_LINE = "\t\tStyle@boom: 1100\n"
V3 = V1.replace("\tVersion: 1\n", "\tVersion: 3\n").replace(STYLE_LINE, STYLE_LINE + KNOB_EXTRA) + TOP_EXTRA

# The same v3 content with the unknown entries interleaved with the known ones (not the writer's order).
V3_MIXED = (V1.replace("BotLearnAll:\n\tVersion: 1\n", "BotLearnAll:\n\tFeatureContract: 0123456789abcdef\n\tVersion: 3\n\tChampion: A4\n")
            .replace("\t\tGlobal: 1200\n", "\t\tMapW@f02: 1040\n\t\tGlobal: 1200\n")
            .replace(STYLE_LINE, STYLE_LINE + "\t\tMapW@f01: 950\n")
            .replace("\tKnob@rush__", "\tResponse@rush__" + KNOB + ":\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n\tKnob@rush__")
            + "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n")

OPAQUE_BLOCKS = [KNOB_EXTRA, "\tChampion: A4\n", "\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n",
                 "\tFeatureContract: 0123456789abcdef\n", "\tResponse@rush__" + KNOB + ":\n\t\tKappa: 500\n\t\tState:\n\t\t\tW0: -12\n"]

CONTEXTS = [("any", "gdi", ["nod"], "nod", "boom"), ("any", "gdi", ["nod", "allies"], "nod", None), ("rush", "allies", ["nod"], "", None),
            ("turtle", None, [], None, "boom"), (None, "gdi", ["allies", "nod", "nod"], "allies", "unseen")]


def known_text(table):
    """The known v1 part of a table as text: the writer's output with every opaque entry and every v2 key (step 5a: Champion, FeatureContract, MapW@) removed
    and the version set back to BASE_VERSION (a copy; the table is untouched)."""
    copy = f.parse_text(f.write_text(table))
    copy.extra = {}
    copy.champion = None
    copy.feature_contract = None
    for knobs in copy.personalities.values():
        for axes in knobs.values():
            axes.extra = {}
            axes.mapw = {}
    copy.version = f.BASE_VERSION
    return f.write_text(copy)


def resolved(table):
    return [table.resolve(personality, KNOB, own, enemies, main, style) for (personality, own, enemies, main, style) in CONTEXTS]


class ReaderParseRule(unittest.TestCase):
    def test_pr1_every_key_of_a_v1_file_resolves_byte_identically(self):
        for parse in (f.parse_text, f.parse_text_strict):
            t = parse(V1)
            self.assertEqual(f.write_text(t), V1, parse.__name__ + ": every v1 key reads back byte-identically")
            self.assertEqual(t.version, 1)
            self.assertEqual(t.extra_count(), 0, "a v1 file has no opaque entry")
            self.assertEqual(t.last_seq, 7)
            self.assertEqual(t.games, {"g1": 7})
            self.assertEqual(t.applied, {"g1|any|" + KNOB, "g1|rush|" + KNOB})
            axes = t.personalities["any"][KNOB]
            self.assertEqual((axes.global_, axes.own, axes.enemy, axes.style), (1200, {"gdi": 900}, {"nod": 1500, "allies": 700}, {"boom": 1100}))
            self.assertEqual(t.personalities["rush"][KNOB].global_, 1300)
            self.assertEqual(t.resolve("any", KNOB, "gdi", ["nod"], "nod", "boom"), f.resolve(1200, 900, 1500, 1100))
            self.assertEqual(t.resolve("rush", KNOB, "gdi", ["nod"], "nod", None), f.resolve(1300, 1300, 1300, 0))
        golden = json.load(open(os.path.join(HERE, "learn_all_golden.json"), encoding="utf-8"))
        for g in golden["games"]:
            t = f.parse_text(g["expect_text"])
            self.assertEqual(f.write_text(t), g["expect_text"], g["name"])
            self.assertEqual(t.extra_count(), 0, g["name"])

    def test_pr2_a_newer_version_with_unknown_keys_loads_the_v1_table(self):
        for parse in (f.parse_text, f.parse_text_strict):
            one = parse(V1)
            for text in (V3, V3_MIXED):
                three = parse(text)
                self.assertEqual(three.version, 3, parse.__name__)
                self.assertEqual(known_text(three), f.write_text(one), parse.__name__ + ": the known table is byte-identical to the v1 file without the unknown keys")
                self.assertEqual(resolved(three), resolved(one), parse.__name__ + ": every decision value is the v1 one")
                # Step 5a: Champion, FeatureContract and MapW@ are v2 keys, known from Version 2 on; only the two others stay opaque in this v3 file.
                self.assertEqual(three.extra_count(), 2, parse.__name__ + ": 2 opaque top-level entries are counted")
                self.assertEqual(sorted(three.extra), ["Council@wave_role", "Response@rush__" + KNOB])
                self.assertEqual(three.personalities["any"][KNOB].extra, {})
                self.assertEqual(three.personalities["any"][KNOB].mapw, {"f01": 950, "f02": 1040})
                self.assertEqual((three.champion, three.feature_contract), ("A4", "0123456789abcdef"))
                self.assertEqual(three.personalities["rush"][KNOB].extra, {})
                self.assertNotEqual(three.personalities, {}, "a newer version is never an empty table")

    def test_unreadable_versions_and_roots_are_the_empty_table(self):
        for text in ("Other:\n\tVersion: 3\n\tKnob@any__k:\n\t\tGlobal: 1500\n", V3.replace("\tVersion: 3\n", ""), V3.replace("Version: 3", "Version: 0"),
                     V3.replace("Version: 3", "Version: -3"), V3.replace("Version: 3", "Version: three")):
            t = f.parse_text(text)
            self.assertEqual((t.personalities, t.extra, t.applied), ({}, {}, set()), text)
            with self.assertRaises(f.SnapshotError, msg=text):
                f.parse_text_strict(text)

    def test_the_same_version_still_ignores_unknown_keys_leniently(self):
        # 1..VERSION is read as always: the lenient reader drops an unknown key (nothing opaque), the strict one refuses it (PR-4).
        t = f.parse_text(V1.replace(STYLE_LINE, STYLE_LINE + KNOB_EXTRA) + TOP_EXTRA)
        self.assertEqual(t.extra_count(), 0)
        self.assertEqual(f.write_text(t), V1)

    def test_the_first_version_line_decides_as_in_the_csharp_reader(self):
        # Fable N1 (R_LEARN_COUNCIL_PARSE_539869D4_FABLE_01): a repeated Version is read from its FIRST line, valid or not.
        later_bad = V1.replace("\tVersion: 1\n", "\tVersion: 1\n\tVersion: three\n")
        self.assertEqual(f.write_text(f.parse_text(later_bad)), V1)
        first_bad = V1.replace("\tVersion: 1\n", "\tVersion: three\n\tVersion: 1\n")
        t = f.parse_text(first_bad)
        self.assertEqual((t.personalities, t.extra, t.applied), ({}, {}, set()))

    def test_a_v1_knob_reads_only_its_depth_two_children(self):
        # Fable N2: a deeper line below a knob field is never a knob field (the C# reader sees only the knob node's own children).
        deep = V1.replace("\t\tOwn@gdi: 900\n", "\t\tOwn@gdi: 900\n\t\t\tGlobal: 5000\n\t\t\tOwn@nod: 4000\n")
        self.assertEqual(f.write_text(f.parse_text(deep)), V1)

    def test_an_opaque_entry_never_moves_to_another_entry(self):
        # A new personality table starts from the "any" axes only, and a renamed knob seeds from the old axes only: opaque children stay with the entry they were read with.
        t = f.parse_text(V3)
        f.apply_game(t, "g2", KNOB, [f.Seat("turtle", "gdi", [("nod", 1)], "nod", None, 1.0)])
        self.assertEqual(t.personalities["turtle"][KNOB].extra, {})
        # Step 5a: MapW@ is a known v2 key now, held in axes.mapw; a new personality table seeds it from "any" (A's seed rule), opaque children never move.
        self.assertEqual(t.personalities["any"][KNOB].mapw, {"f01": 950, "f02": 1040}, "the stepped entry keeps its own weights")
        self.assertEqual(t.personalities["turtle"][KNOB].mapw, {"f01": 950, "f02": 1040})
        t.personalities["any"][KNOB].extra["Opaque@x"] = ["\t\tOpaque@x: 1"]
        f.apply_game(t, "g3", KNOB, [f.Seat("brute", "gdi", [("nod", 1)], "nod", None, 1.0)])
        self.assertEqual(t.personalities["brute"][KNOB].extra, {})
        self.assertEqual(sorted(t.personalities["any"][KNOB].extra), ["Opaque@x"], "the stepped entry keeps its own opaque children")
        f.seed_superseded(t, {"wave_role.renamed": (KNOB,)})
        self.assertEqual(t.personalities["any"]["wave_role.renamed"].extra, {})


class WriterParseRule(unittest.TestCase):
    def test_pr3_parse_then_write_keeps_the_unknown_keys_and_version_three(self):
        for parse in (f.parse_text, f.parse_text_strict):
            self.assertEqual(f.write_text(parse(V3)), V3, parse.__name__ + ": the canonical v3 text round-trips byte-identically")
            out = f.write_text(parse(V3_MIXED))
            self.assertEqual(out, V3, parse.__name__ + ": known entries first, then every opaque entry verbatim in key order")
            self.assertIn("\tVersion: 3\n", out)
            for block in OPAQUE_BLOCKS:
                self.assertIn(block, out, parse.__name__)
            self.assertEqual(f.write_text(parse(out)), out, "stable")

    def test_the_written_version_is_the_larger_of_own_and_file(self):
        # Step 5a: a table without any v2 key is written as the v1 bytes (the shared golden pins the C# writer, which stays at Version 1); a v2 key makes it v2.
        self.assertTrue(f.write_text(f.Table()).startswith("BotLearnAll:\n\tVersion: %d\n" % f.BASE_VERSION), "a new table without v2 content is v1")
        two = f.Table()
        two.feature_contract = "0123456789abcdef"
        self.assertTrue(f.write_text(two).startswith("BotLearnAll:\n\tVersion: %d\n" % f.VERSION), "a v2 key carries the fitter's own version")
        self.assertIn("\tChampion: A4\n", f.write_text(two))
        self.assertTrue(f.write_text(f.parse_text(V1)).startswith("BotLearnAll:\n\tVersion: 1\n"))
        self.assertTrue(f.write_text(f.parse_text(V3)).startswith("BotLearnAll:\n\tVersion: 3\n"))

    def test_the_writer_emits_opaque_entries_without_the_applied_bookkeeping_too(self):
        out = f.write_text(f.parse_text(V3), include_applied=False)
        self.assertNotIn("Applied", out)
        for block in OPAQUE_BLOCKS:
            self.assertIn(block, out)


class FitterParseRule(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        self.snap = os.path.join(self.dir.name, "learn_all.yaml")

    def write(self, path, text):
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)

    def read(self, path):
        with open(path, "rb") as handle:
            return handle.read()

    def fit(self, snapshot, game, seq):
        rec = {"game_id": game, "seq": seq, "seat": "s1", "personality": "rush", "own_faction": "gdi", "main_target": "nod", "main_target_style": "boom",
               "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": KNOB, "signal": 1.0}]}
        exp = os.path.join(self.dir.name, "exp_%s.jsonl" % game)
        self.write(exp, json.dumps(rec) + "\n")
        return f.main(["--exposures", exp, "--snapshot", snapshot, "--receipt", receipt_for([exp])],
                      test_unregistered_knobs=(KNOB,))

    def test_pr3_a_fitter_step_on_a_v3_snapshot_keeps_every_opaque_entry_and_the_version(self):
        self.write(self.snap, V3)
        self.assertEqual(self.fit(self.snap, "g2", 8), 0)
        out = self.read(self.snap).decode("utf-8")
        self.assertTrue(out.startswith("BotLearnAll:\n\tVersion: 3\n"), "the version stays 3")
        self.assertTrue(out.endswith(TOP_EXTRA), "the top-level opaque entries follow every known entry, verbatim and in key order")
        start = out.index("\tKnob@any__" + KNOB + ":\n")
        self.assertIn(KNOB_EXTRA, out[start:out.index("\tKnob@rush__")], "the knob's opaque children stay with their knob, after its known children")
        t = f.parse_text_strict(out)
        self.assertEqual((t.last_seq, t.games), (8, {"g1": 7, "g2": 8}), "the step itself happened")
        self.assertNotEqual(t.personalities["rush"][KNOB].global_, 1300)
        self.assertEqual(t.extra_count(), 2, "step 5a: Champion, FeatureContract and MapW@ are known v2 keys; Council@ and Response@ stay opaque")
        self.assertEqual(t.personalities["any"][KNOB].mapw, {"f01": 950, "f02": 1040})

    def test_pr4_strict_parse_at_the_same_version_refuses_an_unknown_key(self):
        for name, text in (("top-level", V1 + "\tChampion: A4\n"), ("nested top-level", V1 + "\tCouncil@wave_role:\n\t\tA: 600\n"),
                           ("knob child", V1.replace(STYLE_LINE, STYLE_LINE + "\t\tMapW@f01: 950\n"))):
            with self.assertRaises(f.SnapshotError, msg=name):
                f.parse_text_strict(text)
            self.write(self.snap, text)
            before = self.read(self.snap)
            self.assertEqual(self.fit(self.snap, "g2", 8), 6, name + ": damage detection at the same version")
            self.assertEqual(self.read(self.snap), before, name + ": the refusal leaves the bytes untouched")

    def test_strict_parse_of_a_newer_version_still_validates_the_known_entries(self):
        bad = {
            "value outside the store": V3.replace("Global: 1200", "Global: 0"),
            "unknown-shaped known key": V3 + "\tGames: 5\n",
            "line below a known knob child": V3.replace(STYLE_LINE, STYLE_LINE.rstrip("\n") + "\n\t\t\tX: 1\n"),
            "line below a known top-level entry": V3.replace("\tLastSeq: 7\n", "\tLastSeq: 7\n\t\t\tX: 1\n"),
            "duplicate opaque top-level key": V3 + "\tChampion: A5\n",
            "duplicate opaque knob child": V3.replace(KNOB_EXTRA, KNOB_EXTRA + "\t\tMapW@f01: 951\n"),
            "opaque key without a colon": V3 + "\tNoColon\n",
            "two versions": V3.replace("\tVersion: 3\n", "\tVersion: 3\n\tVersion: 4\n"),
            "lastseq is not the largest game sequence": V3.replace("LastSeq: 7", "LastSeq: 6"),
        }
        for name, text in bad.items():
            with self.assertRaises(f.SnapshotError, msg=name):
                f.parse_text_strict(text)


class PromoterParseRule(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)
        self.work = os.path.join(self.dir.name, "work")
        os.makedirs(self.work)
        self.accepted = os.path.join(self.dir.name, "accepted.yaml")
        self.write(self.accepted, V3)

    def write(self, path, text):
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)

    def read(self, path):
        with open(path, "rb") as handle:
            return handle.read()

    def promote(self, name, text):
        cand = os.path.join(self.work, name)
        self.write(cand, text)
        return p.main(promotion_args(cand, self.accepted))

    def test_pr5_a_candidate_that_drops_an_opaque_key_is_refused(self):
        before = self.read(self.accepted)
        drops = {
            "top-level entry": V3.replace("\tChampion: A4\n", ""),
            "nested top-level entry": V3.replace("\tCouncil@wave_role:\n\t\tA: 600\n\t\tB: 200\n\t\tC: 200\n\t\tAuthority: 0\n", ""),
            "knob child": V3.replace("\t\tMapW@f02: 1040\n", ""),
            "every opaque key and the version (a v1 candidate)": V1,
        }
        for name, text in drops.items():
            f.parse_text_strict(text)  # each candidate is itself a valid snapshot: only the history gate can refuse it
            self.assertEqual(self.promote("drop.yaml", text), 3, name)
            self.assertEqual(self.read(self.accepted), before, name + ": the accepted file is untouched")
        self.assertIsNotNone(p.history_loss(f.parse_text_strict(V3), f.parse_text_strict(drops["knob child"])))

    def test_a_changed_opaque_value_is_not_a_loss_and_a_kept_one_promotes(self):
        self.assertIsNone(p.history_loss(f.parse_text_strict(V3), f.parse_text_strict(V3.replace("Champion: A4", "Champion: A5"))), "present = kept; the bytes may change")
        cand = os.path.join(self.work, "learn_all.yaml")
        self.write(cand, V3)
        rec = {"game_id": "g2", "seq": 8, "seat": "s1", "personality": "rush", "own_faction": "gdi", "main_target": "nod", "main_target_style": None,
               "enemies": [{"faction": "nod", "weight": 1}], "knobs": [{"knob": KNOB, "signal": 1.0}]}
        exp = os.path.join(self.work, "exp_g2.jsonl")
        self.write(exp, json.dumps(rec) + "\n")
        self.assertEqual(f.main(["--exposures", exp, "--snapshot", cand, "--receipt", receipt_for([exp])],
                                test_unregistered_knobs=(KNOB,)), 0)
        self.assertEqual(p.main(promotion_args(cand, self.accepted)), 0, "the fitted v3 candidate keeps every opaque key")
        self.assertEqual(self.read(self.accepted), self.read(cand))
        self.assertEqual(self.read(os.path.join(self.work, "learn_all.accepted.before.7.yaml")), V3.encode("utf-8"))


if __name__ == "__main__":
    unittest.main()
