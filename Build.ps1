# Builds Pixquill.exe from Pixquill.cs with the .NET Framework compiler that ships with Windows.
# Closes a running copy first (Pixquill.exe quit) so the exe can be replaced, then starts the new one.
param([switch]$NoStart)
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe = Join-Path $dir 'Pixquill.exe'

if (Get-Process Pixquill -ErrorAction SilentlyContinue) {
    & $exe quit
    for ($i = 0; $i -lt 30 -and (Get-Process Pixquill -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 200 }
    Get-Process Pixquill -ErrorAction SilentlyContinue | Stop-Process -Force
}

$icon = Join-Path $dir 'Pixquill.ico'
$iconArg = if (Test-Path $icon) { "/win32icon:$icon" } else { $null }
$fw = Split-Path $csc
$wm = Join-Path $env:WINDIR 'System32\WinMetadata'
# WinRT pieces for Windows' built-in text recognition (OCR)
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll', 'Microsoft.VisualBasic.dll', 'System.Web.Extensions.dll',
    "$fw\System.Runtime.dll", "$fw\System.Threading.Tasks.dll", "$fw\System.Runtime.WindowsRuntime.dll", "$fw\System.Runtime.InteropServices.WindowsRuntime.dll",
    "$wm\Windows.Foundation.winmd", "$wm\Windows.Media.winmd", "$wm\Windows.Graphics.winmd", "$wm\Windows.Storage.winmd", "$wm\Windows.Globalization.winmd"
$cscArgs = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', "/out:$exe") + ($refs | ForEach-Object { "/r:$_" })
if ($iconArg) { $cscArgs += $iconArg; $cscArgs += "/resource:$icon,Pixquill.ico" }
# pictures cut from the Gemini art by Tools\Cut-Art.ps1; the app draws its own if they're missing
Get-ChildItem (Join-Path $dir 'Art\app') -Filter *.png -ErrorAction SilentlyContinue | ForEach-Object { $cscArgs += "/resource:$($_.FullName),Pixquill.art.$($_.Name)" }
$cscArgs += (Join-Path $dir 'Pixquill.cs')
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "compile failed" }

if (-not (Test-Path $icon)) {
    & $exe makeicon $dir | Out-Null
    Start-Sleep -Milliseconds 500
    & $csc @($cscArgs[0..($cscArgs.Count - 2)] + "/win32icon:$icon" + $cscArgs[-1])
    if ($LASTEXITCODE -ne 0) { throw "compile with icon failed" }
}
"built $exe"
# Start it through WMI so it isn't a child of this shell: a copy started straight from a Claude
# session's PowerShell was closed when that shell ended, and the hotkey went with it (2026-12-06).
if (-not $NoStart) {
    $r = Invoke-CimMethod Win32_Process -MethodName Create -Arguments @{ CommandLine = "`"$exe`""; CurrentDirectory = $dir }
    if ($r.ReturnValue -ne 0) { Start-Process $exe }
    "started"
}
