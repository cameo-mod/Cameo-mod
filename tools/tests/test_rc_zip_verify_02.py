"""Unit tests for tools/rc_zip_verify_02.py (RC-ZIP-VERIFY-02). Pure functions only; no zip is read."""
import importlib.util
import pathlib
import unittest

SCRIPT = pathlib.Path(__file__).resolve().parents[1] / "rc_zip_verify_02.py"
spec = importlib.util.spec_from_file_location("rc_zip_verify_02", SCRIPT)
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


def name_hits(path: str) -> list[str]:
    return [r for r in v.violations_for(path, False) if "test-tool name" in r]


class NameRuleTests(unittest.TestCase):
    def test_test_tool_binaries_and_metadata_are_forbidden(self):
        for path in ["engine/bin/xunit.core.dll", "engine/bin/Moq.dll", "engine/bin/nunit.framework.dll",
                     "engine/bin/coverlet.collector.dll", "engine/bin/Microsoft.TestPlatform.TestHost.dll",
                     "engine/bin/OpenRA.Test.exe",
                     "engine/bin/Foo.Tests.deps.json", "engine/bin/Foo.Tests.runtimeconfig.json",
                     "engine/bin/.msCoverageSourceRootsMapping_OpenRA.Test"]:
            self.assertTrue(name_hits(path), path)

    def test_pdb_is_forbidden_by_extension_not_by_name_rule(self):
        self.assertTrue(v.violations_for("mods/cameo/OpenRA.Mods.Cameo.pdb", False))
        self.assertEqual(name_hits("mods/cameo/OpenRA.Mods.Cameo.pdb"), [])
        self.assertTrue(v.violations_for("engine/bin/Foo.Tests.pdb", False))

    def test_mscoverage_metadata_without_a_test_word_is_not_a_name_hit(self):
        # The name rule needs a test-tool word in the name; .msCoverage* only puts a file under that rule.
        self.assertEqual(name_hits("engine/bin/coverage.msCoverage.xml"), [])

    def test_game_assets_are_exempt_from_the_name_rule(self):
        for path in ["mods/cameo/sequences/latest.png", "mods/cameo/audio/contest.wav",
                     "mods/cameo/rules/testudo.yaml", "mods/cameo/maps/x/map.bin", "mods/cameo/chrome/moqup.png"]:
            self.assertEqual(name_hits(path), [], path)

    def test_name_rule_does_not_apply_to_directories(self):
        self.assertEqual(v.violations_for("mods/cameo/test/", True), [])

    def test_allowlisted_sequence_entry_is_not_a_name_hit_and_has_a_reason(self):
        self.assertIn("mods/cameo/sequences/test.yaml", v.NAME_RULE_ALLOWLIST)
        self.assertTrue(v.NAME_RULE_ALLOWLIST["mods/cameo/sequences/test.yaml"].strip())
        self.assertEqual(v.violations_for("mods/cameo/sequences/test.yaml", False), [])


class OtherRulesUnchangedTests(unittest.TestCase):
    def test_forbidden_folder_extension_dot_folder_and_dev_paths_still_apply(self):
        self.assertTrue(v.violations_for("tools/x.txt", False))
        self.assertTrue(v.violations_for("engine/tools.py", False))
        self.assertTrue(v.violations_for("mods/cameo/notes.log", False))
        self.assertTrue(v.violations_for("a/.git/config", False))
        self.assertTrue(v.violations_for("mods/cameo/rules/dev/x.yaml", False))
        self.assertTrue(v.violations_for("OpenRA.Mods.Cameo.Dev/x.dll", False))

    def test_clean_package_paths_pass(self):
        for path in ["launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe", "engine/glsl/shader.glsl",
                     "mods/cameo/rules/ai.yaml"]:
            self.assertEqual(v.violations_for(path, False), [], path)


if __name__ == "__main__":
    unittest.main()
