# Publishes MusicBurner v1 for Windows x64 as one self-contained executable (spec §3, §10):
# out/win-x64/MusicBurner.exe, with the .NET runtime, Avalonia/Skia natives and the
# LGPL FFmpeg build embedded (self-extracted on first run). No trimming, no Native AOT.
# Symbols are embedded in the assemblies (DebugType=embedded), so no .pdb is left beside it.
# Run from any directory: pwsh scripts/publish-win.ps1
#Requires -Version 7
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$out = Join-Path $repo 'out/win-x64'
$exePath = Join-Path $out 'MusicBurner.exe'
$notices = Join-Path $repo 'THIRD-PARTY-NOTICES.md'
$license = Join-Path $repo 'LICENSE'
$maxBytes = 80MB  # Size budget of spec §10 (40-80 MB).

foreach ($required in $notices, $license) {
    if (-not (Test-Path $required -PathType Leaf)) {
        throw "Missing $required; the release must ship with its license notices."
    }
}

# A running copy locks the exe and makes the clean-up below fail with an obscure error.
$running = Get-Process -Name 'MusicBurner', 'MusicBurner.App' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith((Join-Path $repo 'out'), [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    throw "MusicBurner is running from $($running[0].Path) (PID $($running.Id -join ', ')). Close it and run the script again."
}

if (Test-Path $out) {
    Remove-Item -Recurse -Force $out
}

# MusicBurnerRelease selects win-x64 inside the project, which then turns on self-contained single-file publishing
# (see MusicBurner.App.csproj). Those are not passed here: command-line properties would also reach the referenced
# libraries and no longer match their packages.lock.json. Locked mode makes the restore fail if any package differs
# from packages.lock.json (version or content hash).
dotnet publish (Join-Path $repo 'src/MusicBurner.App') -c Release -p:MusicBurnerRelease=true -o $out `
    -p:DebugType=embedded -p:RestoreLockedMode=true
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# The assembly keeps its name (MusicBurner.App, used by avares:// resource URIs); only the
# shipped file is renamed. The bundle locates its embedded files independently of its name.
Move-Item -Force (Join-Path $out 'MusicBurner.App.exe') $exePath

# Ship the notices and the app license (as LICENSE.txt, the name the notices use) next to the exe.
Copy-Item $notices $out
Copy-Item $license (Join-Path $out 'LICENSE.txt')

$unexpected = Get-ChildItem $out -File |
    Where-Object { $_.Name -notin 'MusicBurner.exe', 'THIRD-PARTY-NOTICES.md', 'LICENSE.txt' }
if ($unexpected) {
    throw "Single-file publish left extra files: $($unexpected.Name -join ', ')"
}

$exe = Get-Item $exePath
Write-Host ("Published {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB))
if ($exe.Length -gt $maxBytes) {
    Write-Warning ("MusicBurner.exe is {0:N1} MB, over the 80 MB budget of spec §10." -f ($exe.Length / 1MB))
}

# The release is not Authenticode-signed (no certificate): publish SHA256SUMS.txt with it so a download can be
# checked with "sha256sum -c SHA256SUMS.txt" or Get-FileHash.
$sums = Join-Path $out 'SHA256SUMS.txt'
$lines = Get-ChildItem $out -File | Where-Object Name -ne 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLowerInvariant(), $_.Name
}
# LF line endings, also on Windows: "sha256sum -c" reads a CR as part of the file name.
[IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"))
Write-Host "SHA-256 of the release written to $sums"
