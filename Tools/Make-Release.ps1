# Makes a Pixquill release after any change, so the app and its documents never drift apart.
#   .\Tools\Make-Release.ps1            build, test, refresh docs, handbook PDF and both zips
#   .\Tools\Make-Release.ps1 -Shots     also redraw every guide picture (Manual\shots) first
#   .\Tools\Make-Release.ps1 -NoBuild   docs/PDF/zips only (the exe is already current)
# Steps:
#  1. Build.ps1 (restarts the tray app), then selftest + practicetest with nothing on screen.
#  2. Reads the version from App.VersionLabel in Pixquill.cs ("0.9 Beta" -> file tag "0.9-Beta")
#     and checks README, CHANGELOG, manual.html, it-fact-sheet.html, handbook-template.html mention it.
#  3. Writes the exe's SHA-256 into Manual\it-fact-sheet.html.
#  4. Manual\Build-Handbook.ps1 -> release\Pixquill-<tag>-Handbook.pdf (cover, contents, brochure,
#     user guide, IT fact sheet, page numbers filled in automatically).
#  5. release\Pixquill-<tag>.zip and Pixquill-<tag>-source.zip; older release files are moved to
#     D:\Apps\Backups\Pixquill\release-old.
param([switch]$Shots, [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$man  = Join-Path $root 'Manual'
$rel  = Join-Path $root 'release'
$exe  = Join-Path $root 'Pixquill.exe'
$enc  = New-Object System.Text.UTF8Encoding($false)
$work = Join-Path $env:TEMP ('pq-release-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $work | Out-Null

# 1. build + tests
if (-not $NoBuild) {
    & (Join-Path $root 'Build.ps1') | Out-Host
    foreach ($t in 'selftest', 'practicetest') {
        $d = Join-Path $work $t; New-Item -ItemType Directory -Force $d | Out-Null
        $p = Start-Process $exe -ArgumentList "$t `"$d`"" -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw "$t failed (exit $($p.ExitCode)); pictures in $d" }
        "$t ok"
    }
    $pt = Get-Content (Join-Path $work 'practicetest\practicetest.txt') -Raw
    if ($pt -notmatch 'all True') { Write-Warning "practicetest did not tick every step - see $work\practicetest" }
}
if ($Shots) {
    $p = Start-Process $exe -ArgumentList "manualshots `"$(Join-Path $man 'shots')`"" -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "manualshots failed" }
    "guide pictures redrawn"
}

# 2. version
$cs = [IO.File]::ReadAllText((Join-Path $root 'Pixquill.cs'), $enc)
$label = [regex]::Match($cs, 'VersionLabel\s*=\s*"([^"]+)"').Groups[1].Value
if (-not $label) { throw 'App.VersionLabel not found in Pixquill.cs' }
$tag = $label -replace '\s+', '-'
"version $label (files: Pixquill-$tag)"
$docs = 'README.md', 'CHANGELOG.md', 'Manual\manual.html', 'Manual\it-fact-sheet.html', 'Manual\handbook-template.html'
foreach ($f in $docs) {
    $t = [IO.File]::ReadAllText((Join-Path $root $f), $enc)
    if ($t -notmatch [regex]::Escape($label)) { Write-Warning "$f does not mention '$label' - update it" }
}
$fv = (Get-Item $exe).VersionInfo.ProductVersion
if ($fv -ne $label) { Write-Warning "exe ProductVersion is '$fv' but VersionLabel is '$label' (AssemblyInformationalVersion in Pixquill.cs)" }

# 3. hash into the fact sheet
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
$fsPath = Join-Path $man 'it-fact-sheet.html'
$fs = [IO.File]::ReadAllText($fsPath, $enc)
$fs2 = [regex]::Replace($fs, 'SHA-256: [0-9a-f]{64}', "SHA-256: $hash")
if ($fs2 -ne $fs) { [IO.File]::WriteAllText($fsPath, $fs2, $enc); "fact sheet hash -> $hash" } else { "fact sheet hash already $hash" }

# 4. handbook PDF
$pdf = Join-Path $rel "Pixquill-$tag-Handbook.pdf"
& (Join-Path $man 'Build-Handbook.ps1') -Out $pdf | Out-Host

# 5. zips (old release files moved aside, never deleted)
$old = 'D:\Apps\Backups\Pixquill\release-old'
New-Item -ItemType Directory -Force $old | Out-Null
Get-ChildItem $rel -File | Where-Object { $_.Name -notlike "Pixquill-$tag*" } | Move-Item -Destination $old -Force
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function New-Zip($zipPath, $folder, $items) {
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $z = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try { foreach ($i in $items) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $i.Path, "$folder\$($i.Name)", 'Optimal') } } finally { $z.Dispose() }
}
function Item($rel2) { [pscustomobject]@{ Path = (Join-Path $root $rel2); Name = $rel2 } }
$common = @((Item 'README.md'), (Item 'CHANGELOG.md'), (Item 'PRIVACY.md'), (Item 'LICENSE'), (Item 'Art\readme-banner.png'),
    [pscustomobject]@{ Path = $pdf; Name = (Split-Path $pdf -Leaf) })
New-Zip (Join-Path $rel "Pixquill-$tag.zip") "Pixquill-$tag" ($common + @(Item 'Pixquill.exe'))
$src = $common + @((Item 'Pixquill.cs'), (Item 'Build.ps1'), (Item 'Pixquill.ico'), (Item 'pixquill.png'), (Item 'Tools\Cut-Art.ps1'), (Item 'Tools\Make-Release.ps1'),
    (Item 'Manual\manual.html'), (Item 'Manual\it-fact-sheet.html'), (Item 'Manual\handbook-template.html'), (Item 'Manual\Build-Handbook.ps1'))
$src += Get-ChildItem (Join-Path $root 'Art\app') -Filter *.png | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Name = "Art\app\$($_.Name)" } }
$src += Get-ChildItem (Join-Path $man 'shots') -Filter *.png | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Name = "Manual\shots\$($_.Name)" } }
New-Zip (Join-Path $rel "Pixquill-$tag-source.zip") "Pixquill-$tag-source" $src
Get-ChildItem $rel | ForEach-Object { "{0,-40} {1,8:N0} KB" -f $_.Name, ($_.Length / 1KB) }
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
