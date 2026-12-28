#requires -Version 5.1
<#
  Builds dist\DEX-Terminal.exe: one console exe (C# 5, .NET Framework 4.x) that embeds
  payload.zip (install.ps1, verify.ps1, uninstall.ps1, files\**) as a managed resource.
  Needs only Windows built-in csc.exe + PowerShell 5.1. Source: DEX-UI.cs, DEX-Core.cs,
  DEX-Pipeline.cs, DEX-Main.cs. ASCII-only file (PS 5.1).
#>
[CmdletBinding()]
param(
  [string]$OutDir = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
if (-not $root) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $OutDir) { $OutDir = Join-Path $root 'dist' }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $csc)) { throw 'csc.exe not found (.NET Framework 4.x is required)' }

$srcNames = @('DEX-UI.cs', 'DEX-Core.cs', 'DEX-Pipeline.cs', 'DEX-Main.cs')
$sources = @()
foreach ($n in $srcNames) {
  $p = Join-Path $root $n
  if (-not (Test-Path -LiteralPath $p)) { throw "missing source: $p" }
  $sources += $p
}

$payloadItems = @('install.ps1', 'verify.ps1', 'uninstall.ps1')
$filesDir = Join-Path $root 'files'
if (-not (Test-Path -LiteralPath $filesDir)) { throw "files folder missing: $filesDir" }

$work = Join-Path $env:TEMP ('dex-build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$zipPath = Join-Path $work 'payload.zip'

try {
  Add-Type -AssemblyName System.IO.Compression
  Add-Type -AssemblyName System.IO.Compression.FileSystem

  $entryCount = 0
  $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
  try {
    foreach ($it in $payloadItems) {
      $src = Join-Path $root $it
      if (-not (Test-Path -LiteralPath $src)) { throw "missing payload file: $src" }
      [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $src, $it, [IO.Compression.CompressionLevel]::Optimal)
      $entryCount++
    }
    $prefixLen = $root.TrimEnd('\').Length + 1
    foreach ($f in @(Get-ChildItem -LiteralPath $filesDir -Recurse -File -Force)) {
      $rel = $f.FullName.Substring($prefixLen).Replace('\', '/')
      [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $rel, [IO.Compression.CompressionLevel]::Optimal)
      $entryCount++
    }
  } finally {
    $zip.Dispose()
  }

  New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
  $outExe = Join-Path $OutDir 'DEX-Terminal.exe'
  if (Test-Path -LiteralPath $outExe) { Remove-Item -LiteralPath $outExe -Force }

  $cscArgs = @(
    '/nologo', '/target:exe', '/optimize+', '/codepage:65001',
    ('/out:' + $outExe),
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Management.dll', '/r:System.IO.Compression.dll',
    ('/resource:' + $zipPath + ',payload.zip')
  ) + $sources

  & $csc @cscArgs
  if ($LASTEXITCODE -ne 0) { throw ("csc failed with exit code " + $LASTEXITCODE) }

  $item = Get-Item -LiteralPath $outExe
  $sha = (Get-FileHash -LiteralPath $outExe -Algorithm SHA256).Hash
  Write-Host ("Built {0} ({1:N0} bytes)" -f $item.FullName, $item.Length) -ForegroundColor Green
  Write-Host ("SHA-256 {0}" -f $sha)
  Write-Host ("payload.zip {0:N0} bytes, {1} entries" -f (Get-Item -LiteralPath $zipPath).Length, $entryCount)
} finally {
  Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
