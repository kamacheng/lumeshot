# Uses the same .NET Framework compiler and XAML as build-release.ps1.
# Only isolated file operations run. No install entry point, registry edits or desktop links.
param(
    [string]$SetupPath,
    [switch]$Gallery,
    [switch]$Native
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'src\Greenshot\obj\SetupTests'
$null = New-Item -ItemType Directory -Path $work -Force
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$version = (Get-Content -LiteralPath (Join-Path $root 'src\version.json') -Raw | ConvertFrom-Json).version
$versionPath = Join-Path $work 'BuildVersion.cs'
$exe = Join-Path $work 'SetupSmoke.exe'
Set-Content -LiteralPath $versionPath -Encoding UTF8 -Value ('[assembly: System.Reflection.AssemblyVersion("' + $version + '.0")]')
$files = @('build\LumeShotSetup.cs','build\SetupWindow.cs','build\PackageFiles.cs','tests\SetupSmoke.cs') |
    ForEach-Object { Join-Path $root $_ }
$view = Join-Path $root 'build\SetupWindow.xaml'
$manifest = Join-Path $root 'build\setup.manifest'
& "$fx\csc.exe" /nologo /target:exe /codepage:65001 /platform:x64 /optimize+ /main:SetupSmoke `
    "/lib:$fx\WPF" "/win32manifest:$manifest" "/resource:$view,LumeShot.SetupWindow.xaml" `
    /r:PresentationCore.dll /r:PresentationFramework.dll /r:WindowsBase.dll /r:System.Xaml.dll `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Windows.Forms.dll `
    "/out:$exe" @files $versionPath
if ($LASTEXITCODE -ne 0) { throw 'Setup test compilation failed' }

$testArgs = @()
if ($Gallery) { $testArgs += '--gallery' }
if ($Native) { $testArgs += '--native' }
if ($SetupPath) { $testArgs += (Resolve-Path -LiteralPath $SetupPath).Path }
& $exe @testArgs
if ($LASTEXITCODE -ne 0) { throw 'Setup smoke tests failed' }
if ($Gallery) { Write-Host "Frames: $work\Frames" }
