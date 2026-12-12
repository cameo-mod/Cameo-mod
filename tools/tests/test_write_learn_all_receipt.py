"""Offline tests for the learn_all receipt writer (schema _02). Synthetic temp dirs only: no fitter run, no game launched."""
import json
import os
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
END = "2026-12-12T10:00:00.1234567Z"
END_SECONDS = int((datetime(2026, 12, 12, 10, 0, 0, tzinfo=timezone.utc)
                   - datetime(1970, 1, 1, tzinfo=timezone.utc)).total_seconds())


def record(uid, seat, outcome, opponents=(), mod_version="{DEV_VERSION}"):
    player = {"seat": seat, "faction": "td_nod", "outcome": outcome, "bot_type": "hard"}
    return {
        "record_id": "%s|%s" % (uid, seat),
        "game_uid": uid,
        "schema": 3,
        "mod_version": mod_version,
        "recorded_utc": END,
        "duration_ticks": 1000,
        "map_uid": "map",
        "player": player,
        "opponents": list(opponents),
        "allies": [],
    }


def duel(uid, second="lost", mod_version="{DEV_VERSION}"):
    first_entry = {"seat": "seat_1", "faction": "td_nod", "home": "", "outcome": "won", "bot_type": "hard"}
    second_entry = {"seat": "seat_2", "faction": "ts_gdi", "home": "", "outcome": second, "bot_type": "hard"}
    return [
        record(uid, "seat_1", "won", opponents=[second_entry], mod_version=mod_version),
        record(uid, "seat_2", second, opponents=[first_entry], mod_version=mod_version),
    ]


class ReceiptWriterTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.logs = pathlib.Path(tmp.name)

    def write_matches(self, records):
        with open(self.logs / judge.MATCHES_NAME, "w", encoding="utf-8", newline="\n") as handle:
            handle.write("".join(json.dumps(r) + "\n" for r in records))

    def write_exposure(self, seqs, uid=UID):
        lines = "".join(json.dumps({"seq": seq, "game_id": uid}) + "\n" for seq in seqs)
        with open(self.logs / ("learn_all_exposure_%s.jsonl" % uid), "w", encoding="utf-8", newline="\n") as handle:
            handle.write(lines)

    def receipt(self):
        with open(self.logs / writer.RECEIPT, "r", encoding="utf-8") as handle:
            return json.loads(handle.read())

    def key(self, uid=UID):
        return (uid, END)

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


if __name__ == "__main__":
    unittest.main()
