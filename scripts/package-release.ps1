# Packages the output of publish-win.ps1 (out/win-x64) as the files of a GitHub release:
#   MusicBurner-<version>-win-x64.zip  the exe with LICENSE.txt and THIRD-PARTY-NOTICES.md
#   MusicBurner-<version>-win-x64.exe  the exe alone, the same file as in the zip
#   SHA256SUMS.txt                     SHA-256 of both, checkable with "sha256sum -c SHA256SUMS.txt"
# The version is the <Version> of MusicBurner.App.csproj. A signed exe must be signed before this runs: signing
# changes its bytes and so its checksum.
# Run from any directory, after publish-win.ps1: pwsh scripts/package-release.ps1 [-OutDir <folder>]
#Requires -Version 7
param(
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$published = Join-Path $repo 'out/win-x64'
if (-not $OutDir) {
    $OutDir = Join-Path $repo 'out/package'
}

$csproj = Join-Path $repo 'src/MusicBurner.App/MusicBurner.App.csproj'
$version = ([xml](Get-Content -Raw $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Could not read a MAJOR.MINOR.PATCH <Version> from $csproj (got '$version')."
}

$files = 'MusicBurner.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md' | ForEach-Object { Join-Path $published $_ }
foreach ($f in $files) {
    if (-not (Test-Path $f -PathType Leaf)) {
        throw "Missing $f; run scripts/publish-win.ps1 first."
    }
}

if (Test-Path $OutDir) {
    Remove-Item -Recurse -Force $OutDir
}
New-Item -ItemType Directory $OutDir | Out-Null

$base = "MusicBurner-$version-win-x64"
$zip = Join-Path $OutDir "$base.zip"
$exe = Join-Path $OutDir "$base.exe"
Compress-Archive -Path $files -DestinationPath $zip -CompressionLevel Optimal
Copy-Item $files[0] $exe

$sums = Join-Path $OutDir 'SHA256SUMS.txt'
$lines = $exe, $zip | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 $_).Hash.ToLowerInvariant(), (Split-Path -Leaf $_)
}
# LF line endings, also on Windows: "sha256sum -c" reads a CR as part of the file name.
[IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"))

Write-Host "Release $version packaged in ${OutDir}:"
Get-ChildItem $OutDir | ForEach-Object { Write-Host ("  {0} ({1:N1} MB)" -f $_.Name, ($_.Length / 1MB)) }
