#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$framework=if([Environment]::Is64BitOperatingSystem){'Framework64'}else{'Framework'}
$fx=Join-Path $env:WINDIR "Microsoft.NET\$framework\v4.0.30319"
# Build only the pure guard, receipt and a fake window. No Desktop.cs, Input.cs or user32 calls.
$exe=Join-Path ([IO.Path]::GetTempPath()) ('wcu-tests-'+[guid]::NewGuid().ToString('N')+'.exe')
try {
    $argsList=@('/nologo','/codepage:65001',"/out:$exe",('/reference:'+(Join-Path $fx 'WPF\UIAutomationClient.dll')),('/reference:'+(Join-Path $fx 'WPF\UIAutomationTypes.dll')),('/reference:'+(Join-Path $fx 'WPF\WindowsBase.dll')),('/reference:'+(Join-Path $fx 'System.Web.Extensions.dll')),(Join-Path $root 'windows-computer-use\scripts\ActionSafety.cs'),(Join-Path $PSScriptRoot 'SafetyTests.cs'))
    & (Join-Path $fx 'csc.exe') @argsList
    if($LASTEXITCODE -ne 0){throw 'Fixture compilation failed'}
    & $exe
    if($LASTEXITCODE -ne 0){throw 'Fixture failed'}
} finally { if([IO.File]::Exists($exe)){[IO.File]::Delete($exe)} }
