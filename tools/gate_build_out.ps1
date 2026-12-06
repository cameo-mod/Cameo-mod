# BUILD-OUT-01: gate build and focused test run that write to a per-worktree output root.
#
# Why: OpenRA.Mods.Cameo.Test imports engine/Directory.Build.props, which sets OutputPath to
# $(EngineRootPath)/bin, and the test project sets EngineRootPath=../engine. Through the engine
# junction, every worktree therefore writes its test DLLs, engine DLLs and source/ copies into the
# one shared engine/bin. A command-line global property overrides the project-level assignment, so
# passing -p:OutputPath=<per-worktree root>/bin/ moves all output with no edit to any project or
# pinned file. EngineRootPath is NOT overridden: the mod projects take their engine ProjectReferences
# from $(EngineRootPath)/..., so overriding it breaks the source references (first attempt failed).
# Object directories stay per project as before; only outputs move.
#
# Usage (sequential, one at a time):
#   powershell -NoProfile -File tools\gate_build_out.ps1 -Mode build
#   powershell -NoProfile -File tools\gate_build_out.ps1 -Mode test -Filter "FullyQualifiedName~ProdBusy02Test"
# Test mode runs --no-build against the same output root, so build first with the same root.
param(
	[ValidateSet('build', 'test')]
	[string] $Mode = 'build',
	[string] $Filter = '',
	[string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$worktreeName = Split-Path -Leaf $repo
# Per-worktree root INSIDE the worktree, so the tests that walk up from AppContext.BaseDirectory
# to find mod.config (64 test files) still reach the repo root. Untracked; ignored via the
# repository's info/exclude (see below). An output root outside the repo broke those walk-ups.
$outRoot = Join-Path $repo '_gate_out'
$outRoot = $outRoot -replace '\\', '/'
$excludeFile = (git -C $repo rev-parse --path-format=absolute --git-path info/exclude).Trim()
if (-not (Test-Path -LiteralPath $excludeFile)) { New-Item -ItemType File -Force -Path $excludeFile | Out-Null }
if (-not (Select-String -LiteralPath $excludeFile -Pattern '^/?_gate_out/?$' -Quiet)) { Add-Content -LiteralPath $excludeFile -Value '/_gate_out/' }

# One gate build at a time: a named mutex, not waited on. This covers gate-script runs only; it does
# not stop builds started by other seats. Fail fast if another gate run holds it.
$gateMutex = New-Object System.Threading.Mutex($false, 'Global\CameoGateBuildOut01')
if (-not $gateMutex.WaitOne(0)) { throw 'another gate build/test (BUILD-OUT-01 mutex) is running; wait and retry' }
$project = Join-Path $repo 'OpenRA.Mods.Cameo.Test\OpenRA.Mods.Cameo.Test.csproj'

$sha = (git -C $repo rev-parse --short=8 HEAD).Trim()
$dirty = @(git -C $repo status --porcelain).Count
$bin = "$outRoot/bin/"
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null
Write-Host "GATE-SOURCE worktree=$worktreeName sha8=$sha dirty_entries=$dirty"
Write-Host "GATE-OUTPUT bin=$bin"

$env:DOTNET_ROLL_FORWARD = 'LatestMajor'
Push-Location $repo
try {
	if ($Mode -eq 'build') {
		& dotnet build $project -c $Configuration -nodeReuse:false -p:UseSharedCompilation=false "-p:OutputPath=$bin"
		if ($LASTEXITCODE -ne 0) { throw "gate build failed with exit code $LASTEXITCODE" }
	} else {
		$testArgs = @('test', $project, '-c', $Configuration, '--no-build', "-p:OutputPath=$bin")
		if ($Filter -ne '') { $testArgs += @('--filter', $Filter) }
		& dotnet @testArgs
		if ($LASTEXITCODE -ne 0) { throw "gate test failed with exit code $LASTEXITCODE" }
	}
} finally {
	Pop-Location
	$gateMutex.ReleaseMutex()
	$gateMutex.Dispose()
}
