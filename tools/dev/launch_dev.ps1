# USER-facing DEV launcher (DEV-ASM-01); use it through launch-dev.cmd at the repo root.
# 1. Builds the DEV entry point CameoDev.proj (the same restore and build flags the gate chain uses) into artifacts\dev-bin.
# 2. Runs check C1 (tools\dev\check_dev_assembly.ps1): the DEV assembly and the cameo-dev manifest must be there.
# 3. Starts artifacts\dev-bin\OpenRA.exe detached with Game.Mod=cameo-dev (the generated manifest that loads OpenRA.Mods.Cameo.Dev.dll and
#    rules/dev/logging.yaml) and the saved Advanced logging preference, then exits. The console is only needed while building.
# Never used for release builds or packaging (it refuses when CameoOfficialPackaging=true). Does not touch engine\bin or the release manifest.
param(
	[switch]$NoBuild,
	[switch]$CheckOnly,
	[string]$SupportDir = "",
	[string[]]$GameArgs = @()
)

$root = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$bin = Join-Path $root "artifacts\dev-bin"
Set-Location $root

if ($env:CameoOfficialPackaging -eq "true") {
	Write-Output "ABORT: CameoOfficialPackaging=true; the DEV launcher is never used for official packaging."
	exit 2
}

if (-not $NoBuild -and -not $CheckOnly) {
	if (-not (Test-Path (Join-Path $root "engine\mods\common"))) {
		Write-Output "ABORT: engine\mods\common is missing; this tree has no engine folder, so it cannot build."
		exit 2
	}
	$python = Get-Command python -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
	$pythonOK = $false
	if ($python) {
		try {
			$version = & $python.Source --version 2>&1
			$pythonOK = ($LASTEXITCODE -eq 0 -and "$version" -match '^Python 3\.')
		} catch { $pythonOK = $false }
	}
	if (-not $pythonOK) {
		Write-Output "ABORT: python --version must report Python 3. Check PATH and the Windows Store alias. Playtesters should use Start Cameo Playtest.cmd in the prebuilt folder."
		exit 2
	}
	New-Item -ItemType Directory -Force (Join-Path $root "artifacts") | Out-Null
	$log = Join-Path $root "artifacts\launch-dev-build.log"
	$restoreList = @(
		"CameoMod.sln",
		"OpenRA.Mods.Cameo.Dev/OpenRA.Mods.Cameo.Dev.csproj",
		"engine/OpenRA.Launcher/OpenRA.Launcher.csproj",
		"engine/OpenRA.Server/OpenRA.Server.csproj",
		"engine/OpenRA.Platforms.Default/OpenRA.Platforms.Default.csproj"
	)
	"launch-dev build $(Get-Date -Format s)" | Out-File $log -Encoding ascii
	foreach ($project in $restoreList) {
		Write-Output "restore $project"
		cmd.exe /c "dotnet restore $project -nodeReuse:false -p:CameoDevLogging=true -p:TargetPlatform=win-x64 --nologo >> `"$log`" 2>&1"
		if ($LASTEXITCODE -ne 0) { Write-Output "BUILD FAILED in restore $project (rc=$LASTEXITCODE); see $log"; exit 1 }
	}
	Write-Output "build CameoDev.proj (DEV, win-x64) ..."
	cmd.exe /c "dotnet build CameoDev.proj -p:CameoDevLogging=true -p:TargetPlatform=win-x64 -nodeReuse:false -p:UseSharedCompilation=false --nologo >> `"$log`" 2>&1"
	if ($LASTEXITCODE -ne 0) { Write-Output "BUILD FAILED (rc=$LASTEXITCODE); tail of $log :"; Get-Content $log -Tail 20; exit 1 }
	Write-Output "build ok ($log)"
}

& (Join-Path $PSScriptRoot "check_dev_assembly.ps1") -BinDir $bin
if ($LASTEXITCODE -ne 0) {
	Write-Output "NOT LAUNCHING: check C1 failed (the DEV assembly is not built or not listed). Run launch-dev.cmd without -NoBuild."
	exit 1
}
if ($CheckOnly) { exit 0 }

$launchArgs = @(
	"Game.Mod=cameo-dev",
	"Engine.EngineDir=`"$bin`"",
	"Engine.ModSearchPaths=`"$bin\mods`""
)
if ($SupportDir) { $launchArgs += "Engine.SupportDir=`"$SupportDir`"" }
$launchArgs += @($GameArgs -notmatch '^Cameo\.BotDecisionLog=')
$proc = Start-Process -FilePath (Join-Path $bin "OpenRA.exe") -WorkingDirectory $bin -PassThru -ArgumentList $launchArgs
$logs = if ($SupportDir) { Join-Path $SupportDir "Logs" } else { Join-Path $env:APPDATA "OpenRA\Logs" }
Write-Output "started OpenRA.exe PID=$($proc.Id) mod=cameo-dev from $bin ; DEV logs: $logs"
exit 0
