#requires -Version 5.1
[CmdletBinding(DefaultParameterSetName='Agent')]
param(
    [Parameter(Mandatory, ParameterSetName='Agent')]
    [ValidateSet('Codex', 'ClaudeCode')]
    [string] $Agent,
    [Parameter(Mandatory, ParameterSetName='Custom')]
    [ValidateNotNullOrEmpty()]
    [string] $SkillsDir,
    [Parameter(Mandatory, ParameterSetName='Portable')]
    [switch] $Portable
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Run this installer on the target Windows computer.' }
$skillName = 'windows-computer-use'
$sourceDir = Join-Path $PSScriptRoot $skillName
$payload = @('SKILL.md', 'scripts\ActionSafety.cs', 'scripts\Desktop.cs', 'scripts\Input.cs', 'scripts\Program.cs', 'scripts\VisualHint.cs')
if ($PSCmdlet.ParameterSetName -eq 'Portable') { $SkillsDir = Join-Path $PSScriptRoot 'portable' }
foreach ($file in $payload) {
    if (!(Test-Path -LiteralPath (Join-Path $sourceDir $file) -PathType Leaf)) {
        throw "Incomplete package. Missing $file under $sourceDir."
    }
}
if ($PSCmdlet.ParameterSetName -eq 'Agent') {
    $subdir = if ($Agent -eq 'Codex') { '.agents\skills' } else { '.claude\skills' }
    $SkillsDir = Join-Path ([Environment]::GetFolderPath('UserProfile')) $subdir
}
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SkillsDir)
$null = [IO.Directory]::CreateDirectory($root)
$dest = Join-Path $root $skillName

function Get-FileDigest([string] $Path) {
    (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash
}

function Get-DoctorResult([string] $Directory) {
    $json = & (Join-Path $Directory 'scripts\computeruse.exe') doctor
    if ($LASTEXITCODE -ne 0) { throw "Helper startup failed: $json" }
    $reply = $json | ConvertFrom-Json
    if (!$reply.ok) { throw "Helper startup failed: $json" }
    $reply.result
}

function Test-IdenticalInstallation {
    foreach ($file in $payload) {
        $installed = Join-Path $dest $file
        if (!(Test-Path -LiteralPath $installed -PathType Leaf)) { return $false }
        if ((Get-FileDigest $installed) -ne (Get-FileDigest (Join-Path $sourceDir $file))) { return $false }
    }
    $exe = Join-Path $dest 'scripts\computeruse.exe'
    $checksum = Join-Path $dest 'scripts\computeruse.sha256'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or !(Test-Path -LiteralPath $checksum -PathType Leaf)) { return $false }
    return (Get-FileDigest $exe) -eq ([IO.File]::ReadAllText($checksum).Trim())
}

$status = 'already-installed'
if (!(Test-Path -LiteralPath $dest)) {
    $framework = if ([Environment]::Is64BitOperatingSystem) { 'Framework64' } else { 'Framework' }
    $fx = Join-Path $env:WINDIR "Microsoft.NET\$framework\v4.0.30319"
    $compiler = Join-Path $fx 'csc.exe'
    $references = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll',
        'System.Web.Extensions.dll','WPF\WindowsBase.dll','WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll')
    foreach ($dependency in (@('csc.exe') + $references)) {
        if (!(Test-Path -LiteralPath (Join-Path $fx $dependency) -PathType Leaf)) {
            throw "Windows .NET Framework 4.x desktop components are incomplete. Missing $dependency."
        }
    }
    $stage = Join-Path $root ('.computeruse-install-' + [guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory((Join-Path $stage 'scripts'))
    try {
        foreach ($file in $payload) {
            [IO.File]::Copy((Join-Path $sourceDir $file), (Join-Path $stage $file))
        }
        $exe = Join-Path $stage 'scripts\computeruse.exe'
        $compilerArgs = @('/nologo','/noconfig','/target:exe','/optimize+','/platform:anycpu','/codepage:65001',"/out:$exe")
        $compilerArgs += $references | ForEach-Object { '/reference:' + (Join-Path $fx $_) }
        $compilerArgs += $payload | Where-Object { $_.EndsWith('.cs') } | ForEach-Object { Join-Path $stage $_ }
        $buildOutput = & $compiler @compilerArgs 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Compilation failed: $buildOutput" }
        $null = Get-DoctorResult $stage
        [IO.File]::WriteAllText((Join-Path $stage 'scripts\computeruse.sha256'), (Get-FileDigest $exe))
        try {
            [IO.Directory]::Move($stage, $dest)
            $status = 'installed'
        } catch [IO.IOException] {
            if (!(Test-Path -LiteralPath $dest)) { throw }
        }
    } finally {
        # Only the private staging folder just created directly inside the selected skills directory.
        if ([IO.Directory]::Exists($stage)) {
            $stageItem = Get-Item -LiteralPath $stage -Force
            if (($stageItem.Parent.FullName -eq ([IO.DirectoryInfo]$root).FullName) -and
                ($stageItem.Name -match '^\.computeruse-install-[0-9a-f]{32}$') -and
                !($stageItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                Remove-Item -LiteralPath $stageItem.FullName -Recurse -Force
            }
        }
    }
}
if (!(Test-IdenticalInstallation)) {
    throw "A different or incomplete skill already exists at $dest. Inspect it or choose another skills directory."
}
$doctor = Get-DoctorResult $dest
[PSCustomObject]@{
    status = $status
    skillPath = $dest
    executable = Join-Path $dest 'scripts\computeruse.exe'
    version = $doctor.version
    interactiveDesktop = $doctor.interactiveDesktop
} | ConvertTo-Json
