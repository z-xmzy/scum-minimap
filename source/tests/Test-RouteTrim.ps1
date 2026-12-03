$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$exe=Join-Path $env:TEMP ('MiniMap-route-trim-'+[guid]::NewGuid().ToString('N')+'.exe')
try {
    $sources=@(Get-ChildItem (Join-Path $root 'src') -Filter 'GridRouter*.cs' | ForEach-Object { $_.FullName })+@('NavigationRouter.cs','NavTrails.cs','RoadRouter.cs','InstallationAssets.cs' | ForEach-Object { Join-Path $root ('src\'+$_) })
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /reference:System.Drawing.dll /reference:System.IO.Compression.dll "/out:$exe" @sources (Join-Path $PSScriptRoot 'RouteTrimTests.cs')
    if($LASTEXITCODE -ne 0) { throw 'Route trim tests failed to compile' }
    & $exe
    if($LASTEXITCODE -ne 0) { throw 'Route trim tests failed' }
}finally { if(Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe } }
