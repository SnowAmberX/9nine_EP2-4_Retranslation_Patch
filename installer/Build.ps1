param(
    [Parameter(Mandatory=$true)][string]$PayloadDirectory,
    [Parameter(Mandatory=$true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }

$resources = foreach ($number in 2,3,4) {
    $path = Join-Path $payload "$number.zip"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing payload: $path" }
    "/resource:$path,$number.zip"
}
$sources = 'SafeFs.cs','Package.cs','PatchActions.cs','Program.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$manifest = Join-Path $PSScriptRoot 'installer.manifest'
& $compiler /nologo /codepage:65001 /langversion:5 /optimize+ /platform:x64 /target:winexe "/win32manifest:$manifest" "/out:$output" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @resources @sources
if ($LASTEXITCODE -ne 0) { throw "Compiler exited with code $LASTEXITCODE." }
