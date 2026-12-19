"""L0 registry truth: every learnable row is wired, frozen or planned, and every wired row names a producer."""

from __future__ import annotations

import os
import pathlib
import unittest

import _bootstrap  # noqa: F401

import miniyaml


ROOT = pathlib.Path(__file__).resolve().parents[2]
REGISTRY = ROOT / "tools" / "ai" / "learnables.yaml"
FROZEN = "frozen_until_training_gate"
SUPERSEDED_PREFIX = "superseded_by "
NO_PROVIDER = "wired_inert_without_provider"
# The rows in NO_PROVIDER at the L0 registry truth (18 after the knob 1-2 ruling of 2026-12-19). Pinned by name.
# A row may leave this state when its provider lands, so the set only shrinks; a row may not enter it unruled.
NO_PROVIDER_ROWS = frozenset({
    "air.bomber_aa_risk_weight_permille",
    "air.bomber_value_weight_permille",
    "army.engage_line_permille",
    "crawl.commit_margin_pct",
    "crawl.contest_line_permille",
    "crawl.front_cover_radius_cells",
    "crawl.pause_bound_ticks",
    "crawl.route_discount_permille",
    "crawl.start_hops",
    "engineer.route_calls",
    "harv.value_per_refinery",
    "power.target_factor",
    "power.target_margin",
    "prod_cap.surplus_permille",
    "scout.region_cooloff_ticks",
    "tech_contest.escort_speed_floor",
    "tp.alloc_margin",
    "wave.min_units_floor",
})


def child(node: miniyaml.Node, key: str) -> miniyaml.Node | None:
    return next((item for item in node.children if item.key == key), None)


def state_of(entry: miniyaml.Node) -> str:
    found = child(entry, "state")
    if found is None or not found.value.strip():
        raise AssertionError(f"{entry.key} has no state")
    return found.value.strip()


def registry_entries() -> list[miniyaml.Node]:
    roots = miniyaml.load(REGISTRY)
    entries = next((node for node in roots if node.key == "learnables"), None)
    if entries is None:
        raise AssertionError("registry has no learnables mapping")
    return list(entries.children)


def is_wired(state: str) -> bool:
    return state == "wired" or state.startswith("wired_")


def is_planned(state: str) -> bool:
    return state == "planned" or state.startswith("planned_")


def owner_file_names(owner_text: str) -> list[str]:
    names = []
    for part in owner_text.split(";"):
        part = part.strip()
        if part:
            names.append(part.split(":", 1)[0].strip().rsplit("/", 1)[-1])
    return names


FIRST_RUN_WIRED = {
    "crawl.parity_floor_pct": "ExpansionPlannerBotModule.CrawlFlapGuard.cs",
    "unit_effect.type": "UnitEffectKnobCentre.cs",
}


def mod_source_file_names() -> set[str]:
    found = set()
    for top in ROOT.iterdir():
        if top.is_dir() and top.name.startswith("OpenRA.Mods."):
            for _, _, files in os.walk(top):
                found.update(name for name in files if name.endswith(".cs"))
    return found


class LearnableStateTruthTests(unittest.TestCase):
    def test_every_state_is_wired_frozen_planned_or_superseded(self):
        bad = []
        for entry in registry_entries():
            state = state_of(entry)
            if is_wired(state) or is_planned(state) or state == FROZEN:
                continue
            if state.startswith(SUPERSEDED_PREFIX) and state[len(SUPERSEDED_PREFIX):].strip():
                continue
            bad.append(f"{entry.key}: {state}")
        self.assertEqual(bad, [], "learnable rows outside the wired, frozen, planned and superseded families")

    def test_superseded_rows_name_a_registered_row(self):
        entries = registry_entries()
        keys = {entry.key for entry in entries}
        for entry in entries:
            state = state_of(entry)
            if state.startswith(SUPERSEDED_PREFIX):
                target = state[len(SUPERSEDED_PREFIX):].strip()
                self.assertIn(target, keys, f"{entry.key} is superseded by unregistered row {target}")

    def test_every_wired_row_names_a_producer(self):
        problems = []
        source_names = None
        for entry in registry_entries():
            if not is_wired(state_of(entry)):
                continue
            owner = child(entry, "owner")
            fitter = child(entry, "fitter")
            if owner is None or not owner.value.strip():
                problems.append(f"{entry.key}: no owner")
                continue
            if fitter is None or not fitter.value.strip():
                problems.append(f"{entry.key}: no fitter")
                continue
            if not (ROOT / fitter.value.strip()).is_file():
                problems.append(f"{entry.key}: fitter file missing {fitter.value.strip()}")
            if source_names is None:
                source_names = mod_source_file_names()
            for name in owner_file_names(owner.value):
                if name not in source_names:
                    problems.append(f"{entry.key}: owner file missing {name}")
        self.assertEqual(problems, [], "wired rows without a producer")

    def test_first_run_knobs_with_providers_are_wired(self):
        by_key = {entry.key: entry for entry in registry_entries()}
        sources = mod_source_file_names()
        for key, source in FIRST_RUN_WIRED.items():
            entry = by_key.get(key)
            self.assertIsNotNone(entry, f"{key} is not registered")
            self.assertEqual(state_of(entry), "wired", f"{key} has a provider in the code, so it is wired")
            reference = child(entry, "artifact_ref")
            self.assertIsNotNone(reference, f"{key} does not reference its artifact")
            self.assertEqual(reference.value.strip(), "learn_all_v1", f"{key} references the wrong artifact")
            evidence = child(entry, "evidence")
            self.assertIsNotNone(evidence, f"{key} has no file:line evidence")
            self.assertIn(source, evidence.value, f"{key} evidence does not name {source}")
            self.assertIn(source, sources, f"{key} evidence file is missing: {source}")
        self.assertTrue((ROOT / "tools" / "ai" / "unit_effect_exposure.py").is_file())

    def test_no_provider_rows_only_shrink(self):
        entering = sorted(
            entry.key for entry in registry_entries()
            if state_of(entry) == NO_PROVIDER and entry.key not in NO_PROVIDER_ROWS
        )
        self.assertEqual(entering, [], "rows entered wired_inert_without_provider; a provider must land first or the row must be frozen")


if __name__ == "__main__":
    unittest.main()
