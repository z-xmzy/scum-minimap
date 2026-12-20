$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$temp=Join-Path (Split-Path $root -Parent) 'temp'
[IO.Directory]::CreateDirectory($temp) | Out-Null
$exe=Join-Path $temp ('MiniMap-blocked-endpoints-'+[guid]::NewGuid().ToString('N')+'.exe')
try {
    $sources=@(Get-ChildItem (Join-Path $root 'src') -Filter 'GridRouter*.cs' | ForEach-Object { $_.FullName })
    $sources+=@('NavigationRouter.cs','NavTrails.cs','RoadRouter.cs','InstallationAssets.cs' | ForEach-Object { Join-Path $root ('src\'+$_) })
    $resources=@('nav-world-grid.bin','nav-world-terrain.bin','nav-world-grade.bin','nav-bridges.bin' | ForEach-Object {
        '/resource:'+(Join-Path $root ('resources\'+$_))+','+$_
    })
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /langversion:5 /optimize+ /target:exe /reference:System.Drawing.dll /reference:System.IO.Compression.dll "/out:$exe" @sources @resources (Join-Path $PSScriptRoot 'BlockedEndpointRoutingTests.cs')
    if($LASTEXITCODE -ne 0) { throw 'Blocked endpoint tests failed to compile' }
    & $exe (Join-Path $PSScriptRoot 'fixtures\blocked-endpoints.tsv')
    if($LASTEXITCODE -ne 0) { throw 'Blocked endpoint tests failed' }
}finally { if(Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe } }
