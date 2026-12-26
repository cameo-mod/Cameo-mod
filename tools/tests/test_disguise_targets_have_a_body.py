"""A spy may only disguise as a unit whose image can play the spy's walk animation.

WithDisguisingInfantryBody shows the image of the target. When the target has no infantry body, the spy keeps its own
"run" sequence name, and an image without that sequence stops the game as soon as the spy moves (visceroid, 2026-12-25).
"""

from __future__ import annotations

import pathlib
import sys
import unittest


ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "audit"))

from miniyaml import Node, Ruleset  # noqa: E402


def is_disguise_target(actor: Node) -> bool:
    return any(
        "Disguise" in [t.strip() for t in (node.get("TargetTypes") or "").split(",")]
        for node in actor.children_named("Targetable"))


def infantry_bodies(actor: Node) -> list[Node]:
    return [c for c in actor.children if c.key.split("@")[0].endswith("InfantryBody")]


def missing_move_sequences(actor: Node, sequences: set[str]) -> list[str]:
    """The walk sequences a spy would ask for in this image and that the image does not have."""
    bodies = infantry_bodies(actor)
    wanted = {body.get("MoveSequence") or "run" for body in bodies} or {"run"}
    return sorted(wanted - sequences)


class DisguiseTargetsHaveABody(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.rules = Ruleset(ROOT)

    def image_sequences(self, actor: Node) -> tuple[str, set[str] | None]:
        image = actor.get("RenderSprites", "Image") or actor.key
        node = self.rules._resolve_generic(image, self.rules.sequence_image, (), "s:")
        return image, None if node is None else {c.key for c in node.children}

    def test_every_disguise_target_can_walk_as_a_spy(self):
        checked = 0
        broken = []
        for name in self.rules.actors:
            if name.startswith("^"):
                continue
            actor = self.rules.resolve(name)
            if not is_disguise_target(actor):
                continue
            checked += 1
            image, sequences = self.image_sequences(actor)
            if sequences is None:
                broken.append(f"{name}: image {image} not found")
                continue
            missing = missing_move_sequences(actor, sequences)
            if missing:
                broken.append(f"{name}: image {image} has no {', '.join(missing)}")

        self.assertGreater(checked, 100, "the scan found too few disguise targets to mean anything")
        self.assertEqual([], broken)

    def test_visceroids_are_no_disguise_targets(self):
        for name in ("vice", "forgotten_visceroid"):
            with self.subTest(name=name):
                actor = self.rules.resolve(name)
                self.assertIsNotNone(actor)
                self.assertEqual([], infantry_bodies(actor))
                self.assertFalse(is_disguise_target(actor))

    def test_the_rule_finds_the_crash_of_25_december(self):
        body = Node("WithInfantryBody", "")
        target = Node("Targetable@disguise", "", [Node("TargetTypes", "Disguise")])
        self.assertTrue(is_disguise_target(Node("vice", "", [target])))
        self.assertEqual(["run"], missing_move_sequences(Node("vice", "", [target]), {"idle", "die"}))
        self.assertEqual([], missing_move_sequences(Node("e1", "", [target, body]), {"stand", "run"}))
        self.assertFalse(is_disguise_target(Node("spy", "", [
            Node("Targetable@disguise", "", [Node("TargetTypes", "DisguisedSpy")])])))


if __name__ == "__main__":
    unittest.main()
