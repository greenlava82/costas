# Fetches jt9 (WSJT-X) and rigctld (Hamlib) for Windows into third_party/. Two Hamlib releases: the main one in
# third_party/hamlib for every radio, and a newer one in third_party/hamlib47 used only for the radios that need it
# (HamlibModels.NeedsNewerHamlib: the Yaesu FTX-1, first in Hamlib 4.7). 4.7.1 and later slow the FT-710 down (every
# mode read takes 2.5 s when its filter width is at Default), so the main one stays at 4.6.5.
# Requires 7-Zip (7z.exe) on PATH to unpack the WSJT-X NSIS installer.
#
# Every download is checked against a pinned SHA-256 before it is unpacked, because what it fetches ships inside the
# signed installer. A version with no pinned hash, or a file that does not match, stops the script. To move to a new
# version, download it, check it against what upstream publishes, and add its hash to $PinnedSha256 below (or pass
# -WsjtxSha256 / -HamlibSha256 / -HamlibNewerSha256 to try one out).
param(
    # 3.0.1 is the newest Windows build on SourceForge (no 3.0.2 build is published there, checked 2026-10-04).
    [string]$WsjtxVersion = '3.0.1',
    [string]$HamlibVersion = '4.6.5',
    [string]$HamlibNewerVersion = '4.7.2',
    [string]$WsjtxSha256 = '',
    [string]$HamlibSha256 = '',
    [string]$HamlibNewerSha256 = ''
)
$ErrorActionPreference = 'Stop'

# File name -> SHA-256 (lower-case hex). How each was obtained:
#   wsjtx-3.0.1-win64.exe   computed from a download of the SourceForge URL below on 2026-11-18 (52,994,240 bytes);
#                           its MD5 (ee8f9ae3393226861779df37eaaa2126) matches the one SourceForge publishes for the file.
#   hamlib-w64-4.6.5.zip    computed from a download of the GitHub release asset below on 2026-11-18 (3,146,339 bytes).
#   hamlib-w64-4.7.2.zip    computed from a download of the GitHub release asset below on 2026-12-07 (3,228,937 bytes);
#                           its SHA-1 (97e101d8bb0174021d1dab8629c3a0b9c274f9ee) and MD5 (6cff1f53d9cfc8b33ef24689af69bc8f)
#                           match the ones SourceForge publishes for the same file.
$PinnedSha256 = @{
    'wsjtx-3.0.1-win64.exe' = '4e3c5006bf919553f79784c7a512c0a9706e78937f0b9ab037078d73d951dc0b'
    'hamlib-w64-4.6.5.zip'  = '2a7bfae280ec8aef1d42558b73eaef7f5f0d1dfa9fd8463c15adde5fdec63851'
    'hamlib-w64-4.7.2.zip'  = '8553bc6c5c6032e8debf99c017e98f58fed7e07e7c25d04815dc3e8bbe3304c7'
}

# The hash $Name must have: $Override if given, else the pinned one. Called before downloading, so a version with no
# pinned hash fails straight away.
function Get-ExpectedSha256([string]$Name, [string]$Override) {
    $expected = if ($Override) { $Override } else { $PinnedSha256[$Name] }
    if ($expected -notmatch '^[0-9a-fA-F]{64}$') {
        throw "SHA-256 for $Name is not pinned in third_party/fetch.ps1. Download it, check it against what upstream publishes, and add it to `$PinnedSha256."
    }
    $expected
}

# Checks $Path against $Expected. A mismatch deletes the file, so the next run downloads it again instead of reusing a
# bad copy from the cache.
function Assert-Sha256([string]$Path, [string]$Expected) {
    $name = Split-Path $Path -Leaf
    $actual = (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant()
    if ($actual -ne $Expected.ToLowerInvariant()) {
        Remove-Item $Path -Force
        throw "SHA-256 mismatch for $name`: expected $Expected, got $actual. The file was deleted; do not ship it."
    }
    Write-Host "SHA-256 OK: $name"
}

$root = $PSScriptRoot
$tmp = Join-Path $root '.download'
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

$wsjtxExe = Join-Path $tmp "wsjtx-$WsjtxVersion-win64.exe"
$wsjtxSha = Get-ExpectedSha256 (Split-Path $wsjtxExe -Leaf) $WsjtxSha256
if (-not (Test-Path $wsjtxExe)) {
    $url = "https://sourceforge.net/projects/wsjt/files/wsjtx-$WsjtxVersion/wsjtx-$WsjtxVersion-win64.exe/download"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $wsjtxExe -UserAgent 'Wget'
}
# Checked every run, including a copy restored from the CI cache.
Assert-Sha256 $wsjtxExe $wsjtxSha
$wsjtxDir = Join-Path $root 'wsjtx'
Remove-Item -Recurse -Force $wsjtxDir -ErrorAction SilentlyContinue
& 7z x $wsjtxExe "-o$wsjtxDir" -y | Out-Null
if ($LASTEXITCODE -ne 0) { throw '7z failed to unpack the WSJT-X installer' }
if (-not (Test-Path (Join-Path $wsjtxDir 'bin/jt9.exe'))) { throw 'jt9.exe not found after unpacking' }

# Downloads, checks and unpacks one Hamlib release into third_party/<Folder>.
function Get-Hamlib([string]$Version, [string]$Override, [string]$Folder) {
    $zip = Join-Path $tmp "hamlib-w64-$Version.zip"
    $sha = Get-ExpectedSha256 (Split-Path $zip -Leaf) $Override
    if (-not (Test-Path $zip)) {
        $url = "https://github.com/Hamlib/Hamlib/releases/download/$Version/hamlib-w64-$Version.zip"
        Write-Host "Downloading $url"
        Invoke-WebRequest -Uri $url -OutFile $zip
    }
    Assert-Sha256 $zip $sha
    $dir = Join-Path $root $Folder
    Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
    $unpacked = Join-Path $tmp "hamlib-w64-$Version"
    Remove-Item -Recurse -Force $unpacked -ErrorAction SilentlyContinue
    Expand-Archive -Path $zip -DestinationPath $tmp -Force
    Move-Item $unpacked $dir
    if (-not (Test-Path (Join-Path $dir 'bin/rigctld.exe'))) { throw "rigctld.exe not found after unpacking Hamlib $Version" }
    $dir
}
$hamDir = Get-Hamlib $HamlibVersion $HamlibSha256 'hamlib'
$hamNewerDir = Get-Hamlib $HamlibNewerVersion $HamlibNewerSha256 'hamlib47'

# cty.dat changes every few weeks, so it cannot be pinned. It is not shipped from here either: the app embeds the copy
# committed in src/Ft8Client.Data/Resources (and checks any newer download with CountryFile.Parse). This copy is only
# checked for being a country file rather than an error page.
# The site sometimes answers a CI runner with something else (CI on PR #188 got a page with no entities), so it is tried
# three times and a bad answer only warns, as fetch.sh does: nothing in the build uses this copy.
$cty = Join-Path $tmp 'cty.dat'
$entities = 0
foreach ($try in 1..3) {
    try {
        Invoke-WebRequest -Uri 'https://www.country-files.com/cty/cty.dat' -OutFile $cty
        $ctyText = Get-Content -Raw $cty
        $entities = ([regex]::Matches($ctyText, '(?m)^[^\s:][^:]*:\s*\d+:\s*\d+:\s*[A-Z]{2}:')).Count
        if ((Get-Item $cty).Length -ge 20KB -and (Get-Item $cty).Length -le 5MB -and $ctyText -notmatch '<' -and $entities -ge 300) {
            Move-Item $cty (Join-Path $root 'cty.dat') -Force
            break
        }
    }
    catch {
        Write-Host "cty.dat download failed: $($_.Exception.Message)"
    }
    Remove-Item $cty -ErrorAction SilentlyContinue
    if ($try -lt 3) { Start-Sleep -Seconds (5 * $try) }
    else { Write-Warning "cty.dat download is not a country file ($entities entities); kept the old one. The app uses its embedded copy." }
}
Write-Host "Done. jt9: $wsjtxDir\bin\jt9.exe  rigctld: $hamDir\bin\rigctld.exe and $hamNewerDir\bin\rigctld.exe"
