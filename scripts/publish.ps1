param(
    [switch]$SelfContained,
    [string]$OutputDirectory = 'artifacts/publish/p32-win-x64',
    [string]$ArchiveName = 'DesktopPet-P32-win-x64.zip'
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\package-validation.ps1"
function Move-TaskPublishDirectory {
    param([string]$Source, [string]$Destination)
    $taskMoveSource = [IO.Path]::GetFullPath($Source)
    $taskMoveTarget = [IO.Path]::GetFullPath($Destination)
    if (-not $taskMoveSource.StartsWith($taskPublishPrefix, [StringComparison]::OrdinalIgnoreCase) -or
        -not $taskMoveTarget.StartsWith($taskPublishPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing a directory move outside artifacts/publish/.'
    }
    # A recently published EXE can temporarily hold a directory handle while
    # Windows indexes/scans it. Retry the same rename; never merge directories.
    for ($taskAttempt = 0; $taskAttempt -lt 24; $taskAttempt++) {
        try {
            [IO.Directory]::Move($taskMoveSource, $taskMoveTarget)
            return
        } catch {
            if ($taskAttempt -eq 23) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}
try {
    . "$PSScriptRoot\use-dotnet.ps1"
    Push-Location (Split-Path -Parent $PSScriptRoot)
    try {
        $taskOutput = [IO.Path]::GetFullPath((Join-Path (Get-Location) $OutputDirectory))
        $taskPublishRoot = [IO.Path]::GetFullPath((Join-Path (Get-Location) 'artifacts\publish'))
        $taskPublishPrefix = $taskPublishRoot.TrimEnd('\') + '\'
        if (-not $taskOutput.StartsWith($taskPublishPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'OutputDirectory must be a child directory of this workspace artifacts/publish/.'
        }
        if ([IO.Path]::GetFileName($ArchiveName) -ne $ArchiveName -or -not $ArchiveName.EndsWith('.zip')) {
            throw 'ArchiveName must be a ZIP file name without directory components.'
        }
        $taskOutputParent = Split-Path -Parent $taskOutput
        New-Item -ItemType Directory -Path $taskOutputParent -Force | Out-Null
        $taskStageRoot = Join-Path $taskOutputParent ('.p32-stage-' + [Guid]::NewGuid().ToString('N'))
        $taskStage = Join-Path $taskStageRoot ([IO.Path]::GetFileName($taskOutput))
        if ($SelfContained) {
            dotnet publish src/DesktopPet/DesktopPet.csproj -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -o $taskStage
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        } else {
            # Prefer the official runtime already installed on this build machine.
            $taskDotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
            $taskDesktopRoot = Join-Path $taskDotnetRoot 'shared\Microsoft.WindowsDesktop.App'
            if (-not (Test-Path -LiteralPath $taskDesktopRoot)) {
                throw 'No local Windows Desktop runtime found. Use -SelfContained on an online build machine.'
            }
            $taskRuntimeVersion = Get-ChildItem -LiteralPath $taskDesktopRoot -Directory |
                Where-Object { $_.Name -match '^10\.\d+\.\d+$' } |
                Sort-Object { [version]$_.Name } -Descending |
                Where-Object { (Test-Path -LiteralPath (Join-Path $taskDotnetRoot "shared\Microsoft.NETCore.App\$($_.Name)")) -and
                    (Test-Path -LiteralPath (Join-Path $taskDotnetRoot "host\fxr\$($_.Name)")) } |
                Select-Object -First 1 -ExpandProperty Name
            if (-not $taskRuntimeVersion) { throw 'No matching .NET 10 Core/Desktop/host runtime found.' }
            $taskOfflineFeed = Join-Path (Get-Location) '.tools\offline-feed'
            New-Item -ItemType Directory -Path $taskOfflineFeed -Force | Out-Null
            dotnet publish src/DesktopPet/DesktopPet.csproj -c Release -r win-x64 --self-contained false -p:PublishTrimmed=false -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=runtime -p:NuGetAudit=false --source $taskOfflineFeed -o $taskStage
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            $taskRuntimeOutput = Join-Path $taskStage 'runtime'
            foreach ($taskRelativeRuntime in @("host\fxr\$taskRuntimeVersion", "shared\Microsoft.NETCore.App\$taskRuntimeVersion", "shared\Microsoft.WindowsDesktop.App\$taskRuntimeVersion")) {
                $taskRuntimeParent = Join-Path $taskRuntimeOutput (Split-Path -Parent $taskRelativeRuntime)
                New-Item -ItemType Directory -Path $taskRuntimeParent -Force | Out-Null
                Copy-Item -LiteralPath (Join-Path $taskDotnetRoot $taskRelativeRuntime) -Destination $taskRuntimeParent -Recurse -Force
            }
            foreach ($taskRuntimeFile in @('dotnet.exe', 'LICENSE.txt', 'ThirdPartyNotices.txt')) {
                Copy-Item -LiteralPath (Join-Path $taskDotnetRoot $taskRuntimeFile) -Destination $taskRuntimeOutput -Force
            }
        }
        if (-not (Test-Path -LiteralPath (Join-Path $taskStage 'DesktopPet.exe'))) {
            throw 'Publish finished without DesktopPet.exe.'
        }
        $taskArchive = Join-Path (Join-Path (Get-Location) 'artifacts') $ArchiveName
        $taskArchiveStage = Join-Path (Split-Path -Parent $taskArchive) ('.package-' + [Guid]::NewGuid().ToString('N') + '.zip')
        Compress-Archive -LiteralPath $taskStage -DestinationPath $taskArchiveStage -CompressionLevel Optimal
        Test-DesktopPetPackage -OutputDirectory $taskStage -ArchivePath $taskArchiveStage
        $taskPrevious = $null
        $taskPromoted = $false
        try {
            if (Test-Path -LiteralPath $taskOutput) {
                $taskPrevious = Join-Path $taskOutputParent ('.p32-previous-' + [Guid]::NewGuid().ToString('N'))
                Move-TaskPublishDirectory $taskOutput $taskPrevious
            }
            Move-TaskPublishDirectory $taskStage $taskOutput
            $taskPromoted = $true
            # PowerShell binds $null to an empty string here; File.Replace needs a CLR null backup path.
            if (Test-Path -LiteralPath $taskArchive) {
                [IO.File]::Replace($taskArchiveStage, $taskArchive, [System.Management.Automation.Language.NullString]::Value)
            }
            else { [IO.File]::Move($taskArchiveStage, $taskArchive) }
        } catch {
            if ($taskPromoted) {
                $taskFailed = Join-Path $taskOutputParent ('.p32-failed-' + [Guid]::NewGuid().ToString('N'))
                Move-TaskPublishDirectory $taskOutput $taskFailed
            }
            if ($taskPrevious -and (Test-Path -LiteralPath $taskPrevious) -and -not (Test-Path -LiteralPath $taskOutput)) {
                Move-TaskPublishDirectory $taskPrevious $taskOutput
            }
            throw
        }
        if ($taskPrevious) {
            $taskPreviousResolved = [IO.Path]::GetFullPath($taskPrevious)
            if (-not $taskPreviousResolved.StartsWith($taskPublishPrefix, [StringComparison]::OrdinalIgnoreCase) -or
                -not ([IO.Path]::GetFileName($taskPreviousResolved).StartsWith('.p32-previous-'))) {
                throw 'Refusing an unverified previous build path.'
            }
            Write-Host "Previous build retained: $taskPreviousResolved"
        }
        Write-Host "EXE: $(Join-Path $taskOutput 'DesktopPet.exe')"
        Write-Host "ZIP: $taskArchive"
    } finally { Pop-Location }
} catch {
    Write-Host $_.ScriptStackTrace
    Write-Error $_
    exit 1
}
exit 0
