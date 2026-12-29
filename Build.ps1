#requires -Version 7.0
param(
    [ValidateSet('Export', 'Build')][string]$Mode = 'Build',
    [string]$Inputs = 'inputs',
    [string]$Out
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The installer requires Windows x64.' }
if (-not $Out) { $Out = if ($Mode -eq 'Export') { 'export' } else { 'build' } }
$outDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
if (Test-Path -LiteralPath $outDir) { throw "Please choose a new output directory: $outDir" }
$python = Join-Path $PSScriptRoot '.venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python -PathType Leaf)) {
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot '.venv')) { throw 'Check the existing .venv folder first.' }
    & uv venv --python 3.13 (Join-Path $PSScriptRoot '.venv')
    if ($LASTEXITCODE -ne 0) { throw 'uv could not create the build environment.' }
}
$entry = if ($Mode -eq 'Export') { 'tools\prepare_export.py' } else { 'script\build.py' }
$arguments = @('--out', $outDir)
$inputDir = if ($Mode -eq 'Build') {
    (Resolve-Path -LiteralPath $Inputs).Path
} else {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Inputs)
}
$arguments += @('--inputs', $inputDir)
& uv run --no-project --offline --python $python python -B (Join-Path $PSScriptRoot $entry) @arguments
if ($LASTEXITCODE -ne 0) { throw "Failed during $Mode." }
if ($Mode -eq 'Export') {
    Write-Host 'Export scripts prepared. See README.md before starting Steam.'
    return
}
$output = Join-Path $outDir '9-nine_Sakura_Steam_EP2-4.exe'
& (Join-Path $PSScriptRoot 'installer\Build.ps1') -PayloadDirectory (Join-Path $outDir 'packs') -OutputPath $output
Get-FileHash -LiteralPath $output -Algorithm SHA256
