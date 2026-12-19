"""Charged attacks opt into an owner-scoped condition with no actor allowlist."""

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2] / "mods" / "cameo"
TRAIT = re.compile(r"^(\s*)AttackFrontalCharged(?:@[^:]+)?:\s*(?:#.*)?$")
ROOT_NODE = re.compile(r"^([^\s#][^:]*):\s*(?:#.*)?$")
FIELD = re.compile(r"^\s*NestedChargedCondition:\s*bot-charged-fix\s*(?:#.*)?$")
INHERIT = re.compile(r"^\tInherits(?:@[^:]+)?:\s*\^BotChargedFix\s*(?:#.*)?$")


def actor_sections(text):
    sections = []
    for line in text.splitlines():
        root = ROOT_NODE.match(line)
        if root:
            sections.append((root.group(1), []))
        elif sections:
            sections[-1][1].append(line)
    return sections


def declarations(text):
    for actor, lines in actor_sections(text):
        inherited = any(INHERIT.match(line) for line in lines)
        for i, line in enumerate(lines):
            trait = TRAIT.match(line)
            if trait is None:
                continue
            indent = len(trait.group(1).expandtabs(8))
            fields = []
            for field in lines[i + 1:]:
                if not field.strip() or field.lstrip().startswith("#"):
                    continue
                ws = len(field) - len(field.lstrip())
                if len(field[:ws].expandtabs(8)) <= indent:
                    break
                fields.append(field)
            yield actor, inherited, any(FIELD.match(field) for field in fields)


def grant_fields(text, name):
    lines = text.splitlines()
    marker = f"\tGrantConditionOnBotOwner@{name}:"
    found = [i for i, line in enumerate(lines) if line == marker]
    if len(found) != 1:
        raise AssertionError(f"expected one grant {name}, found {len(found)}")
    fields = {}
    for line in lines[found[0] + 1:]:
        if not line.startswith("\t\t"):
            break
        key, sep, value = line.strip().partition(":")
        if sep:
            fields[key] = value.strip()
    return fields


class NestedChargedConditionTest(unittest.TestCase):
    def test_declarations_inherit_only_the_narrow_owner_template(self):
        findings = []
        forbidden = {"^Vehicle", "^Infantry", "^ArtilleryTemplate"}
        for path in ROOT.rglob("*.yaml"):
            text = path.read_text(encoding="utf-8-sig")
            for actor, inherited, condition in declarations(text):
                findings.append((path, actor, inherited, condition))
            for actor, lines in actor_sections(text):
                if actor in forbidden:
                    self.assertFalse(any(INHERIT.match(line) for line in lines), f"shared base {actor} in {path}")
        self.assertTrue(findings, "no charged-attack declarations found")
        self.assertEqual([(str(p), a) for p, a, inherits, condition in findings if not inherits or not condition], [])

    def test_synthetic_actor_is_discovered_without_an_actor_list(self):
        present = "future_actor:\n\tInherits@BotChargedFix: ^BotChargedFix\n\tAttackFrontalCharged:\n\t\tNestedChargedCondition: bot-charged-fix\n"
        absent = "future_actor:\n\tAttackFrontalCharged:\n\t\tChargeRate: 1\n"
        self.assertEqual(list(declarations(present)), [("future_actor", True, True)])
        self.assertEqual(list(declarations(absent)), [("future_actor", False, False)])

    def test_grant_tracks_all_generic_bot_types_and_excludes_classic(self):
        text = (ROOT / "ai" / "ai.yaml").read_text(encoding="utf-8-sig")
        chosen = grant_fields(text, "chargedfix")
        self.assertEqual(chosen["Condition"], "bot-charged-fix")
        generic = set()
        for name in ("generic", "noobgeneric", "exploitstack"):
            grant = grant_fields(text, name)
            self.assertEqual(grant["Condition"], "genericbot")
            generic.update(value.strip() for value in grant["Bots"].split(","))
        self.assertEqual({value.strip() for value in chosen["Bots"].split(",")}, generic)
        self.assertNotIn("classic", generic)
