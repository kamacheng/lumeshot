# Builds a self-contained Windows 11 x64 portable directory & ZIP into dist/
# Clean root layout: dist/LumeShot/LumeShot.exe + dist/LumeShot/app/ (strictly 2 items!)
param(
    [switch]$NoRestore,
    [switch]$PortableOnly
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$SlnPath = Join-Path $Root 'src\LumeShot.sln'
$BinOut = Join-Path $Root 'src\Greenshot\bin\Release-Light\net480'
$IconIco = Join-Path $Root 'assets\icon.ico'
$IconPng = Join-Path $Root 'assets\icon.png'
$LauncherCs = Join-Path $Root 'build\launcher.cs'
$UpdateCs = Join-Path $Root 'build\ApplyUpdate.cs'
$PackageCs = Join-Path $Root 'build\PackageFiles.cs'
$SetupCs = Join-Path $Root 'build\LumeShotSetup.cs'
$SetupManifest = Join-Path $Root 'build\setup.manifest'
$DistDir = Join-Path $Root 'dist'
if (-not (Test-Path $IconIco)) {
    throw "Missing icon file: $IconIco"
}
if (-not $PortableOnly -and -not (Test-Path -LiteralPath $IconPng)) {
    throw "Missing installer icon: $IconPng. Run scripts\build-icon.ps1."
}
if (-not (Test-Path $LauncherCs)) {
    throw "Missing launcher source: $LauncherCs"
}

# Package into a fresh directory. An open instance may have unsaved annotations.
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

$folder = "LumeShot-$Version"
$target = Join-Path $DistDir $folder
$index = 1
while (Test-Path -LiteralPath $target) {
    $index++
    $target = Join-Path $DistDir "$folder-$index"
}
$DistDir = $target
$PackageRoot = Join-Path $DistDir 'LumeShot'
$AppDir = Join-Path $PackageRoot 'app'
$ZipPath = Join-Path $DistDir "LumeShot-$Version-portable-win-x64.zip"
$SetupPath = Join-Path $DistDir "LumeShot-$Version-setup.exe"

Write-Host "=== Packaging LumeShot v$Version (Clean Root: LumeShot.exe + app/) ===" -ForegroundColor Cyan

New-Item -ItemType Directory -Path $DistDir | Out-Null
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null

# 2. Only runtime files go in the package. Never include personal INIs, logs or debug/test files.
Write-Host '-> Copying runtime files into app/...'
Get-ChildItem -LiteralPath $BinOut -File | Where-Object {
    $_.Extension -eq '.dll' -or $_.Name -in 'LumeShot.exe', 'LumeShot.exe.config', 'log4net.xml'
} | Copy-Item -Destination $AppDir
$LangDir = Join-Path $AppDir 'Languages'
New-Item -ItemType Directory -Path $LangDir | Out-Null
$KeepLangs = @('greenshot.zh-cn.ini', 'greenshot.zh-tw.ini', 'greenshot.en-us.ini')
Get-ChildItem -LiteralPath (Join-Path $BinOut 'Languages') -File |
    Where-Object { $_.Name -in $KeepLangs } | Copy-Item -Destination $LangDir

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
Theme=Light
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
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$IconIco" "/out:$LauncherOut" `
    /codepage:65001 /r:System.IO.Compression.dll /r:System.Windows.Forms.dll $LauncherCs $UpdateCs $PackageCs $VerInfoCs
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

# Publish next to the ZIP. This is the checksum source when the public Releases API is rate limited.
$metadata = [ordered]@{
    tag_name = "v$Version"
    assets = @([ordered]@{
        name = [IO.Path]::GetFileName($ZipPath)
        size = (Get-Item -LiteralPath $ZipPath).Length
        state = 'uploaded'
        digest = 'sha256:' + (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    })
}
$feedPath = Join-Path $DistDir 'LumeShot-update.json'
[IO.File]::WriteAllText($feedPath, ($metadata | ConvertTo-Json -Depth 4), $utf8NoBom)
Write-Host "Release metadata $feedPath"

if ($PortableOnly) {
    Remove-Item -LiteralPath $VerInfoCs -Force
    Write-Host "Portable folder $PackageRoot"
    Write-Host "Portable archive $ZipPath"
    return
}

# 6. Build Native Windows 11 Frosted Acrylic Setup & Uninstaller (64-bit WPF stub + appended ZIP payload)
$StubOut = Join-Path $DistDir 'LumeShotSetupStub.exe'
Write-Host "-> Compiling Win11 Acrylic Setup & Uninstaller: $SetupPath"
& $CscExe /nologo /target:winexe /platform:x64 /optimize+ `
    "/win32icon:$IconIco" `
    "/resource:$IconPng,LumeShot.Icon.png" `
    "/win32manifest:$SetupManifest" `
    "/lib:$WpfDir" `
    /r:PresentationCore.dll `
    /r:PresentationFramework.dll `
    /r:WindowsBase.dll `
    /r:System.Xaml.dll `
    /r:System.IO.Compression.dll `
    /r:System.IO.Compression.FileSystem.dll `
    /r:System.Windows.Forms.dll `
    "/out:$StubOut" /codepage:65001 $SetupCs $PackageCs $VerInfoCs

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
