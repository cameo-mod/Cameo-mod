####### The starting point for the script is the bottom #######

###############################################################
########################## FUNCTIONS ##########################
###############################################################
# MAKE-RC-01: a failed compile must fail the script. The build is failed when dotnet returns a non-zero exit code OR its output reports "N Error(s)" with
# N > 0 (make.ps1 returned 0 for a CS0246 compile error on 2026-12-08). The failure is remembered and the script exits 1 at its end.
#
# MAKE-RC-02: every requested phase fails closed. A missing prerequisite (solution, SDK, utility, luac, mod.config, matching engine), a non-zero exit code of
# any tool, a missing "N Error(s)" build summary, or an unknown command sets $script:makeFailed (or exits 1 at once when the script cannot go on).
# The script always ends with an explicit exit code: 0 only when every requested phase gave its success evidence.
$script:makeFailed = $false
$script:lastBuildFailed = $false
$script:interactive = $false

function Fail-Make([string] $message)
{
	Write-Host $message -ForegroundColor Red
	$script:makeFailed = $true
}

# $requireSummary: the output must contain a "N Error(s)" summary line; a build that prints none gave no success evidence.
function Test-BuildOutputFailed([int] $exitCode, $output, [bool] $requireSummary = $true)
{
	if ($exitCode -ne 0)
	{
		return $true
	}

	$sawSummary = $false
	foreach ($line in @($output))
	{
		if ("$line" -match '(?<![0-9])([0-9]+) Error\(s\)')
		{
			$sawSummary = $true
			if ([int64] $Matches[1] -ne 0)
			{
				return $true
			}
		}
	}

	if ($requireSummary -and !$sawSummary)
	{
		return $true
	}

	return $false
}

function Invoke-DotnetBuild([string[]] $buildArguments)
{
	# The build output stays on the output stream (callers and logs see it unchanged); the verdict is in $script:lastBuildFailed.
	& dotnet build @buildArguments | Tee-Object -Variable buildOutput
	$exitCode = $LASTEXITCODE
	$script:lastBuildFailed = Test-BuildOutputFailed $exitCode $buildOutput
	if ($script:lastBuildFailed)
	{
		$script:makeFailed = $true
	}
}

function All-Command
{
	If (!(Test-Path "*.sln"))
	{
		Fail-Make "No custom solution file found. Aborting."
		return
	}

	if ((CheckForDotnet) -eq 1)
	{
		$script:makeFailed = $true
		return
	}

	Write-Host "Building $modID in" $configuration "configuration..." -ForegroundColor Cyan
	Invoke-DotnetBuild @("CameoMod.sln", "-c", $configuration, "--nologo", "-p:TargetPlatform=win-x64")

	if ($script:lastBuildFailed)
	{
		Write-Host "Build failed. If just the development tools failed to build, try installing Visual Studio. You may also still be able to run the game." -ForegroundColor Red
	}
	else
	{
		Write-Host "Build succeeded." -ForegroundColor Green
	}
}

function Clean-Command
{
	If (!(Test-Path "*.sln"))
	{
		Fail-Make "No custom solution file found - nothing to clean. Aborting."
		return
	}

	if ((CheckForDotnet) -eq 1)
	{
		$script:makeFailed = $true
		return
	}

	Write-Host "Cleaning $modID..." -ForegroundColor Cyan

	& dotnet clean CameoMod.sln /nologo
	if ($LASTEXITCODE -ne 0)
	{
		Fail-Make "dotnet clean failed with exit code $LASTEXITCODE."
		return
	}

	Remove-Item ./*/obj -Recurse -ErrorAction Ignore
	Remove-Item env:ENGINE_DIRECTORY/bin -Recurse -ErrorAction Ignore
	Remove-Item env:ENGINE_DIRECTORY/*/obj -Recurse -ErrorAction Ignore

	Write-Host "Clean complete." -ForegroundColor Green
}

function Version-Command
{
	if ($command.Length -gt 1)
	{
		$version = $command[1]
	}
	elseif (Get-Command 'git' -ErrorAction SilentlyContinue)
	{
		$gitRepo = git rev-parse --is-inside-work-tree
		if ($gitRepo)
		{
			$version = git name-rev --name-only --tags --no-undefined HEAD 2>$null
			if ($version -eq $null)
			{
				$version = "git-" + (git rev-parse --short HEAD)
			}
		}
		else
		{
			Write-Host "Not a git repository. The version will remain unchanged." -ForegroundColor Red
		}
	}
	else
	{
		Write-Host "Unable to locate Git. The version will remain unchanged." -ForegroundColor Red
	}

	if ($version -ne $null)
	{
		$mod = "mods/" + $modID + "/mod.yaml"
		$replacement = (gc $mod) -Replace "Version:.*", ("Version: {0}" -f $version)
		sc $mod $replacement

		$prefix = $(gc $mod) | Where { $_.ToString().EndsWith(": User") }
		if ($prefix -and $prefix.LastIndexOf("/") -ne -1)
		{
			$prefix = $prefix.Substring(0, $prefix.LastIndexOf("/"))
		}
		$replacement = (gc $mod) -Replace ".*: User", ("{0}/{1}: User" -f $prefix, $version)
		sc $mod $replacement

		Write-Host ("Version strings set to '{0}'." -f $version)
	}
}

function Test-Command
{
	if ((CheckForUtility) -eq 1)
	{
		$script:makeFailed = $true
		return
	}

	Write-Host "Testing $modID mod MiniYAML..." -ForegroundColor Cyan
	Invoke-Utility @($modID, "--check-yaml")
}

function Check-Command
{
	If (!(Test-Path "*.sln"))
	{
		Fail-Make "No custom solution file found. The static code checks cannot run."
		return
	}

	if ((CheckForDotnet) -eq 1)
	{
		$script:makeFailed = $true
		return
	}

	Write-Host "Compiling $modID in Debug configuration..." -ForegroundColor Cyan

	# Enabling EnforceCodeStyleInBuild and GenerateDocumentationFile as a workaround for some code style rules (in particular IDE0005) being bugged and not reporting warnings/errors otherwise.
	& dotnet clean CameoMod.sln -c Debug --nologo --verbosity minimal
	if ($LASTEXITCODE -ne 0)
	{
		Fail-Make "dotnet clean failed with exit code $LASTEXITCODE."
		return
	}

	Invoke-DotnetBuild @("CameoMod.sln", "-c", "Debug", "--nologo", "-warnaserror", "-p:TargetPlatform=win-x64", "-p:EnforceCodeStyleInBuild=true", "-p:GenerateDocumentationFile=true")
	if ($script:lastBuildFailed)
	{
		# The utility checks would run against stale binaries: stop here.
		Write-Host "Build failed." -ForegroundColor Red
		return
	}

	if ((CheckForUtility) -eq 1)
	{
		$script:makeFailed = $true
		return
	}

	Write-Host "Checking $modID for explicit interface violations..." -ForegroundColor Cyan
	Invoke-Utility @($modID, "--check-explicit-interfaces")

	Write-Host "Checking $modID for incorrect conditional trait interface overrides..." -ForegroundColor Cyan
	Invoke-Utility @($modID, "--check-conditional-trait-interface-overrides")
}

function Check-Scripts-Command
{
	if ((Get-Command "luac" -ErrorAction SilentlyContinue) -eq $null)
	{
		Fail-Make "luac could not be found. Please install Lua."
		return
	}

	Write-Host "Testing Lua scripts..." -ForegroundColor Cyan
	$luaScripts = @(Get-ChildItem "mods/*/maps/*/*.lua")
	if ($luaScripts.Count -eq 0)
	{
		# Nothing was checked (wrong folder, or no scripts): that is not success evidence.
		Fail-Make "No Lua scripts found under mods/*/maps. Check aborted."
		return
	}

	$luaFailures = 0
	foreach ($luaScript in $luaScripts)
	{
		& luac -p $luaScript.FullName
		if ($LASTEXITCODE -ne 0)
		{
			$luaFailures++
		}
	}

	if ($luaFailures -gt 0)
	{
		Fail-Make "$luaFailures of $($luaScripts.Count) Lua script(s) failed the syntax check."
	}
	else
	{
		Write-Host "Check completed: $($luaScripts.Count) Lua script(s)." -ForegroundColor Green
	}
}

function CheckForUtility
{
	if (Test-Path $utilityPath)
	{
		return 0
	}

	Write-Host "OpenRA.Utility.exe could not be found. Build the project first using the `"all`" command." -ForegroundColor Red
	return 1
}

function CheckForDotnet
{
	if ((Get-Command "dotnet" -ErrorAction SilentlyContinue) -eq $null)
	{
		Write-Host "The 'dotnet' tool is required to compile OpenRA. Please install the .NET 6.0 SDK and try again. https://dotnet.microsoft.com/download/dotnet/6.0" -ForegroundColor Red
		return 1
	}

	return 0
}

function WaitForInput
{
	# Only a window that was opened without arguments waits for a key. The caller decides the exit code; this function never exits.
	if (!$script:interactive)
	{
		return
	}

	Write-Host "Press enter to continue."
	try
	{
		while (![System.Console]::KeyAvailable)
		{
			Start-Sleep -Milliseconds 50
		}
	}
	catch
	{
		# No console (redirected input): nothing to wait for.
	}
}

function ReadConfigLine($line, $name)
{
	$prefix = $name + '='
	if ($line.StartsWith($prefix))
	{
		[Environment]::SetEnvironmentVariable($name, $line.Replace($prefix, '').Replace('"', ''))
	}
}

function ParseConfigFile($fileName)
{
	$names = @("MOD_ID", "ENGINE_VERSION", "AUTOMATIC_ENGINE_MANAGEMENT", "AUTOMATIC_ENGINE_SOURCE",
		"AUTOMATIC_ENGINE_EXTRACT_DIRECTORY", "AUTOMATIC_ENGINE_TEMP_ARCHIVE_NAME", "ENGINE_DIRECTORY")

	if (!(Test-Path -LiteralPath $fileName -PathType Leaf))
	{
		Fail-Make "Config file '$fileName' was not found. Aborting."
		WaitForInput
		exit 1
	}

	$reader = [System.IO.File]::OpenText($fileName)
	while($null -ne ($line = $reader.ReadLine()))
	{
		foreach ($name in $names)
		{
			ReadConfigLine $line $name
		}
	}
	$reader.Close()

	$missing = @()
	foreach ($name in $names)
	{
		if (!([System.Environment]::GetEnvironmentVariable($name)))
		{
			$missing += $name
		}
	}

	if ($missing)
	{
		Write-Host "Required mod.config variables are missing:"
		foreach ($m in $missing)
		{
			Write-Host "   $m"
		}
		Write-Host "Repair your mod.config (or user.config) and try again."
		WaitForInput
		exit 1
	}
}

function Invoke-Utility([string[]] $utilityArguments)
{
	# Call operator with an argument array (no expression string), and the exit code read at once.
	& $utilityPath @utilityArguments
	$exitCode = $LASTEXITCODE
	if ($exitCode -ne 0)
	{
		Fail-Make "OpenRA.Utility '$($utilityArguments -join ' ')' failed with exit code $exitCode."
	}
}

###############################################################
############################ Main #############################
###############################################################
$script:interactive = ($args.Length -eq 0)

# The build check reads the English summary line "N Error(s)". On a Windows in another language dotnet prints it translated,
# so a good build was reported as failed and the mod dlls were never built. The engine script inherits this setting.
$env:DOTNET_CLI_UI_LANGUAGE = "en"

if ($PSVersionTable.PSVersion.Major -clt 3)
{
    Write-Host "The makefile requires PowerShell version 3 or higher." -ForegroundColor Red
    Write-Host "Please download and install the latest Windows Management Framework version from Microsoft." -ForegroundColor Red
    WaitForInput
    exit 1
}

if ($args.Length -eq 0)
{
	Write-Host "Command list:"
	Write-Host ""
	Write-Host "  all             Builds the game, its development tools and the mod dlls."
	Write-Host "  version         Sets the version strings for all mods to the latest"
	Write-Host "                  version for the current Git branch."
	Write-Host "  clean           Removes all built and copied files."
	Write-Host "                  from the mods and the engine directories."
	Write-Host "  test            Tests the mod's MiniYAML for errors."
	Write-Host "  check           Checks .cs files for StyleCop violations."
	Write-Host "  check-scripts   Checks .lua files for syntax errors."
	Write-Host ""
	$command = (Read-Host "Enter command").Split(' ', 2)
}
else
{
	$command = $args
}

# Set the working directory for our IO methods
$templateDir = $pwd.Path
[System.IO.Directory]::SetCurrentDirectory($templateDir)

# Load the environment variables from the config file
# and get the mod ID from the local environment variable
ParseConfigFile "mod.config"

if (Test-Path "user.config")
{
	ParseConfigFile "user.config"
}

$modID = $env:MOD_ID

$env:MOD_SEARCH_PATHS = "./mods,$env:ENGINE_DIRECTORY/mods"
$env:ENGINE_DIR = ".." # Set to potentially be used by the Utility and different than $env:ENGINE_DIRECTORY, which is for the script.

function Invoke-EngineMake([string[]] $engineArguments)
{
	if (!(Test-Path -LiteralPath $env:ENGINE_DIRECTORY -PathType Container))
	{
		throw "Engine directory '$env:ENGINE_DIRECTORY' was not found. Aborting."
	}

	$engineMake = Join-Path $env:ENGINE_DIRECTORY "make.cmd"
	if (!(Test-Path -LiteralPath $engineMake -PathType Leaf))
	{
		throw "Engine build script '$engineMake' was not found. Aborting."
	}
	$engineMake = (Resolve-Path -LiteralPath $engineMake -ErrorAction Stop).Path

	Push-Location $env:ENGINE_DIRECTORY
	try
	{
		& $engineMake @engineArguments 2>&1 | Tee-Object -Variable engineOutput
		$exitCode = $LASTEXITCODE
		if ($exitCode -ne 0)
		{
			throw "Engine command '$($engineArguments -join ' ')' failed with exit code $exitCode."
		}

		# make.cmd can return 0 for a failed build: read its output too. "all" must show a build summary; other commands must not show errors.
		if (Test-BuildOutputFailed $exitCode $engineOutput ($engineArguments[0] -eq "all"))
		{
			throw "Engine command '$($engineArguments -join ' ')' returned 0 but its output shows build errors or no build summary."
		}
	}
	finally
	{
		Pop-Location
	}
}

# A failed engine command ends the script with an explicit exit code, after the same key wait as every other fatal path.
function Invoke-EngineMakeOrExit([string[]] $engineArguments)
{
	try
	{
		Invoke-EngineMake $engineArguments
	}
	catch
	{
		Fail-Make "$_"
		WaitForInput
		exit 1
	}
}

# Fetch the engine if required
if ($command -eq "all" -or $command -eq "clean" -or $command -eq "check")
{
	$versionFile = $env:ENGINE_DIRECTORY + "/VERSION"
	$currentEngine = ""
	if (Test-Path $versionFile)
	{
		$reader = [System.IO.File]::OpenText($versionFile)
		$currentEngine = $reader.ReadLine()
		$reader.Close()
	}

	if ($currentEngine -ne "" -and $currentEngine -eq $env:ENGINE_VERSION)
	{
		Invoke-EngineMakeOrExit @($command)
		Write-Host ""
	}
	elseif ($env:AUTOMATIC_ENGINE_MANAGEMENT -ne "True")
	{
		Write-Host "Automatic engine management is disabled."
		Fail-Make "Please manually update the engine to version $env:ENGINE_VERSION."
		WaitForInput
		exit 1
	}
	else
	{
		Write-Host "OpenRA engine version $env:ENGINE_VERSION is required."

		Write-Host "Downloading engine..."

		if (Test-Path $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY)
		{
			rm $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY -r
		}

		$url = $env:AUTOMATIC_ENGINE_SOURCE
		$url = $url.Replace("$", "").Replace("{ENGINE_VERSION}", $env:ENGINE_VERSION)

		mkdir $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY > $null
		$dlPath = Join-Path $pwd (Split-Path -leaf $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY)
		$dlPath = Join-Path $dlPath (Split-Path -leaf $env:AUTOMATIC_ENGINE_TEMP_ARCHIVE_NAME)

		try
		{
			$client = new-object System.Net.WebClient
			[Net.ServicePointManager]::SecurityProtocol = 'Tls12'
			$client.DownloadFile($url, $dlPath)

			Add-Type -assembly "system.io.compression.filesystem"
			[io.compression.zipfile]::ExtractToDirectory($dlPath, $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY)

			$extractedRoots = @(Get-ChildItem -LiteralPath $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY -Directory)
			if ($extractedRoots.Count -ne 1)
			{
				throw "Engine archive contained $($extractedRoots.Count) top-level directories; expected exactly one."
			}

			$extractedDir = $extractedRoots[0]
			$requiredFiles = @("make.cmd", "OpenRA.Game/OpenRA.Game.csproj")
			foreach ($requiredFile in $requiredFiles)
			{
				if (!(Test-Path -LiteralPath (Join-Path $extractedDir.FullName $requiredFile) -PathType Leaf))
				{
					throw "Downloaded engine is incomplete: '$requiredFile' was not found."
				}
			}

			# Only replace the working engine after the new archive has downloaded, extracted, and validated.
			if (Test-Path -LiteralPath $env:ENGINE_DIRECTORY)
			{
				if ($currentEngine -ne "")
				{
					Write-Host "Replacing engine version $currentEngine."
				}
				else
				{
					Write-Host "Replacing existing engine (unknown version)."
				}

				Remove-Item -LiteralPath $env:ENGINE_DIRECTORY -Recurse -Force -ErrorAction Stop
			}

			Move-Item -LiteralPath $extractedDir.FullName -Destination $env:ENGINE_DIRECTORY -ErrorAction Stop
		}
		catch
		{
			Write-Error "Unable to install OpenRA engine ${env:ENGINE_VERSION}: $_"
			exit 1
		}
		finally
		{
			if (Test-Path -LiteralPath $dlPath)
			{
				Remove-Item -LiteralPath $dlPath -Force
			}

			if (Test-Path -LiteralPath $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY)
			{
				Remove-Item -LiteralPath $env:AUTOMATIC_ENGINE_EXTRACT_DIRECTORY -Recurse -Force
			}
		}

		Invoke-EngineMakeOrExit @("version", $env:ENGINE_VERSION)
		Invoke-EngineMakeOrExit @($command)
		Write-Host ""
	}
}

$utilityPath = $env:ENGINE_DIRECTORY + "/bin/OpenRA.Utility.exe"

$configuration = "Release"
if ($args.Contains("CONFIGURATION=Debug"))
{
	$configuration = "Debug"
}

$execute = $command
if ($command.Length -gt 1)
{
	$execute = $command[0]
}

switch ($execute)
{
	"all" { All-Command }
	"version" { Version-Command }
	"clean" { Clean-Command }
	"test" { Test-Command }
	"check" { Check-Command }
	"check-scripts" { Check-Scripts-Command }
	Default { Fail-Make ("Invalid command '{0}'" -f $command) }
}

# In case the script was called without any parameters we keep the window open
if ($args.Length -eq 0)
{
	WaitForInput
}

# MAKE-RC-01 / MAKE-RC-02: a failed phase is a failed script, and success is an explicit 0.
if ($script:makeFailed)
{
	exit 1
}

exit 0
