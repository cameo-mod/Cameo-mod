"""Contract checks for the offline learnability catalog and committed artifacts."""

from __future__ import annotations

import pathlib
import re
import unittest

import _bootstrap  # noqa: F401

import miniyaml


ROOT = pathlib.Path(__file__).resolve().parents[2]
REGISTRY = ROOT / "tools" / "ai" / "learnables.yaml"
LEARNED_DIR = ROOT / "mods" / "cameo" / "ai" / "learned"
ALLOWED_SCOPES = {
    "faction", "matchup", "doctrine", "temperament", "map_feature_vector",
    "squad_type", "unit_role", "own_role", "enemy_role", "range_band", "phase",
    "threat_role", "target_class", "power_type", "starting_temperament",
    "distance_band",
}
# Contiguous ranks on master (1..53). Rows above it are reserved per branch and may leave gaps.
BASE_RANK_COUNT = 53
IDENTITY_FIELD = re.compile(
    r"(?i)(?:player_name|player_id|account(?:_id)?|client(?:_id|index)?|"
    r"game_uid|match_id|map_(?:name|uid|id|hash|author)|rating|unique_id)"
)


def child(node: miniyaml.Node, key: str) -> miniyaml.Node | None:
    return next((item for item in node.children if item.key == key), None)


def required(node: miniyaml.Node, key: str) -> str:
    found = child(node, key)
    if found is None or not found.value.strip():
        raise AssertionError(f"{node.key} is missing non-empty {key}")
    return found.value.strip()


def split_bounds(value: str) -> tuple[float, float]:
    low, sep, high = value.partition("..")
    if not sep:
        raise AssertionError(f"invalid bounds {value!r}; expected min..max")
    return float(low), float(high)


def nodes_within(root: miniyaml.Node, predicate) -> list[miniyaml.Node]:
    return [n for n in root.children if predicate(n.key)]


def numeric_leaves(node: miniyaml.Node):
    for child_node in node.children:
        if child_node.children:
            yield from numeric_leaves(child_node)
        elif child_node.value.strip():
            yield child_node


def walk(node: miniyaml.Node):
    yield node
    for child_node in node.children:
        yield from walk(child_node)


def assert_values_in_bounds(case: unittest.TestCase, values: list[str], bounds: str, label: str) -> None:
    low, high = split_bounds(bounds)
    for value in values:
        try:
            number = float(value)
        except ValueError as exc:
            raise AssertionError(f"{label} is not numeric: {value!r}") from exc
        case.assertGreaterEqual(number, low, f"{label} below {low}")
        case.assertLessEqual(number, high, f"{label} above {high}")


def registry_data() -> tuple[list[miniyaml.Node], dict[str, tuple[str, miniyaml.Node]]]:
    roots = miniyaml.load(REGISTRY)
    entries = next((node for node in roots if node.key == "learnables"), None)
    if entries is None:
        raise AssertionError("registry has no learnables mapping")

    records = []
    artifacts = {}
    for entry in entries.children:
        records.append(entry)
        artifact = child(entry, "artifact")
        if artifact is None:
            continue
        path = required(artifact, "path")
        if path in artifacts:
            raise AssertionError(f"artifact is registered more than once: {path}")
        artifacts[path] = (required(artifact, "schema"), artifact)

    return records, artifacts


def artifact_reference(entry: miniyaml.Node) -> str | None:
    """The id (schema) of an already-declared artifact that a row points at, or None. A path is declared once."""
    found = child(entry, "artifact_ref")
    return found.value.strip() if found is not None else None


class LearnabilityRegistryTests(unittest.TestCase):
    def test_registry_has_complete_bounded_rows_and_known_switches(self):
        records, _ = registry_data()
        self.assertGreaterEqual(len(records), BASE_RANK_COUNT)
        ranks = []
        switch_text = (ROOT / "tools" / "ai" / "increment_switches.yaml").read_text(encoding="utf-8")
        # A known switch is any group key (two-space indent) under the top-level `groups:` section.
        # The old whitelist (two capital letters + underscore, plus two fixed names) rejected the
        # lower-case group names (air_scout, bomber_damage_targets) that later rows registered.
        groups_text = switch_text.split("\ngroups:\n", 1)[1]
        known_switches = set(re.findall(r"(?m)^  ([A-Za-z0-9_]+):", groups_text))

        required_fields = (
            "rank", "name", "owner", "bounds", "feature_schema",
            "credit_metric", "method", "scope_keys", "fitter",
            "sample_floor", "switch", "state",
        )
        for entry in records:
            for field in required_fields:
                required(entry, field)
            self.assertRegex(required(entry, "owner"), r"\.cs:[A-Za-z_]")
            ranks.append(int(required(entry, "rank")))
            bounds = required(entry, "bounds")
            fields = dict(part.split("=", 1) for part in bounds.split(","))
            self.assertTrue({"min", "max", "safety_floor", "unit"} <= fields.keys())
            low, high = float(fields["min"]), float(fields["max"])
            floor = float(fields["safety_floor"])
            self.assertLessEqual(low, floor)
            self.assertLessEqual(floor, high)
            self.assertGreater(int(required(entry, "sample_floor").split()[0]), 0)

            scopes = {scope.strip() for scope in required(entry, "scope_keys").split(",")}
            self.assertTrue(scopes)
            self.assertTrue(scopes <= ALLOWED_SCOPES, f"{entry.key} has disallowed scope {scopes - ALLOWED_SCOPES}")

            switch = required(entry, "switch")
            self.assertTrue(switch == "unscheduled" or switch in known_switches,
                            f"{entry.key} refers to unknown switch {switch}")

        # Ranks 1..BASE_RANK_COUNT are the contiguous base on master. Rows from branches that
        # have not landed yet carry reserved ranks above it (Orchestrator ruling 12-07), so a
        # gap above the base is allowed; a duplicate rank is not (see the uniqueness test).
        self.assertEqual(sorted(ranks)[:BASE_RANK_COUNT], list(range(1, BASE_RANK_COUNT + 1)))

    def test_registry_keys_and_ranks_are_unique(self):
        records, _ = registry_data()
        keys = [entry.key for entry in records]
        duplicate_keys = sorted({key for key in keys if keys.count(key) > 1})
        self.assertEqual(duplicate_keys, [], f"learnable key registered more than once: {duplicate_keys}")

        ranks = [int(required(entry, "rank")) for entry in records]
        duplicate_ranks = sorted({rank for rank in ranks if ranks.count(rank) > 1})
        self.assertEqual(duplicate_ranks, [], f"learnable rank used more than once: {duplicate_ranks}")
        self.assertGreaterEqual(min(ranks), 1)

    def test_wired_learnables_require_existing_artifacts(self):
        records, artifacts = registry_data()
        by_schema = {schema: path for path, (schema, _) in artifacts.items()}
        for entry in records:
            if required(entry, "state") != "wired":
                continue
            reference = artifact_reference(entry)
            if reference is not None:
                self.assertIn(reference, by_schema, f"wired learnable {entry.key} refers to an undeclared artifact {reference}")
                path = by_schema[reference]
            else:
                artifact = child(entry, "artifact")
                self.assertIsNotNone(artifact, f"wired learnable {entry.key} has no artifact declaration")
                path = required(artifact, "path")
            self.assertTrue((ROOT / pathlib.Path(path)).is_file(),
                            f"wired learnable {entry.key} artifact is missing: {path}")

    def test_artifact_references_point_at_a_declared_artifact(self):
        records, artifacts = registry_data()
        schemas = [schema for schema, _ in artifacts.values()]
        repeated = sorted({s for s in schemas if schemas.count(s) > 1})
        self.assertEqual(repeated, [], "artifact id declared by more than one path")
        for entry in records:
            reference = artifact_reference(entry)
            if reference is None:
                continue
            self.assertIsNone(child(entry, "artifact"), f"{entry.key} both declares and references an artifact")
            self.assertIn(reference, schemas, f"{entry.key} references an undeclared artifact {reference}")

    def test_manifest_and_learned_artifacts_do_not_use_identity_fields(self):
        roots = miniyaml.load(REGISTRY)
        for root in roots:
            for node in walk(root):
                self.assertIsNone(
                    IDENTITY_FIELD.search(node.key),
                    f"identity-bearing manifest key: {node.key}",
                )
        records, _ = registry_data()
        for entry in records:
            for field in ("scope_keys", "feature_schema"):
                value = required(entry, field)
                match = IDENTITY_FIELD.search(value)
                self.assertIsNone(match, f"{entry.key} has identity feature {match.group(0) if match else ''}")

        for path in LEARNED_DIR.rglob("*.yaml"):
            nodes = miniyaml.load(path)
            for root in nodes:
                for node in walk(root):
                    self.assertIsNone(
                        IDENTITY_FIELD.search(node.key),
                        f"identity-bearing key {node.key!r} in {path.relative_to(ROOT)}",
                    )

    def test_every_learned_yaml_is_registered_and_numeric_values_are_bounded(self):
        records, artifacts = registry_data()
        discovered = {
            path.relative_to(ROOT).as_posix()
            for path in LEARNED_DIR.rglob("*.yaml")
        }
        mapped = {path for path in artifacts if (ROOT / pathlib.Path(path)).is_file()}
        self.assertEqual(discovered, mapped, f"unregistered learned yaml: {discovered - mapped}")

        for relative_path in sorted(discovered):
            schema, artifact = artifacts[relative_path]
            bounds_node = child(artifact, "storage_bounds")
            self.assertIsNotNone(bounds_node, f"{relative_path} has no storage bounds")
            bounds = {node.key: node.value.strip() for node in bounds_node.children}
            file_nodes = miniyaml.load(ROOT / pathlib.Path(relative_path))
            if schema == "arsenal_priors_v1":
                root = next(node for node in file_nodes if node.key == "BotArsenalPriors")
                for node in root.children:
                    if node.key == "VisibilityPercentByPhase":
                        assert_values_in_bounds(self, node.value.split(","), bounds["visibility_percent"], node.key)
                    elif node.key.startswith("TradePercent@"):
                        for leaf in numeric_leaves(node):
                            assert_values_in_bounds(self, [leaf.value], bounds["raw_trade_percent"], leaf.key)
                    else:
                        self.fail(f"unrecognized arsenal-prior field {node.key}")
            elif schema == "build_order_knobs_v1":
                root = next(node for node in file_nodes if node.key == "BotBuildOrderKnobs")
                for node in root.children:
                    if node.key.startswith("Knobs@"):
                        for leaf in numeric_leaves(node):
                            assert_values_in_bounds(self, [leaf.value], bounds["knob_thousandths"], leaf.key)
                    elif node.key.startswith("Openings@"):
                        for leaf in numeric_leaves(node):
                            assert_values_in_bounds(
                                self, leaf.value.split(), bounds["opening_alpha_beta"], leaf.key,
                            )
                    elif node.key == "SpsaSteps":
                        for leaf in numeric_leaves(node):
                            assert_values_in_bounds(self, [leaf.value], bounds["spsa_step"], leaf.key)
                    elif node.key not in {"ProcessedKnobs", "ProcessedOpenings"}:
                        self.fail(f"unrecognized build-order field {node.key}")
            elif schema == "plan_bandits_v1":
                root = next(node for node in file_nodes if node.key == "BotPlanBandits")
                for scope in root.children:
                    if not (scope.key.startswith("Personality@") or scope.key.startswith("Plan@")):
                        if scope.key != "Processed":
                            self.fail(f"unrecognized plan-bandit field {scope.key}")
                        continue
                    for arm in scope.children:
                        values = arm.value.split()
                        self.assertEqual(len(values), 3, f"invalid posterior for {arm.key}")
                        for value, key in zip(values, ("observations", "mean_total_milli", "m2_total_milli")):
                            assert_values_in_bounds(self, [value], bounds[key], f"{scope.key}/{arm.key}/{key}")
            elif schema == "engagement_priors_v1":
                # This catalog row may receive its first YAML in a later fit; keep its parser contract reserved.
                if not file_nodes:
                    continue
                root = next(node for node in file_nodes if node.key == "BotEngagementPriors")
                for node in root.children:
                    if node.key.startswith(("DeliveryArmour@", "DefenceState@")) or node.key in {
                        "IntoDefencesMilli", "GlobalScaleMilli", "AttritionExponentMilli",
                    }:
                        assert_values_in_bounds(
                            self, [node.value], bounds["correction_permille"], node.key,
                        )
                    elif node.key.startswith("PriorPct@"):
                        assert_values_in_bounds(
                            self, [node.value], bounds["resolved_versus_percent"], node.key,
                        )
                    elif node.key in {"Engagements", "IntoDefencesEvidence"} or node.key.startswith(
                        ("Evidence@", "DefenceStateEvidence@"),
                    ):
                        assert_values_in_bounds(self, [node.value], bounds["evidence_count"], node.key)
                    elif node.key.startswith(("AttackTiming@", "Response@")):
                        assert_values_in_bounds(
                            self, node.value.split(","), bounds["timing_ticks"], node.key,
                        )
                    elif node.key.startswith("SuicideIndex@"):
                        assert_values_in_bounds(
                            self, [node.value], bounds["suicide_index"], node.key,
                        )
                    elif node.key == "FitVersion":
                        assert_values_in_bounds(self, [node.value], bounds["fit_version"], node.key)
                    elif node.key == "StalenessTauMilli":
                        assert_values_in_bounds(
                            self, [node.value], bounds["staleness_tau_milli"], node.key,
                        )
                    elif node.key not in {"LedgerHash", "Schema"}:
                        self.fail(f"unrecognized engagement-prior field {node.key}")
            elif schema == "fight_learning_v1":
                root = next(node for node in file_nodes if node.key == "BotFightLearning")
                for node in root.children:
                    if node.key == "Schema":
                        assert_values_in_bounds(self, [node.value], bounds["schema_version"], node.key)
                    elif node.key in {"CalibrationMinimumSamples", "ThresholdMinimumSamples"}:
                        assert_values_in_bounds(self, [node.value], bounds["minimum_samples"], node.key)
                    elif node.key.startswith("Evidence@"):
                        assert_values_in_bounds(self, [node.value], bounds["evidence_count"], node.key)
                    elif node.key.startswith("CalibrationMilli@"):
                        assert_values_in_bounds(self, [node.value], bounds["calibration_milli"], node.key)
                    elif node.key.startswith("EffectiveValueMilli@"):
                        assert_values_in_bounds(self, [node.value], bounds["effective_value_milli"], node.key)
                    elif node.key.startswith("RetreatMultPct@"):
                        assert_values_in_bounds(self, [node.value], bounds["retreat_mult_pct"], node.key)
                    elif node.key.startswith("EngageMarginPct@"):
                        assert_values_in_bounds(self, [node.value], bounds["engage_margin_pct"], node.key)
                    else:
                        self.fail(f"unrecognized fight-learning field {node.key}")
            elif schema == "learn_all_v1":
                root = next(node for node in file_nodes if node.key == "BotLearnAll")
                for node in root.children:
                    if node.key == "Version":
                        assert_values_in_bounds(self, [node.value], bounds["version"], node.key)
                    elif node.key == "Applied":
                        self.assertTrue(all(not game.value.strip() for game in node.children), "Applied lists game ids only")
                    elif node.key.startswith("Knob@"):
                        for leaf in numeric_leaves(node):
                            if not leaf.key.startswith(("Own@", "Enemy@", "Style@")) and leaf.key != "Global":
                                self.fail(f"unrecognized learn-all field {leaf.key}")
                            assert_values_in_bounds(self, [leaf.value], bounds["estimate_permille"], leaf.key)
                    else:
                        self.fail(f"unrecognized learn-all field {node.key}")
            else:
                self.fail(f"unknown artifact schema {schema}")


if __name__ == "__main__":
    unittest.main()
