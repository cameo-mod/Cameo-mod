"""Offline tests for the learn_all receipt writer (schema _02, spec change 1; F1 + N1 successor). Synthetic temp dirs only:
no fitter run, no game launched."""
import json
import pathlib
import sys
import tempfile
import unittest
from datetime import datetime, timezone

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import learn_all_game_validity as judge  # noqa: E402
import write_learn_all_receipt as writer  # noqa: E402

UID = "33333333-4444-5555-6666-777777777777"
OTHER = "88888888-9999-aaaa-bbbb-cccccccccccc"
THIRD = "cccccccc-dddd-eeee-ffff-000000000000"
EARLY = "2026-12-12T09:00:00.0000000Z"
END = "2026-12-12T10:00:00.1234567Z"
LATE = "2026-12-12T12:00:00.0000000Z"
END_SECONDS = int((datetime(2026, 12, 12, 10, 0, 0, tzinfo=timezone.utc)
                   - datetime(1970, 1, 1, tzinfo=timezone.utc)).total_seconds())


def record(uid, seat, outcome, when=END, opponents=(), mod_version="{DEV_VERSION}"):
    player = {"seat": seat, "faction": "td_nod", "outcome": outcome, "bot_type": "hard"}
    return {
        "record_id": "%s|%s" % (uid, seat),
        "game_uid": uid,
        "schema": 3,
        "mod_version": mod_version,
        "recorded_utc": when,
        "duration_ticks": 1000,
        "map_uid": "map",
        "player": player,
        "opponents": list(opponents),
        "allies": [],
    }


def duel(uid, when=END, second="lost", mod_version="{DEV_VERSION}"):
    first_entry = {"seat": "seat_1", "faction": "td_nod", "home": "", "outcome": "won", "bot_type": "hard"}
    second_entry = {"seat": "seat_2", "faction": "ts_gdi", "home": "", "outcome": second, "bot_type": "hard"}
    return [
        record(uid, "seat_1", "won", when, opponents=[second_entry], mod_version=mod_version),
        record(uid, "seat_2", second, when, opponents=[first_entry], mod_version=mod_version),
    ]


class ReceiptWriterTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.logs = pathlib.Path(tmp.name)

    def write_matches(self, records):
        with open(self.logs / judge.MATCHES_NAME, "w", encoding="utf-8", newline="\n") as handle:
            handle.write("".join(json.dumps(r) + "\n" for r in records))

    def write_mixed(self, items, final_newline=True):
        """Lines in file order: a dict is a record; a str is written as it is (a damaged line)."""
        text = "".join((item if isinstance(item, str) else json.dumps(item)) + "\n" for item in items)
        if not final_newline:
            text = text[:-1]
        with open(self.logs / judge.MATCHES_NAME, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)

    def write_exposure(self, seqs, uid=UID):
        lines = "".join(json.dumps({"seq": seq, "game_id": uid}) + "\n" for seq in seqs)
        with open(self.logs / ("learn_all_exposure_%s.jsonl" % uid), "w", encoding="utf-8", newline="\n") as handle:
            handle.write(lines)

    def receipt(self):
        with open(self.logs / writer.RECEIPT, "r", encoding="utf-8") as handle:
            return json.loads(handle.read())

    def key(self, uid=UID, when=END):
        return (uid, when)

    def test_valid_game_without_exposure_uses_the_game_end_seconds(self):
        self.write_matches(duel(UID))
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt(), {"receipt": "learn_all_game", "version": 1, "game_id": UID, "seq": END_SECONDS})

    def test_censored_game_gets_a_zero_signal_receipt(self):
        self.write_matches(duel(UID, second="undecided"))
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 0, message)
        self.assertIn("CENSORED", message)
        self.assertEqual(self.receipt()["seq"], END_SECONDS)

    def test_invalid_game_writes_nothing(self):
        self.write_matches(duel(UID, mod_version=""))
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 2, message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_exposure_seq_is_copied_into_the_receipt(self):
        self.write_matches(duel(UID))
        self.write_exposure([1796042487, 1796042487])
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt()["seq"], 1796042487)

    def test_empty_exposure_file_falls_back_to_the_game_end(self):
        self.write_matches(duel(UID))
        self.write_exposure([])
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt()["seq"], END_SECONDS)

    def test_mixed_exposure_seq_is_refused_and_nothing_is_written(self):
        self.write_matches(duel(UID))
        self.write_exposure([1, 2])
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 5, message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_bad_game_id_is_refused(self):
        bad = "bad uid"
        self.write_matches(duel(bad))
        code, message = writer.write_receipt(str(self.logs), self.key(bad))
        self.assertEqual(code, 5, message)
        self.assertIn("game_id", message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_identical_receipt_is_a_no_op(self):
        self.write_matches(duel(UID))
        first_code, _ = writer.write_receipt(str(self.logs), self.key())
        before = (self.logs / writer.RECEIPT).read_bytes()
        second_code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual((first_code, second_code), (0, 0), message)
        self.assertEqual((self.logs / writer.RECEIPT).read_bytes(), before)

    def test_different_receipt_is_refused_and_not_overwritten(self):
        self.write_matches(duel(UID))
        other = '{"receipt": "learn_all_game", "version": 1, "game_id": "%s", "seq": 5}\n' % UID
        (self.logs / writer.RECEIPT).write_text(other, encoding="utf-8")
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 5, message)
        self.assertEqual((self.logs / writer.RECEIPT).read_text(encoding="utf-8"), other)

    # Cumulative folder (spec _02 change 1): other games are ignored, the latest game is the default.

    def test_no_key_picks_the_latest_game_and_names_it(self):
        self.write_matches(duel(UID, when=EARLY) + duel(OTHER, when=END))
        code, message = writer.write_receipt(str(self.logs))
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt()["game_id"], OTHER)
        self.assertIn(OTHER, message)
        self.assertIn("latest game", message)

    def test_other_games_in_the_folder_are_ignored_not_refused(self):
        self.write_matches(duel(UID, when=END) + duel(OTHER, when=EARLY))
        code, message = writer.write_receipt(str(self.logs), self.key(UID, END))
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt()["game_id"], UID)

    def test_key_missing_from_the_folder_is_refused(self):
        self.write_matches(duel(UID, when=END))
        code, message = writer.write_receipt(str(self.logs), self.key(UID, LATE))
        self.assertEqual(code, 5, message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_inseparable_key_is_refused(self):
        first = record(UID, "seat_1", "won")
        self.write_matches([first, dict(first)])
        code, message = writer.write_receipt(str(self.logs), self.key(UID, END))
        self.assertEqual(code, 5, message)
        self.assertIn("overlap", message)

    def test_no_separable_game_and_no_key_is_refused(self):
        first = record(UID, "seat_1", "won")
        self.write_matches([first, dict(first)])
        code, message = writer.write_receipt(str(self.logs))
        self.assertEqual(code, 5, message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_second_game_is_refused_until_the_first_receipt_is_retired(self):
        self.write_matches(duel(UID, when=END) + duel(OTHER, when=LATE))
        first_code, _ = writer.write_receipt(str(self.logs), self.key(UID, END))
        refused_code, _ = writer.write_receipt(str(self.logs), self.key(OTHER, LATE))
        self.assertEqual((first_code, refused_code), (0, 5))
        retire_code, retire_message = writer.retire_receipt(str(self.logs))
        self.assertEqual(retire_code, 0, retire_message)
        second_code, message = writer.write_receipt(str(self.logs), self.key(OTHER, LATE))
        self.assertEqual(second_code, 0, message)
        self.assertEqual(self.receipt()["game_id"], OTHER)
        self.assertTrue((self.logs / ("learn_all_receipt.%s.%d.json" % (UID, END_SECONDS))).exists())

    # Retire (N1): the post-game step renames the receipt only after the fitter exits 0.

    def test_retire_renames_the_receipt_to_game_and_seq(self):
        self.write_matches(duel(UID))
        writer.write_receipt(str(self.logs), self.key())
        before = (self.logs / writer.RECEIPT).read_bytes()
        code, message = writer.retire_receipt(str(self.logs))
        self.assertEqual(code, 0, message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())
        renamed = self.logs / ("learn_all_receipt.%s.%d.json" % (UID, END_SECONDS))
        self.assertEqual(renamed.read_bytes(), before)

    def test_retire_with_no_receipt_is_refused(self):
        code, message = writer.retire_receipt(str(self.logs))
        self.assertEqual(code, 5, message)
        self.assertIn("no learn_all_receipt.json", message)

    def test_retire_refuses_a_target_that_holds_other_bytes(self):
        self.write_matches(duel(UID))
        writer.write_receipt(str(self.logs), self.key())
        target = self.logs / ("learn_all_receipt.%s.%d.json" % (UID, END_SECONDS))
        target.write_text("other\n", encoding="utf-8")
        code, message = writer.retire_receipt(str(self.logs))
        self.assertEqual(code, 5, message)
        self.assertTrue((self.logs / writer.RECEIPT).exists())
        self.assertEqual(target.read_text(encoding="utf-8"), "other\n")

    def test_retire_refuses_a_receipt_with_an_extra_field(self):
        text = '{"receipt": "learn_all_game", "version": 1, "game_id": "%s", "seq": 5, "x": 1}\n' % UID
        (self.logs / writer.RECEIPT).write_text(text, encoding="utf-8")
        code, message = writer.retire_receipt(str(self.logs))
        self.assertEqual(code, 5, message)
        self.assertTrue((self.logs / writer.RECEIPT).exists())

    def test_retire_refuses_a_version_of_true(self):
        # True == 1 in Python: the fitter's _is_int refuses it, so the writer must refuse it too (Workhorse nit).
        text = '{"receipt": "learn_all_game", "version": true, "game_id": "%s", "seq": 5}\n' % UID
        (self.logs / writer.RECEIPT).write_text(text, encoding="utf-8")
        code, message = writer.retire_receipt(str(self.logs))
        self.assertEqual(code, 5, message)
        self.assertTrue((self.logs / writer.RECEIPT).exists())

    # Damaged lines (F1): a damaged line poisons only the games next to it; a file fault refuses (exit 5).

    def test_damaged_line_next_to_the_key_is_invalid_and_writes_nothing(self):
        self.write_mixed(duel(UID, END) + ["not json"])
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 2, message)
        self.assertIn("not JSON", message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_damaged_line_elsewhere_does_not_block_a_game(self):
        self.write_mixed(duel(UID, EARLY) + duel(OTHER, END) + ["not json"] + duel(THIRD, LATE))
        code, message = writer.write_receipt(str(self.logs), self.key(UID, EARLY))
        self.assertEqual(code, 0, message)
        self.assertEqual(self.receipt()["game_id"], UID)

    def test_latest_game_next_to_a_damaged_line_is_invalid_by_default(self):
        self.write_mixed(duel(UID, EARLY) + duel(OTHER, END) + ["not json"] + duel(THIRD, LATE))
        code, message = writer.write_receipt(str(self.logs))
        self.assertEqual(code, 2, message)
        self.assertIn("line 5", message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())

    def test_torn_last_line_makes_only_the_last_game_invalid(self):
        self.write_mixed(duel(UID, END) + duel(OTHER, LATE), final_newline=False)
        code_first, _ = writer.write_receipt(str(self.logs), self.key(UID, END))
        code_last, message = writer.write_receipt(str(self.logs), self.key(OTHER, LATE))
        self.assertEqual((code_first, code_last), (0, 2), message)
        self.assertEqual(self.receipt()["game_id"], UID)

    def test_missing_matches_file_is_refused(self):
        code, message = writer.write_receipt(str(self.logs), self.key())
        self.assertEqual(code, 5, message)
        self.assertIn("unreadable", message)
        self.assertFalse((self.logs / writer.RECEIPT).exists())


if __name__ == "__main__":
    unittest.main()
