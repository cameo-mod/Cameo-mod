"""Offline tests for the learn_all game validity judge (spec _02). Synthetic files live in temp dirs.
The evidence reads are read-only and skip when the fleet evidence is absent. Nothing here launches a game."""
import json
import os
import pathlib
import sys
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools/ai"))
import learn_all_game_validity as judge  # noqa: E402

FLEET = pathlib.Path(os.environ.get("CAMEO_FLEET_EVIDENCE") or pathlib.Path.home() / "Documents/GitHub/Cameo-mod-fleet/evidence")
STACK03 = FLEET / "playtest_20261212_stack03_5c543d521/Logs/cameo-ai-matches.jsonl"
SIX_V_SIX = FLEET / "playtest_20261212_6v6_ID_5c543d521/Logs/cameo-ai-matches.jsonl"
AC747195 = "ac747195-12c8-4288-9591-4b66e9dd17c4"
B6191E42 = "b6191e42-10f8-43bb-8a26-387f38008f1d"
F22E1819 = "f22e1819-4150-402a-b094-c7f9fbbe48ff"

UID = "11111111-2222-3333-4444-555555555555"
T1 = "2026-12-12T10:00:00.1234567Z"
T2 = "2026-12-12T11:00:00.0000000Z"


def player_record(uid, seat, outcome, when=T1, bot=True, opponents=(), allies=(), rid=None,
                  schema=3, mod_version="{DEV_VERSION}"):
    player = {"seat": seat, "faction": "td_nod", "outcome": outcome}
    if bot:
        player["bot_type"] = "hard"
    return {
        "record_id": rid or "%s|%s" % (uid, seat),
        "game_uid": uid,
        "schema": schema,
        "mod_version": mod_version,
        "recorded_utc": when,
        "duration_ticks": 1000,
        "map_uid": "map",
        "player": player,
        "opponents": list(opponents),
        "allies": list(allies),
    }


def mention(seat, outcome, bot=True):
    entry = {"seat": seat, "faction": "ts_gdi", "home": "", "outcome": outcome}
    if bot:
        entry["bot_type"] = "hard"
    return entry


def duel(uid, when=T1, first="won", second="lost"):
    return [
        player_record(uid, "seat_1", first, when, opponents=[mention("seat_2", second)]),
        player_record(uid, "seat_2", second, when, opponents=[mention("seat_1", first)]),
    ]


class SyntheticJudgeTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = pathlib.Path(tmp.name)

    def matches(self, records, final_newline=True):
        text = "".join(json.dumps(record) + "\n" for record in records)
        if not final_newline:
            text = text[:-1]
        return self.raw(text)

    def raw(self, text):
        path = self.dir / judge.MATCHES_NAME
        with open(path, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        return path

    def only_key(self, path, uid):
        keys = [key for key in judge.list_games(path) if key.game_uid == uid]
        self.assertEqual(len(keys), 1)
        return keys[0]

    def test_natural_two_seat_game_is_valid(self):
        path = self.matches(duel(UID))
        verdict, reason = judge.judge_game(path, self.only_key(path, UID))
        self.assertEqual(verdict, judge.VALID, reason)

    def test_undecided_seat_is_censored(self):
        path = self.matches(duel(UID, second="undecided"))
        verdict, reason = judge.judge_game(path, self.only_key(path, UID))
        self.assertEqual(verdict, judge.CENSORED, reason)

    def test_decided_game_with_no_winner_is_invalid(self):
        path = self.matches(duel(UID, first="lost", second="lost"))
        verdict, reason = judge.judge_game(path, self.only_key(path, UID))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("none won", reason)

    def test_missing_file_is_invalid(self):
        verdict, reason = judge.judge_game(self.dir / "missing.jsonl", (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("unreadable", reason)

    def test_empty_file_is_invalid(self):
        path = self.raw("")
        verdict, _ = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)

    def test_truncated_last_line_is_invalid(self):
        path = self.matches(duel(UID), final_newline=False)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("truncated", reason)

    def test_malformed_line_is_invalid(self):
        good = json.dumps(duel(UID)[0]) + "\n"
        path = self.raw(good + "not json\n")
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("not JSON", reason)

    def test_missing_dev_marker_is_invalid(self):
        records = duel(UID)
        records[0]["mod_version"] = ""
        path = self.matches(records)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("DEV marker", reason)

    def test_schema_two_is_invalid(self):
        records = [player_record(UID, "seat_1", "won", schema=2)]
        path = self.matches(records)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("schema", reason)

    def test_bot_seat_without_player_record_is_invalid(self):
        records = [player_record(UID, "seat_1", "won", opponents=[mention("seat_2", "lost")])]
        path = self.matches(records)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("seat_2 has no player record", reason)

    def test_outcome_conflict_between_records_is_invalid(self):
        records = [
            player_record(UID, "seat_1", "won", opponents=[mention("seat_2", "won")]),
            player_record(UID, "seat_2", "lost", opponents=[mention("seat_1", "won")]),
        ]
        path = self.matches(records)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("outcome conflict", reason)

    def test_unknown_outcome_is_invalid(self):
        path = self.matches([player_record(UID, "seat_1", "draw")])
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("not won, lost or undecided", reason)

    def test_two_player_records_for_one_seat_are_invalid(self):
        records = [
            player_record(UID, "seat_1", "won", rid="a"),
            player_record(UID, "seat_1", "lost", rid="b"),
        ]
        path = self.matches(records)
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("two player records", reason)

    def test_repeated_record_id_splits_one_uid_into_two_games(self):
        path = self.matches(duel(UID, T1) + duel(UID, T2))
        keys = [key for key in judge.list_games(path) if key.game_uid == UID]
        self.assertEqual([key.session_start for key in keys], [T1, T2])
        for key in keys:
            verdict, reason = judge.judge_game(path, key)
            self.assertEqual(verdict, judge.VALID, reason)

    def test_clock_reset_with_disjoint_spans_splits_cleanly(self):
        path = self.matches(duel(UID, T2) + duel(UID, T1))
        keys = [key for key in judge.list_games(path) if key.game_uid == UID]
        self.assertEqual([key.session_start for key in keys], [T1, T2])
        self.assertNotIn(UID, judge.list_problems(path))

    def test_overlapping_games_of_one_uid_are_inseparable(self):
        records = [
            player_record(UID, "seat_1", "won", rid="x"),
            player_record(UID, "seat_2", "lost", rid="x"),
        ]
        path = self.matches(records)
        self.assertIn(UID, judge.list_problems(path))
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("overlap", reason)

    def test_key_that_is_not_in_the_file_is_invalid(self):
        path = self.matches(duel(UID, T1))
        verdict, reason = judge.judge_game(path, (UID, T2))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("starts at", reason)

    def test_duplicate_record_in_one_game_is_invalid(self):
        record = player_record(UID, "seat_1", "won")
        verdict, reason = judge._judge_records([record, record])
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("duplicate record", reason)

    def mixed(self, items, final_newline=True):
        """Lines in file order: a dict is a record; a str is written as it is (a damaged line)."""
        text = "".join((item if isinstance(item, str) else json.dumps(item)) + "\n" for item in items)
        if not final_newline:
            text = text[:-1]
        return self.raw(text)

    def test_damaged_middle_line_poisons_only_the_games_next_to_it(self):
        hours = ["2026-12-12T%02d:00:00.0000000Z" % hour for hour in (8, 9, 10, 11)]
        path = self.mixed(duel("U1", hours[0]) + duel("U2", hours[1]) + ["not json"]
                          + duel("U3", hours[2]) + duel("U4", hours[3]))
        verdicts = [judge.judge_game(path, (uid, hours[i]))[0] for i, uid in enumerate(["U1", "U2", "U3", "U4"])]
        self.assertEqual(verdicts, [judge.VALID, judge.INVALID, judge.INVALID, judge.VALID])
        verdict, reason = judge.judge_game(path, ("U2", hours[1]))
        self.assertIn("line 5", reason)
        self.assertIn("not JSON", reason)
        self.assertIn("line 5", judge.list_problems(path))

    def test_torn_last_line_poisons_only_the_last_game(self):
        hours = ["2026-12-12T08:00:00.0000000Z", "2026-12-12T09:00:00.0000000Z"]
        path = self.mixed(duel("U1", hours[0]) + duel("U2", hours[1]), final_newline=False)
        self.assertEqual(judge.judge_game(path, ("U1", hours[0]))[0], judge.VALID)
        verdict, reason = judge.judge_game(path, ("U2", hours[1]))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("truncated", reason)
        self.assertIn("line 4", judge.list_problems(path))

    def test_only_damaged_lines_is_a_file_fault(self):
        path = self.raw("not json\n")
        verdict, reason = judge.judge_game(path, (UID, T1))
        self.assertEqual(verdict, judge.INVALID)
        self.assertIn("no record", reason)

    def test_loaded_save_is_closed_at_the_source_and_named_in_the_docstring(self):
        self.assertIn("BENCH M12", judge.__doc__)
        self.assertIn("AiMatchLogWriterDev.cs:82", judge.__doc__)


@unittest.skipUnless(STACK03.is_file(), "stack03 evidence absent")
class StackEvidenceTests(unittest.TestCase):
    def test_ac747195_is_six_natural_games(self):
        keys = [key for key in judge.list_games(STACK03) if key.game_uid == AC747195]
        self.assertEqual(len(keys), 6)
        for key in keys:
            verdict, reason = judge.judge_game(STACK03, key)
            self.assertEqual(verdict, judge.VALID, reason)

    def test_b6191e42_is_one_natural_game(self):
        keys = [key for key in judge.list_games(STACK03) if key.game_uid == B6191E42]
        self.assertEqual(len(keys), 1)
        verdict, reason = judge.judge_game(STACK03, keys[0])
        self.assertEqual(verdict, judge.VALID, reason)


@unittest.skipUnless(SIX_V_SIX.is_file(), "6v6 evidence absent")
class SixVSixEvidenceTests(unittest.TestCase):
    def test_f22e1819_is_one_natural_twelve_seat_game(self):
        keys = [key for key in judge.list_games(SIX_V_SIX) if key.game_uid == F22E1819]
        self.assertEqual(len(keys), 1)
        verdict, reason = judge.judge_game(SIX_V_SIX, keys[0])
        self.assertEqual(verdict, judge.VALID, reason)


if __name__ == "__main__":
    unittest.main()
