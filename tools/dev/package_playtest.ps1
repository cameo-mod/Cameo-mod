# Local only. Run tools\dev\package_playtest.cmd from a full Windows checkout.
# Requires a reviewed build and launch slot. No release targets, upload or installer.
[CmdletBinding()]
param([string]$OutputRoot = 'C:\cameo-playtest')

$ErrorActionPreference = 'Stop'
if ($env:CameoOfficialPackaging -eq 'true') { throw 'Official packaging cannot produce a DEV playtest.' }
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$seven = 'C:\Program Files\7-Zip\7z.exe'
$utf8 = [Text.UTF8Encoding]::new($false)
$platforms = 'win-x64','linux-x64','osx-x64','osx-arm64'

function Assert-Space([string]$Path, [long]$Bytes) {
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Path))
    if ($drive.AvailableFreeSpace -lt ($Bytes + 12GB)) {
        throw "Insufficient space on $drive for $Bytes bytes and the 12 GiB reserve."
    }
}

function Invoke-DotnetStep {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE) for $args" }
}

function Write-Checksums([string]$Dir) {
    $sum = Join-Path $Dir 'SHA256SUMS'
    $writer = [IO.StreamWriter]::new($sum, $false, $utf8)
    try {
        foreach ($file in [IO.Directory]::EnumerateFiles($Dir, '*', 'AllDirectories')) {
            if ($file -eq $sum) { continue }
            $name = $file.Substring($Dir.Length + 1).Replace('\','/')
            $writer.WriteLine((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $name)
        }
    } finally { $writer.Dispose() }
}

function Assert-Payload([string]$Dir, [string]$Rid) {
    $exe = 'OpenRA'
    $core = 'libcoreclr.so'
    if ($Rid -eq 'win-x64') { $exe = 'OpenRA.exe'; $core = 'coreclr.dll' }
    if ($Rid.StartsWith('osx-')) { $core = 'libcoreclr.dylib' }
    $server = if ($Rid -eq 'win-x64') { 'OpenRA.Server.exe' } else { 'OpenRA.Server' }
    $required = @($exe, $server, $core, 'OpenRA.Game.dll', 'OpenRA.Platforms.Default.dll',
        'OpenRA.runtimeconfig.json','System.Private.CoreLib.dll','VERSION','mods\common\metrics.yaml',
        'mods\cameo\mod.yaml','mods\cameo-content\mod.yaml','mods\common-content\content.yaml',
        'mods\cameo\rules\dev\logging.yaml','mods\cameo-dev\mod.yaml','OpenRA.Mods.Cameo.Dev.dll')
    foreach ($rel in $required) {
        $file = [IO.FileInfo]::new((Join-Path $Dir $rel))
        if (!$file.Exists -or !$file.Length) { throw "$Rid missing $rel" }
    }
    $manifest = Get-Content -LiteralPath "$Dir\mods\cameo-dev\mod.yaml" -Raw
    if ($manifest -notmatch 'rules/dev/logging\.yaml' -or $manifest -notmatch '(?m)^Assemblies: (.+)$' -or $manifest.IndexOf('OpenRA.Mods.Cameo.Dev.dll') -lt 0) {
        throw "Invalid DEV manifest for $Rid"
    }
    foreach ($assembly in ($Matches[1] -split ',')) {
        if (!(Test-Path -LiteralPath (Join-Path $Dir $assembly.Trim()) -PathType Leaf)) { throw "Missing $assembly" }
    }
    $runtime = (Get-Content -LiteralPath "$Dir\OpenRA.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions
    if (!$runtime.includedFrameworks -or $runtime.framework -or $runtime.frameworks) { throw "$Rid requires an external runtime" }
    if (!(Get-ChildItem -LiteralPath "$Dir\glsl" -Filter '*.vert')) { throw 'Missing shaders' }
    foreach ($file in [IO.Directory]::EnumerateFiles($Dir, '*', 'AllDirectories')) {
        $rel = $file.Substring($Dir.Length + 1)
        if ($rel -match '(^|\\)(\.git|bin|obj|tools)(\\|$)|\.(cs|csproj|sln|ps1|py|cmd|bat)$') { throw "Unexpected payload file $rel" }
    }
}

function Confirm-WindowsMenu([string]$Dir) {
    & "$PSScriptRoot\check_dev_assembly.ps1" -BinDir $Dir
    if ($LASTEXITCODE -ne 0) { throw 'DEV assembly check failed' }
    $support = Join-Path $root ('artifacts\playtest-verify-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $support | Out-Null
    Write-Host "Verification logs at $support\Logs"
    # Suppress first-run prompts only in the isolated probe. Never override the checkbox.
    $oldSupport = $env:CAMEO_PLAYTEST_VERIFY_DIR
    try {
        $env:CAMEO_PLAYTEST_VERIFY_DIR = $support
        $proc = Start-Process -FilePath $env:ComSpec -WorkingDirectory $Dir -ArgumentList '/d /c call "Start Cameo Playtest.cmd" --verify' -PassThru -WindowStyle Hidden
    } finally { $env:CAMEO_PLAYTEST_VERIFY_DIR = $oldSupport }
    if (!$proc.WaitForExit(180000)) {
        # Close only this verification process tree.
        if (!$proc.HasExited) { & "$env:SystemRoot\System32\taskkill.exe" /PID $proc.Id /T /F | Out-Null }
        throw 'Playtest menu probe timed out'
    }
    if ($proc.ExitCode -ne 0 -or (Get-Content -LiteralPath "$support\playtest-menu.ok" -Raw) -cne 'MAIN_MENU BOTDECISIONLOG_CHECKBOX=ON') {
        throw "Main menu or bound checkbox failed, exit $($proc.ExitCode)"
    }
    if (!(Select-String -LiteralPath "$support\Logs\debug.log" -SimpleMatch '[CAMEO-DEV] Dev assembly loaded' -Quiet)) {
        throw 'Missing DEV assembly load marker'
    }
}

$windows = @'
@echo off
setlocal DisableDelayedExpansion
echo Logs are in "%APPDATA%\OpenRA\Logs"
pushd "%~dp0" || goto failed
set "support=%APPDATA%\OpenRA"
set "probe="
if /i "%~1"=="--verify" (
    if not defined CAMEO_PLAYTEST_VERIFY_DIR exit /b 2
    set "support=%CAMEO_PLAYTEST_VERIFY_DIR%"
    set "probe=Cameo.VerifyPlaytest=True Game.IntroductionPromptVersion=2 Debug.SystemInformationVersionPrompt=6 Debug.SendSystemInformation=False Debug.CheckVersion=False Game.FetchNews=False"
)
if not exist "%support%" mkdir "%support%"
".\OpenRA.exe" Game.Mod=cameo-dev Engine.EngineDir=. Engine.ModSearchPaths=mods Engine.SupportDir="%support%" %probe%
set "rc=%errorlevel%"
popd
if "%rc%"=="0" exit /b 0
:failed
if /i "%~1"=="--verify" exit /b 1
echo Cameo could not start or exited with an error. Send "%APPDATA%\OpenRA\Logs" to the team.
pause
exit /b 1
'@
$unix = @'
#!/bin/sh
set -eu
cd "$(dirname "$0")"
chmod +x ./OpenRA ./OpenRA.Server
exec ./OpenRA Game.Mod=cameo-dev Engine.EngineDir=. Engine.ModSearchPaths=mods
'@

Push-Location $root
try {
    if (!(Test-Path -LiteralPath $seven)) { throw "Builder needs $seven" }
    $version = & python --version
    if ($LASTEXITCODE -ne 0 -or "$version" -notmatch '^Python 3\.') { throw 'The builder needs working Python 3 on PATH.' }
    $sha = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $sha -notmatch '^[0-9a-f]{40}$') { throw 'Cannot identify mod revision' }
    $master = git rev-parse --verify refs/heads/master
    if ($LASTEXITCODE -ne 0 -or $sha -ne $master) { throw 'Use the approved local master revision.' }
    $changes = git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Use a clean checkout.' }
    $pin = Select-String -LiteralPath 'mod.config' -Pattern '^ENGINE_VERSION="([0-9a-f]{40})"$'
    if (!$pin) { throw 'Expected an exact engine SHA in mod.config.' }
    $engine = $pin.Matches[0].Groups[1].Value
    if (!(Test-Path 'engine\OpenRA.Launcher\OpenRA.Launcher.csproj')) { throw 'Missing engine sources.' }
    if (Test-Path 'engine\.git') {
        $actual = git -C engine rev-parse --verify HEAD
        if ($LASTEXITCODE -ne 0 -or $actual -ne $engine) { throw 'Engine checkout differs from mod.config.' }
        $dirty = git -C engine status --porcelain
        if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Use a clean engine checkout.' }
    } elseif ((Get-Content -LiteralPath 'engine\VERSION' -Raw).Trim() -ne $engine) {
        throw 'Fetched engine VERSION differs from mod.config.'
    }
    $name = 'Cameo-DEV-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $sha.Substring(0,8)
    $out = Join-Path ([IO.Path]::GetFullPath($OutputRoot)) $name
    if ($out -notmatch '^[A-Za-z]:\\' -or $out.Contains(';')) { throw 'Use a local drive path without semicolons.' }
    Assert-Space $root 1GB
    Assert-Space $out 1GB
    New-Item -ItemType Directory -Path $out | Out-Null
    $readme = @"
Cameo DEV playtest $name
Mod $sha
Engine $engine

Extract the entire archive to a short writable path. Keep the files together.
Windows x64: double-click Start Cameo Playtest.cmd.
Linux x64 and macOS: from the extracted directory run sh "Start Cameo Playtest.sh".
If macOS blocks launch, send the warning to the team. Do not disable system security.
On Apple Silicon use osx-arm64. On Intel Macs use osx-x64.
The runtime is included. This folder does not need a compiler, SDK or Python.
Windows was checked at the main menu with a fresh profile and bot decision logging on.
Linux and macOS are built, not launch-verified.

Settings > Advanced controls Cameo match telemetry. It defaults on in a fresh
profile. Please leave it on before starting a match. Changes take effect next game.
This includes the host's decision log plus mission, engagement, context, flight, match,
situation, placement, insurance, memory, player, economy, truth, infantry rejects,
harvester raids, squad orders, learning evidence and debug output.
SimAggregator and FrameProbe retain their own switches.
After playing, close the game. Send the Logs folder and matching Replays along with
your platform, this build name and what happened. Check files for personal details first.
Windows: %APPDATA%\OpenRA
Linux: ~/.config/openra (or XDG_CONFIG_HOME/openra)
macOS: ~/Library/Application Support/OpenRA
Existing installations may use a legacy support directory.
"@

    # Mirrors packaging/functions.sh install_mod_assemblies and engine install_assemblies.
    # Their official entry points explicitly reject DEV, so reuse the publish inputs
    # and CameoDev.proj's content target without running release cleanup or uploads.
    $dev = '-p:CameoDevLogging=true'
    $projects = 'CameoMod.sln','OpenRA.Mods.Cameo.Dev/OpenRA.Mods.Cameo.Dev.csproj',
        'engine/OpenRA.Platforms.Default/OpenRA.Platforms.Default.csproj',
        'engine/OpenRA.Server/OpenRA.Server.csproj','engine/OpenRA.Launcher/OpenRA.Launcher.csproj'
    $bytes = 0L
    foreach ($rid in $platforms) {
        Assert-Space $out ([Math]::Max(1GB, [long]$bytes))
        $dir = Join-Path $out $rid
        New-Item -ItemType Directory -Path $dir | Out-Null
        $dest = $dir.Replace('\','/') + '/'
        foreach ($project in $projects) {
            # RuntimeIdentifier as an MSBuild property also works on the solution.
            Invoke-DotnetStep publish $project -c Release $dev "-p:TargetPlatform=$rid" "-p:RuntimeIdentifier=$rid" '-p:SelfContained=true' '-p:CopyGenericLauncher=true' '-p:PublishTrimmed=false' '-p:PublishSingleFile=false' '-p:DebugType=None' '-p:UseSharedCompilation=false' '-nodeReuse:false' "-p:PublishDir=$dest"
        }
        Invoke-DotnetStep msbuild CameoDev.proj '-t:StageDevContent' $dev "-p:CameoDevOutputPath=$dest" '-nodeReuse:false'
        Assert-Payload $dir $rid
        if ($rid -eq 'win-x64') {
            [IO.File]::WriteAllText("$dir\Start Cameo Playtest.cmd", ($windows -replace '\r?\n', [Environment]::NewLine) + [Environment]::NewLine, [Text.Encoding]::ASCII)
            Confirm-WindowsMenu $dir
        } else {
            [IO.File]::WriteAllText("$dir\Start Cameo Playtest.sh", ($unix -replace '\r','') + [char]10, $utf8)
        }
        [IO.File]::WriteAllText("$dir\README_PLAYTEST.txt", $readme, $utf8)
        Write-Checksums $dir
        $bytes = (Get-ChildItem -LiteralPath $dir -File -Recurse -Force | Measure-Object -Property Length -Sum).Sum
        if ($bytes -le 0) { throw "Empty package $rid" }
        Write-Host "$rid payload size $bytes bytes"
        Assert-Space $out ([long]($bytes * 1.1) + 64MB)
        $archive = Join-Path $out "$name-$rid.7z"
        Push-Location $out
        try {
            & $seven a -t7z -mx=3 -mmt=2 $archive $rid
            if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $archive).Length -le 0) { throw "Archive failed for $rid" }
            & $seven t $archive
            if ($LASTEXITCODE -ne 0) { throw "Archive integrity check failed for $rid" }
        } finally { Pop-Location }
        Write-Host "$archive $((Get-Item -LiteralPath $archive).Length) bytes SHA256 $((Get-FileHash -LiteralPath $archive).Hash)"
    }
    [IO.File]::WriteAllText("$out\README_PLAYTEST.txt", $readme, $utf8)
    Write-Checksums $out
    Write-Host "Local playtest complete at $out"
} finally { Pop-Location }
