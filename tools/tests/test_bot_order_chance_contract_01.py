"""Check every declared bot-order chance without imposing a fixed actor list."""

import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2] / "mods" / "cameo"
TRAIT = re.compile(r"^(\s*)IssueOrderToBot(?:@[^:]+)?:\s*(?:#.*)?$")
CHANCE = re.compile(r"^\s*OrderChance:\s*([^#]*?)(?:\s*#.*)?$")


class BotOrderChanceContractTest(unittest.TestCase):
    def test_explicit_chances_are_in_range(self):
        declarations = 0
        for path in ROOT.rglob("*.yaml"):
            lines = path.read_text(encoding="utf-8-sig").splitlines()
            for i, line in enumerate(lines):
                trait = TRAIT.match(line)
                if trait is None:
                    continue
                declarations += 1
                indent = len(trait.group(1).expandtabs(8))
                for field in lines[i + 1:]:
                    if not field.strip() or field.lstrip().startswith("#"):
                        continue
                    field_indent = len(field) - len(field.lstrip())
                    if len(field[:field_indent].expandtabs(8)) <= indent:
                        break
                    match = CHANCE.match(field)
                    if match:
                        value = match.group(1).strip()
                        self.assertRegex(value, r"^-?\d+$", f"{path}:{i + 1}: {value!r}")
                        chance = int(value)
                        self.assertTrue(0 <= chance <= 100, f"{path}:{i + 1}: {chance}")
        self.assertGreater(declarations, 0, "no IssueOrderToBot declarations found")
