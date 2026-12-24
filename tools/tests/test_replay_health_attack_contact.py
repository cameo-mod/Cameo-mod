"""ATTACK_WAVE_LOG_FIX_02: attack_contact (version 2) row shapes and per-kind field sets.

Both readers (replay_health and playtest_stats_from_logs) must use the same per-kind field set
and the same per-phase shape check, so a malformed contact row fails the same way in either,
and a contact field on any other kind is rejected.
"""

import importlib.util
import unittest
from pathlib import Path

TOOLS_AI = Path(__file__).resolve().parents[1] / "ai"
_spec = importlib.util.spec_from_file_location("replay_health", TOOLS_AI / "replay_health.py")
health = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(health)

BASE = {
    "schema": "cameo-player-event", "version": 2, "game_uid": "g-test", "record_id": "r-test",
    "tick": 1500, "seat": "seat_1", "kind": "attack_contact", "seq": 7,
}
OPEN = dict(BASE, phase="open", to_seat="seat_2", units=3, cost=900, cell="40,22")
CLOSE_ABSENT = dict(BASE, tick=2000, phase="close", to_seat="seat_2", cause="absent", duration_ticks=450)
CLOSE_GAME_END = dict(BASE, tick=2400, phase="close", to_seat="seat_2", cause="game_end", duration_ticks=300)
OUTPOST = dict(BASE, kind="outpost_stage", stage="contest", cover_value=2, at_risk_value=5, episode=1)


class AttackContactShapeTests(unittest.TestCase):
    def check_row(self, row):
        health.reject_unknown_fields(row, health.v2_field_set(row["kind"]), "player-event v2")
        health.validate_attack_contact_shape(row)

    def test_open_row_is_valid(self):
        self.check_row(OPEN)

    def test_close_rows_are_valid_for_absent_and_game_end(self):
        self.check_row(CLOSE_ABSENT)
        self.check_row(CLOSE_GAME_END)

    def test_open_row_rejects_close_fields(self):
        for extra in ({"duration_ticks": 10}, {"cause": "absent"}):
            with self.subTest(extra=extra):
                with self.assertRaises(health.EvidenceError):
                    health.validate_attack_contact_shape(dict(OPEN, **extra))

    def test_close_row_rejects_open_fields(self):
        for extra in ({"units": 3}, {"cost": 900}, {"cell": "40,22"}):
            with self.subTest(extra=extra):
                with self.assertRaises(health.EvidenceError):
                    health.validate_attack_contact_shape(dict(CLOSE_ABSENT, **extra))

    def test_open_row_needs_target_units_cost_and_centroid(self):
        bad = ({"units": 0}, {"units": True}, {"units": -1}, {"cost": -5},
               {"cell": "40"}, {"cell": "40,22,1"}, {"cell": "a,b"}, {"to_seat": ""})
        for changes in bad:
            with self.subTest(changes=changes):
                with self.assertRaises(health.EvidenceError):
                    health.validate_attack_contact_shape(dict(OPEN, **changes))

    def test_close_row_needs_target_cause_and_duration(self):
        bad = ({"cause": "timeout"}, {"cause": None}, {"duration_ticks": -1}, {"to_seat": ""})
        for changes in bad:
            with self.subTest(changes=changes):
                with self.assertRaises(health.EvidenceError):
                    health.validate_attack_contact_shape(dict(CLOSE_ABSENT, **changes))

    def test_other_phases_are_rejected(self):
        with self.assertRaises(health.EvidenceError):
            health.validate_attack_contact_shape(dict(OPEN, phase="pause"))

    def test_contact_fields_are_exclusive_to_attack_contact(self):
        # An outpost_stage row carrying a contact field fails its own kind's field set.
        for extra in ({"phase": "open"}, {"cost": 900}, {"duration_ticks": 10}):
            with self.subTest(extra=extra):
                with self.assertRaises(health.EvidenceError):
                    health.reject_unknown_fields(dict(OUTPOST, **extra),
                                                 health.v2_field_set("outpost_stage"), "player-event v2")
        # Positive control: the outpost row passes its own field set.
        health.reject_unknown_fields(OUTPOST, health.v2_field_set("outpost_stage"), "player-event v2")
        # An attack_contact row carrying an outpost field fails the contact field set.
        with self.assertRaises(health.EvidenceError):
            health.reject_unknown_fields(dict(OPEN, stage="contest"),
                                         health.v2_field_set("attack_contact"), "player-event v2")

    def test_global_v2_set_is_unchanged(self):
        for name in ("phase", "cost", "duration_ticks"):
            self.assertNotIn(name, health.PLAYER_EVENT_V2_FIELDS)

    def test_attack_contact_is_a_v2_kind_only(self):
        self.assertIn("attack_contact", health.PLAYER_EVENT_V2_KINDS)
        self.assertNotIn("attack_contact", health.PLAYER_EVENT_KINDS)

    def test_both_readers_use_the_per_kind_field_set_and_shape_check(self):
        replay = (TOOLS_AI / "replay_health.py").read_text(encoding="utf-8")
        stats = (TOOLS_AI / "playtest_stats_from_logs.py").read_text(encoding="utf-8")
        self.assertIn('reject_unknown_fields(row, v2_field_set(row.get("kind")), "player-event v2")', replay)
        self.assertIn("validate_attack_contact_shape(row)", replay)
        self.assertIn('reject_unknown_fields(row, health.v2_field_set(row.get("kind")), "player-event v2")', stats)
        self.assertIn("health.validate_attack_contact_shape(row)", stats)
        self.assertNotIn('health.PLAYER_EVENT_V2_FIELDS, "player-event v2"', stats)


if __name__ == "__main__":
    unittest.main()
