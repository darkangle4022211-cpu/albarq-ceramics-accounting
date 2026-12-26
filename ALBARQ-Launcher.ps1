Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$ErrorActionPreference = "Stop"
$scriptDir = $PSScriptRoot
$zipPath = Join-Path $scriptDir "ALBARQ-v1.0-with-model.zip"
$extractDir = Join-Path $env:LOCALAPPDATA "ALBARQ"
$exePath = Join-Path $extractDir "publish-singlefile-new\ALBARQ.exe"

# If already extracted, just launch
if (Test-Path $exePath) {
    Write-Host "AL-BARQ already extracted. Launching..."
} else {
    Write-Host "First run: extracting AL-BARQ (~660 MB) to $extractDir ..."
    if (Test-Path $extractDir) {
        Remove-Item -Recurse -Force $extractDir
    }
    New-Item -ItemType Directory -Force -Path $extractDir | Out-Null
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $extractDir)
    Write-Host "Extraction complete."
}

Set-Location (Split-Path $exePath -Parent)
& $exePath
