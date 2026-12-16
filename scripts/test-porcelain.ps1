# Run the compiled WPF controls off-screen. The harness has its own directory and no keyboard hook.
[CmdletBinding()]
param([switch]$Quick, [switch]$PinWindows, [switch]$Gallery, [switch]$WindowsOcr)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'src\Greenshot\bin\Release-Light\net480'
$manifest = Join-Path $root 'src\Greenshot\greenshot.manifest'
$testSource = @('tests\PorcelainSmoke.cs','tests\PorcelainGallery.cs') | ForEach-Object { Join-Path $root $_ }
$out = Join-Path $root 'src\Greenshot\obj\PorcelainTests'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath "$bin\LumeShot.exe")) {
    throw 'First run dotnet build src\LumeShot.sln -c ReleaseLight'
}

New-Item -ItemType Directory -Path $out -Force | Out-Null
Get-ChildItem -LiteralPath $bin -File | Where-Object { $_.Extension -in '.dll', '.exe', '.config' } |
    Copy-Item -Destination $out -Force
Copy-Item -LiteralPath "$bin\LumeShot.exe.config" -Destination "$out\Greenshot.Tests.exe.config" -Force
Push-Location -LiteralPath $out
try {
    $references = @('LumeShot.exe', 'Greenshot.Base.dll', 'Dapplo.Ini.dll', 'Dapplo.Windows.Common.dll',
        'Dapplo.Windows.Clipboard.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Xaml.dll',
        "$fx\WPF\PresentationCore.dll", "$fx\WPF\PresentationFramework.dll", "$fx\WPF\WindowsBase.dll") |
        ForEach-Object { "/r:$_" }
    & "$fx\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 "/win32manifest:$manifest" /out:Greenshot.Tests.exe $references $testSource
    if ($LASTEXITCODE -ne 0) { throw 'Smoke test compilation failed.' }
    $options = @()
    if ($Quick) { $options += 'quick' }
    if ($PinWindows) { $options += 'native' }
    if ($Gallery) { $options += 'gallery' }
    if ($WindowsOcr) { $options += 'ocr' }
    & .\Greenshot.Tests.exe @options
    if ($LASTEXITCODE -ne 0) { throw 'Porcelain smoke tests failed.' }
}
finally {
    Pop-Location
}
