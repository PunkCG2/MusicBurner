# Regenerates the embedded Inter fonts in src/MusicBurner.App/Assets/Fonts/Inter as subsets
# of the official Inter 4.001 TTFs (https://github.com/rsms/inter/releases/tag/v4.001).
# Kept: Latin (Basic, Latin-1, Ext-A/B, Ext Additional), combining marks, punctuation,
# currency, letterlike, arrows, math, technical, shapes, symbols, dingbats; the shaping
# features HarfBuzz applies by default; hinting and every name record. Text in other scripts
# (Greek, Cyrillic...) falls back to the system font. Inter has no Reserved Font Name, so
# the OFL allows the subset to keep its name.
# Requires: Python with fonttools (pip install fonttools).
# Run: pwsh scripts/subset-inter.ps1 -Source <folder with the original Inter-*.ttf>
#Requires -Version 7
param([Parameter(Mandatory)] [string] $Source)
$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$target = Join-Path $repo 'src/MusicBurner.App/Assets/Fonts/Inter'
$unicodes = 'U+0000-024F,U+02B0-036F,U+1E00-1EFF,U+2000-206F,U+2070-20CF,U+2100-214F,U+2190-21FF,' +
            'U+2200-22FF,U+2300-23FF,U+25A0-25FF,U+2600-26FF,U+2700-27BF,U+FB00-FB06,U+FEFF,U+FFFD'
$features = 'ccmp,locl,mark,mkmk,kern,liga,calt,clig,rlig,rvrn'

foreach ($name in 'Inter-Regular', 'Inter-Italic', 'Inter-SemiBold', 'Inter-Bold') {
    python -m fontTools.subset (Join-Path $Source "$name.ttf") "--unicodes=$unicodes" `
        "--layout-features=$features" '--name-IDs=*' '--name-languages=*' --name-legacy `
        --notdef-outline --recalc-bounds "--output-file=$(Join-Path $target "$name.ttf")"
    if ($LASTEXITCODE -ne 0) { throw "fontTools.subset failed for $name" }
}
Get-ChildItem $target -Filter *.ttf | Format-Table Name, Length
