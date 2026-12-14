# Builds clean Plain Frame-style Windows 11 x64 portable directory & ZIP into dist/
# Clean root layout: dist/LumeShot/LumeShot.exe + dist/LumeShot/app/ (strictly 2 items!)
param(
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$SlnPath = Join-Path $Root 'src\LumeShot.sln'
$BinOut = Join-Path $Root 'src\Greenshot\bin\Release-Light\net480'
$IconIco = Join-Path $Root 'assets\icon.ico'
$LauncherCs = Join-Path $Root 'build\launcher.cs'
$SetupCs = Join-Path $Root 'build\LumeShotSetup.cs'
$SetupManifest = Join-Path $Root 'build\setup.manifest'
$DistDir = Join-Path $Root 'dist'
$PackageRoot = Join-Path $DistDir 'LumeShot'
$AppDir = Join-Path $PackageRoot 'app'

if (-not (Test-Path $IconIco)) {
    throw "Missing icon file: $IconIco"
}
if (-not (Test-Path $LauncherCs)) {
    throw "Missing launcher source: $LauncherCs"
}

# Stop any running LumeShot instance cleanly before rebuilding/packaging
$running = Get-Process -Name 'LumeShot' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host '-> Stopping running LumeShot instance...' -ForegroundColor Yellow
    $runningExe = $running | ForEach-Object { try { $_.Path } catch { $null } } | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if ($runningExe) {
        & $runningExe --exit 2>$null
        Start-Sleep -Milliseconds 900
    }
    Get-Process -Name 'LumeShot' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

# 1. Build ReleaseLight x64 solution
$BuildArgs = @('build', $SlnPath, '-c', 'ReleaseLight')
if ($NoRestore) { $BuildArgs += '--no-restore' }

Write-Host '=== Building LumeShot (ReleaseLight x64) ===' -ForegroundColor Cyan
& dotnet @BuildArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

$BuiltExe = Join-Path $BinOut 'LumeShot.exe'
if (-not (Test-Path $BuiltExe)) { throw "Missing built executable: $BuiltExe" }

$FileVer = (Get-Item $BuiltExe).VersionInfo.FileVersion
$VerParts = @($FileVer -split '\.' | Where-Object { $_ -match '^\d+$' } | Select-Object -First 3)
while ($VerParts.Count -lt 3) { $VerParts += '0' }
$Version = ($VerParts -join '.').Trim()
if (-not $Version -or $Version -eq '0.0.0') { $Version = '1.0.0' }

$ZipPath = Join-Path $DistDir "LumeShot-$Version-portable-win-x64.zip"
$SetupPath = Join-Path $DistDir "LumeShot-$Version-setup.exe"

Write-Host "=== Packaging LumeShot v$Version (Clean Root: LumeShot.exe + app/) ===" -ForegroundColor Cyan

if (Test-Path $DistDir) {
    Remove-Item -Path $DistDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $AppDir | Out-Null

# 2. Copy runtime payload into dist/LumeShot/app/
Write-Host '-> Copying runtime files into app/...'
Copy-Item -Path (Join-Path $BinOut '*') -Destination $AppDir -Recurse -Force

# 3. Trim debug symbols, user state, unused emoji assets & extra locale packs
Write-Host '-> Trimming unused assets, symbols & extra language packs...'
Get-ChildItem -Path $AppDir -Filter '*.pdb' -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem -Path $AppDir -Filter '*.xml' -File | Where-Object { $_.Name -ne 'log4net.xml' } | Remove-Item -Force -ErrorAction SilentlyContinue

foreach ($unused in @('Twemoji.Mozilla.woff', 'lumeshot.ini', 'greenshot.ini')) {
    $p = Join-Path $AppDir $unused
    if (Test-Path $p) { Remove-Item -Path $p -Force -ErrorAction SilentlyContinue }
}

$LangDir = Join-Path $AppDir 'Languages'
if (Test-Path $LangDir) {
    $KeepLangs = @('greenshot.zh-cn.ini', 'greenshot.zh-tw.ini', 'greenshot.en-us.ini')
    Get-ChildItem -Path $LangDir -File | ForEach-Object {
        if ($KeepLangs -notcontains $_.Name.ToLowerInvariant()) {
            Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
        }
    }
}

# Include GPL-3.0 LICENSE & icon.ico inside app/ (keeps root strictly 2 items: LumeShot.exe + app/)
$LicenseSrc = Join-Path $Root 'LICENSE'
if (Test-Path $LicenseSrc) {
    Copy-Item -Path $LicenseSrc -Destination (Join-Path $AppDir 'LICENSE') -Force
}
Copy-Item -Path $IconIco -Destination (Join-Path $AppDir 'icon.ico') -Force

# Seed a clean default portable lumeshot.ini (zero personal paths/history baked in)
$CleanIniPath = Join-Path $AppDir 'lumeshot.ini'
$CleanIniContent = @"
[__metadata__]
Version=$Version
CreatedBy=LumeShot
UserValuesOnly=True

[Core]
Language=zh-CN
Theme=Dark
FrostStrength=35
RegionHotkey=F1
FullscreenHotkey=Alt + F1
QuickSaveFullscreenHotkey=F12
ClipboardHotkey=F3
"@
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText($CleanIniPath, $CleanIniContent, $utf8NoBom)

# Verify required runtime files inside app/
$RequiredFiles = @(
    'LumeShot.exe',
    'LumeShot.exe.config',
    'Greenshot.Base.dll',
    'log4net.xml',
    'lumeshot.ini',
    'Languages\greenshot.zh-CN.ini',
    'Languages\greenshot.en-US.ini'
)
foreach ($rel in $RequiredFiles) {
    $full = Join-Path $AppDir $rel
    if (-not (Test-Path $full)) {
        throw "Packaging verification failed: missing '$rel' in $AppDir"
    }
}

# 4. Compile tiny inbox .NET Framework x64 root launcher (dist/LumeShot/LumeShot.exe -> app/LumeShot.exe)
$FxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$WpfDir = Join-Path $FxDir 'WPF'
$CscExe = Join-Path $FxDir 'csc.exe'
if (-not (Test-Path $CscExe)) { throw "Inbox csc.exe not found at $CscExe" }

$VerInfoCs = Join-Path $DistDir 'BuildVersion.cs'
$AsmVer = if (($Version -split '\.').Count -eq 3) { "$Version.0" } else { '1.0.0.0' }
Set-Content -Path $VerInfoCs -Encoding UTF8 -Value @"
using System.Reflection;
[assembly: AssemblyVersion("$AsmVer")]
[assembly: AssemblyFileVersion("$AsmVer")]
"@

$LauncherOut = Join-Path $PackageRoot 'LumeShot.exe'
Write-Host "-> Compiling clean root launcher: $LauncherOut"
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$IconIco" "/out:$LauncherOut" $LauncherCs $VerInfoCs
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $LauncherOut)) {
    Remove-Item -Path $VerInfoCs -Force -ErrorAction SilentlyContinue
    throw "Failed to compile root launcher stub (exit $LASTEXITCODE)"
}

# 5. Create Portable ZIP (top-level inside LumeShot/: ONLY LumeShot.exe + app/)
Write-Host "-> Creating portable ZIP: $ZipPath"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $PackageRoot,
    $ZipPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true
)

# 6. Build Native Windows 11 Frosted Acrylic Setup & Uninstaller (64-bit WPF stub + appended ZIP payload)
$StubOut = Join-Path $DistDir 'LumeShotSetupStub.exe'
Write-Host "-> Compiling Win11 Acrylic Setup & Uninstaller: $SetupPath"
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ `
    "/win32icon:$IconIco" `
    "/win32manifest:$SetupManifest" `
    "/lib:$WpfDir" `
    /r:PresentationCore.dll `
    /r:PresentationFramework.dll `
    /r:WindowsBase.dll `
    /r:System.Xaml.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Windows.Forms.dll `
    "/out:$StubOut" $SetupCs $VerInfoCs

Remove-Item -Path $VerInfoCs -Force -ErrorAction SilentlyContinue
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $StubOut)) {
    throw "Failed to compile Acrylic Setup stub (exit $LASTEXITCODE)"
}

# Assemble final self-extracting setup: [Stub][ZIP][Int64 payloadOffset][ASCII "LSSETUP1"]
$StubBytes = [IO.File]::ReadAllBytes($StubOut)
$PayloadOffset = [Int64]$StubBytes.LongLength
$OffsetBytes = [BitConverter]::GetBytes($PayloadOffset)
$MagicBytes = [Text.Encoding]::ASCII.GetBytes('LSSETUP1')

$OutStream = [IO.File]::Create($SetupPath)
try {
    $OutStream.Write($StubBytes, 0, $StubBytes.Length)
    $ZipStream = [IO.File]::OpenRead($ZipPath)
    try {
        $ZipStream.CopyTo($OutStream)
    } finally {
        $ZipStream.Dispose()
    }
    $OutStream.Write($OffsetBytes, 0, $OffsetBytes.Length)
    $OutStream.Write($MagicBytes, 0, $MagicBytes.Length)
} finally {
    $OutStream.Dispose()
}
Remove-Item -Path $StubOut -Force -ErrorAction SilentlyContinue

$RootItems = @(Get-ChildItem -Path $PackageRoot)
$AppCount = @(Get-ChildItem -Path $AppDir -Recurse -File).Count
$DirSizeMB = [Math]::Round(((Get-ChildItem -Path $PackageRoot -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1MB, 1)
$ZipSizeMB = [Math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
$SetupSizeMB = [Math]::Round((Get-Item $SetupPath).Length / 1MB, 1)

Write-Host ''
Write-Host 'OK: Packaging complete!' -ForegroundColor Green
Write-Host "  Root items : $($RootItems.Name -join ', ') ($($RootItems.Count) items)"
Write-Host "  Portable   : $PackageRoot ($DirSizeMB MB, $AppCount files in app/)"
Write-Host "  ZIP        : $ZipPath ($ZipSizeMB MB)"
Write-Host "  Installer  : $SetupPath ($SetupSizeMB MB)"
