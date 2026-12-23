"""The same registry holds frozen estimates in the CLI and private DEV preview."""
import contextlib
import io
import json
import tempfile
import unittest
from dataclasses import replace
from pathlib import Path
from unittest.mock import patch

import test_validate_learn_all_receipt_m906_v2 as inputs
import fit_learn_all as fitter
import m906_candidate_preview as preview
from fitter_receipt import receipt_for

FROZEN = "tactics.cycling.withdraw_hp_permille"
LEGACY = "CrawlLossMemory"
CANONICAL = "bb.crawl_loss_memory"
ACTIVE = "army.engage_line_permille"
PLANNED = "harass_target"
PLANNED_ALIAS = "defence.ratio"
SUPERSEDED = "tl.engage_line_permille"
UNREGISTERED = "zz.not_in_registry"


def parent_text():
    return ("BotLearnAll:\n\tVersion: 1\n"
            f"\tKnob@any__{FROZEN}:\n\t\tGlobal: 1400\n\t\tOwn@a: 1450\n"
            "\t\tEnemy@b: 1500\n\t\tStyle@rush: 1600\n"
            f"\tKnob@any__{LEGACY}:\n\t\tGlobal: 1375\n")


def records():
    rows = [inputs.evidence(index) for index in (1, 4)]
    for row in rows:
        row["knobs"].extend({"knob": key, "signal": 0.75} for key in (FROZEN, CANONICAL))
    return rows


class RegistryFreezeTests(unittest.TestCase):
    def assert_frozen_values(self, table):
        original = fitter.parse_text_strict(parent_text())
        for key in (FROZEN, LEGACY):
            before, after = original.personalities["any"][key], table.personalities["any"][key]
            self.assertEqual((after.global_, after.own, after.enemy, after.style),
                             (before.global_, before.own, before.enemy, before.style))
        self.assertNotIn(CANONICAL, table.personalities["any"])
        self.assertEqual({key.rsplit("|", 1)[-1] for key in table.applied}, {ACTIVE})

    def test_cli_reports_and_preserves_a_frozen_row_while_an_active_row_steps(self):
        with tempfile.TemporaryDirectory() as work:
            snapshot = Path(work) / "learn_all.yaml"
            exposure = Path(work) / "exposure.jsonl"
            snapshot.write_text(parent_text(), encoding="utf-8")
            exposure.write_bytes(inputs.lines(records()))
            err = io.StringIO()
            args = ["--snapshot", str(snapshot), "--exposures", str(exposure),
                    "--receipt", receipt_for([str(exposure)])]
            with contextlib.redirect_stderr(err):
                self.assertEqual(fitter.main(args), 0)
                once = snapshot.read_bytes()
                self.assertEqual(fitter.main(args), 0)
            self.assertIn(FROZEN, err.getvalue())
            self.assertIn(CANONICAL, err.getvalue())
            self.assertEqual(snapshot.read_bytes(), once)
            self.assert_frozen_values(fitter.parse_text_strict(once.decode("utf-8")))

    def test_candidate_uses_the_same_registry_filter_and_applied_key_set(self):
        facts = inputs.sealed()
        facts["exposure"] = inputs.lines(records())
        facts["end"] = replace(facts["end"], exposure_sha256=inputs.digest(facts["exposure"]))
        parent = parent_text().encode("utf-8")
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            draft = preview.prepare_candidate(
                **facts, receipt=inputs.gate.prepare_receipt(**facts), working_parent=parent,
                expected_parent_sha256=inputs.digest(parent), slot_id="first", attempt_number=1, completed=())
        self.assert_frozen_values(fitter.parse_text_strict(draft.candidate.decode("utf-8")))
        self.assertEqual({key.rsplit("|", 1)[-1] for key in draft.added_applied}, {ACTIVE})
        self.assertIn(FROZEN, err.getvalue())

    def test_frozen_legacy_alias_is_not_an_allowed_signal_or_seed(self):
        rows = records()
        rows[0]["knobs"] = [{"knob": LEGACY, "signal": 0.5}]
        with contextlib.redirect_stderr(io.StringIO()):
            filtered, seeds = fitter.training_inputs(rows)
        self.assertEqual(filtered[0]["knobs"], [])
        self.assertNotIn(CANONICAL, seeds)

    def test_planned_and_superseded_rows_are_held_and_the_successor_still_seeds(self):
        rows = records()
        rows[0]["knobs"] = [{"knob": key, "signal": 0.5} for key in (PLANNED, PLANNED_ALIAS, SUPERSEDED, ACTIVE)]
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            filtered, seeds = fitter.training_inputs(rows)
        self.assertEqual([item["knob"] for item in filtered[0]["knobs"]], [ACTIVE])
        for key in (PLANNED, PLANNED_ALIAS, SUPERSEDED):
            self.assertIn(key, err.getvalue())
        self.assertEqual(seeds[ACTIVE], (SUPERSEDED,))

    def test_every_registry_state_is_wired_or_held(self):
        roots = fitter.miniyaml.load_text(fitter.REGISTRY.read_text(encoding="utf-8-sig"), str(fitter.REGISTRY))
        rows = next(node for node in roots if node.key == "learnables").children
        states = {node.value for row in rows for node in row.children if node.key == "state"}
        loose = sorted(state for state in states if not state.startswith(("wired",) + fitter.HELD_STATES))
        self.assertEqual(loose, [], "a new state word must be wired or added to HELD_STATES")

    def test_one_game_with_all_four_states_steps_the_wired_key_and_names_every_held_signal_with_its_count(self):
        rows = records()[:1]
        rows[0]["knobs"] = [{"knob": key, "signal": 0.5} for key in (FROZEN, PLANNED, SUPERSEDED, ACTIVE)]
        err = io.StringIO()
        with contextlib.redirect_stderr(err):
            filtered, _ = fitter.training_inputs(rows)
        self.assertEqual([item["knob"] for item in filtered[0]["knobs"]], [ACTIVE], "the game still counts: the wired signal stays")
        self.assertIn("held signals not stepped: 3 (", err.getvalue())
        for key, word in ((FROZEN, "frozen"), (PLANNED, "planned"), (SUPERSEDED, "superseded")):
            self.assertIn("%s=1 (%s" % (key, word), err.getvalue())

    def test_an_unregistered_signal_refuses_the_game_by_name_and_leaves_the_snapshot_unchanged(self):
        rows = records()
        rows[0]["knobs"].append({"knob": UNREGISTERED, "signal": 0.5})
        with self.assertRaisesRegex(fitter.SnapshotError, "unregistered training signal.*" + UNREGISTERED):
            fitter.training_inputs(rows)
        with tempfile.TemporaryDirectory() as work:
            snapshot = Path(work) / "learn_all.yaml"
            exposure = Path(work) / "exposure.jsonl"
            snapshot.write_text(parent_text(), encoding="utf-8")
            exposure.write_bytes(inputs.lines(rows))
            before = snapshot.read_bytes()
            err = io.StringIO()
            with contextlib.redirect_stderr(err):
                code = fitter.main(["--snapshot", str(snapshot), "--exposures", str(exposure), "--receipt", receipt_for([str(exposure)])])
            self.assertEqual(code, 6)
            self.assertIn(UNREGISTERED, err.getvalue())
            self.assertEqual(snapshot.read_bytes(), before)

    def test_a_null_signal_or_a_registered_family_member_is_not_unregistered(self):
        rows = records()[:1]
        rows[0]["knobs"] = [{"knob": UNREGISTERED, "signal": None}, {"knob": "unit_effect.test_unit", "signal": 0.5}]
        with contextlib.redirect_stderr(io.StringIO()):
            filtered, _ = fitter.training_inputs(rows)
        self.assertEqual([item["knob"] for item in filtered[0]["knobs"]], [UNREGISTERED, "unit_effect.test_unit"])

    def test_the_fixture_override_admits_only_unknown_keys_and_never_a_held_one(self):
        rows = records()[:1]
        rows[0]["knobs"] = [{"knob": key, "signal": 0.5} for key in (UNREGISTERED, PLANNED, ACTIVE)]
        with contextlib.redirect_stderr(io.StringIO()):
            filtered, _ = fitter.training_inputs(rows, test_unregistered_knobs=(UNREGISTERED, PLANNED))
        self.assertEqual([item["knob"] for item in filtered[0]["knobs"]], [UNREGISTERED, ACTIVE])

    def test_missing_registry_fails_closed(self):
        with (tempfile.TemporaryDirectory() as work, patch.object(fitter, "REGISTRY", Path(work) / "missing.yaml"),
              self.assertRaisesRegex(fitter.SnapshotError, "registry unreadable")):
            fitter.training_inputs(records())
