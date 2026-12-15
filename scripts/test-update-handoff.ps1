$ErrorActionPreference = 'Stop'
# Test the real launcher and update handoff using two small stand-ins for the desktop app.
# Never run the installed LumeShot, a downloaded package, or Setup. Logs go under obj.
$rootDir=Split-Path -Parent $PSScriptRoot
$work=Join-Path $rootDir 'tests'
$proof=Join-Path (Join-Path $rootDir 'src\Greenshot\obj') ('handoff-'+[guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $proof -Force |Out-Null
Write-Host $proof
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$sdk=Join-Path (Split-Path -Parent (Get-Command dotnet).Source) 'sdk'
$roslyn=Join-Path $sdk ((dotnet --version) + '\Roslyn\bincore\csc.dll')
$ref=$fx
foreach($build in ('1.3.0','1.3.1')) {
    $name=if($build -eq '1.3.0') {'original'} else {'release'}
    $dest="$proof\$name\LumeShot"
    New-Item -ItemType Directory -Path "$dest\app\Languages" -Force|Out-Null
    Set-Content -LiteralPath "$proof\version.cs" -Value ('[assembly:System.Reflection.AssemblyVersion("'+$build+'.0")]') -Encoding UTF8
    & "$fx\csc.exe" /nologo /platform:x64 /target:winexe /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/out:$dest\LumeShot.exe" "$rootDir\build\launcher.cs" "$rootDir\build\ApplyUpdate.cs" "$rootDir\build\PackageFiles.cs" "$work\QuietNotice.cs" "$proof\version.cs"
    if($LASTEXITCODE -ne 0){throw 'launcher compile failed'}
    & dotnet $roslyn /nologo /noconfig /nostdlib+ /platform:x64 /target:winexe /optimize+ /codepage:65001 "/r:$ref\mscorlib.dll" "/r:$ref\System.dll" "/r:$ref\System.Core.dll" "/r:$ref\System.IO.Compression.dll" "/out:$dest\app\LumeShot.exe" "$work\UpdateFixture.cs" "$proof\version.cs" "$rootDir\build\PackageFiles.cs" "$rootDir\src\Greenshot\Helpers\PreparedUpdate.cs"
    if($LASTEXITCODE -ne 0){throw 'core fixture compile failed'}
    foreach($item in ('Greenshot.Base.dll','Greenshot.Editor.dll','Languages\greenshot.zh-CN.ini','Languages\greenshot.en-US.ini','log4net.xml','lumeshot.ini')){ [IO.File]::WriteAllText("$dest\app\$item",$build) }
    [IO.File]::WriteAllText("$dest\app\LumeShot.exe.config",'<configuration><startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup></configuration>')
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=Join-Path $proof 'mock.zip'
[IO.Compression.ZipFile]::CreateFromDirectory("$proof\release\LumeShot",$zip,[IO.Compression.CompressionLevel]::Fastest,$true)
$hash=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
foreach($case in 'update','rollback') {
    $root=Join-Path $proof $case
    Copy-Item -LiteralPath "$proof\original\LumeShot" -Destination $root -Recurse
    if($case -eq 'rollback'){[IO.File]::WriteAllText("$root\simulateExit",'1')}
    [IO.File]::WriteAllText("$root\app\custom.txt",'keep me')
    $p=Start-Process -FilePath "$root\app\LumeShot.exe" -ArgumentList @(('"{0}"' -f $zip),$hash) -WorkingDirectory $root -WindowStyle Hidden -PassThru -Wait
    if($p.ExitCode -ne 0){ Get-Content -LiteralPath "$root\fixture-error.log";throw 'fixture failed'}
    for($i=0;$i -lt 180;$i++) {
        if(Test-Path -LiteralPath "$root\result.log"){break}
        if(Test-Path -LiteralPath "$root\fixture-error.log"){break}
        Start-Sleep -Milliseconds 100
    }
    foreach($item in ('notice.log','fixture-error.log','result.log')){if(Test-Path -LiteralPath "$root\$item"){Get-Content -LiteralPath "$root\$item"}}
    $want=if($case -eq 'update'){'1.3.1 confirmed=True'}else{'1.3.0 confirmed=False'}
    if([IO.File]::ReadAllText("$root\result.log") -ne $want){throw 'incorrect restart state'}
    if([IO.File]::ReadAllText("$root\app\lumeshot.ini") -ne '1.3.0' -or [IO.File]::ReadAllText("$root\app\custom.txt") -ne 'keep me'){ throw 'preferences or unknown files were changed' }
    if(@(Get-ChildItem -LiteralPath $root -Directory -Force -Filter '.lumeshot-update-*').Count -ne 0){throw 'staging files remain'}
    Write-Host "PASS $case"
}
