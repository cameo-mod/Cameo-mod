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
$stamp = Join-Path $bin "cameo-dev-build.txt"
Set-Location $root

# Build identity for the DEV logs. Every helper returns empty when it cannot tell; nothing is guessed and nothing stops the launch.
# The commit of a git checkout (a worktree too), with "-dirty" when it has changes; empty without git or a repository.
function Get-CommitId([string]$repo) {
	try {
		if (-not (Test-Path (Join-Path $repo ".git")) -or -not (Get-Command git -ErrorAction SilentlyContinue)) { return "" }
		$sha = "$(& git -C $repo rev-parse HEAD)"
		if ($LASTEXITCODE -ne 0 -or $sha -notmatch '^[0-9a-f]{40}$') { return "" }
		$changes = & git -C $repo status --porcelain
		if ($LASTEXITCODE -ne 0) { return "" }
		if ($changes) { return "$sha-dirty" }
		return $sha
	} catch { return "" }
}

function Get-Sha256Hex([byte[]]$bytes) {
	-join ([Security.Cryptography.SHA256]::Create().ComputeHash($bytes) | ForEach-Object { $_.ToString("x2") })
}

# SHA-256 of the "<sha256>  <dll>" list of the five game binaries in $bin (the same recipe as the build 5 start script).
function Get-BinDigest {
	try {
		$list = foreach ($dll in "OpenRA.Game.dll", "OpenRA.Mods.Common.dll", "OpenRA.Mods.CA.dll", "OpenRA.Mods.Cameo.dll", "OpenRA.Mods.Cameo.Dev.dll") {
			"$(Get-Sha256Hex ([IO.File]::ReadAllBytes((Join-Path $bin $dll))))  $dll"
		}
		return Get-Sha256Hex ([Text.Encoding]::UTF8.GetBytes(($list -join "`n") + "`n"))
	} catch { return "" }
}

# Fingerprint of the built tree: the binaries plus path, size and time of every staged yaml file. A build made another way changes it.
function Get-StageMark([string]$digest) {
	try {
		if (-not $digest) { return "" }
		$files = Get-ChildItem -LiteralPath (Join-Path $bin "mods") -Recurse -File -Filter *.yaml -ErrorAction Stop |
			ForEach-Object { "$($_.FullName.Substring($bin.Length))|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" } | Sort-Object
		return Get-Sha256Hex ([Text.Encoding]::UTF8.GetBytes("$digest`n" + ($files -join "`n")))
	} catch { return "" }
}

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
	# The build stamp names the commits of the binaries in $bin: removed before a build, written after a successful one.
	if (Test-Path -LiteralPath $stamp) { Remove-Item -LiteralPath $stamp -Force -ErrorAction SilentlyContinue }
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
	$ids = @()
	$mod = Get-CommitId $root
	$engine = Get-CommitId (Join-Path $root "engine")
	# A fetched engine (no checkout) names its commit in VERSION; a checkout git cannot read stays unnamed.
	if (-not $engine -and -not (Test-Path (Join-Path $root "engine\.git"))) {
		$fetched = "$(Get-Content -LiteralPath (Join-Path $root "engine\VERSION") -TotalCount 1 -ErrorAction SilentlyContinue)".Trim()
		if ($fetched -match '^[0-9a-f]{40}$') { $engine = $fetched }
	}
	if ($mod) { $ids += "Cameo.ModSha=$mod" }
	if ($engine) { $ids += "Cameo.EngineSha=$engine" }
	$mark = Get-StageMark (Get-BinDigest)
	if ($mark -and $ids.Count) { Set-Content -LiteralPath $stamp -Value (@("Build.Mark=$mark") + $ids) -Encoding ascii -ErrorAction SilentlyContinue }
}

& (Join-Path $PSScriptRoot "check_dev_assembly.ps1") -BinDir $bin
if ($LASTEXITCODE -ne 0) {
	Write-Output "NOT LAUNCHING: check C1 failed (the DEV assembly is not built or not listed). Run launch-dev.cmd without -NoBuild."
	exit 1
}
if ($CheckOnly) { exit 0 }

# build_sha256 of the learn-end record: the hash of the binaries about to start, else unset (never one inherited from the shell).
$digest = Get-BinDigest
if ($digest) { $env:CAMEO_LEARN_BUILD_SHA256 = $digest }
else { Remove-Item Env:CAMEO_LEARN_BUILD_SHA256 -ErrorAction SilentlyContinue }
# The stamp's commits count only while the tree is still the one that build made.
$stampIds = @()
$mark = Get-StageMark $digest
$stampLines = @(Get-Content -LiteralPath $stamp -ErrorAction SilentlyContinue)
if ($mark -and $stampLines -contains "Build.Mark=$mark") { $stampIds = $stampLines }

$launchArgs = @(
	"Game.Mod=cameo-dev",
	"Engine.EngineDir=`"$bin`"",
	"Engine.ModSearchPaths=`"$bin\mods`""
)
if ($SupportDir) { $launchArgs += "Engine.SupportDir=`"$SupportDir`"" }
$launchArgs += @($GameArgs -notmatch '^Cameo\.BotDecisionLog=')
# mod_sha / engine_sha of the decision log header, from the stamp of the last successful build; ids the caller passed win.
# No usable stamp adds nothing, and the header says missing_arg.
foreach ($line in $stampIds) {
	if ($line -match '^(Cameo\.(Mod|Engine)Sha=)[0-9a-f]{40}(-dirty)?$') {
		$key = $Matches[1]
		if (-not ($launchArgs -like "$key*")) { $launchArgs += $line }
	}
}
$proc = Start-Process -FilePath (Join-Path $bin "OpenRA.exe") -WorkingDirectory $bin -PassThru -ArgumentList $launchArgs
$logs = if ($SupportDir) { Join-Path $SupportDir "Logs" } else { Join-Path $env:APPDATA "OpenRA\Logs" }
Write-Output "started OpenRA.exe PID=$($proc.Id) mod=cameo-dev from $bin ; DEV logs: $logs"
exit 0
