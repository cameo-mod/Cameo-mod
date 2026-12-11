# Check C1 (DEV-ASM-01): static proof that a DEV bin folder carries the DEV assembly and the cameo-dev manifest that loads it.
# No build, no launch. Used by tools\dev\launch_dev.ps1 and tools\boot_gate.ps1 -Mod cameo-dev, and fine to run by hand:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\dev\check_dev_assembly.ps1 -BinDir <tree>\artifacts\dev-bin
# Exit 0 = PASS, 1 = FAIL. Every line starts with "C1 ok:" or "C1 FAIL:".
param([Parameter(Mandatory = $true)][string]$BinDir, [string]$Mod = "cameo-dev")

$script:fail = 0
function Report([bool]$ok, [string]$text) {
	if ($ok) { Write-Output "C1 ok: $text" } else { Write-Output "C1 FAIL: $text"; $script:fail++ }
}

$dll = Join-Path $BinDir "OpenRA.Mods.Cameo.Dev.dll"
Report ((Test-Path $dll) -and ((Get-Item $dll).Length -gt 0)) "OpenRA.Mods.Cameo.Dev.dll is next to OpenRA.exe ($dll)"
Report (Test-Path (Join-Path $BinDir "OpenRA.exe")) "OpenRA.exe is in the same folder"

# The launch uses this folder as the EngineDir: the engine loads shaders from <EngineDir>\glsl (no fallback) and reads <EngineDir>\VERSION.
$glsl = Join-Path $BinDir "glsl"
Report ((Test-Path $glsl) -and (@(Get-ChildItem $glsl -Filter "*.vert" -ErrorAction SilentlyContinue).Count -gt 0)) "glsl\*.vert shaders are in the EngineDir ($glsl)"
Report (Test-Path (Join-Path $BinDir "VERSION")) "VERSION is in the EngineDir"

$manifest = Join-Path $BinDir "mods\$Mod\mod.yaml"
$text = ""
if (Test-Path $manifest) { $text = Get-Content $manifest -Raw }
Report ($text.Length -gt 0) "mods\$Mod\mod.yaml exists ($manifest)"
$assemblies = @($text -split "`n" | Where-Object { $_ -match '^Assemblies:' } | Select-Object -First 1)
Report (($assemblies.Count -gt 0) -and ($assemblies[0] -match 'OpenRA\.Mods\.Cameo\.Dev\.dll')) "the Assemblies line of the $Mod manifest lists OpenRA.Mods.Cameo.Dev.dll"
Report ($text -match 'rules/dev/logging\.yaml') "the $Mod manifest includes rules/dev/logging.yaml"

# The release manifest next to it must stay free of the DEV assembly (the release side is never changed by DEV-ASM-01).
$release = Join-Path $BinDir "mods\cameo\mod.yaml"
if (Test-Path $release) {
	Report (-not ((Get-Content $release -Raw) -match 'OpenRA\.Mods\.Cameo\.Dev\.dll')) "the release manifest mods\cameo\mod.yaml does not name the DEV assembly"
}

# The existing playtest check: the DEV compile symbol is in the main assembly (UTF-16 string "slow_cap").
$main = Join-Path $BinDir "OpenRA.Mods.Cameo.dll"
if (Test-Path $main) {
	$latin = [System.Text.Encoding]::GetEncoding(28591)
	$haystack = $latin.GetString([System.IO.File]::ReadAllBytes($main))
	$needle = $latin.GetString([System.Text.Encoding]::Unicode.GetBytes("slow_cap"))
	Report ($haystack.IndexOf($needle, [System.StringComparison]::Ordinal) -ge 0) "slow_cap (UTF-16) is in OpenRA.Mods.Cameo.dll"
} else {
	Report $false "OpenRA.Mods.Cameo.dll is in the bin folder"
}

if ($script:fail -gt 0) { Write-Output "C1 FAIL ($script:fail check(s))"; exit 1 }
Write-Output "C1 PASS"
exit 0
