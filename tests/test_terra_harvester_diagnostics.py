"""Safety checks for the DEV-only harvester request diagnostics."""

import pathlib
import unittest


ROOT = pathlib.Path(__file__).resolve().parents[1]
SOURCE = ROOT / "OpenRA.Mods.CA/Traits/BotModules/HarvesterBotModuleCA.cs"


def without_dev_blocks(text):
    result = []
    depth = 0
    for line in text.splitlines():
        directive = line.strip()
        if directive.startswith("#if "):
            if depth or directive == "#if CAMEO_DEV_LOGGING":
                depth += 1
                continue
        elif directive == "#endif" and depth:
            depth -= 1
            continue
        if not depth:
            result.append(line)
    if depth:
        raise AssertionError("unclosed DEV conditional")
    return "\n".join(result)


class HarvesterDiagnosticsTests(unittest.TestCase):
    def test_release_source_contains_no_diagnostic_call_or_implementation(self):
        release = without_dev_blocks(SOURCE.read_text(encoding="utf-8"))
        self.assertNotIn("RecordHarvesterRequestDetail", release)
        self.assertNotIn("harvester_request_detail", release)

    def test_diagnostics_are_guarded_and_do_not_issue_orders(self):
        source = SOURCE.read_text(encoding="utf-8")
        detail = source.split("void RecordHarvesterRequestDetail(string item)", 1)[1]
        detail = detail.split("#endif", 1)[0]
        self.assertLess(detail.index("decisionHub?.Decisions.Enabled != true"),
                        detail.index("world.ActorsHavingTrait"))
        for operation in ("QueueOrder(", "IssueOrder(", "RequestUnitProduction("):
            self.assertNotIn(operation, detail)
        for field in ('"selected"', '"candidates"', '"yuri_mobile"',
                      '"yuri_deployed"', '"yuri_workers"'):
            self.assertIn(field, detail)


if __name__ == "__main__":
    unittest.main()
