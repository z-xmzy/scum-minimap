param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'

# These harnesses were authored without shell access.
# This runner performs their compilation and runtime verification on Windows.
$Executable = [IO.Path]::GetFullPath($Executable)
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)

if (!(Test-Path -LiteralPath $Executable -PathType Leaf)) {
    throw "Application executable does not exist: $Executable"
}

[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null

$root = Split-Path $PSScriptRoot -Parent
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'

if (!(Test-Path -LiteralPath $csc -PathType Leaf)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
    $csc = Join-Path $framework 'csc.exe'
}

if (!(Test-Path -LiteralPath $csc -PathType Leaf)) {
    throw 'The .NET Framework 4.x C# compiler was not found.'
}

# Preserve previous test runs, including their executables and data.
$runId = [Guid]::NewGuid().ToString('N')
$markerHarness = Join-Path $OutputDirectory ('ServerMarkerFixTests-' + $runId + '.exe')
$squadHarness = Join-Path $OutputDirectory ('SquadFixTests-' + $runId + '.exe')
$profile = Join-Path $OutputDirectory ('isolated-profile-' + $runId)
$work = Join-Path $OutputDirectory ('squad-work-' + $runId)

[IO.Directory]::CreateDirectory($profile) | Out-Null
[IO.Directory]::CreateDirectory($work) | Out-Null

$common = @(
    '/nologo'
    '/codepage:65001'
    '/langversion:5'
    '/target:exe'
)

$markerReferences = @(
    '/reference:System.Core.dll'
    '/reference:System.Drawing.dll'
    '/reference:System.Windows.Forms.dll'
    '/reference:System.Xaml.dll'
    "/reference:$framework\WPF\PresentationCore.dll"
    "/reference:$framework\WPF\PresentationFramework.dll"
    "/reference:$framework\WPF\WindowsBase.dll"
)

$markerSource = Join-Path $PSScriptRoot 'ServerMarkerFixTests.cs'

$squadSources = @(
    (Join-Path $root 'src\PrivatePositions.cs')
    (Join-Path $root 'src\RelayGroups.cs')
    (Join-Path $root 'src\PeerNetworkSetup.cs')
    (Join-Path $root 'src\Position.cs')
    (Join-Path $PSScriptRoot 'SquadFixTests.cs')
)

$previousTemp = $env:TEMP
$previousTmp = $env:TMP

try {
    $env:TEMP = $OutputDirectory
    $env:TMP = $OutputDirectory

    & $csc @common @markerReferences "/out:$markerHarness" $markerSource
    if ($LASTEXITCODE -ne 0) {
        throw "Server marker fix test compilation failed with exit code $LASTEXITCODE."
    }

    & $markerHarness $Executable $profile
    if ($LASTEXITCODE -ne 0) {
        throw "Server marker fix checks failed with exit code $LASTEXITCODE."
    }

    & $csc @common "/out:$squadHarness" @squadSources
    if ($LASTEXITCODE -ne 0) {
        throw "Squad fix test compilation failed with exit code $LASTEXITCODE."
    }

    & $squadHarness $work
    if ($LASTEXITCODE -ne 0) {
        throw "Squad fix checks failed with exit code $LASTEXITCODE."
    }
}
finally {
    $env:TEMP = $previousTemp
    $env:TMP = $previousTmp
}
