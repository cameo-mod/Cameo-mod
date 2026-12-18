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


if __name__ == "__main__":
    unittest.main()
