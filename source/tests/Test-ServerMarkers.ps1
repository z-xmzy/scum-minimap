param(
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$framework=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$harness=Join-Path $OutputDirectory 'ServerMarkerTests.exe'
& (Join-Path $framework 'csc.exe') /nologo /codepage:65001 /target:exe /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xaml.dll "/reference:$framework/WPF/PresentationCore.dll" "/reference:$framework/WPF/PresentationFramework.dll" "/reference:$framework/WPF/WindowsBase.dll" "/out:$harness" (Join-Path $PSScriptRoot 'ServerMarkerTests.cs')
if($LASTEXITCODE -ne 0) { throw 'Server marker test compilation failed' }
# Each invocation gets fresh data without deleting a previous run.
$profile=Join-Path $OutputDirectory ('isolated-profile-' + [Guid]::NewGuid().ToString('N'))
& $harness ([IO.Path]::GetFullPath($Executable)) $profile
if($LASTEXITCODE -ne 0) { throw 'Server marker checks failed' }
