"""Charged attacks opt into an owner-scoped condition with no actor allowlist."""

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2] / "mods" / "cameo"
TRAIT = re.compile(r"^\tAttackFrontalCharged(?:@[^:]+)?:\s*(?:#.*)?$")
ROOT_NODE = re.compile(r"^([^\s#][^:]*):\s*(?:#.*)?$")
INHERIT = re.compile(r"^\tInherits(?:@[^:]+)?:\s*([^#\s]+)")
FIELD = re.compile(r"^\t\tNestedChargedCondition:\s*([^#\s]+)")


def actor_sections(text):
    sections = []
    for line in text.splitlines():
        root = ROOT_NODE.match(line)
        if root:
            sections.append((root.group(1), []))
        elif sections:
            sections[-1][1].append(line)
    return sections


def merge_sections(texts):
    sections = {}
    for text in texts:
        for name, lines in actor_sections(text):
            sections.setdefault(name, []).extend(lines)
    return sections


def parents(lines):
    return [match.group(1) for line in lines if (match := INHERIT.match(line))]


def has_owner(name, sections, visited=None):
    if name == "^BotChargedFix":
        return True
    visited = set() if visited is None else visited
    if name in visited:
        return False
    visited.add(name)
    return any(has_owner(parent, sections, visited) for parent in parents(sections.get(name, [])))


def has_condition(name, sections, visited=None):
    visited = set() if visited is None else visited
    if name in visited:
        return False
    visited.add(name)
    lines = sections.get(name, [])
    for i, line in enumerate(lines):
        if TRAIT.match(line) is None:
            continue
        for field in lines[i + 1:]:
            if not field.strip() or field.lstrip().startswith("#"):
                continue
            if not field.startswith("\t\t"):
                break
            match = FIELD.match(field)
            if match:
                return match.group(1) == "bot-charged-fix"
    return any(has_condition(parent, sections, visited) for parent in parents(lines))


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
        paths = list(ROOT.rglob("*.yaml"))
        sections = merge_sections(path.read_text(encoding="utf-8-sig") for path in paths)
        declared = [name for name, lines in sections.items() if any(TRAIT.match(line) for line in lines)]
        self.assertTrue(declared, "no charged-attack declarations found")
        self.assertEqual([name for name in declared if not has_owner(name, sections) or not has_condition(name, sections)], [])
        for base in ("^Vehicle", "^Infantry", "^ArtilleryTemplate"):
            self.assertFalse(has_owner(base, sections), f"shared base {base}")

    def test_synthetic_actor_inherits_without_an_actor_list(self):
        text = ("^FutureCharged:\n\tInherits@BotChargedFix: ^BotChargedFix\n"
                "\tAttackFrontalCharged:\n\t\tNestedChargedCondition: bot-charged-fix\n"
                "future_actor:\n\tInherits: ^FutureCharged\n\tAttackFrontalCharged:\n\t\tChargeRate: 1\n")
        sections = merge_sections([text])
        self.assertTrue(has_owner("future_actor", sections))
        self.assertTrue(has_condition("future_actor", sections))
        self.assertFalse(has_owner("unknown_actor", sections))

    def test_grant_and_switch_track_all_generic_bots_and_exclude_classic(self):
        text = (ROOT / "ai" / "ai.yaml").read_text(encoding="utf-8-sig")
        chosen = grant_fields(text, "chargedfix")
        self.assertEqual(chosen["Condition"], "bot-charged-fix")
        generic = set()
        for name in ("generic", "noobgeneric", "exploitstack"):
            grant = grant_fields(text, name)
            self.assertEqual(grant["Condition"], "genericbot")
            generic.update(value.strip() for value in grant["Bots"].split(","))
        chosen_bots = {value.strip() for value in chosen["Bots"].split(",")}
        self.assertEqual(chosen_bots, generic)
        self.assertNotIn("classic", generic)
        switches = (ROOT.parent.parent / "tools" / "ai" / "increment_switches.yaml").read_text(encoding="utf-8")
        rows = re.findall(r"(?m)^  nested_charged_attack:\s*\n    GrantConditionOnBotOwner@chargedfix:\s*\n      Bots:\s*([^\n#]+)", switches)
        self.assertEqual(len(rows), 1)
        self.assertEqual({value.strip() for value in rows[0].split(",")}, chosen_bots)
