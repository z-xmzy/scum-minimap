$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $env:TEMP ('MiniMap-flight-' + [guid]::NewGuid().ToString('N') + '.exe')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @(
    (Join-Path $root 'src\FlightDetector.cs')
    (Join-Path $root 'src\Position.cs')
    (Join-Path $PSScriptRoot 'FlightDetectorTests.cs')
)

try {
    & $csc /nologo /codepage:65001 /langversion:5 /target:exe "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Flight detector tests failed to compile' }

    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Flight detector tests failed' }
}
finally {
    if (Test-Path -LiteralPath $exe) {
        Remove-Item -LiteralPath $exe
    }
}
