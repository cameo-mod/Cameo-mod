# Local only. Run tools\dev\package_playtest.cmd from a full Windows checkout.
# Requires a reviewed build and launch slot. No release targets, upload or installer.
[CmdletBinding()]
param([string]$OutputRoot = 'C:\cameo-playtest', [switch]$WindowsOnly)

$ErrorActionPreference = 'Stop'
if ($env:CameoOfficialPackaging -eq 'true') { throw 'Official packaging cannot produce a DEV playtest.' }
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$seven = 'C:\Program Files\7-Zip\7z.exe'
$utf8 = [Text.UTF8Encoding]::new($false)
$platforms = 'win-x64','linux-x64','osx-x64','osx-arm64'
if ($WindowsOnly) { $platforms = @('win-x64') }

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

function Write-Checksums([string]$Dir, [string]$LauncherPath = '') {
    $sum = Join-Path $Dir 'SHA256SUMS'
    $writer = [IO.StreamWriter]::new($sum, $false, $utf8)
    try {
        foreach ($file in [IO.Directory]::EnumerateFiles($Dir, '*', 'AllDirectories')) {
            if ($file -eq $sum) { continue }
            $name = $file.Substring($Dir.Length + 1).Replace('\','/')
            $writer.WriteLine((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $name)
        }
        if ($LauncherPath) { $writer.WriteLine((Get-FileHash -LiteralPath $LauncherPath -Algorithm SHA256).Hash.ToLowerInvariant() + '  ../' + [IO.Path]::GetFileName($LauncherPath)) }
    } finally { $writer.Dispose() }
}

# PKG-SETTINGS-CHECK-01 (G1): saved player settings must never ship in a playtest. A settings file from the
# builder's profile would silently override the tester's fresh defaults (the bound telemetry checkbox among them).
# Every check below fails closed: a hit, an unreadable entry or an unreadable listing stops packaging, and nothing
# is deleted, repaired or excepted automatically. File contents are never read or printed (the one allowlisted engine file is only hashed).
# The one engine file with that name is UI chrome that CameoDev.proj stages from engine/mods/common (it is not a saved
# setting). It is allowed by EXACT path, as a regular file, in every platform payload and nowhere else.
$settingsAllowed = 'mods/common/chrome/settings.yaml'
# Reference for that file: SHA-256 and size of engine mods/common/chrome/settings.yaml, taken from the pinned engine sources with git show (identical at
# 92118097ed12b6571278101af37162f7106a5aab, the mod.config pin, and at a4c4ca43, the v04 pin). A constant, never read back from the working engine
# tree, which is also the copy source. An engine bump that changes the file stops the build here; the constants are then updated deliberately.
$settingsAllowedSha = '26C6999A92EB1FEA75B4A1F0AA050CCFC32E145941FAEBE9B65AD6A020D3ED9A'
$settingsAllowedSize = 1288L

function Stop-Package([string]$Message) {
    # The top-level catch marks the output as incomplete once this run has created it, then rethrows.
    throw $Message
}

function Test-SavedSettingsName([string]$Leaf) {
    # Windows ignores trailing dots and spaces in a name, so those forms are the same file there.
    $name = $Leaf.TrimEnd('.', ' ')
    return ($name -ieq 'settings.yaml') -or ($name -ieq 'settings.yml')
}

# The exact allowlisted path for an archive entry. A listing has no content, so the size must equal the engine source (the content hash was checked on the folder the archive was made from).
function Test-SettingsAllowedListed([string]$Rel, [string]$Folder, [long]$Size) {
    # Folder status is derived from the 7-Zip Attributes field.
    return $Folder -ceq '-' -and ($Rel -ceq $settingsAllowed) -and $Size -eq $settingsAllowedSize
}

# $RidFolders: $Dir is the output root, whose first path segment must be one of the platform folders.
function Assert-NoSavedSettings([string]$Dir, [string]$Stage, [string[]]$AllowedPaths) {
    if (!(Test-Path -LiteralPath $Dir -PathType Container)) { Stop-Package "Settings check ($Stage): missing directory." }
    $counts = @{}; foreach ($rel in $AllowedPaths) { $counts[$rel] = 0 }
    $seen = 0; $files = 0; $pending = [Collections.Generic.Stack[string]]::new(); $pending.Push($Dir)
    while ($pending.Count -gt 0) {
        $current = $pending.Pop()
        foreach ($entry in [IO.DirectoryInfo]::new($current).EnumerateFileSystemInfos()) {
            $seen++; $rel = $entry.FullName.Substring($Dir.Length).TrimStart('\', '/').Replace('\', '/')
            $isFolder = $entry -is [IO.DirectoryInfo]
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-Package "Settings check ($Stage): link at $rel." }
            if (Test-SavedSettingsName $entry.Name) {
                $exact = @($AllowedPaths | Where-Object { $_ -ceq $rel })
                if ($exact.Count -ne 1 -or $isFolder -or $entry.Length -ne $settingsAllowedSize -or (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash -cne $settingsAllowedSha) { Stop-Package "Settings check ($Stage): unexpected settings entry $rel." }
                $counts[$exact[0]]++
            }
            if ($isFolder) { $pending.Push($entry.FullName) } else { $files++ }
        }
    }
    if ($seen -eq 0) { Stop-Package "Settings check ($Stage): empty tree." }
    foreach ($rel in $AllowedPaths) { if ($counts[$rel] -ne 1) { Stop-Package "Settings check ($Stage): expected exactly one $rel." } }
    $allowed = @($AllowedPaths).Count
    Write-Host "Settings check ($Stage): $allowed allowlisted (sha ok), 0 other, $files files scanned"
}

# Checks the entry list of a finished 7z, not the folder it was made from. Returns the number of entries checked.
function Assert-ArchiveListing([string]$Archive, [string]$Rid) {
    $lines = @(& $seven l -slt $Archive)
    if ($LASTEXITCODE -ne 0) { Stop-Package "Settings check (archive $Rid): 7z listing failed ($LASTEXITCODE)." }
    if ($lines.Count -eq 0) { Stop-Package "Settings check (archive $Rid): empty listing." }
    $start = @(0..($lines.Count - 1) | Where-Object { $lines[$_] -ceq '----------' })
    if ($start.Count -ne 1) { Stop-Package "Settings check (archive $Rid): listing has no single entry section." }
    $entries = 0
    $paths = [Collections.Generic.List[string]]::new()
    $record = 0
    $pathLines = 0
    $path = ''
    $folder = ''
    $attrs = ''
    $size = -1L
    $allowed = 0
    for ($i = $start[0] + 1; $i -le $lines.Count; $i++) {
        $line = if ($i -lt $lines.Count) { [string]$lines[$i] } else { '' }
        if ($line.Trim().Length -eq 0) {
            if ($record -gt 0) {
                if ($pathLines -ne 1) { Stop-Package "Settings check (archive $Rid): entry without exactly one path." }
                # A finished record: every path part is checked; only the exact allowlisted regular file may carry the name.
                $parts = $path.Split('/')
                $hit = $false
                foreach ($part in $parts) { if (Test-SavedSettingsName $part) { $hit = $true } }
                # CONT_03: 7-Zip 26.02 prints no 'Folder =' line in -slt records; a record with an Attributes line and no D flag is a regular file, a D flag is a folder.
                if ($attrs -eq '') { Stop-Package "Settings check (archive $Rid): missing Attributes for $path." }; $folder = if ($attrs.Contains('D')) { '+' } else { '-' }
                if ($hit) {
                    if (Test-SettingsAllowedListed $path.Substring(6) $folder $size) { $allowed++ }
                    else { Stop-Package "Settings check (archive $Rid): saved settings entry, or not the engine chrome file, $path." }
                }
            }
            $record = 0
            $pathLines = 0
            $path = ''
            $folder = ''
            $attrs = ''
            $size = -1L
            continue
        }
        # Header-style record lines only. A name with an embedded line break shows up as a line that does not parse.
        if ($line -notmatch '^[A-Za-z][A-Za-z ]* =( |$)') { Stop-Package "Settings check (archive $Rid): unparseable listing line." }
        $record++
        # Folder status is derived only from Attributes at the end of the record.
        if ($line -match '^Attributes = (.*)$') { $attrs = $Matches[1] }
        if ($line -match '^Size = (\d+)$') { $size = [long]$Matches[1] }
        if ($line.StartsWith('Path = ', [StringComparison]::Ordinal)) {
            $pathLines++
            $entries++
            $path = $line.Substring(7).Replace('\', '/')
            if ($path.Length -eq 0 -or $path.StartsWith('/') -or $path -match '(^|/)\.\.(/|$)' -or $path -match '^[A-Za-z]:') { Stop-Package "Settings check (archive $Rid): unsafe entry path." }
            if ($path -cne 'Cameo' -and !$path.StartsWith('Cameo/', [StringComparison]::Ordinal) -and $path -cne $(if ($Rid -eq 'win-x64') { 'Start Cameo Playtest.cmd' } else { 'Start Cameo Playtest.sh' })) { Stop-Package "Unexpected archive root entry: $path" }
            if ($path -ceq 'Cameo') { $path = 'Cameo/' }
            $paths.Add($path)
        }
    }
    # The engine chrome file must be listed exactly once: an archive without it, or with it twice, fails closed.
    if ($allowed -ne 1) { Stop-Package "Settings check (archive $Rid): the engine chrome file $settingsAllowed must be listed exactly once (found $allowed)." }
    Write-Host "Settings check (archive $Rid): $allowed allowlisted (path and size ok), 0 other"
    foreach ($expected in @($(if ($Rid -eq 'win-x64') { 'Start Cameo Playtest.cmd' } else { 'Start Cameo Playtest.sh' }), 'Cameo/README_PLAYTEST.txt', 'Cameo/mods/cameo-dev/mod.yaml')) {
        if (!($paths | Where-Object { $_ -ieq $expected })) { Stop-Package "Settings check (archive $Rid): listing is missing $expected." }
    }
    return $entries
}

# A listing has no content, so the archived BYTES of the one allowlisted entry are checked here: only that entry is extracted to a fresh temp directory
# outside the output tree, hashed against the constant, and the directory is deleted again. Any failure, a missing entry included, stops the build.
# Boundary: the temp directory and the output root are resolved to full paths first; a temp directory equal to or inside the output root stops the build before anything is created.
# Deletion: the temp directory must be gone afterwards; a delete that fails or leaves it behind stops the build even when the hash matched.
function Assert-ArchivedSettingsHash([string]$Archive, [string]$Rid, [string]$OutputRoot) {
    $temp = Join-Path ([IO.Path]::GetTempPath()) ('cameo-g1-' + [guid]::NewGuid().ToString('N'))
    $tempFull = [IO.Path]::GetFullPath($temp).TrimEnd('\', '/')
    $rootFull = [IO.Path]::GetFullPath($OutputRoot).TrimEnd('\', '/')
    if ($tempFull -ieq $rootFull -or ($tempFull + '\').StartsWith($rootFull + '\', [StringComparison]::OrdinalIgnoreCase)) {
        Stop-Package "Settings check (archive $Rid): the temp directory $tempFull is the output root or inside it ($rootFull)."
    }
    New-Item -ItemType Directory -Path $temp | Out-Null
    $failure = $null
    try {
        $entry = ("Cameo/$settingsAllowed").Replace('/', '\')
        & $seven e $Archive "-o$temp" -y -- $entry | Out-Null
        if ($LASTEXITCODE -ne 0) { Stop-Package "Settings check (archive $Rid): extracting the engine chrome entry failed ($LASTEXITCODE)." }
        $files = @([IO.DirectoryInfo]::new($temp).EnumerateFileSystemInfos())
        if ($files.Count -ne 1) { Stop-Package "Settings check (archive $Rid): extraction gave $($files.Count) items, expected exactly the engine chrome file." }
        $file = $files[0]
        if ($file -is [IO.DirectoryInfo] -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Name -cne 'settings.yaml') { Stop-Package "Settings check (archive $Rid): the extracted entry is not a regular settings.yaml file." }
        if ($file.Length -ne $settingsAllowedSize) { Stop-Package "Settings check (archive $Rid): the archived engine chrome file is $($file.Length) bytes, expected $settingsAllowedSize." }
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $settingsAllowedSha) { Stop-Package "Settings check (archive $Rid): the archived engine chrome file hash differs from the constant." }
    } catch { $failure = $_ }
    # Only the directory this call created. The delete always runs; its error is never swallowed (see below).
    $deleteError = $null
    try { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Stop } catch { $deleteError = $_.Exception.Message }
    # The original failure, if any, is the verdict; a delete problem on top of a failure is part of the same stop.
    if ($failure) { throw $failure }
    if ($deleteError -or (Test-Path -LiteralPath $temp)) { Stop-Package "Settings check (archive $Rid): the temp directory $temp could not be deleted ($deleteError)." }
    Write-Host "Settings check (archive $Rid): archived engine chrome file sha ok, temp directory deleted"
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
        if ($rel -match '(^|\\)(\.git|bin|obj|tools)(\\|$)|\.(cs|csproj|sln|ps1|py|cmd|bat|pdb)$') { throw "Unexpected payload file $rel" }
    }
}

function Confirm-WindowsMenu([string]$Dir) {
    & "$PSScriptRoot\check_dev_assembly.ps1" -BinDir (Join-Path $Dir 'Cameo')
    if ($LASTEXITCODE -ne 0) { throw 'DEV assembly check failed' }
    $support = Join-Path $root ('artifacts\playtest-verify-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $support | Out-Null
    Write-Host "Verification logs at $support\Logs"
    # Suppress first-run prompts only in the isolated probe. Never override the checkbox.
    $oldSupport = $env:CAMEO_PLAYTEST_VERIFY_DIR
    try {
        $env:CAMEO_PLAYTEST_VERIFY_DIR = $support
        $proc = Start-Process -FilePath $env:ComSpec -WorkingDirectory $Dir -ArgumentList '/d /c call ".\Start Cameo Playtest.cmd" --verify' -PassThru -WindowStyle Hidden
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

# Files of our own must not carry the builder's user folder or a private e-mail. Third-party binaries in the
# payload root hold their own authors' build paths, so only the OpenRA* ones are read there. The match is never printed.
$privatePatterns = @(
    @('a Windows user folder path', [regex]::new('(?i)(?<=[A-Z]):[\\/]+Users[\\/]+[^\\/\r\n"]+', 'Compiled')),
    @('a home folder path', [regex]::new('/home/[a-z0-9_.-]+/', 'Compiled')),
    @('a macOS user folder path', [regex]::new('/Users/[A-Za-z0-9_.-]+/', 'Compiled')),
    @('an e-mail address', [regex]::new('(?i)(?<=[A-Z0-9._%+-])@(gmail|googlemail|hotmail|outlook|live|yahoo|proton|protonmail|gmx|icloud)\.[A-Z]', 'Compiled')))

function Find-PrivateData([byte[]]$Bytes) {
    # Latin-1 keeps every byte; the second form, without NULs, also reads UTF-16 strings inside binaries.
    $text = [Text.Encoding]::GetEncoding(28591).GetString($Bytes)
    foreach ($form in @($text, $text.Replace("`0", ''))) {
        foreach ($pattern in $privatePatterns) { if ($pattern[1].IsMatch($form)) { return $pattern[0] } }
    }
    return ''
}

# $Dir is one platform folder: the start script and the payload folder Cameo.
function Assert-NoPrivateData([string]$Dir) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $payloadRoot = Join-Path $Dir 'Cameo'
    $checked = 0
    foreach ($file in [IO.Directory]::EnumerateFiles($Dir, '*', 'AllDirectories')) {
        $info = [IO.FileInfo]::new($file)
        if ($info.DirectoryName -ieq $payloadRoot -and $info.Extension -match '^\.(dll|exe|so|dylib)$' -and $info.Name -notlike 'OpenRA*') { continue }
        $rel = $file.Substring($Dir.Length + 1)
        if ($info.Extension -match '^\.(oramap|zip)$') {
            $zip = [IO.Compression.ZipFile]::OpenRead($file)
            try {
                foreach ($entry in $zip.Entries) {
                    $buffer = [IO.MemoryStream]::new()
                    $stream = $entry.Open()
                    try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
                    $kind = Find-PrivateData $buffer.ToArray()
                    if ($kind) { Stop-Package "Private data check: $rel, entry $($entry.FullName), holds $kind." }
                }
            } finally { $zip.Dispose() }
        } else {
            $kind = Find-PrivateData ([IO.File]::ReadAllBytes($file))
            if ($kind) { Stop-Package "Private data check: $rel holds $kind." }
        }
        $checked++
    }
    if ($checked -eq 0) { Stop-Package 'Private data check: no file was read.' }
    Write-Host "Private data check: $checked files, no user folder path or e-mail"
}

$otherStart = @'
Linux x64 and macOS: from the extracted directory run sh "Start Cameo Playtest.sh".
If macOS blocks launch, send the warning to the team. Do not disable system security.
On Apple Silicon use osx-arm64. On Intel Macs use osx-x64.
'@
$otherChecked = 'Linux and macOS are built, not launch-verified.'
if ($WindowsOnly) {
    $otherStart = 'This package is Windows x64 only. Linux and macOS builds come in a later pass.'
    $otherChecked = ''
}

$windows = @'
@echo off
setlocal DisableDelayedExpansion
echo Logs are in "%APPDATA%\OpenRA\Logs"
pushd "%~dp0Cameo" || goto failed
set "support=%APPDATA%\OpenRA"
set "probe="
if /i "%~1"=="--verify" (
    if not defined CAMEO_PLAYTEST_VERIFY_DIR exit /b 2
    set "support=%CAMEO_PLAYTEST_VERIFY_DIR%"
    set "probe=Cameo.VerifyPlaytest=True Game.IntroductionPromptVersion=2 Debug.SystemInformationVersionPrompt=6 Debug.SendSystemInformation=False Debug.CheckVersion=False Game.FetchNews=False"
)
if not exist "%support%" mkdir "%support%"
".\OpenRA.exe" Game.Mod=cameo-dev Engine.EngineDir=. Engine.ModSearchPaths=mods Engine.SupportDir="%support%" Cameo.ModSha=@@MODSHA@@ Cameo.EngineSha=@@ENGINESHA@@ %probe%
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
cd "$(dirname "$0")/Cameo"
chmod +x ./OpenRA ./OpenRA.Server
exec ./OpenRA Game.Mod=cameo-dev Engine.EngineDir=. Engine.ModSearchPaths=mods Cameo.ModSha=@@MODSHA@@ Cameo.EngineSha=@@ENGINESHA@@
'@

$outCreated = $false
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
    # The start scripts name the exact build, so each decision log carries it.
    $windows = $windows.Replace('@@MODSHA@@', $sha).Replace('@@ENGINESHA@@', $engine)
    $unix = $unix.Replace('@@MODSHA@@', $sha).Replace('@@ENGINESHA@@', $engine)
    $name = 'Cameo-DEV-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $sha.Substring(0,8)
    $out = Join-Path ([IO.Path]::GetFullPath($OutputRoot)) $name
    if ($out -notmatch '^[A-Za-z]:\\' -or $out.Contains(';')) { throw 'Use a local drive path without semicolons.' }
    Assert-Space $root 1GB
    Assert-Space $out 1GB
    # G1: a fresh, unique output only (7z a would otherwise update an archive left behind by an earlier run).
    if (Test-Path -LiteralPath $out) { throw "Output already exists: $out" }
    New-Item -ItemType Directory -Path $out | Out-Null
    $outCreated = $true
    $readme = @"
Cameo DEV playtest $name
Mod $sha
Engine $engine

Extract the entire archive to a short writable path. Keep the files together.
Windows x64: double-click Start Cameo Playtest.cmd.
$otherStart
The runtime is included. This folder does not need a compiler, SDK or Python.
Windows was checked at the main menu with a fresh profile and bot decision logging on.
$otherChecked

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
    $archivesChecked = 0
    foreach ($rid in $platforms) {
        Assert-Space $out ([Math]::Max(1GB, [long]$bytes))
        $dir = Join-Path $out $rid
        New-Item -ItemType Directory -Path $dir | Out-Null
        $payload = Join-Path $dir 'Cameo'
        New-Item -ItemType Directory -Path $payload | Out-Null
        $dest = $payload.Replace('\','/') + '/'
        foreach ($project in $projects) {
            # RuntimeIdentifier as an MSBuild property also works on the solution.
            Invoke-DotnetStep publish $project -c Release $dev "-p:TargetPlatform=$rid" "-p:RuntimeIdentifier=$rid" '-p:SelfContained=true' '-p:CopyGenericLauncher=true' '-p:PublishTrimmed=false' '-p:PublishSingleFile=false' '-p:DebugType=None' '-p:UseSharedCompilation=false' '-nodeReuse:false' "-p:PublishDir=$dest"
        }
        Invoke-DotnetStep msbuild CameoDev.proj '-t:StageDevContent' $dev "-p:CameoDevOutputPath=$dest" '-nodeReuse:false'
        # Debug symbols carry the builder's source paths; none goes to a tester.
        foreach ($pdb in @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force | Where-Object { $_.Extension -ieq '.pdb' })) {
            Remove-Item -LiteralPath $pdb.FullName -Force
            Write-Host "$rid removed debug symbols $($pdb.Name)"
        }
        Assert-Payload $payload $rid
        if ($rid -eq 'win-x64') {
            [IO.File]::WriteAllText("$dir\Start Cameo Playtest.cmd", ($windows -replace '\r?\n', [Environment]::NewLine) + [Environment]::NewLine, [Text.Encoding]::ASCII)
            Confirm-WindowsMenu $dir
        } else {
            [IO.File]::WriteAllText("$dir\Start Cameo Playtest.sh", ($unix -replace '\r','') + [char]10, $utf8)
        }
        [IO.File]::WriteAllText("$payload\README_PLAYTEST.txt", $readme, $utf8)
        # G1: the payload is complete (launcher and README included); nothing else is added before the checksums and the archive.
        Assert-NoSavedSettings $payload "$rid payload" @($settingsAllowed)
        Assert-NoPrivateData $dir
        $startName = if ($rid -eq 'win-x64') { 'Start Cameo Playtest.cmd' } else { 'Start Cameo Playtest.sh' }
        Write-Checksums $payload (Join-Path $dir $startName)
        $bytes = (Get-ChildItem -LiteralPath $dir -File -Recurse -Force | Measure-Object -Property Length -Sum).Sum
        if ($bytes -le 0) { throw "Empty package $rid" }
        Write-Host "$rid payload size $bytes bytes"
        Assert-Space $out ([long]($bytes * 1.1) + 64MB)
        $archive = Join-Path $out "$name-$rid.7z"
        Push-Location $dir
        try {
            & $seven a -t7z -mx=3 -mmt=2 $archive '*'
            if ($LASTEXITCODE -ne 0 -or (Get-Item -LiteralPath $archive).Length -le 0) { throw "Archive failed for $rid" }
            & $seven t $archive
            if ($LASTEXITCODE -ne 0) { throw "Archive integrity check failed for $rid" }
            $listed = Assert-ArchiveListing $archive $rid
            Assert-ArchivedSettingsHash $archive $rid $out
            $archivesChecked++
            Write-Host "$rid archive listing checked: $listed entries, no saved settings"
        } finally { Pop-Location }
        Write-Host "$archive $((Get-Item -LiteralPath $archive).Length) bytes SHA256 $((Get-FileHash -LiteralPath $archive).Hash)"
    }
    [IO.File]::WriteAllText("$out\README_PLAYTEST.txt", $readme, $utf8)
    # G1: the whole output tree, then every archive must have been listed, before the checksums and the success message.
    $allowedOutput = @($platforms | ForEach-Object { "$_/Cameo/$settingsAllowed" })
    Assert-NoSavedSettings $out "output tree" $allowedOutput
    if ($archivesChecked -ne @($platforms).Count) { Stop-Package "Settings check: $archivesChecked of $(@($platforms).Count) archives were listed." }
    Write-Checksums $out
    Assert-NoSavedSettings $out "output tree after checksums" $allowedOutput
    Write-Host "Local playtest complete at $out"
} catch {
    # Mark the output as incomplete, but only a folder this run created. Any failure counts, not only the settings checks.
    if ($outCreated) {
        try { [IO.File]::WriteAllText((Join-Path $out 'INCOMPLETE_DO_NOT_SHIP.txt'), "Packaging stopped: " + $_.Exception.Message + [Environment]::NewLine + "Do not hand out anything from this folder." + [Environment]::NewLine, $utf8) } catch { }
    }
    throw
} finally { Pop-Location }
