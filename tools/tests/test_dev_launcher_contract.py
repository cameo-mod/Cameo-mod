"""DEV-ASM-01 contract: the DEV launcher, the C1/C2 checks and the release side. Isolated launcher checks (no build, no launch)."""
import os
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def text(relative):
    return (ROOT / relative).read_text(encoding="utf-8")


class DevLauncherContractTests(unittest.TestCase):
    @unittest.skipUnless(os.name == "nt", "requires Windows PowerShell")
    def test_decision_log_defaults_on_and_respects_override(self):
        launcher = text("tools/dev/launch_dev.ps1")
        fragment = launcher[launcher.index("$launchArgs = @("):launcher.index("$proc = Start-Process")]
        self.assertNotIn("Start-Process", fragment)
        for flag in ("", "Cameo.BotDecisionLog=False", "cameo.botdecisionlog=0", "Cameo.BotDecisionLog=1"):
            with self.subTest(flag=flag):
                args = ["Test.Other=True"] + ([flag] if flag else [])
                script = "$bin='test'; $SupportDir=''; $GameArgs=@(" + ",".join(map(repr, args)) + ")\n"
                result = subprocess.run(
                    ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script + fragment + "\n$launchArgs"],
                    capture_output=True, check=True, text=True, timeout=10)
                lines = result.stdout.splitlines()
                self.assertIn("Test.Other=True", lines)
                self.assertEqual([x for x in lines if x.lower().startswith("cameo.botdecisionlog=")],
                                 [flag or "Cameo.BotDecisionLog=True"])

    @unittest.skipUnless(os.name == "nt", "requires cmd.exe")
    def test_standard_notice_handles_quoted_config_and_overrides(self):
        launcher = text("launch-game.cmd")
        # Run only config parsing and the notice, never the engine command.
        prefix = launcher.split("set TEMPLATE_LAUNCHER=", 1)[0]
        notice = next(line for line in launcher.splitlines() if "echo [Cameo]" in line)
        self.assertNotIn("OpenRA.exe", prefix + notice)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "notice.cmd").write_text(prefix + notice + "\nexit /b 0\n", encoding="ascii")
            (root / "mod.config").write_text('MOD_ID="cameo"\n', encoding="ascii")
            dev = root / "launch-dev.cmd"
            dev.touch()
            for override, available, expected in [(None, True, True), ("CAMEO", True, True),
                                                   ('"cameo-dev"', True, False), ("cameo", False, False)]:
                with self.subTest(override=override, available=available):
                    if override:
                        (root / "user.config").write_text(f"MOD_ID={override}\n", encoding="ascii")
                    if not available:
                        dev.unlink()
                    result = subprocess.run(["cmd.exe", "/d", "/c", "notice.cmd"], cwd=root,
                                            capture_output=True, text=True, timeout=5)
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual("cannot record AI decision logs" in result.stdout, expected)
                    if expected:
                        self.assertIn("launch-dev.cmd", result.stdout)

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

    def test_launcher_starts_the_built_game(self):
        # A lost space once made "Start-Process-FilePath": no such command, no game, and the script still said "started".
        self.assertIn('\n$proc = Start-Process -FilePath (Join-Path $bin "OpenRA.exe") ', text("tools/dev/launch_dev.ps1"))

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
