param(
    [string]$RoMultiExe,
    [string]$OutDll
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (-not $RoMultiExe) {
    $RoMultiExe = Join-Path (Split-Path -Parent $root) "RoMulti\build\RoMulti.exe"
}
if (-not (Test-Path -LiteralPath $RoMultiExe -PathType Leaf)) {
    throw "RoMulti.exe not found at $RoMultiExe. Build RoMulti first."
}
if (-not $OutDll) {
    $outDir = Join-Path $root "build"
    [IO.Directory]::CreateDirectory($outDir) | Out-Null
    $OutDll = Join-Path $outDir "CloverEventWatcher.dll"
}

$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $framework "csc.exe"
$wpf = Join-Path $framework "WPF"
$winMd = Join-Path $env:WINDIR "System32\WinMetadata"

$refs = @(
    "/r:$RoMultiExe",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$framework\System.Xaml.dll",
    "/r:$framework\System.Drawing.dll",
    "/r:$framework\System.Core.dll",
    "/r:$framework\System.Net.Http.dll",
    "/r:$framework\System.Web.Extensions.dll",
    "/r:$framework\System.Runtime.dll",
    "/r:$framework\System.Runtime.WindowsRuntime.dll",
    "/r:$framework\System.Threading.Tasks.dll",
    "/r:$winMd\Windows.Foundation.winmd",
    "/r:$winMd\Windows.Globalization.winmd",
    "/r:$winMd\Windows.Graphics.winmd",
    "/r:$winMd\Windows.Media.winmd",
    "/r:$winMd\Windows.Storage.winmd"
)

$sources = @("NativeMethods", "CloverConfig", "EventCatalog", "ChatOcrEngine", "DiscordNotifier", "RobloxLogTracker", "CloverExtension", "CloverStyles", "CloverView") |
    ForEach-Object { Join-Path $root "src\$_.cs" }

& $csc /nologo /target:library /platform:x64 /optimize+ /debug- "/out:$OutDll" @refs @sources
if ($LASTEXITCODE -ne 0) {
    throw "CloverEventWatcher.dll build failed."
}

$info = Get-Item -LiteralPath $OutDll
Write-Host "Built $($info.FullName) ($([Math]::Round($info.Length / 1KB, 1)) KB)"
