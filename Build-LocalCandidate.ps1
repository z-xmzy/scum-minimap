$ErrorActionPreference='Stop'
$env:TEMP=Join-Path $PSScriptRoot 'temp'
$env:TMP=$env:TEMP
New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
$root=Join-Path $PSScriptRoot 'source'
$resources=Join-Path $root 'resources'
$output=Join-Path $PSScriptRoot 'package/SCUM-MiniMap/app'
if (!(Test-Path -LiteralPath (Join-Path $output 'assets/map-tiles.bin'))) { throw 'Prepare the local app assets in app/ before building.' }
# The complete existing bunker atlas is retained in this isolated app/assets directory.
Copy-Item -LiteralPath (Join-Path $root 'ATTRIBUTION.md') -Destination $output -Force
Copy-Item -LiteralPath (Join-Path $resources 'fonts/OFL-Inter.txt') -Destination $output -Force
Copy-Item -LiteralPath (Join-Path $resources 'marker-icons\LICENSE.txt') -Destination (Join-Path $output 'Lucide-LICENSE.txt') -Force
$manifest=Join-Path $PSScriptRoot 'checks\installation-assets.txt'
$assetLines=@('map-tiles.bin','roads.bin' | ForEach-Object { $_+'='+(Get-FileHash -LiteralPath (Join-Path $output ('assets\'+$_)) -Algorithm SHA256).Hash.ToLowerInvariant() })
[IO.File]::WriteAllLines($manifest,$assetLines,[Text.UTF8Encoding]::new($false))
$sources=@(& (Join-Path $root 'scripts\Get-MiniMapSources.ps1'))
$mainSource=Join-Path $root 'src\MiniMap.cs'
$version=([regex]::Match([IO.File]::ReadAllText($mainSource),'public const string VersionString\s*=\s*"(\d+\.\d+\.\d+)"')).Groups[1].Value
if(!$version){throw 'VersionString not found in MiniMap.cs.'}
$stamped=[IO.File]::ReadAllText($mainSource) -replace '\[assembly:\s*AssemblyVersion\("[^"]+"\)\]',"[assembly: AssemblyVersion(""$version.0"")]"
$stamped=$stamped -replace '\[assembly:\s*AssemblyFileVersion\("[^"]+"\)\]',"[assembly: AssemblyFileVersion(""$version.0"")]"
$stamped=$stamped -replace '\[assembly:\s*AssemblyInformationalVersion\("[^"]+"\)\]',"[assembly: AssemblyInformationalVersion(""$version-local-map"")]"
$stampedPath=Join-Path $PSScriptRoot 'checks\MiniMap.build.cs'
[IO.File]::WriteAllText($stampedPath,$stamped,[Text.UTF8Encoding]::new($false))
$sources=@($sources | ForEach-Object { if([IO.Path]::GetFullPath($_) -eq $mainSource) { $stampedPath } else { $_ } })
$embedded=@('nav-world-grid.bin','nav-world-terrain.bin','nav-world-grade.bin','nav-bridges.bin','zones.tsv','water-mask.bin','scummap.bin','spawn-items.tsv','spawn-compatibility.tsv','spawn-item-names-pl.tsv','keyboard-setup.png','steam-logo.png' | ForEach-Object { '/resource:'+(Join-Path $resources $_)+','+$_ })
$embedded+=@('BarlowSemiCondensed-Regular.ttf','BarlowSemiCondensed-SemiBold.ttf','Inter-Regular.otf','Inter-SemiBold.otf','Inter-Bold.otf','BarlowCondensed-SemiBold.ttf','BarlowCondensed-Bold.ttf','BarlowCondensed-ExtraBold.ttf' | ForEach-Object { '/resource:'+(Join-Path $resources ('fonts\'+$_))+','+$_ })
$embedded+='/resource:'+$manifest+',installation-assets.txt'
$embedded+='/resource:'+(Join-Path $root 'packaging\detect_zones.py')+',detect_zones.py'
$embedded+=@(& (Join-Path $root 'scripts\Get-LocalizationResources.ps1'))
$embedded+=@(& (Join-Path $root 'scripts\Get-VoiceResources.ps1'))
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$references=@('/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:Accessibility.dll','/reference:System.Xaml.dll','/reference:System.IO.Compression.dll')
$references+=@('PresentationCore.dll','PresentationFramework.dll','WindowsBase.dll' | ForEach-Object { '/reference:'+(Join-Path $framework ('WPF\'+$_)) })
$fine=Join-Path $output 'fine'
if(!(Test-Path (Join-Path $fine 'world/models.bin')) -or !(Test-Path (Join-Path $fine 'runtime/python314._pth'))) {
    & python -B (Join-Path $PSScriptRoot 'tools/prepare-runtime.py')
    if($LASTEXITCODE -ne 0){throw 'Fine world data preparation failed.'}
}
Copy-Item -Path (Join-Path $root 'fine/*.py') -Destination $fine -Force
& (Join-Path $framework 'csc.exe') /nologo /optimize+ /platform:x64 /r:System.IO.Compression.dll ("/out:"+(Join-Path $fine 'WorldRaster.exe')) (Join-Path $root 'fine/WorldWorker.cs')
if($LASTEXITCODE -ne 0){throw 'Fine raster compilation failed.'}
$exe=Join-Path $output 'SkynettMiniMap.exe'
# The embedded voice clips make the argument list longer than Windows allows on a command line,
# so the compiler reads its arguments from a response file (one quoted argument per line).
$compileArguments=@('/nologo','/codepage:65001','/optimize+','/target:winexe','/platform:x64','/define:MINIMAP_LOCAL')+$embedded+@("/out:$exe")+$references+@("/win32icon:$resources\App-Icon.ico","/win32manifest:$root\packaging\MiniMap.manifest")+$sources
$responseFile=Join-Path $env:TEMP 'candidate-compile.rsp'
[IO.File]::WriteAllLines($responseFile,@($compileArguments | ForEach-Object { '"'+$_+'"' }),[Text.UTF8Encoding]::new($true))
& (Join-Path $framework 'csc.exe') "@$responseFile"
$compileExit=$LASTEXITCODE
Remove-Item -LiteralPath $responseFile
if($compileExit -ne 0) { throw 'Candidate compilation failed.' }
$repairStub=Join-Path $env:TEMP 'RepairVersion.cs'
[IO.File]::WriteAllText($repairStub,('namespace ScumMiniMap { public static class MapWindow { public const string VersionString="'+$version+'"; } }'))
$repairSources=@('IntegrityRepair','FileUpdate','UpdateService','InstallationAssets','UpdatePackage','UpdateBootstrap' | ForEach-Object { Join-Path $root "src\$_.cs" })
$repairExe=Join-Path (Split-Path $output -Parent) 'MiniMapRepair.exe'
& (Join-Path $framework 'csc.exe') /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll "/out:$repairExe" "/win32icon:$resources\App-Icon.ico" "/win32manifest:$root\packaging\MiniMap.manifest" (Join-Path $root 'repair\RepairProgram.cs') $repairStub @repairSources
if($LASTEXITCODE -ne 0){throw 'Repair tool compilation failed.'}
$package=@(('version='+$version),('SkynettMiniMap.exe='+(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()))+@($assetLines | ForEach-Object { 'assets/'+$_ })
[IO.File]::WriteAllLines((Join-Path $output 'package.txt'),$package,[Text.UTF8Encoding]::new($false))
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\Test-PackagedMiniMap.ps1') -AssemblyPath $exe
if($LASTEXITCODE -ne 0) { throw 'Candidate packaged check failed.' }
& powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File (Join-Path $root 'tests\Test-LocalStartup.ps1') -AssemblyPath $exe
if($LASTEXITCODE -ne 0) { throw 'Candidate standalone startup check failed.' }
Write-Output "Local candidate built: $exe"
