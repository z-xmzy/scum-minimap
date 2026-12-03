$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$work=if(Test-Path -LiteralPath 'D:\codex' -PathType Container){'D:\codex'}else{[IO.Path]::GetTempPath()}
$output=Join-Path $work ('MiniMap-squad-tests-'+[guid]::NewGuid().ToString('N')+'.exe')
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(!(Test-Path -LiteralPath $csc)){$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'}
$sources=@(
    (Join-Path $root 'src\PrivatePositions.cs')
    (Join-Path $root 'src\RelayGroups.cs')
    (Join-Path $root 'src\PeerNetworkSetup.cs')
    (Join-Path $root 'src\Position.cs')
    (Join-Path $PSScriptRoot 'SquadCommandTests.cs')
)
try {
    & $csc /nologo /langversion:5 /target:exe "/out:$output" @sources
    if($LASTEXITCODE -ne 0){throw 'Squad command tests did not compile'}
    & $output $work
    if($LASTEXITCODE -ne 0){throw 'Squad command tests failed'}
}finally{
    if(Test-Path -LiteralPath $output){Remove-Item -LiteralPath $output}
}
