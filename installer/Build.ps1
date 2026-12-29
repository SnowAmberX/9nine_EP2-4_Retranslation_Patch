param(
    [Parameter(Mandatory=$true)][string]$PayloadDirectory,
    [Parameter(Mandatory=$true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$prefix = @{2='b';3='c';4='d'}
$count = @{2=36;3=48;4=52}
$common = @('envscript.tjs','_patch/main/syslangtext_sc.ini.s9','_patch/main/help_conf_sc.txt.s9','_patch/main/help_exch_sc.txt.s9')
$resources = foreach ($number in 2,3,4) {
    $path = Join-Path $payload "$number.zip"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing payload: $path" }
    $zip = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName })
        if (@($names | Sort-Object -Unique).Count -ne $names.Count) {
            throw "EP$number contains duplicate payload paths."
        }
        $missing = @($common | Where-Object { $names -cnotcontains $_ })
        $pattern = "^_patch/scn/$($prefix[$number])[A-Za-z0-9_-]*\.txt\.scn\.s9$"
        $scripts = @($names | Where-Object { $_ -cmatch $pattern })
        $allowed = $common
        if ($number -eq 4) { $allowed += '_patch/scenario/chartlist_sc.ks' }
        $unexpected = @($names | Where-Object { $allowed -cnotcontains $_ -and $_ -cnotmatch $pattern })
        if ($missing.Count -gt 0 -or $unexpected.Count -gt 0 -or $scripts.Count -ne $count[$number]) {
            throw "EP$number does not match the slim payload contract. Missing: $missing. Unexpected: $unexpected. Scene deltas: $($scripts.Count)."
        }
        foreach ($entry in $zip.Entries) {
            if (-not $entry.FullName.EndsWith('.s9', [StringComparison]::Ordinal)) { continue }
            $reader = [IO.BinaryReader]::new($entry.Open())
            try {
                if ([Text.Encoding]::ASCII.GetString($reader.ReadBytes(4)) -cne 'S9D1') {
                    throw "EP$number has an invalid S9D1 header: $($entry.FullName)"
                }
            } finally { $reader.Dispose() }
        }
    } finally { $zip.Dispose() }
    "/resource:$path,$number.zip"
}
$sources = 'SafeFs.cs','Package.cs','S9Delta.cs','SteamOriginals.cs','PatchActions.cs','Program.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
$manifest = Join-Path $PSScriptRoot 'installer.manifest'
& $compiler /nologo /codepage:65001 /langversion:5 /optimize+ /platform:x64 /target:winexe "/win32manifest:$manifest" "/out:$output" /reference:System.IO.Compression.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @resources @sources
if ($LASTEXITCODE -ne 0) { throw "Compiler exited with code $LASTEXITCODE." }
