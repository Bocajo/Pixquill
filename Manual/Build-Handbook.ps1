# Builds the combined Pixquill handbook PDF: cover + contents + brochure (2 pages)
# + user guide (manual.html) + IT fact sheet (it-fact-sheet.html).
# The guide and fact sheet stay the single source; edit them, then run this.
#   .\Build-Handbook.ps1 [-Out <pdf>]
param([string]$Out = (Join-Path $PSScriptRoot '..\release\Pixquill-0.9-Beta-Handbook.pdf'))
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$enc = New-Object System.Text.UTF8Encoding($false)
function Read-Text($p) { [IO.File]::ReadAllText((Join-Path $dir $p), $enc) }
function Get-Between($s, $a, $b) { $i = $s.IndexOf($a); $j = $s.IndexOf($b, $i + 1); if ($i -lt 0 -or $j -lt 0) { throw "markers not found: $a / $b" }; $s.Substring($i, $j - $i) }

$tpl    = Read-Text 'handbook-template.html'
$guide  = Read-Text 'manual.html'
$facts  = Read-Text 'it-fact-sheet.html'

# --- guide: CSS without @page, body from chapter 1 on, and its contents list
$gcss = (Get-Between $guide '<style>' '</style>').Substring(7)
$gcss = ($gcss -split "`n" | Where-Object { $_ -notmatch '^\s*@page' }) -join "`n"
$gbody = Get-Between $guide '<h2 id="start">' '</body>'
$gbody = $gbody.Replace('<h2 id="start">', ('<h2 id="start"><span class="eyebrow">Part 2 ' + [char]0xB7 + ' User guide</span>'))
$gtoc = ''
foreach ($m in [regex]::Matches((Get-Between $guide '<ol class="toc">' '</ol>'), '<li><a href="#([\w-]+)">(.*?)</a>(?:\s*<span>(.*?)</span>)?</li>')) {
    $id = $m.Groups[1].Value; $t = $m.Groups[2].Value
    $gtoc += "<li><a href=""#$id"">$t</a><span class=""pg"">{{P_$id}}</span></li>`n"
}

# --- fact sheet: CSS scoped under .fs, body
$fcss = (Get-Between $facts '<style>' '</style>').Substring(7)
$scoped = foreach ($line in $fcss -split "`n") {
    $l = $line.Trim()
    if ($l -match '^(@page|\*|body)\b' -or $l -eq '') { continue }
    if ($l -match '^([^{]+)\{(.*)\}$') {
        $sels = ($Matches[1].Split(',') | ForEach-Object { '.fs ' + $_.Trim() }) -join ', '
        "$sels { $($Matches[2].Trim()) }"
    }
}
$fbody = Get-Between $facts '<div class="head">' '</body>'

# --- brochure comparison rows
$tick = '<svg class="ok" viewBox="0 0 24 24" fill="none" stroke="#12873F" stroke-width="3" stroke-linecap="round" stroke-linejoin="round" role="img" aria-label="Yes"><path d="M5 12.5l4.5 4.5L19 7.5"/></svg>'
$tickS = $tick.Replace('#12873F', '#4A5668')
$rows = @(
    @('Price', 'Free', 'Paid yearly *'),
    @('Capture an area, a window or the whole screen', 'y', 'y'),
    @('Capture a whole scrolling page', 'y', 'y'),
    @('Capture after a delay', 'y', 'y'),
    @('Arrows, boxes, callouts, numbered steps, stamps', 'y', 'y'),
    @('Pen, highlighter, magnifier, spotlight', 'y', 'y'),
    @('Blur private details', 'y', 'y'),
    @('Copy the text out of a picture', 'y', 'y'),
    @('Record the screen as MP4 with a microphone', 'y', 'y'),
    @('Make animated GIFs', 'y', 'y'),
    @('Rotate, resize, borders, shadows, torn edges', 'y', 'y'),
    @('A library of past captures you can search', 'y', 'y')
)
$browRows = ($rows | ForEach-Object {
    $p = if ($_[1] -eq 'y') { $tick } else { $_[1] }
    $s = if ($_[2] -eq 'y') { $tickS } else { $_[2] }
    "<tr><td>$($_[0])</td><td class=""p"">$p</td><td class=""s"">$s</td></tr>"
}) -join "`n"

$html = $tpl.Replace('{{GUIDE_CSS}}', $gcss).Replace('{{FACTS_CSS}}', ($scoped -join "`n")).Replace('{{GUIDE_BODY}}', $gbody).Replace('{{FACTS_BODY}}', $fbody).Replace('{{GUIDE_TOC}}', $gtoc).Replace('{{BRO_ROWS}}', $browRows)

# --- print twice: the first pass finds which page each section starts on (from the PDF's
#     named destinations), the second fills those numbers into the contents page.
$chrome = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
$tmpHtml = Join-Path $dir '_handbook.html'
$profile = Join-Path $env:TEMP 'pq-pdf-profile'
function Print-Pdf($h, $pdf) {
    [IO.File]::WriteAllText($tmpHtml, $h, $enc)
    if (Test-Path $pdf) { Remove-Item $pdf -Force }
    $url = 'file:///' + ($tmpHtml -replace '\\', '/')
    $p = Start-Process $chrome -ArgumentList @('--headless=new', '--disable-gpu', '--no-pdf-header-footer', "--user-data-dir=`"$profile`"", "--print-to-pdf=`"$pdf`"", $url) -PassThru -Wait -WindowStyle Hidden
    for ($i = 0; $i -lt 50 -and -not (Test-Path $pdf); $i++) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path $pdf)) { throw "Chrome did not write $pdf" }
}
function Get-PageMap($pdf) {
    # page object numbers in order, then each named destination -> page index (1-based)
    $raw = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($pdf))
    $kidsOf = @{}
    foreach ($o in [regex]::Matches($raw, '(?s)(\d+) 0 obj\s*<<\s*/Type\s*/Pages\b(.*?)endobj')) {
        $k = [regex]::Match($o.Groups[2].Value, '/Kids\s*\[([^\]]*)\]')
        $kidsOf[$o.Groups[1].Value] = @([regex]::Matches($k.Groups[1].Value, '(\d+)\s+0\s+R') | ForEach-Object { $_.Groups[1].Value })
    }
    $root = [regex]::Match($raw, '/Type\s*/Catalog[^>]*?/Pages\s+(\d+)\s+0\s+R').Groups[1].Value
    if (-not $root) { $root = [regex]::Match($raw, '/Pages\s+(\d+)\s+0\s+R').Groups[1].Value }
    $order = @{}; $script:n = 0
    function Walk($id) { if ($kidsOf.ContainsKey($id)) { foreach ($c in $kidsOf[$id]) { Walk $c } } else { $script:n++; $order[$id] = $script:n } }
    Walk $root
    $map = @{ '_pages' = $script:n }
    foreach ($d in [regex]::Matches($raw, '/([A-Za-z][\w-]*)\s*\[\s*(\d+)\s+0\s+R\s*/XYZ')) { if ($order.ContainsKey($d.Groups[2].Value)) { $map[$d.Groups[1].Value] = $order[$d.Groups[2].Value] } }
    $map
}

$tmpPdf = Join-Path $env:TEMP 'pq-handbook-pass1.pdf'
Print-Pdf ($html -replace '\{\{P_[\w-]+\}\}', '00') $tmpPdf
$map = Get-PageMap $tmpPdf
$need = @('part1', 'part1b', 'part3') + ([regex]::Matches($gtoc, '\{\{P_([\w-]+)\}\}') | ForEach-Object { $_.Groups[1].Value })
$missing = $need | Where-Object { -not $map.ContainsKey($_) }
if ($missing) { Write-Warning ("no page found for: " + ($missing -join ', ')) }
$html = $html.Replace('{{P_BRO}}', "$($map['part1'])").Replace('{{P_BRO2}}', "$($map['part1b'])").Replace('{{P_FACTS}}', "$($map['part3'])")
$html = [regex]::Replace($html, '\{\{P_([\w-]+)\}\}', { param($m) "$($map[$m.Groups[1].Value])" })

$Out = [IO.Path]::GetFullPath($Out)
Print-Pdf $html $Out
Remove-Item $tmpHtml, $tmpPdf -Force -ErrorAction SilentlyContinue
$final = Get-PageMap $Out
"pages: $($final['_pages']) ; sections: " + (($need | ForEach-Object { "$_=$($final[$_])" }) -join ' ')
"wrote $Out"
