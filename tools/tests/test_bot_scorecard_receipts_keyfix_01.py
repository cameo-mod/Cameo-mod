"""Static successor for the scorecard's DEV launch dependency and legacy config."""
import re
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
with patch.object(sys, "path", [str(ROOT / "tools/ai"), *sys.path]):
    import bot_scorecard as bs


def source(relative):
    return (ROOT / relative).read_text(encoding="utf-8-sig")


class ScorecardKeyFix01Tests(unittest.TestCase):
    def test_active_dev_dependency_and_legacy_config(self):
        dependency = bs.load_config(bs.DEFAULT_CONFIG)["runtime_dependencies"]["bot_decision_log"]
        settings = source("OpenRA.Mods.Cameo/CameoDebugSettings.cs")
        node = re.search(r'YamlNode\("(\w+)"', settings)
        self.assertIsNotNone(node)
        self.assertEqual(node.group(1), "CameoDebug")
        sink = source("OpenRA.Mods.Cameo.Dev/BotDecisionLogSinkDev.cs")
        field = re.search(r"GetSettings<CameoDebugSettings>\(\)\?\.(\w+)", sink)
        self.assertIsNotNone(field)
        self.assertEqual(field.group(1), "BotDecisionLog")
        self.assertIn("public bool BotDecisionLog", settings)
        expected = f"{node.group(1)}.{field.group(1)}=True"
        self.assertEqual(dependency, {"ablation": "bot_decision_log", "dev_launch_arg": expected,
                                      "enabled_sink_required": True})

        installer = source("OpenRA.Mods.Cameo.Dev/CameoDevLogSinkInstaller.cs")
        self.assertLess(installer.index("BotDecisionLogSinkDev.Capture("),
                        installer.index("BotDecisionLogSinkDev.TryStart("))
        self.assertIn("!CameoTelemetry.Enabled(world)", sink)
        launcher = source("tools/dev/launch_dev.ps1")
        forwarding = launcher[launcher.index("$launchArgs = @("):launcher.index("$proc = Start-Process")]
        patterns = re.findall(r"\$GameArgs\s+-notmatch\s+'([^']+)'", forwarding, re.IGNORECASE)
        self.assertEqual(len(patterns), 1)
        # PowerShell -notmatch is case insensitive. This filter uses a shared regex subset.
        excluded = re.compile(patterns[0], re.IGNORECASE)
        for legacy in ("Cameo.BotDecisionLog=True", "cameo.botdecisionlog=0", "CAMEO.BOTDECISIONLOG=False"):
            self.assertRegex(legacy, excluded)
        self.assertNotRegex(dependency["dev_launch_arg"], excluded)
        self.assertNotRegex(expected.lower(), excluded)
        self.assertEqual(bs.parse_yaml("version: 1\nskip_ticks: 10\n"), {"version": 1, "skip_ticks": 10})
