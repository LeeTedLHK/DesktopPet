param([string]$OutputDirectory = 'artifacts/verification/publish-tests')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\package-validation.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression

# Each case copies the real publisher into its own workspace. The child process
# sees a fake dotnet command and never builds or starts DesktopPet.
$taskWorkspace = Split-Path -Parent $PSScriptRoot
$taskTestRoot = Join-Path (Join-Path $taskWorkspace $OutputDirectory) ([Guid]::NewGuid().ToString('N'))
$taskShell = (Get-Process -Id $PID).Path
$taskCaseCount = 0
New-Item -ItemType Directory -Path $taskTestRoot -Force | Out-Null
$taskRunner = @'
param([string]$Mode)
$ErrorActionPreference = 'Stop'
function global:dotnet {
    $outputIndex = [Array]::IndexOf($args, '-o')
    if ($outputIndex -lt 0) { throw 'Fixture expected dotnet publish -o.' }
    $outputPath = $args[$outputIndex + 1]
    New-Item -ItemType Directory -Path (Join-Path $outputPath 'Assets\Pet') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $outputPath 'DesktopPet.exe'), 'new-executable')
    [IO.File]::WriteAllText((Join-Path $outputPath 'DesktopPet.dll'), 'new-library')
    [IO.File]::WriteAllText((Join-Path $outputPath 'Assets\Pet\frame.png'), 'new-frame')
    if ($Mode -eq 'hidden') {
        $hiddenPath = Join-Path $outputPath 'required-hidden.dll'
        [IO.File]::WriteAllText($hiddenPath, 'hidden-payload')
        [IO.File]::SetAttributes($hiddenPath, [IO.FileAttributes]::Hidden)
    }
    $global:LASTEXITCODE = 0
}
& "$PSScriptRoot\scripts\publish.ps1" -SelfContained -OutputDirectory artifacts/publish/pet -ArchiveName DesktopPet-fixture.zip
'@

function Assert-TaskPublish {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) { throw $Message }
}

function Test-TaskPublishCase {
    param([string]$Name, [bool]$HasPrevious, [bool]$HiddenPayload, [bool]$LockArchive)
    $caseRoot = Join-Path $taskTestRoot ('case-' + ($script:taskCaseCount + 1))
    $scripts = Join-Path $caseRoot 'scripts'
    $published = Join-Path $caseRoot 'artifacts\publish\pet'
    $archive = Join-Path $caseRoot 'artifacts\DesktopPet-fixture.zip'
    New-Item -ItemType Directory -Path $scripts, (Split-Path -Parent $published) -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $caseRoot 'case.txt'), $Name)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'publish.ps1'), (Join-Path $PSScriptRoot 'package-validation.ps1') -Destination $scripts
    Set-Content -LiteralPath (Join-Path $scripts 'use-dotnet.ps1') -Value '# Isolated fixture: no SDK or environment changes.' -Encoding UTF8
    Set-Content -LiteralPath (Join-Path $caseRoot 'run.ps1') -Value $taskRunner -Encoding UTF8
    if ($HasPrevious) {
        New-Item -ItemType Directory -Path $published -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $published 'DesktopPet.exe'), 'previous-executable')
        [IO.File]::WriteAllText((Join-Path $published 'legacy.txt'), 'previous-only')
        Compress-Archive -LiteralPath $published -DestinationPath $archive
    } elseif ($LockArchive) {
        [IO.File]::WriteAllText($archive, 'previous-archive-without-directory')
    }
    $oldArchiveHash = if (Test-Path -LiteralPath $archive) { (Get-FileHash -LiteralPath $archive).Hash } else { $null }
    $archiveLock = $null
    try {
        if ($LockArchive) { $archiveLock = [IO.File]::Open($archive, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::None) }
        $mode = if ($HiddenPayload) { 'hidden' } else { 'valid' }
        $stdout = Join-Path $caseRoot 'stdout.log'
        $stderr = Join-Path $caseRoot 'stderr.log'
        $runner = Join-Path $caseRoot 'run.ps1'
        $arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-File', ('"' + $runner + '"'), '-Mode', $mode)
        $process = Start-Process -FilePath $taskShell -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    } finally {
        if ($archiveLock) { $archiveLock.Dispose() }
    }
    $shouldPass = -not $HiddenPayload -and -not $LockArchive
    $caseLog = (Get-Content -LiteralPath $stdout -Raw) + (Get-Content -LiteralPath $stderr -Raw)
    if ($shouldPass) {
        Assert-TaskPublish ($process.ExitCode -eq 0) "$Name failed (exit $($process.ExitCode)): $caseLog"
        Assert-TaskPublish ([IO.File]::ReadAllText((Join-Path $published 'DesktopPet.exe')) -eq 'new-executable') "$Name did not promote the new executable."
        Assert-TaskPublish (-not (Test-Path -LiteralPath (Join-Path $published 'legacy.txt'))) "$Name merged a stale file into the new output."
        Test-DesktopPetPackage -OutputDirectory $published -ArchivePath $archive | Out-Null
        if ($HasPrevious) {
            $previous = @(Get-ChildItem -LiteralPath (Split-Path -Parent $published) -Directory -Force | Where-Object Name -match '^\.p\d+-previous-')
            Assert-TaskPublish ($previous.Count -eq 1) "$Name did not retain exactly one previous build."
            Assert-TaskPublish ([IO.File]::ReadAllText((Join-Path $previous[0].FullName 'DesktopPet.exe')) -eq 'previous-executable') "$Name changed the retained previous build."
        }
    } else {
        Assert-TaskPublish ($process.ExitCode -ne 0) "$Name unexpectedly succeeded."
        if ($HiddenPayload) {
            Assert-TaskPublish ($caseLog -match 'ZIP missing file: pet/required-hidden.dll') "$Name failed before reaching package validation: $caseLog"
        } else {
            Assert-TaskPublish ($caseLog -match 'PASS: ZIP matches all 3 published files') "$Name failed before reaching the archive commit: $caseLog"
            Assert-TaskPublish ($caseLog -match 'Replace') "$Name did not exercise replacement of the locked archive: $caseLog"
        }
        if ($HasPrevious) {
            Assert-TaskPublish ([IO.File]::ReadAllText((Join-Path $published 'DesktopPet.exe')) -eq 'previous-executable') "$Name replaced the previous executable after failure."
            Assert-TaskPublish ([IO.File]::ReadAllText((Join-Path $published 'legacy.txt')) -eq 'previous-only') "$Name did not restore the complete previous directory."
        } else {
            Assert-TaskPublish (-not (Test-Path -LiteralPath $published)) "$Name left an uncommitted final publish directory."
        }
        if ($oldArchiveHash) {
            Assert-TaskPublish ((Get-FileHash -LiteralPath $archive).Hash -eq $oldArchiveHash) "$Name changed the previous archive after failure."
        } else {
            Assert-TaskPublish (-not (Test-Path -LiteralPath $archive)) "$Name left an uncommitted final archive."
        }
    }
    $script:taskCaseCount++
    Write-Output "PASS: $Name"
}

Test-TaskPublishCase 'first-publish' $false $false $false
Test-TaskPublishCase 'replace-publish' $true $false $false
Test-TaskPublishCase 'hidden-file-preserves-previous' $true $true $false
Test-TaskPublishCase 'hidden-file-first-publish' $false $true $false
Test-TaskPublishCase 'locked-archive-restores-previous' $true $false $true
Test-TaskPublishCase 'locked-archive-without-previous-directory' $false $false $true
Write-Output "Publish checks passed: $taskCaseCount"
Write-Output "Evidence: $taskTestRoot"
