#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = @('README.md', '发给agent.txt', 'install.ps1', 'release.ps1',
    'tests/SafetyTests.cs', 'tests/run.ps1',
    'windows-computer-use/SKILL.md', 'windows-computer-use/scripts/ActionSafety.cs', 'windows-computer-use/scripts/Desktop.cs',
    'windows-computer-use/scripts/Input.cs', 'windows-computer-use/scripts/Program.cs',
    'windows-computer-use/scripts/VisualHint.cs')
$root = (Get-Item -LiteralPath $PSScriptRoot).FullName
foreach ($relative in $files) {
    $source = Get-Item -LiteralPath (Join-Path $root $relative)
    if ($source.PSIsContainer -or ($source.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Not a regular release file: $relative"
    }
    $parent = $source.Directory
    while ($parent.FullName -ne $root) {
        if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked directory: $relative" }
        $parent = $parent.Parent
    }
}
$zip = Join-Path $root 'windows-computer-use.zip'
$tmp = Join-Path $root ('.computeruse-zip-' + [guid]::NewGuid().ToString('N') + '.tmp')
$stream = [IO.File]::Open($tmp, [IO.FileMode]::CreateNew)
try {
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true, [Text.Encoding]::UTF8)
        try {
            foreach ($relative in $files) {
                $entry = $archive.CreateEntry($relative, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
                $output = $entry.Open()
                try {
                    $inputStream = [IO.File]::OpenRead((Join-Path $root $relative))
                    try { $inputStream.CopyTo($output) } finally { $inputStream.Dispose() }
                } finally { $output.Dispose() }
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    if ([IO.File]::Exists($zip)) {
        if ((Get-Item -LiteralPath $zip -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing to replace a linked ZIP.' }
        [IO.File]::Replace($tmp, $zip, [System.Management.Automation.Language.NullString]::Value)
    } else { [IO.File]::Move($tmp, $zip) }
} finally {
    if ((Split-Path -Parent $tmp) -eq $root -and (Split-Path -Leaf $tmp) -match '^\.computeruse-zip-[0-9a-f]{32}\.tmp$' -and [IO.File]::Exists($tmp)) {
        [IO.File]::Delete($tmp)
    }
}
[PSCustomObject]@{ archive=$zip; files=$files.Count; sha256=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash } | ConvertTo-Json
