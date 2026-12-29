$ErrorActionPreference = 'Stop'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = Join-Path $PSScriptRoot ('verify-' + [guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $dir | Out-Null
$exe = Join-Path $dir 'InstallerTests.exe'
$sources = 'SafeFs.cs','Package.cs','S9Delta.cs','SteamOriginals.cs','PatchActions.cs','Tests.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler /nologo /codepage:65001 /langversion:5 /target:exe "/out:$exe" /reference:System.IO.Compression.dll @sources
if ($LASTEXITCODE -ne 0) { throw "Test compile exited with code $LASTEXITCODE." }
& $exe $dir
if ($LASTEXITCODE -ne 0) { throw "Installer tests exited with code $LASTEXITCODE." }
$game = Join-Path $dir 'install_restore_idempotence\steamapps\common\9-nine-Episode 2'
$userDir = Join-Path $dir 'user-files'
New-Item -ItemType Directory -Path $userDir | Out-Null
Set-Content -LiteralPath (Join-Path $userDir 'owned-by-user.txt') -Value 'untouched' -NoNewline
$link = Join-Path $game 'video'
New-Item -ItemType Junction -Path $link -Target $userDir | Out-Null
try {
    & $exe reparse $game $userDir
    if ($LASTEXITCODE -ne 0) { throw "Reparse handling tests exited with code $LASTEXITCODE." }
} finally {
    $item = Get-Item -LiteralPath $link -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        [IO.Directory]::Delete($item.FullName)
    }
}
Write-Output "Test output: $dir"
