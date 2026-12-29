param([string]$OutputDirectory = 'artifacts/verification/package-tests')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\package-validation.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.IO.Compression
$taskTestRoot = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) $OutputDirectory) ([Guid]::NewGuid().ToString('N'))
$taskPublished = Join-Path $taskTestRoot 'pet'
New-Item -ItemType Directory -Path (Join-Path $taskPublished 'runtime'), (Join-Path $taskPublished 'Assets\Pet') -Force | Out-Null
[IO.File]::WriteAllBytes((Join-Path $taskPublished 'DesktopPet.exe'), [byte[]](1,2,3,4))
[IO.File]::WriteAllBytes((Join-Path $taskPublished 'DesktopPet.dll'), [byte[]](5,6,7,8))
[IO.File]::WriteAllBytes((Join-Path $taskPublished 'runtime\dotnet.exe'), [byte[]](9,10,11,12))
[IO.File]::WriteAllBytes((Join-Path $taskPublished 'Assets\Pet\frame.png'), [byte[]](13,14,15,16))
[IO.File]::WriteAllBytes((Join-Path $taskPublished 'empty.txt'), [byte[]]@())
$taskEntries = @(Get-ChildItem -LiteralPath $taskPublished -Recurse -File | ForEach-Object {
    [pscustomobject]@{ Name = 'pet/' + $_.FullName.Substring($taskPublished.Length + 1).Replace([char]92, [char]47); Bytes = [IO.File]::ReadAllBytes($_.FullName) }
})
function Test-TaskPackageCase {
    param([string]$Name, [object[]]$Entries, [bool]$ShouldPass)
    $taskZipPath = Join-Path $taskTestRoot ($Name + '.zip')
    $taskZip = [IO.Compression.ZipFile]::Open($taskZipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($taskEntry in $Entries) {
            $taskStream = $taskZip.CreateEntry($taskEntry.Name).Open()
            try { $taskStream.Write($taskEntry.Bytes, 0, $taskEntry.Bytes.Length) }
            finally { $taskStream.Dispose() }
        }
    } finally { $taskZip.Dispose() }
    $taskFailure = $null
    try { Test-DesktopPetPackage -OutputDirectory $taskPublished -ArchivePath $taskZipPath | Out-Null }
    catch { $taskFailure = $_ }
    if ($ShouldPass -and $taskFailure) { throw "$Name unexpectedly failed: $taskFailure" }
    if (-not $ShouldPass -and -not $taskFailure) { throw "$Name unexpectedly accepted a corrupt package" }
    Write-Output "PASS: $Name"
}
Test-TaskPackageCase 'valid' $taskEntries $true
Test-TaskPackageCase 'windows-separators' @($taskEntries | ForEach-Object {
    [pscustomobject]@{ Name=$_.Name.Replace([char]47,[char]92); Bytes=$_.Bytes }
}) $true
Test-TaskPackageCase 'empty-payloads' @($taskEntries | ForEach-Object {
    [pscustomobject]@{ Name=$_.Name; Bytes=[byte[]]@() }
}) $false
foreach ($taskCorruptFile in @('DesktopPet.exe','DesktopPet.dll','runtime/dotnet.exe','Assets/Pet/frame.png')) {
    Test-TaskPackageCase ('changed-' + $taskCorruptFile.Replace('/','-')) @($taskEntries | ForEach-Object {
        $taskBytes = $_.Bytes
        if ($_.Name -eq "pet/$taskCorruptFile") { $taskBytes = [byte[]](16,15,14,13) }
        [pscustomobject]@{ Name=$_.Name; Bytes=$taskBytes }
    }) $false
}
Test-TaskPackageCase 'missing-file' @($taskEntries | Where-Object Name -ne 'pet/DesktopPet.dll') $false
Test-TaskPackageCase 'unexpected-file' ($taskEntries + [pscustomobject]@{ Name='pet/extra.dll'; Bytes=[byte[]](1) }) $false
Test-TaskPackageCase 'duplicate-file' ($taskEntries + [pscustomobject]@{ Name='pet/DESKTOPPET.EXE'; Bytes=[byte[]](1,2,3,4) }) $false
Test-TaskPackageCase 'parent-traversal' ($taskEntries + [pscustomobject]@{ Name='pet/../escape'; Bytes=[byte[]]@() }) $false
Test-TaskPackageCase 'unexpected-directory' ($taskEntries + [pscustomobject]@{ Name='pet/stale/'; Bytes=[byte[]]@() }) $false
Test-TaskPackageCase 'valid-directories' ($taskEntries + @(
    [pscustomobject]@{ Name='pet/'; Bytes=[byte[]]@() },
    [pscustomobject]@{ Name='pet/Assets/'; Bytes=[byte[]]@() }
)) $true
Write-Output 'Package checks passed: 13'
