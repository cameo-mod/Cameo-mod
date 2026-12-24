"""BOT-STORY-TOPICS-01: decision rows are tallied by topic (REASON_TOPICS) or, when a row carries no topic, by module (REASON_MODULES, unit_repair only). Each row counts once. Observation only, stdlib, no game."""
import importlib.util
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("bot_story", ROOT / "tools" / "ai" / "bot_story.py")
bot_story = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(bot_story)

NEW_TOPICS = ("crawl_waste", "squad_fire", "team_push_sync", "unit_repair", "tech_upgrade", "tech_build", "eng_sneak")

# Exact field set emitted by REPAIR B _03 (PT_REPAIR_USE_01_B_CODEMONKEY_03.patch: Record(), lines 1100-1115):
# kind decision, module unit_repair, decision, reason, unit_id, target_id, seat; no topic.
B03_ROW = {"kind": "decision", "module": "unit_repair", "decision": "repair_queue_enqueue", "reason": "depot",
           "tick": 100, "unit_id": 7, "target_id": 9, "seat": 2}
# The coming REPAIR B _04 shape: the same row plus topic=unit_repair.
B04_ROW = dict(B03_ROW, topic="unit_repair")


class BotStoryTopicsTest(unittest.TestCase):
    def test_new_topics_are_in_the_reason_tuple(self):
        for topic in NEW_TOPICS:
            self.assertIn(topic, bot_story.REASON_TOPICS)

    def test_a_new_topic_row_is_tallied(self):
        rows = [{"kind": "decision", "seat": 2, "topic": "crawl_waste", "reason": "objective_no_unplanned_legal_cell"}]
        self.assertEqual(bot_story.reason_histogram(rows)[2]["crawl_waste:objective_no_unplanned_legal_cell"], 1)

    def test_a_decision_row_is_tallied_by_its_decision_value(self):
        rows = [{"kind": "decision", "seat": 2, "topic": "squad_fire", "decision": "retreat"}]
        self.assertEqual(bot_story.reason_histogram(rows)[2]["squad_fire:retreat"], 1)

    def test_a_row_without_a_reason_does_not_crash(self):
        rows = [{"kind": "decision", "seat": 2, "topic": "squad_fire"}]
        self.assertEqual(bot_story.reason_histogram(rows)[2]["squad_fire:None"], 1)

    def test_a_row_without_a_topic_or_a_module_is_skipped(self):
        rows = [{"kind": "decision", "seat": 2, "reason": "x"}]
        self.assertEqual(len(bot_story.reason_histogram(rows)), 0)

    def test_an_unrelated_module_row_without_a_topic_is_skipped(self):
        rows = [{"kind": "decision", "seat": 2, "module": "base_builder", "reason": "objective_no_unplanned_legal_cell"}]
        self.assertEqual(len(bot_story.reason_histogram(rows)), 0)

    def test_the_real_b03_unit_repair_row_is_counted_once(self):
        hist = bot_story.reason_histogram([B03_ROW])
        self.assertEqual(hist[2]["unit_repair:depot"], 1)
        self.assertEqual(sum(hist[2].values()), 1)

    def test_the_b04_shape_with_topic_is_counted_once_under_the_same_key(self):
        hist = bot_story.reason_histogram([B04_ROW])
        self.assertEqual(hist[2]["unit_repair:depot"], 1)
        self.assertEqual(sum(hist[2].values()), 1)

    def test_old_b03_rows_and_new_b04_rows_share_one_key(self):
        hist = bot_story.reason_histogram([B03_ROW, B04_ROW])
        self.assertEqual(hist[2]["unit_repair:depot"], 2)
        self.assertEqual(sum(hist[2].values()), 2)

    def test_a_topic_row_that_also_names_a_module_counts_once_under_the_topic(self):
        row = {"kind": "decision", "seat": 2, "topic": "squad_fire", "module": "unit_repair", "decision": "retreat"}
        hist = bot_story.reason_histogram([row])
        self.assertEqual(dict(hist[2]), {"squad_fire:retreat": 1})


    def test_mcv_delay_gate_emission_is_counted_once(self):
        row = {"kind": "decision", "seat": 2, "module": "unit_builder", "topic": "mcv_delay_gate_pass", "reason": "order_emitted", "stage": "order_emitted"}
        hist = bot_story.reason_histogram([row])
        self.assertEqual(hist[2]["mcv_delay_gate_pass:order_emitted"], 1)
        self.assertEqual(sum(hist[2].values()), 1)


if __name__ == "__main__":
    unittest.main()
