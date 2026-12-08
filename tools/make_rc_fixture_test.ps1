# MAKE-RC-02: exit-code tests for make.ps1 with fake tools. No real build, no engine, no game.
#
# Each case builds a throw-away mod folder under %TEMP% (fake solution, fake engine with make.cmd, fake dotnet.cmd / luac.cmd on a
# minimal PATH), runs a copy of this repository's make.ps1 in it, and compares the exit code with the expected one.
#
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\make_rc_fixture_test.ps1
# Exit code 0 = every case as expected; 1 = at least one case differs.
param([switch] $KeepFixtures)

$ErrorActionPreference = 'Stop'
$makeScript = (Resolve-Path (Join-Path $PSScriptRoot '..\make.ps1')).Path
$powershellExe = Join-Path $PSHOME 'powershell.exe'
$system32 = Join-Path $env:SystemRoot 'System32'
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('make_rc_fixture_' + [Guid]::NewGuid().ToString('N'))
$fakeNames = @('FAKE_BUILD_RC', 'FAKE_BUILD_ERRORS', 'FAKE_BUILD_NOSUMMARY', 'FAKE_CLEAN_RC', 'FAKE_ENGINE_RC', 'FAKE_ENGINE_ERRORS', 'FAKE_ENGINE_NOSUMMARY', 'FAKE_LUAC_RC')
$configNames = @('MOD_ID', 'ENGINE_VERSION', 'AUTOMATIC_ENGINE_MANAGEMENT', 'AUTOMATIC_ENGINE_SOURCE', 'AUTOMATIC_ENGINE_EXTRACT_DIRECTORY', 'AUTOMATIC_ENGINE_TEMP_ARCHIVE_NAME', 'ENGINE_DIRECTORY')

function Write-Ascii([string] $path, [string[]] $lines)
{
	[System.IO.File]::WriteAllLines($path, $lines, [System.Text.Encoding]::ASCII)
}

# $options: NoSln, NoDotnet, NoLuac, NoLua, NoConfig, ConfigMissingVar, EngineVersionMismatch, Utility = 'none' | 'failing'
function New-Fixture([string] $name, [hashtable] $options)
{
	$dir = Join-Path $root $name
	New-Item -ItemType Directory -Force -Path $dir, "$dir\bin_dotnet", "$dir\bin_luac", "$dir\engine\bin", "$dir\mods\cameo\maps\m1" | Out-Null
	Copy-Item -LiteralPath $makeScript -Destination "$dir\make.ps1"

	if (!$options.NoSln)
	{
		Write-Ascii "$dir\CameoMod.sln" @('fake solution')
	}

	if (!$options.NoConfig)
	{
		$config = @(
			'MOD_ID="cameo"',
			'ENGINE_VERSION="fakever"',
			'AUTOMATIC_ENGINE_MANAGEMENT="False"',
			'AUTOMATIC_ENGINE_SOURCE="none"',
			'AUTOMATIC_ENGINE_EXTRACT_DIRECTORY="./engine_temp"',
			'AUTOMATIC_ENGINE_TEMP_ARCHIVE_NAME="engine.zip"')
		if (!$options.ConfigMissingVar)
		{
			$config += 'ENGINE_DIRECTORY="./engine"'
		}

		Write-Ascii "$dir\mod.config" $config
	}

	$engineVersion = 'fakever'
	if ($options.EngineVersionMismatch)
	{
		$engineVersion = 'otherver'
	}

	Write-Ascii "$dir\engine\VERSION" @($engineVersion)
	Write-Ascii "$dir\engine\make.cmd" @(
		'@echo off',
		'echo fake engine make %*',
		'if "%1"=="all" if not "%FAKE_ENGINE_NOSUMMARY%"=="1" echo     %FAKE_ENGINE_ERRORS% Error(s)',
		'exit /b %FAKE_ENGINE_RC%')
	Write-Ascii "$dir\bin_dotnet\dotnet.cmd" @(
		'@echo off',
		'echo fake dotnet %*',
		'if "%1"=="clean" exit /b %FAKE_CLEAN_RC%',
		'if not "%FAKE_BUILD_NOSUMMARY%"=="1" echo     %FAKE_BUILD_ERRORS% Error(s)',
		'exit /b %FAKE_BUILD_RC%')
	Write-Ascii "$dir\bin_luac\luac.cmd" @('@echo off', 'exit /b %FAKE_LUAC_RC%')
	if (!$options.NoLua)
	{
		Write-Ascii "$dir\mods\cameo\maps\m1\a.lua" @('-- fake')
	}

	Write-Ascii "$dir\mods\cameo\mod.yaml" @('Metadata:', '	Version: {DEV_VERSION}')

	if ($options.Utility -eq 'failing')
	{
		# where.exe returns non-zero for arguments it cannot find: a real executable that fails.
		Copy-Item -LiteralPath (Join-Path $system32 'where.exe') -Destination "$dir\engine\bin\OpenRA.Utility.exe"
	}

	$path = @()
	if (!$options.NoDotnet) { $path += "$dir\bin_dotnet" }
	if (!$options.NoLuac) { $path += "$dir\bin_luac" }
	$path += $system32
	return @{ Dir = $dir; Path = ($path -join ';') }
}

$script:failures = 0
$script:count = 0
function Invoke-Case([string] $name, [int] $expected, [string[]] $makeArguments, [hashtable] $options = @{}, [hashtable] $fake = @{})
{
	$script:count++
	$fixture = New-Fixture $name $options
	$saved = @{ PATH = $env:PATH }
	foreach ($n in ($fakeNames + $configNames)) { $saved[$n] = [Environment]::GetEnvironmentVariable($n) }
	try
	{
		$env:FAKE_BUILD_RC = '0'; $env:FAKE_BUILD_ERRORS = '0'; $env:FAKE_BUILD_NOSUMMARY = '0'; $env:FAKE_CLEAN_RC = '0'
		$env:FAKE_ENGINE_RC = '0'; $env:FAKE_ENGINE_ERRORS = '0'; $env:FAKE_ENGINE_NOSUMMARY = '0'; $env:FAKE_LUAC_RC = '0'
		foreach ($key in $fake.Keys) { [Environment]::SetEnvironmentVariable($key, [string] $fake[$key]) }
		foreach ($n in $configNames) { [Environment]::SetEnvironmentVariable($n, $null) }
		$env:PATH = $fixture.Path

		Push-Location $fixture.Dir
		try
		{
			$ErrorActionPreference = 'Continue'
			& $powershellExe -NoProfile -ExecutionPolicy Bypass -File "$($fixture.Dir)\make.ps1" @makeArguments *> "$($fixture.Dir)\case.log"
			$actual = $LASTEXITCODE
		}
		finally
		{
			$ErrorActionPreference = 'Stop'
			Pop-Location
		}
	}
	finally
	{
		foreach ($n in $saved.Keys) { [Environment]::SetEnvironmentVariable($n, $saved[$n]) }
	}

	if ($actual -eq $expected)
	{
		Write-Host ("PASS {0,-34} rc {1}" -f $name, $actual)
	}
	else
	{
		$script:failures++
		Write-Host ("FAIL {0,-34} rc {1}, expected {2}  (log: {3}\case.log)" -f $name, $actual, $expected, $fixture.Dir)
	}
}

# all
Invoke-Case 'all_ok' 0 @('all')
Invoke-Case 'all_build_rc1' 1 @('all') @{} @{ FAKE_BUILD_RC = 1 }
Invoke-Case 'all_rc0_one_error' 1 @('all') @{} @{ FAKE_BUILD_ERRORS = 1 }
Invoke-Case 'all_rc0_ten_errors' 1 @('all') @{} @{ FAKE_BUILD_ERRORS = 10 }
Invoke-Case 'all_rc0_no_summary' 1 @('all') @{} @{ FAKE_BUILD_NOSUMMARY = 1 }
Invoke-Case 'all_no_solution' 1 @('all') @{ NoSln = $true }
Invoke-Case 'all_no_dotnet' 1 @('all') @{ NoDotnet = $true }
Invoke-Case 'all_engine_rc1' 1 @('all') @{} @{ FAKE_ENGINE_RC = 1 }
Invoke-Case 'all_engine_rc0_errors' 1 @('all') @{} @{ FAKE_ENGINE_ERRORS = 2 }
Invoke-Case 'all_engine_rc0_no_summary' 1 @('all') @{} @{ FAKE_ENGINE_NOSUMMARY = 1 }
Invoke-Case 'all_engine_version_mismatch' 1 @('all') @{ EngineVersionMismatch = $true }
Invoke-Case 'all_no_mod_config' 1 @('all') @{ NoConfig = $true }
Invoke-Case 'all_config_missing_variable' 1 @('all') @{ ConfigMissingVar = $true }

# clean
Invoke-Case 'clean_ok' 0 @('clean')
Invoke-Case 'clean_dotnet_clean_rc1' 1 @('clean') @{} @{ FAKE_CLEAN_RC = 1 }
Invoke-Case 'clean_no_solution' 1 @('clean') @{ NoSln = $true }
Invoke-Case 'clean_no_dotnet' 1 @('clean') @{ NoDotnet = $true }

# test (MiniYAML check through the utility)
Invoke-Case 'test_no_utility' 1 @('test')
Invoke-Case 'test_utility_fails' 1 @('test') @{ Utility = 'failing' }

# check
Invoke-Case 'check_build_fails' 1 @('check') @{ Utility = 'failing' } @{ FAKE_BUILD_ERRORS = 3 }
Invoke-Case 'check_clean_fails' 1 @('check') @{} @{ FAKE_CLEAN_RC = 1 }
Invoke-Case 'check_no_solution' 1 @('check') @{ NoSln = $true }
Invoke-Case 'check_no_utility' 1 @('check')
Invoke-Case 'check_utility_fails' 1 @('check') @{ Utility = 'failing' }

# check-scripts
Invoke-Case 'scripts_ok' 0 @('check-scripts')
Invoke-Case 'scripts_no_luac' 1 @('check-scripts') @{ NoLuac = $true }
Invoke-Case 'scripts_luac_rc1' 1 @('check-scripts') @{} @{ FAKE_LUAC_RC = 1 }
Invoke-Case 'scripts_zero_lua_files' 1 @('check-scripts') @{ NoLua = $true }

# other
Invoke-Case 'version_explicit' 0 @('version', 'test-1')
Invoke-Case 'invalid_command' 1 @('bogus')

if (!$KeepFixtures -and $script:failures -eq 0)
{
	Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ("{0} cases, {1} failed" -f $script:count, $script:failures)
if ($script:failures -gt 0)
{
	exit 1
}

exit 0
