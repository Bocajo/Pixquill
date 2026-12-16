# Makes a Pixquill release after any change, so the app and its documents never drift apart.
#   .\Tools\Make-Release.ps1            build, test, refresh docs, handbook PDF and both zips
#   .\Tools\Make-Release.ps1 -Shots     also redraw every guide picture (Manual\shots) first
#   .\Tools\Make-Release.ps1 -NoBuild   docs/PDF/zips only (the exe is already current)
#   .\Tools\Make-Release.ps1 -NoSign    leave the exe unsigned
# Steps:
#  1. Build.ps1 -NoStart, sign the exe (Authenticode, "Pierce Productions" certificate), then
#     selftest + practicetest with nothing on screen, then start the tray app again.
#     The certificate is SELF-SIGNED (made once in Cert:\CurrentUser\My, valid 5 years): fine for
#     beta and for testing this step, but other PCs still see "Unknown publisher". To switch to a
#     real certificate (Azure Trusted Signing etc.), replace Get-SigningCert / the Set-AuthenticodeSignature
#     call with signtool. Signing must happen BEFORE step 3: it changes the exe's hash.
#  2. Reads the version from App.VersionLabel in Pixquill.cs ("0.9 Beta" -> file tag "0.9-Beta")
#     and checks README, CHANGELOG, manual.html, it-fact-sheet.html, handbook-template.html mention it.
#  3. Writes the exe's SHA-256 into Manual\it-fact-sheet.html.
#  4. Manual\Build-Handbook.ps1 -> release\Pixquill-<tag>-Handbook.pdf (cover, contents, brochure,
#     user guide, IT fact sheet, page numbers filled in automatically).
#  5. release\Pixquill-<tag>.zip and Pixquill-<tag>-source.zip; older release files are moved to
#     D:\Apps\Backups\Pixquill\release-old.
param([switch]$Shots, [switch]$NoBuild, [switch]$NoSign)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$man  = Join-Path $root 'Manual'
$rel  = Join-Path $root 'release'
$exe  = Join-Path $root 'Pixquill.exe'
$enc  = New-Object System.Text.UTF8Encoding($false)
$work = Join-Path $env:TEMP ('pq-release-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $work | Out-Null

$signer = 'Pierce Productions'
function Get-SigningCert {
    $c = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
        Where-Object { $_.Subject -eq "CN=$signer" -and $_.NotAfter -gt (Get-Date).AddDays(30) -and $_.HasPrivateKey } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $c) {
        $c = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=$signer" -FriendlyName "$signer code signing (self-signed)" `
            -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(5)
        Write-Host "made self-signed certificate CN=$signer ($($c.Thumbprint)), valid to $($c.NotAfter.ToString('yyyy-MM-dd'))"
    }
    $c
}
function Stop-Pixquill {
    if (Get-Process Pixquill -ErrorAction SilentlyContinue) {
        & $exe quit
        for ($i = 0; $i -lt 30 -and (Get-Process Pixquill -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 200 }
        Get-Process Pixquill -ErrorAction SilentlyContinue | Stop-Process -Force
    }
}
function Start-Pixquill {   # through WMI, like Build.ps1, so it outlives this shell
    $r = Invoke-CimMethod Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$exe`""; CurrentDirectory = $root }
    if ($r.ReturnValue -ne 0) { Start-Process $exe }
}

# 1. build, sign, tests
if (-not $NoBuild) { & (Join-Path $root 'Build.ps1') -NoStart | Out-Host }
if (-not $NoSign) {
    $cert = Get-SigningCert
    $cur = Get-AuthenticodeSignature $exe
    if ($cur.SignerCertificate -and $cur.SignerCertificate.Thumbprint -eq $cert.Thumbprint) {
        "exe already signed by $signer"
    } else {
        $wasRunning = [bool](Get-Process Pixquill -ErrorAction SilentlyContinue)
        Stop-Pixquill   # a running exe is locked and can't be signed
        # the timestamp keeps the signature valid after the certificate expires (needs internet; optional)
        $s = $null
        try { $s = Set-AuthenticodeSignature $exe -Certificate $cert -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com' -ErrorAction Stop } catch { }
        if (-not $s -or -not $s.SignerCertificate) {
            Write-Warning 'timestamp server not reached - signing without a timestamp'
            $s = Set-AuthenticodeSignature $exe -Certificate $cert -HashAlgorithm SHA256
        }
        if (-not $s.SignerCertificate -or $s.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { throw "signing failed: $($s.StatusMessage)" }
        # a self-signed certificate reads 'UnknownError' (root not trusted) - expected
        "signed by CN=$signer ($($s.Status)$(if ($s.TimeStamperCertificate) { ', timestamped' }))"
        if ($wasRunning -and $NoBuild) { Start-Pixquill }
    }
}
if (-not $NoBuild) {
    foreach ($t in 'selftest', 'practicetest') {
        $d = Join-Path $work $t; New-Item -ItemType Directory -Force $d | Out-Null
        $p = Start-Process $exe -ArgumentList "$t `"$d`"" -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw "$t failed (exit $($p.ExitCode)); pictures in $d" }
        "$t ok"
    }
    $pt = Get-Content (Join-Path $work 'practicetest\practicetest.txt') -Raw
    if ($pt -notmatch 'all True') { Write-Warning "practicetest did not tick every step - see $work\practicetest" }
    Start-Pixquill; "tray app started"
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
$src += Get-ChildItem (Join-Path $root 'Art\brand') -File | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Name = "Art\brand\$($_.Name)" } }
$src += Get-ChildItem (Join-Path $man 'shots') -Filter *.png | ForEach-Object { [pscustomobject]@{ Path = $_.FullName; Name = "Manual\shots\$($_.Name)" } }
New-Zip (Join-Path $rel "Pixquill-$tag-source.zip") "Pixquill-$tag-source" $src
Get-ChildItem $rel | ForEach-Object { "{0,-40} {1,8:N0} KB" -f $_.Name, ($_.Length / 1KB) }
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
