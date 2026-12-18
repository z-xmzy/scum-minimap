param([string]$AssemblyPath,[string]$OutputFolder)
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Path $OutputFolder -Force | Out-Null
$env:TEMP=$OutputFolder;$env:TMP=$OutputFolder
$framework=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$harness=Join-Path $OutputFolder 'OnboardingHudTests.exe'
& (Join-Path $framework 'csc.exe') /nologo /codepage:65001 /target:exe /platform:x64 /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Xaml.dll "/reference:$framework/WPF/PresentationCore.dll" "/reference:$framework/WPF/PresentationFramework.dll" "/reference:$framework/WPF/WindowsBase.dll" ('/out:'+$harness) (Join-Path $PSScriptRoot 'OnboardingHudTests.cs')
if($LASTEXITCODE -ne 0){throw 'Onboarding overlay test compilation failed'}
& $harness $AssemblyPath (Join-Path $OutputFolder 'profiles')
if($LASTEXITCODE -ne 0){throw 'Onboarding overlay checks failed'}
