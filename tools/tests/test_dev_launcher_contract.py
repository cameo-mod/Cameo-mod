"""DEV-ASM-01 contract: the DEV launcher, the C1/C2 checks and the release side. Text-level only (no build, no launch)."""
import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def text(relative):
    return (ROOT / relative).read_text(encoding="utf-8")


class DevLauncherContractTests(unittest.TestCase):
    def test_launcher_builds_the_dev_entry_point_and_starts_the_dev_mod(self):
        cmd = text("launch-dev.cmd")
        self.assertIn("tools\\dev\\launch_dev.ps1", cmd)
        ps1 = text("tools/dev/launch_dev.ps1")
        for needle in ("CameoDev.proj", "-p:CameoDevLogging=true", "-p:TargetPlatform=win-x64", "Game.Mod=cameo-dev",
                       "Cameo.BotDecisionLog=True", "check_dev_assembly.ps1", "CameoOfficialPackaging", "artifacts\\dev-bin"):
            self.assertIn(needle, ps1, needle)
        self.assertNotIn("launch-game.cmd", ps1)
        self.assertNotIn('Join-Path $root "engine\\bin', ps1)
        self.assertNotIn('Join-Path $bin "engine', ps1)

    def test_c1_checks_the_assembly_the_manifest_and_the_release_manifest(self):
        c1 = text("tools/dev/check_dev_assembly.ps1")
        for needle in ("OpenRA.Mods.Cameo.Dev.dll", "mods\\$Mod\\mod.yaml", "^Assemblies:", "rules/dev/logging", "mods\\cameo\\mod.yaml", "slow_cap", '"glsl"', "*.vert", '"VERSION"'):
            self.assertIn(needle, c1, needle)

    def test_dev_bin_carries_what_the_engine_loads_from_its_engine_dir(self):
        # The launch uses artifacts/dev-bin as the EngineDir; the engine reads <EngineDir>/glsl (no fallback) and <EngineDir>/VERSION.
        proj = text("CameoDev.proj")
        for needle in ("engine/glsl/**/*", "$(CameoDevOutputPath)glsl/", "engine/VERSION", "The engine glsl folder or VERSION file is missing."):
            self.assertIn(needle, proj, needle)
        self.assertIn("The DEV entry point requires CameoDevLogging=true.", proj)

    def test_c2_marker_is_the_same_string_in_the_dev_assembly_and_the_boot_gate(self):
        source = text("OpenRA.Mods.Cameo.Dev/CameoDevLogSinkInstaller.cs")
        match = re.search(r'DevAssemblyLoadedMarker = "([^"]+)";', source)
        self.assertIsNotNone(match)
        self.assertIn(match.group(1), text("tools/boot_gate.ps1"))
        self.assertIn('Log.Write("debug", DevAssemblyLoadedMarker', source)
        before_start_flight = source.index("DevAssemblyLoadedMarker + ") < source.index("sink.StartFlight(world);")
        self.assertTrue(before_start_flight, "the marker is written before any early return in WorldLoaded")

    def test_boot_gate_default_mod_is_still_the_release_mod(self):
        gate = text("tools/boot_gate.ps1")
        self.assertIn('[string]$Mod = "cameo"', gate)
        self.assertIn('"Game.Mod=cameo", "Engine.EngineDir=.."', gate)
        self.assertIn("check_dev_assembly.ps1", gate)

    def test_release_side_never_names_the_dev_launcher_or_the_dev_mod(self):
        self.assertNotIn("cameo-dev", text("mods/cameo/mod.yaml"))
        self.assertNotIn("launch-dev", text("packaging/functions.sh"))
        self.assertNotIn("OpenRA.Mods.Cameo.Dev", text("mods/cameo/mod.yaml"))
        self.assertIn("assert_no_dev_content", text("packaging/functions.sh"))


if __name__ == "__main__":
    unittest.main()
