param(
    [switch]$StartCheck,
    [string]$OutputDirectory = 'artifacts/publish/p24-win-x64',
    [string]$ArchiveName = 'DesktopPet-P24-win-x64.zip'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\package-validation.ps1"
$taskRoot = Split-Path -Parent $PSScriptRoot
$taskSource = Join-Path $taskRoot 'src\DesktopPet\Assets\Pet'
$taskOutput = Join-Path $taskRoot $OutputDirectory
$taskLeaf = Split-Path -Leaf $taskOutput
$taskAssetOutput = Join-Path $taskOutput 'Assets\Pet'
$taskExpected = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
$taskCount = 0
# Match csproj content: ball photograph and walking video are development references only.
foreach ($taskFile in Get-ChildItem -LiteralPath $taskSource -Recurse -File | Where-Object { $_.Extension -in '.png','.json' -or $_.Name -eq 'pet.jpg' }) {
    $taskRelative = $taskFile.FullName.Substring($taskSource.Length).TrimStart('\')
    [void]$taskExpected.Add($taskRelative)
    $taskTarget = Join-Path $taskAssetOutput $taskRelative
    if (-not (Test-Path -LiteralPath $taskTarget)) { throw "Missing published asset: $taskRelative" }
    if ((Get-FileHash -LiteralPath $taskFile.FullName).Hash -ne (Get-FileHash -LiteralPath $taskTarget).Hash) {
        throw "Asset hash differs: $taskRelative"
    }
    $taskCount++
}
foreach ($taskFile in Get-ChildItem -LiteralPath $taskAssetOutput -Recurse -File | Where-Object { $_.Extension -in '.png','.jpg','.json' }) {
    $taskRelative = $taskFile.FullName.Substring($taskAssetOutput.Length).TrimStart('\')
    if (-not $taskExpected.Contains($taskRelative)) { throw "Stale published asset: $taskRelative" }
}
Write-Output "PASS: $taskCount published assets match source hashes, no stale images"
$taskRuntimeOutput = Join-Path $taskOutput 'runtime'
if (Test-Path -LiteralPath (Join-Path $taskRuntimeOutput 'dotnet.exe') -PathType Leaf) {
    & (Join-Path $taskRuntimeOutput 'dotnet.exe') --list-runtimes
    if ($LASTEXITCODE -ne 0) { throw 'Private runtime is unusable' }
} else {
    $taskRuntimeOutput = $taskOutput
    foreach ($taskRuntimeFile in @('hostfxr.dll','hostpolicy.dll','coreclr.dll','wpfgfx_cor3.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $taskOutput $taskRuntimeFile) -PathType Leaf)) {
            throw "Missing self-contained runtime file: $taskRuntimeFile"
        }
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $taskOutput 'DesktopPet.exe') -PathType Leaf)) { throw 'Missing DesktopPet.exe' }
if ([IO.Path]::GetFileName($ArchiveName) -ne $ArchiveName -or -not $ArchiveName.EndsWith('.zip')) {
    throw 'ArchiveName must be a ZIP file name without directory components.'
}
$taskArchivePath = Join-Path (Join-Path $taskRoot 'artifacts') $ArchiveName
Test-DesktopPetPackage -OutputDirectory $taskOutput -ArchivePath $taskArchivePath
if ($StartCheck) {
    $taskExtractRoot = Join-Path $taskRoot ('artifacts\verification\package-' + [Guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($taskArchivePath, $taskExtractRoot)
    $taskRuntimeRelative = $taskRuntimeOutput.Substring($taskOutput.Length)
    $taskOutput = Join-Path $taskExtractRoot $taskLeaf
    $taskRuntimeOutput = $taskOutput + $taskRuntimeRelative
    $taskExe = Join-Path $taskOutput 'DesktopPet.exe'
    $taskProcess = Start-Process -FilePath $taskExe -WorkingDirectory $taskOutput -WindowStyle Hidden -PassThru
    if ($taskProcess.WaitForExit(5000)) { throw "EXE exited during startup: $($taskProcess.ExitCode)" }
    $taskProcess.Refresh()
    $taskModuleNames = @('hostfxr.dll','hostpolicy.dll','coreclr.dll','wpfgfx_cor3.dll')
    $taskModules = @($taskProcess.Modules | Where-Object { $_.ModuleName -in $taskModuleNames } |
        Select-Object ModuleName,FileName)
    if ($taskModules.Count -ne 4) { throw 'Startup did not load all expected runtime modules' }
    foreach ($taskModule in $taskModules) {
        if (-not $taskModule.FileName.StartsWith($taskRuntimeOutput + '\', [StringComparison]::OrdinalIgnoreCase)) {
            throw "System runtime unexpectedly loaded: $($taskModule.ModuleName)"
        }
    }
    $taskLogFile = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ("DesktopPet\logs\" + (Get-Date -Format 'yyyy-MM-dd') + '.log')
    $taskSignalBefore = @(Get-Content -LiteralPath $taskLogFile -ErrorAction SilentlyContinue | Select-String -SimpleMatch 'Existing instance revealed by startup signal').Count
    $taskSecond = Start-Process -FilePath $taskExe -WorkingDirectory $taskOutput -WindowStyle Hidden -PassThru
    if (-not $taskSecond.WaitForExit(5000) -or $taskSecond.ExitCode -ne 0) { throw 'Single-instance startup check failed' }
    $taskSignalReceived = $false
    for ($taskSignalAttempt = 0; $taskSignalAttempt -lt 20; $taskSignalAttempt++) {
        $taskSignalAfter = @(Get-Content -LiteralPath $taskLogFile -ErrorAction SilentlyContinue | Select-String -SimpleMatch 'Existing instance revealed by startup signal').Count
        if ($taskSignalAfter -gt $taskSignalBefore) { $taskSignalReceived = $true; break }
        Start-Sleep -Milliseconds 100
    }
    if (-not $taskSignalReceived) { throw 'Second instance exited without revealing existing instance' }
    $taskProcess.Refresh()
    if ($taskProcess.HasExited -or -not $taskProcess.Responding) { throw 'Final EXE is not responding' }
    $taskReport = @{ ProcessId=$taskProcess.Id; Responding=$taskProcess.Responding; Exe=$taskExe;
        RuntimeModules=$taskModules; DuplicateExitCode=$taskSecond.ExitCode; ExistingInstanceSignal=$taskSignalReceived; AssetCount=$taskCount }
    $taskReport | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $taskRoot "artifacts\verification\$taskLeaf-startup.json") -Encoding UTF8
    Write-Output "PASS: final EXE running (PID $($taskProcess.Id)), private runtime loaded, duplicate startup reveals existing instance and exits 0"
}
