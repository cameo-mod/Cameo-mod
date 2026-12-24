"""PKG-SETTINGS-CHECK-01 (G1): static contract of the saved-settings exclusion in tools/dev/package_playtest.ps1.

New file; the published contracts (test_playtest_package_contract.py, test_dev_launcher_contract.py) stay untouched.
Reads the script text only. It starts no package build and no process.
"""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def package():
    return (ROOT / "tools/dev/package_playtest.ps1").read_text(encoding="utf-8-sig")


def before(text, first, second, label):
    a = text.index(first)
    b = text.index(second, a)
    assert a < b, label


def guard_block(text):
    return text.split("function Stop-Package", 1)[1].split("function Assert-Payload", 1)[0]


def test_guard_functions_exist_and_match_both_spellings_case_insensitively():
    text = package()
    for name in ("function Stop-Package", "function Test-SavedSettingsName",
                 "function Assert-NoSavedSettings", "function Assert-ArchiveListing"):
        assert name in text
    block = guard_block(text)
    assert "-ieq 'settings.yaml'" in block
    assert "-ieq 'settings.yml'" in block
    # Trailing dots and spaces are the same file on Windows.
    assert "TrimEnd('.', ' ')" in block


def archived_hash_function(block):
    return block.split("function Assert-ArchivedSettingsHash", 1)[1]


def test_guard_never_repairs_reads_or_excepts():
    block = guard_block(package())
    # The one deletion is the temp directory that Assert-ArchivedSettingsHash created itself (checked below).
    rest = block.split("function Assert-ArchivedSettingsHash", 1)[0]
    for forbidden in ("Remove-Item", "Move-Item", "Rename-Item", "Get-Content", "ReadAllText", "-ErrorAction SilentlyContinue"):
        assert forbidden not in rest
    tail = archived_hash_function(block)
    for forbidden in ("Move-Item", "Rename-Item", "Get-Content", "ReadAllText", "-ErrorAction SilentlyContinue"):
        assert forbidden not in tail
    assert tail.count("Remove-Item") == 1 and "Remove-Item -LiteralPath $temp -Recurse -Force" in tail
    assert block.count("Remove-Item") == 1
    # Fail closed: reparse points and an empty tree stop the build; a hit is a throw, not a warning.
    assert "ReparsePoint" in block
    assert "empty tree" in block
    assert "Write-Warning" not in block


def test_archive_listing_is_checked_from_the_archive_itself():
    block = guard_block(package())
    listing = block.split("function Assert-ArchiveListing", 1)[1]
    assert "& $seven l -slt $Archive" in listing
    assert "$LASTEXITCODE -ne 0" in listing
    assert "'----------'" in listing
    assert "unparseable listing line" in listing
    assert "entry without exactly one path" in listing
    # The archive root holds the start script and the Cameo folder, nothing else.
    assert "Unexpected archive root entry" in listing
    assert "!$path.StartsWith('Cameo/', [StringComparison]::Ordinal)" in listing
    for expected in ("Cameo/README_PLAYTEST.txt", "Cameo/mods/cameo-dev/mod.yaml", "Start Cameo Playtest.cmd", "Start Cameo Playtest.sh"):
        assert expected in listing


def test_payload_check_runs_after_everything_is_staged_and_before_checksums_and_archive():
    text = package()
    loop = text.split("foreach ($rid in $platforms) {", 1)[1]
    before(loop, 'Start Cameo Playtest.cmd", (', 'Assert-NoSavedSettings $payload "$rid payload"', "windows launcher staged first")
    before(loop, 'Start Cameo Playtest.sh", (', 'Assert-NoSavedSettings $payload "$rid payload"', "unix launcher staged first")
    before(loop, "Confirm-WindowsMenu $dir", 'Assert-NoSavedSettings $payload "$rid payload"', "menu probe before the check")
    before(loop, '"$payload\\README_PLAYTEST.txt"', 'Assert-NoSavedSettings $payload "$rid payload"', "README staged first")
    before(loop, 'Assert-NoSavedSettings $payload "$rid payload"', "Assert-NoPrivateData $dir", "private data check with the payload complete")
    before(loop, "Assert-NoPrivateData $dir", "Write-Checksums $payload (Join-Path $dir $startName)", "check before the payload checksums")
    before(loop, "Write-Checksums $payload (Join-Path $dir $startName)", "& $seven a -t7z", "checksums before the archive")
    before(loop, "& $seven t $archive", "Assert-ArchiveListing $archive $rid", "listing after the integrity test")
    before(loop, "Assert-ArchiveListing $archive $rid", "$archivesChecked++", "count only a listed archive")


def test_whole_tree_and_every_archive_are_confirmed_before_the_root_checksums():
    text = package()
    tail = text.split("foreach ($rid in $platforms) {", 1)[1].split("Write-Host \"$archive ", 1)[1]
    before(tail, '"$out\\README_PLAYTEST.txt"', 'Assert-NoSavedSettings $out "output tree"', "root README staged first")
    before(tail, 'Assert-NoSavedSettings $out "output tree"', "$archivesChecked -ne @($platforms).Count", "archive count confirmed")
    before(tail, "$archivesChecked -ne @($platforms).Count", "Write-Checksums $out", "before the root checksums")
    before(tail, "Write-Checksums $out", 'Assert-NoSavedSettings $out "output tree after checksums"', "final scan")
    before(tail, 'Assert-NoSavedSettings $out "output tree after checksums"', "Local playtest complete", "success message last")
    assert "$archivesChecked = 0" in text
    assert "Output already exists" in text


def test_the_engine_chrome_file_is_allowed_by_exact_path_only():
    text = package()
    block = guard_block(text)
    # CameoDev.proj stages engine/mods/common/** to mods/common/**; mod.yaml loads common|chrome/settings.yaml. It is UI chrome, not a saved setting.
    assert "$settingsAllowed = 'mods/common/chrome/settings.yaml'" in text
    assert "-ceq $settingsAllowed" in block
    assert "$exact = @($AllowedPaths | Where-Object { $_ -ceq $rel })" in block
    assert "$exact.Count -ne 1 -or $isFolder" in block
    # No leaf-name or wildcard exception, and the allowlist has exactly one entry.
    assert text.count("$settingsAllowed =") == 1
    assert "-like" not in block and "-match 'settings" not in block
    # Both scans go through the allowlist: the payload by its own path, the output root by platform folder, Cameo and path.
    assert 'Assert-NoSavedSettings $payload "$rid payload" @($settingsAllowed)' in text
    assert "Test-SettingsAllowedListed $path.Substring(6) $folder $size" in block
    assert '$allowedOutput = @($platforms | ForEach-Object { "$_/Cameo/$settingsAllowed" })' in text
    assert 'Assert-NoSavedSettings $out "output tree" $allowedOutput' in text
    assert 'Assert-NoSavedSettings $out "output tree after checksums" $allowedOutput' in text


def test_incomplete_marker_covers_any_failure_and_only_a_folder_this_run_created():
    text = package()
    assert "$outCreated = $false" in text
    before(text, "$outCreated = $false", "Push-Location $root", "flag set before the try")
    before(text, "if (Test-Path -LiteralPath $out) { throw", "New-Item -ItemType Directory -Path $out", "refuse an existing output first")
    before(text, "New-Item -ItemType Directory -Path $out", "$outCreated = $true", "flag only after creation")
    tail = text.split("$outCreated = $true", 1)[1]
    assert "} catch {" in tail and "if ($outCreated)" in tail and "INCOMPLETE_DO_NOT_SHIP.txt" in tail
    before(tail, "} catch {", "} finally { Pop-Location }", "catch before finally")
    catch = tail.split("} catch {", 1)[1].split("} finally { Pop-Location }", 1)[0]
    assert catch.rstrip().endswith("throw")
    # Stop-Package no longer writes anything: the marker has one writer.
    stop = text.split("function Stop-Package", 1)[1].split("function ", 1)[0]
    assert "WriteAllText" not in stop and "throw $Message" in stop


def test_the_allowed_file_must_equal_the_pinned_engine_source_and_the_hit_is_reported():
    text = package()
    block = guard_block(text)
    # Folder scans compare the SHA-256 with the engine source file; archive listings compare path, folder flag and size.
    assert "(Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash -cne $settingsAllowedSha" in block
    assert "$Size -eq $settingsAllowedSize" in block
    assert "$entry.Length -ne $settingsAllowedSize" in block
    # The reference is a constant from the pinned engine sources (git show at 92118097 and a4c4ca43: same bytes), never read back from the working engine tree.
    assert "$settingsAllowedSha = '26C6999A92EB1FEA75B4A1F0AA050CCFC32E145941FAEBE9B65AD6A020D3ED9A'" in text
    assert "$settingsAllowedSize = 1288L" in text
    assert "chromeSource" not in text
    assert "Get-FileHash -LiteralPath $chromeSource" not in text
    assert text.count("$settingsAllowedSha =") == 1 and text.count("$settingsAllowedSize =") == 1
    # A listing record must say "Folder = -" itself before the allowed file passes.
    assert "$Folder -ceq '-'" in block
    assert "$folder = ''" in block
    assert "$folder = $false" not in block
    # Every scan reports its allowlisted hit, a folder scan also how many files it walked; anything else already threw.
    assert 'Write-Host "Settings check ($Stage): $allowed allowlisted (sha ok), 0 other, $files files scanned"' in block
    assert "if ($isFolder) { $pending.Push($entry.FullName) } else { $files++ }" in block
    assert 'Write-Host "Settings check (archive $Rid): $allowed allowlisted (path and size ok), 0 other"' in block
    # A directory of that name is never allowed.
    assert 'if ($exact.Count -ne 1 -or $isFolder -or ' in block
    assert 'Stop-Package "Settings check ($Stage): unexpected settings entry $rel."' in block


def test_the_engine_chrome_file_is_required_exactly_once_in_every_payload():
    block = guard_block(package())
    scan = block.split("function Assert-NoSavedSettings", 1)[1].split("function Assert-ArchiveListing", 1)[0]
    # Counted per allowed path: the caller names one path for a payload folder, one per platform for the output root.
    required = "foreach ($rel in $AllowedPaths) { if ($counts[$rel] -ne 1) { Stop-Package"
    assert "$counts = @{}; foreach ($rel in $AllowedPaths) { $counts[$rel] = 0 }" in scan
    assert "$counts[$exact[0]]++" in scan
    assert required in scan
    assert "expected exactly one $rel" in scan
    # The requirement runs after the whole walk (and after the empty-tree stop) and before the success line.
    before(scan, "if ($isFolder) { $pending.Push($entry.FullName) }", "empty tree", "empty-tree stop after the walk")
    before(scan, "empty tree", required, "required check after the empty-tree stop")
    before(scan, required, 'Write-Host "Settings check ($Stage)', "required check before the success line")
    # A missing file cannot pass: nothing after the requirement treats a zero count as fine.
    assert "-eq 0" not in scan.split(required, 1)[1]
    # Size is part of the tree test, not only the hash.
    before(scan, "$entry.Length -ne $settingsAllowedSize", "Get-FileHash", "size before the hash")


def test_the_archive_must_list_the_engine_chrome_file_exactly_once():
    block = guard_block(package())
    listing = block.split("function Assert-ArchiveListing", 1)[1].split("function Assert-ArchivedSettingsHash", 1)[0]
    assert "if ($allowed -ne 1) { Stop-Package" in listing
    assert "must be listed exactly once" in listing
    before(listing, "for ($i = $start[0] + 1;", "if ($allowed -ne 1)", "count checked after the listing loop")
    before(listing, "if ($allowed -ne 1)", 'Write-Host "Settings check (archive $Rid)', "count checked before the success line")


def test_the_archived_bytes_of_the_one_allowed_entry_are_hashed_from_a_temp_extract():
    text = package()
    block = guard_block(text)
    fn = archived_hash_function(block)
    # Only that one entry is extracted, to a fresh directory outside the output tree, and the directory is deleted afterwards.
    assert "[IO.Path]::GetTempPath()" in fn and "[guid]::NewGuid()" in fn
    assert '& $seven e $Archive "-o$temp" -y -- $entry' in fn
    assert '$entry = ("Cameo/$settingsAllowed").Replace' in fn
    assert "$LASTEXITCODE -ne 0" in fn
    # Fail closed on anything but exactly one regular file named settings.yaml with the constant size and hash.
    assert "$files.Count -ne 1" in fn
    assert "-is [IO.DirectoryInfo]" in fn and "ReparsePoint" in fn and "-cne 'settings.yaml'" in fn
    assert "$file.Length -ne $settingsAllowedSize" in fn
    assert "(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $settingsAllowedSha" in fn
    before(fn, "New-Item -ItemType Directory -Path $temp", "try {", "directory created before the try")
    # Boundary: both paths resolved to full paths; a temp directory equal to or inside the output root stops the build BEFORE anything is created.
    assert "[IO.Path]::GetFullPath($temp)" in fn and "[IO.Path]::GetFullPath($OutputRoot)" in fn
    assert "$tempFull -ieq $rootFull" in fn
    assert "($tempFull + '\\').StartsWith($rootFull + '\\', [StringComparison]::OrdinalIgnoreCase)" in fn
    before(fn, "is the output root or inside it", "New-Item -ItemType Directory -Path $temp", "boundary stop before the directory is created")
    # Deletion fails closed: the delete always runs, its error is kept, and success is only reached with the directory gone.
    assert "Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction Stop" in fn
    assert "$deleteError = $_.Exception.Message" in fn
    assert "if ($failure) { throw $failure }" in fn
    assert "if ($deleteError -or (Test-Path -LiteralPath $temp)) { Stop-Package" in fn
    assert "} finally {" not in fn  # no swallowing cleanup block
    before(fn, "Remove-Item -LiteralPath $temp -Recurse -Force", "if ($deleteError -or (Test-Path", "delete before its verdict")
    before(fn, "if ($deleteError -or (Test-Path", 'Write-Host "Settings check (archive $Rid): archived engine chrome file sha ok', "success only after the delete is verified")
    assert "catch { Write-Host" not in fn
    # The temp directory never lives under the output tree: it comes from GetTempPath, not from $out or $dir.
    assert "$out" not in fn and "$dir" not in fn
    # Called once per archive, after the listing check and before the archive is counted.
    loop = text.split("foreach ($rid in $platforms) {", 1)[1]
    before(loop, "Assert-ArchiveListing $archive $rid", "Assert-ArchivedSettingsHash $archive $rid", "bytes after the listing")
    before(loop, "Assert-ArchivedSettingsHash $archive $rid", "$archivesChecked++", "count only a hashed archive")
    assert text.count("Assert-ArchivedSettingsHash $archive $rid") == 1
