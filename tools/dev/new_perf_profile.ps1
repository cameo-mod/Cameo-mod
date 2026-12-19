# Builder-only. Supply this new directory as Engine.SupportDir for each DEV perf arm.
# Never use this for the package's fresh-profile menu check or a tester launch.
param([Parameter(Mandatory = $true)][string]$SupportDir)
$ErrorActionPreference = 'Stop'
if ($env:CameoOfficialPackaging -eq 'true') { throw 'DEV profiles only.' }
$path = [IO.Path]::GetFullPath($SupportDir)
if (Test-Path -LiteralPath $path) { throw 'Use a new isolated perf profile.' }
New-Item -ItemType Directory -Path $path | Out-Null
$settings = Join-Path $path 'settings.yaml'
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText($settings, "CameoDebug:`n`tBotDecisionLog: False`n", $utf8)
$receipt = [ordered]@{
    support_dir = $path
    bot_decision_log = $false
    settings_sha256 = (Get-FileHash -LiteralPath $settings -Algorithm SHA256).Hash
    source = 'isolated perf profile'
}
[IO.File]::WriteAllText((Join-Path $path 'perf-profile.json'), ($receipt | ConvertTo-Json), $utf8)
$receipt
