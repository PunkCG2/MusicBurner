# Publishes MusicBurner v1 for Windows x64 as one self-contained executable (spec §3, §10):
# out/win-x64/MusicBurner.exe, with the .NET runtime, Avalonia/Skia natives and the
# LGPL FFmpeg build embedded (self-extracted on first run). No trimming, no Native AOT.
# Symbols are embedded in the assemblies (DebugType=embedded), so no .pdb is left beside it.
# Run from any directory: pwsh scripts/publish-win.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$out = Join-Path $repo 'out/win-x64'

if (Test-Path $out) {
    Remove-Item -Recurse -Force $out
}

dotnet publish (Join-Path $repo 'src/MusicBurner.App') -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out `
    -p:DebugType=embedded
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# The assembly keeps its name (MusicBurner.App, used by avares:// resource URIs); only the
# shipped file is renamed. The bundle locates its embedded files independently of its name.
Move-Item -Force (Join-Path $out 'MusicBurner.App.exe') (Join-Path $out 'MusicBurner.exe')

# Ship the notices and the app license next to the executable.
Copy-Item (Join-Path $repo 'THIRD-PARTY-NOTICES.md') $out
Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $out 'LICENSE.txt')

$unexpected = Get-ChildItem $out -File |
    Where-Object { $_.Name -notin 'MusicBurner.exe', 'THIRD-PARTY-NOTICES.md', 'LICENSE.txt' }
if ($unexpected) {
    throw "Single-file publish left extra files: $($unexpected.Name -join ', ')"
}

$exe = Get-Item (Join-Path $out 'MusicBurner.exe')
Write-Host ("Published {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB))
