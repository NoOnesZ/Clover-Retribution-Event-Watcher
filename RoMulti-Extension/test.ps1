param([string]$RoMultiExe)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (-not $RoMultiExe) {
    $RoMultiExe = Join-Path (Split-Path -Parent $root) "RoMulti\build\RoMulti.exe"
}
if (-not (Test-Path -LiteralPath $RoMultiExe -PathType Leaf)) {
    throw "RoMulti.exe not found at $RoMultiExe. Build RoMulti first."
}

$framework = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $framework "csc.exe"
$wpf = Join-Path $framework "WPF"
$winMd = Join-Path $env:WINDIR "System32\WinMetadata"
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$testDir = Join-Path $tempRoot ("Clover-SelfTest-" + [Guid]::NewGuid().ToString("N"))
[IO.Directory]::CreateDirectory($testDir) | Out-Null

try {
    Copy-Item -LiteralPath $RoMultiExe -Destination (Join-Path $testDir "RoMulti.exe") -Force
    $testExe = Join-Path $testDir "CloverSelfTests.exe"
    $srcFiles = Get-ChildItem -LiteralPath (Join-Path $root "src") -Filter "*.cs" -File -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty FullName
    $refs = @(
        "/r:$testDir\RoMulti.exe",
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
    & $csc /nologo /platform:x64 "/out:$testExe" /main:CloverEventWatcher.CloverSelfTests @refs @srcFiles (Join-Path $root "tests\CloverSelfTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "Clover self-test build failed." }
    & $testExe $testDir
    if ($LASTEXITCODE -ne 0) { throw "Clover self-tests failed." }
}
finally {
    $resolved = (Resolve-Path -LiteralPath $testDir).ProviderPath
    if ($resolved.StartsWith($tempRoot + "\Clover-SelfTest-", [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
