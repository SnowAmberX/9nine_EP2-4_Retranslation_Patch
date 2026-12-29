param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$InstallerPath,
    [ValidateNotNullOrEmpty()]
    [string]$OriginalDirectory
)

$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$separator = [IO.Path]::DirectorySeparatorChar
if (-not $installer.StartsWith($workspace.TrimEnd($separator) + $separator, [StringComparison]::OrdinalIgnoreCase) -or
    -not (Test-Path -LiteralPath $installer -PathType Leaf) -or [IO.Path]::GetExtension($installer) -ine '.exe') {
    throw '请提供当前任务工作区内的安装器 EXE 路径。'
}

$run = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot ('verify-real-' + [guid]::NewGuid().ToString('N').Substring(0,12))))
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$test = Join-Path $run.FullName 'TestRealPayload.exe'
$sources = 'SafeFs.cs','Package.cs','S9Delta.cs','SteamOriginals.cs','PatchActions.cs','TestRealPayload.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }

& $compiler /nologo /codepage:65001 /langversion:5 /platform:x64 /target:exe "/out:$test" /reference:System.IO.Compression.dll @sources
if ($LASTEXITCODE -ne 0) { throw "载荷测试编译失败，退出码 $LASTEXITCODE。工作目录：$($run.FullName)" }

if ($OriginalDirectory) {
    $source = (Resolve-Path -LiteralPath $OriginalDirectory).Path
    if (-not (Test-Path -LiteralPath $source -PathType Container)) { throw '原版导出路径不是目录。' }
    & $test $installer $source
} else {
    & $test $installer
}
if ($LASTEXITCODE -ne 0) { throw "真实载荷测试失败，退出码 $LASTEXITCODE。隔离目录已保留：$($run.FullName)" }

$root = (Get-Item -LiteralPath $run.FullName -Force)
$parentPrefix = $PSScriptRoot.TrimEnd($separator) + $separator
if (-not $root.FullName.StartsWith($parentPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $root.Name -notmatch '^verify-real-[a-f0-9]{12}$' -or
    ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "测试成功，但隔离目录无法安全清理：$($run.FullName)"
}
if (Get-ChildItem -LiteralPath $root.FullName -Recurse -Force |
    Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } |
    Select-Object -First 1) {
    throw "测试成功，但隔离目录出现了重解析项，已保留：$($root.FullName)"
}
Remove-Item -LiteralPath $root.FullName -Recurse -Force
