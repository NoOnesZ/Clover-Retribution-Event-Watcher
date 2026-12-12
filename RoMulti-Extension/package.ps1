param([string]$RoMultiExe)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$outDir = Join-Path $root "build"
[IO.Directory]::CreateDirectory($outDir) | Out-Null

$dllPath = Join-Path $outDir "CloverEventWatcher.dll"
& (Join-Path $root "build.ps1") -RoMultiExe $RoMultiExe -OutDll $dllPath

$manifestPath = Join-Path $root "manifest.json"
$manifest = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
$zipPath = Join-Path $outDir ("CloverEventWatcher-Extension-" + $manifest.version + ".zip")

Compress-Archive -LiteralPath @($manifestPath, $dllPath) -DestinationPath $zipPath -CompressionLevel Optimal -Force
$hash = Get-FileHash -LiteralPath $zipPath -Algorithm SHA256
Write-Host "Packaged $zipPath"
Write-Host ("SHA256 " + $hash.Hash)
