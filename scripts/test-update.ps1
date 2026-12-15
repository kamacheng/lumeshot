# Only exercises isolated application files and simulated HTTP responses. No shell, registry or installer calls.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Archive
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'src\Greenshot\bin\Release-Light\net480'
$out = Join-Path $root 'src\Greenshot\obj\UpdateTests'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$zip = (Resolve-Path -LiteralPath $Archive).Path
$feed = Join-Path (Split-Path -Parent $zip) 'LumeShot-update.json'
if (-not (Test-Path -LiteralPath $feed)) { throw "Cannot find $feed" }
New-Item -ItemType Directory -Path $out -Force | Out-Null
Get-ChildItem -LiteralPath $bin -File | Where-Object { $_.Extension -in '.dll', '.exe', '.config' } |
    Copy-Item -Destination $out -Force
Copy-Item -LiteralPath "$bin\LumeShot.exe.config" -Destination "$out\Greenshot.Tests.exe.config" -Force
Push-Location -LiteralPath $out
try {
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /out:Greenshot.Tests.exe `
        /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:LumeShot.exe `
        "$root\build\ApplyUpdate.cs" "$root\tests\UpdateSmoke.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Update test compilation failed.' }
    & .\Greenshot.Tests.exe $zip $feed
    if ($LASTEXITCODE -ne 0) { throw 'Update tests failed.' }
}
finally {
    Pop-Location
}
