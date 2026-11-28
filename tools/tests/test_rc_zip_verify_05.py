"""Unit tests for tools/rc_zip_verify_05.py (RC-ZIP-VERIFY-05). Pure functions only; no zip is read."""
import importlib.util
import pathlib
import unittest

SCRIPT = pathlib.Path(__file__).resolve().parents[1] / "rc_zip_verify_05.py"
spec = importlib.util.spec_from_file_location("rc_zip_verify_05", SCRIPT)
v = importlib.util.module_from_spec(spec)
spec.loader.exec_module(v)


def name_hits(path: str) -> list[str]:
    return [r for r in v.violations_for(path, False) if "test-tool name" in r]


def reasons(path: str, is_dir: bool = False) -> list[str]:
    return v.violations_for(path, is_dir)


GOOD_FILES = {
    "launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe", "mods/cameo/mod.yaml",
    "engine/bin/OpenRA.Game.dll", "engine/bin/OpenRA.Mods.Cameo.dll",
    "engine/glsl/combined.frag", "engine/mods/common/mod.yaml", "engine/mods/common-content/x.png",
    "engine/mods/common/fluent/x.ftl", "engine/mods/cnc/fluent/x.ftl", "engine/mods/ts/fluent/x.ftl",
    "mods/cameo/rules/ai.yaml", "mods/cameo/bits/x.shp",
}


class NameRuleTests(unittest.TestCase):
    def test_test_tool_binaries_and_config_metadata_are_name_hits(self):
        for path in ["engine/bin/xunit.core.dll", "engine/bin/Moq.dll", "engine/bin/nunit.framework.dll",
                     "engine/bin/coverlet.collector.dll", "engine/bin/Microsoft.TestPlatform.TestHost.dll",
                     "engine/bin/OpenRA.Test.exe", "engine/bin/OpenRA.Test.dll.config",
                     "engine/bin/OpenRA.Test.exe.config", "engine/bin/Foo.Tests.deps.json",
                     "engine/bin/Foo.Tests.runtimeconfig.json",
                     "engine/bin/.msCoverageSourceRootsMapping_OpenRA.Test"]:
            self.assertTrue(name_hits(path), path)

    def test_pdb_is_forbidden_by_extension_not_by_name_rule(self):
        self.assertTrue(reasons("mods/cameo/OpenRA.Mods.Cameo.pdb"))
        self.assertEqual(name_hits("mods/cameo/OpenRA.Mods.Cameo.pdb"), [])

    def test_game_assets_and_plain_configs_are_exempt_from_the_name_rule(self):
        for path in ["mods/cameo/sequences/latest.png", "mods/cameo/audio/contest.wav",
                     "mods/cameo/rules/testudo.yaml", "mods/cameo/maps/x/map.bin",
                     "mods/cameo/chrome/moqup.png", "mods/cameo/test.config", "engine/bin/OpenRA.exe.config"]:
            self.assertEqual(name_hits(path), [], path)
        self.assertEqual(name_hits("engine/bin/OpenRA.exe.config"), [])

    def test_mscoverage_metadata_without_a_test_word_is_not_a_name_hit(self):
        self.assertEqual(name_hits("engine/bin/coverage.msCoverage.xml"), [])

    def test_name_rule_does_not_apply_to_directories(self):
        self.assertEqual(reasons("mods/cameo/test/", True), [])

    def test_allowlisted_sequence_entry_is_not_a_name_hit_and_has_a_reason(self):
        self.assertTrue(v.NAME_RULE_ALLOWLIST["mods/cameo/sequences/test.yaml"].strip())
        self.assertEqual(reasons("mods/cameo/sequences/test.yaml"), [])


class DevAssemblyTests(unittest.TestCase):
    def test_dev_assembly_filename_is_rejected_anywhere(self):
        self.assertTrue(any("dev assembly" in r for r in reasons("engine/bin/OpenRA.Mods.Cameo.Dev.dll")))
        self.assertTrue(any("dev assembly" in r for r in reasons("mods/cameo/OpenRA.Mods.Cameo.Dev.pdb")))
        self.assertTrue(any("dev assembly" in r for r in reasons("engine/bin/openra.mods.cameo.dev.exe")))

    def test_generic_dev_dll_is_rejected(self):
        self.assertTrue(any("dev assembly" in r for r in reasons("engine/bin/Some.Other.Dev.dll")))

    def test_dev_folder_and_rules_dev_still_rejected(self):
        self.assertTrue(reasons("OpenRA.Mods.Cameo.Dev/x.txt"))
        self.assertTrue(reasons("mods/cameo/rules/dev/x.yaml"))


class EngineSubtreeTests(unittest.TestCase):
    def test_stock_trees_other_than_the_allowlist_are_rejected(self):
        for path in ["engine/mods/ra/rules/x.yaml", "engine/mods/d2k/fluent/x.ftl",
                     "engine/mods/cnc/rules/x.yaml", "engine/mods/ts/rules/x.yaml", "engine/mods/all/mod.yaml",
                     "engine/mods/cnc-content/x.png", "engine/mods/ts-content/x.png", "engine/mods/readme.txt"]:
            self.assertTrue(any("engine/mods subtree" in r for r in reasons(path)), path)
        self.assertTrue(any("engine/mods subtree" in r for r in reasons("engine/mods/ra/", True)))

    def test_allowlisted_engine_paths_pass(self):
        for path in ["engine/mods/cnc/fluent/x.ftl", "engine/mods/ts/fluent/x.ftl",
                     "engine/mods/common/mod.yaml", "engine/mods/common-content/x.png"]:
            self.assertFalse(any("engine/mods subtree" in r for r in reasons(path)), path)

    def test_container_directories_pass(self):
        for path in ["engine/mods/", "engine/mods/cnc/", "engine/mods/ts/"]:
            self.assertEqual(reasons(path, True), [], path)


class RequiredEntryTests(unittest.TestCase):
    def test_complete_package_has_no_missing_entries(self):
        self.assertEqual(v.missing_required(GOOD_FILES), [])

    def test_launcher_config_exe_only_zip_is_missing_shaders_common_and_cameo(self):
        missing = v.missing_required({"launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe"})
        self.assertIn("mods/cameo/mod.yaml", missing)
        self.assertIn("engine/glsl/ (at least one file entry)", missing)
        self.assertIn("engine/mods/common/ (at least one file entry)", missing)

    def test_empty_glsl_directory_entry_does_not_satisfy_the_shader_prefix(self):
        # The caller passes FILE entries only, so an empty engine/glsl/ directory never reaches this set.
        files = GOOD_FILES - {"engine/glsl/combined.frag"}
        self.assertIn("engine/glsl/ (at least one file entry)", v.missing_required(files))

    def test_runtime_assemblies_are_required(self):
        self.assertIn("engine/bin/OpenRA.Game.dll", v.missing_required(GOOD_FILES - {"engine/bin/OpenRA.Game.dll"}))
        self.assertIn("engine/bin/OpenRA.Mods.Cameo.dll",
                      v.missing_required(GOOD_FILES - {"engine/bin/OpenRA.Mods.Cameo.dll"}))

    def test_stock_fluent_and_cameo_bits_are_required(self):
        self.assertIn("engine/mods/cnc/fluent/ (at least one file entry)",
                      v.missing_required(GOOD_FILES - {"engine/mods/cnc/fluent/x.ftl"}))
        self.assertIn("engine/mods/ts/fluent/ (at least one file entry)",
                      v.missing_required(GOOD_FILES - {"engine/mods/ts/fluent/x.ftl"}))
        self.assertIn("mods/cameo/bits/ (at least one file entry)",
                      v.missing_required(GOOD_FILES - {"mods/cameo/bits/x.shp"}))

    def test_fluent_and_common_content_are_each_required(self):
        self.assertIn("engine/mods/common/fluent/ (at least one file entry)",
                      v.missing_required(GOOD_FILES - {"engine/mods/common/fluent/x.ftl"}))
        self.assertIn("engine/mods/common-content/ (at least one file entry)",
                      v.missing_required(GOOD_FILES - {"engine/mods/common-content/x.png"}))


class MixedCaseStockTreeTests(unittest.TestCase):
    """Pin for the Sol/Leader FIX_STATIC on 04: Windows treats Engine/Mods/RA and engine/mods/ra as one path."""

    def test_mixed_case_stock_tree_is_rejected_beside_valid_required_entries(self):
        # The required set is complete and lowercase; the stock file is mixed case.
        self.assertEqual(v.missing_required(GOOD_FILES), [])
        stock = "Engine/Mods/RA/mod.yaml"
        self.assertTrue(any("engine/mods subtree" in r for r in reasons(stock)), stock)
        self.assertTrue(any("engine/mods subtree" in r for r in reasons("ENGINE/MODS/ra/rules/x.yaml")))
        self.assertTrue(any("engine/mods subtree" in r for r in reasons("Engine/Mods/D2k/", True)))

    def test_mixed_case_allowlisted_tree_still_passes(self):
        for path in ["Engine/Mods/Common/mod.yaml", "ENGINE/MODS/CNC/FLUENT/x.ftl", "Engine/Mods/TS/Fluent/x.ftl"]:
            self.assertFalse(any("engine/mods subtree" in r for r in reasons(path)), path)

    def test_double_slash_dot_and_dotdot_segments_are_ambiguous(self):
        for path in ["engine//mods/ra/x.yaml", "engine/mods/./ra/x.yaml", "engine/mods/../mods/ra/x.yaml",
                     "engine/mods/cnc/fluent/../../ra/x.yaml"]:
            self.assertTrue(any("ambiguous path component" in r for r in reasons(path)), path)

    def test_trailing_space_dot_and_colon_are_ambiguous(self):
        for path in ["engine/mods/ra/x.yaml.", "engine/mods/cnc/fluent/x.ftl ", "engine/mods/c:/x.yaml",
                     "mods/cameo/rules/ai.yaml.."]:
            self.assertTrue(any("ambiguous" in r for r in reasons(path)), path)

    def test_clean_directory_marker_is_not_ambiguous(self):
        self.assertEqual(v.ambiguous_reason("engine/mods/cnc/fluent/"), None)
        self.assertEqual(v.ambiguous_reason("engine/mods/"), None)
        self.assertEqual(v.ambiguous_reason("mods/cameo/rules/ai.yaml"), None)


class OtherRulesUnchangedTests(unittest.TestCase):
    def test_forbidden_folder_extension_and_dot_folder_still_apply(self):
        self.assertTrue(reasons("tools/x.txt"))
        self.assertTrue(reasons("engine/tools.py"))
        self.assertTrue(reasons("mods/cameo/notes.log"))
        self.assertTrue(reasons("a/.git/config"))

    def test_clean_package_paths_pass(self):
        for path in ["launch-game.cmd", "mod.config", "engine/bin/OpenRA.exe", "engine/glsl/shader.glsl",
                     "mods/cameo/rules/ai.yaml", "mods/cameo/mod.yaml"]:
            self.assertEqual(reasons(path), [], path)


if __name__ == "__main__":
    unittest.main()
