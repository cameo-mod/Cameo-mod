"""Static successor for the two launch flag tests in test_dev_launcher_contract.py."""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def source(name):
    return (ROOT / name).read_text(encoding="utf-8-sig")


def test_checkbox_is_the_dev_decision_switch():
    settings = source("OpenRA.Mods.Cameo/CameoDebugSettings.cs")
    assert "#if CAMEO_DEV_LOGGING\n\t\tpublic bool BotDecisionLog = true;\n#else\n\t\tpublic bool BotDecisionLog = false;\n#endif" in settings
    advanced = source("OpenRA.Mods.Cameo/Widgets/Logic/CameoAdvancedSettingsLogic.cs")
    assert 'BindCheckboxPref(panel, "BOTDECISIONLOG_CHECKBOX", cameoDebugSettings, "BotDecisionLog")' in advanced
    assert 'Get("BOTDECISIONLOG_CHECKBOX_CONTAINER").Parent.Visible = false;' in advanced
    sink = source("OpenRA.Mods.Cameo.Dev/BotDecisionLogSinkDev.cs")
    assert "GetSettings<CameoDebugSettings>()?.BotDecisionLog != true" in sink
    assert "Cameo.BotDecisionLog" not in sink
    assert 'Manifest.Id == "cameo-dev"' in source("OpenRA.Mods.Cameo/Traits/BotDecisionLogInstaller.cs")


def test_launch_and_package_contract():
    launcher = source("tools/dev/launch_dev.ps1")
    assert "tools\\dev\\launch_dev.ps1" in source("launch-dev.cmd")
    for fragment in ("CameoDev.proj", "-p:CameoDevLogging=true", "-p:TargetPlatform=win-x64",
                     "Game.Mod=cameo-dev", "check_dev_assembly.ps1", "CameoOfficialPackaging",
                     "artifacts\\dev-bin", "--version", "$LASTEXITCODE -eq 0"):
        assert fragment in launcher
    assert "launch-game.cmd" not in launcher
    assert 'Join-Path $root "engine\\bin' not in launcher
    assert 'Join-Path $bin "engine' not in launcher
    package = source("tools/dev/package_playtest.ps1")
    for fragment in ("win-x64", "linux-x64", "osx-x64", "osx-arm64", "SelfContained=true",
                     "CameoDevLogging=true", "CameoOfficialPackaging", "StageDevContent",
                     "MAIN_MENU BOTDECISIONLOG_CHECKBOX=ON", "SHA256SUMS", "README_PLAYTEST.txt"):
        assert fragment in package
    for script in (launcher, package, source("launch-dev.cmd")):
        assert "cameo.botdecisionlog=" not in script.lower()
    for name in ("windows", "unix"):
        script = package.split("$" + name + " = @'\n", 1)[1].split("\n'@", 1)[0]
        assert "Game.Mod=cameo-dev" in script
        for forbidden in ("python", "dotnet", "msbuild", "launch-dev"):
            assert forbidden not in script.lower()
