# Run the F12 recipe against a fixed frame. No keyboard hook, desktop capture or user settings.
[CmdletBinding()]
param(
    [string]$BinDir,
    [ValidateSet('2560','3840','6400')][int[]]$Width = @(2560,3840,6400),
    [ValidateRange(1,50)][int]$Samples = 3,
    [ValidateRange(1,60000)][int]$MaxMilliseconds = 1000
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $BinDir) { $BinDir = Join-Path $root 'src\Greenshot\bin\Release-Light\net480' }
$work = Join-Path $root 'src\Greenshot\obj\QuickSaveTests'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$frame = Join-Path $root 'docs\screenshots\capture.png'
$test = Join-Path $root 'tests\QuickSaveSmoke.cs'
if (-not (Test-Path -LiteralPath (Join-Path $BinDir 'LumeShot.exe'))) { throw 'Build ReleaseLight first.' }
$null = New-Item -ItemType Directory -Path $work -Force
Get-ChildItem -LiteralPath $BinDir -File | Where-Object { $_.Extension -eq '.dll' -or $_.Name -eq 'LumeShot.exe' } |
    Copy-Item -Destination $work -Force
Copy-Item -LiteralPath (Join-Path $BinDir 'LumeShot.exe.config') -Destination "$work\Greenshot.Tests.exe.config" -Force
Push-Location -LiteralPath $work
try {
    $references = @('LumeShot.exe','Greenshot.Base.dll','Greenshot.Editor.dll','Dapplo.Ini.dll','Dapplo.Windows.Common.dll',
        'Dapplo.Windows.dll','Dapplo.Windows.User32.dll','System.Drawing.dll','System.Windows.Forms.dll',"$fx\WPF\WindowsBase.dll",
        "$fx\WPF\PresentationCore.dll","$fx\WPF\PresentationFramework.dll") | ForEach-Object { "/r:$_" }
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /out:Greenshot.Tests.exe $references $test
    if ($LASTEXITCODE -ne 0) { throw 'Quick-save test compilation failed.' }
    & .\Greenshot.Tests.exe $frame ($Width -join ',') $Samples $MaxMilliseconds
    if ($LASTEXITCODE -ne 0) { throw 'Quick-save tests failed.' }
}
finally {
    Pop-Location
}
