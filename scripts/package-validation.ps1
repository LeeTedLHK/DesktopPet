function Test-DesktopPetPackage {
    param(
        [Parameter(Mandatory=$true)][string]$OutputDirectory,
        [Parameter(Mandatory=$true)][string]$ArchivePath
    )
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $packageRoot = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd([char]92, [char]47)
    $packageLeaf = Split-Path -Leaf $packageRoot
    $packageFiles = New-Object 'System.Collections.Generic.Dictionary[string,System.IO.FileInfo]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($packageFile in Get-ChildItem -LiteralPath $packageRoot -Recurse -File -Force) {
        $packageRelative = $packageFile.FullName.Substring($packageRoot.Length + 1).Replace([char]92, [char]47)
        $packageFiles.Add("$packageLeaf/$packageRelative", $packageFile)
    }
    if ($packageFiles.Count -eq 0) { throw 'Published directory is empty.' }
    $packageSeen = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $packageArchive = [IO.Compression.ZipFile]::OpenRead($ArchivePath)
    $packageSha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($packageEntry in $packageArchive.Entries) {
            $packageName = $packageEntry.FullName.Replace([char]92, [char]47)
            $packageIsDirectory = $packageName.EndsWith('/')
            $packageKey = $packageName.TrimEnd([char]47)
            $packageParts = $packageKey.Split([char]47)
            if ($packageParts.Length -lt 1 -or $packageParts[0] -cne $packageLeaf -or
                ($packageParts | Where-Object { $_ -in '', '.', '..' -or $_.Contains(':') })) {
                throw "Invalid ZIP path: $packageName"
            }
            if (-not $packageSeen.Add($packageKey)) { throw "Duplicate ZIP path: $packageName" }
            if ($packageIsDirectory) {
                $packageRelative = ($packageParts | Select-Object -Skip 1) -join [IO.Path]::DirectorySeparatorChar
                $packageDirectory = if ($packageRelative) { Join-Path $packageRoot $packageRelative } else { $packageRoot }
                if (-not (Test-Path -LiteralPath $packageDirectory -PathType Container) -or $packageEntry.Length -ne 0) {
                    throw "Unexpected ZIP directory: $packageName"
                }
                continue
            }
            if (-not $packageFiles.ContainsKey($packageName)) { throw "Unexpected ZIP file: $packageName" }
            $packageFile = $packageFiles[$packageName]
            if ($packageEntry.Length -ne $packageFile.Length) { throw "ZIP length differs: $packageName" }
            $packageStream = $packageEntry.Open()
            try { $packageHash = [BitConverter]::ToString($packageSha.ComputeHash($packageStream)).Replace('-', '') }
            finally { $packageStream.Dispose() }
            if ($packageHash -ne (Get-FileHash -LiteralPath $packageFile.FullName -Algorithm SHA256).Hash) {
                throw "ZIP hash differs: $packageName"
            }
        }
        foreach ($packageName in $packageFiles.Keys) {
            if (-not $packageSeen.Contains($packageName)) { throw "ZIP missing file: $packageName" }
        }
        Write-Output "PASS: ZIP matches all $($packageFiles.Count) published files by length and SHA-256"
    } finally {
        $packageSha.Dispose()
        $packageArchive.Dispose()
    }
}
