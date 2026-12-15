# Rebuild the icon resources from the VermilionIcon WPF templates.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'src\Greenshot\obj\IconTools'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Path $out -Force | Out-Null
& "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ "/out:$out\ExportIcon.exe" `
    "/lib:$fx\WPF" /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll `
    "$root\build\ExportIcon.cs"
if ($LASTEXITCODE -ne 0) { throw 'Icon compiler build failed.' }
& "$out\ExportIcon.exe" $root
if ($LASTEXITCODE -ne 0) { throw 'Icon export failed.' }
