#requires -Version 5.1
<#
  oa-bridge one-line bootstrap (Windows 10/11, PowerShell 5.1+).
  Downloads the public repo zip from GitHub, then runs install.ps1 from it. install.ps1
  auto-installs the missing prerequisites first (Node.js 24, Google Antigravity,
  OpenCode Desktop 2.2.7 with its updater frozen) and then sets the stack up.

  One-liner (PowerShell window on the target machine):
    irm https://raw.githubusercontent.com/NamhoangAz/oa-bridge/main/bootstrap.ps1 | iex

  Options when piped to iex (parameters cannot be passed through irm):
    $env:OA_BOOTSTRAP_ARGS = '-NoAutoInstall'; irm https://raw.githubusercontent.com/NamhoangAz/oa-bridge/main/bootstrap.ps1 | iex

  Or run the file directly with normal parameters:
    powershell -NoProfile -ExecutionPolicy Bypass -File .\bootstrap.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File .\bootstrap.ps1 -InstallDir D:\tools\oa-bridge -Force
#>
[CmdletBinding()]
param(
  [string]$RepoZipUrl = 'https://github.com/NamhoangAz/oa-bridge/archive/refs/heads/main.zip',
  [string]$InstallDir = '',
  [string]$SkillReadPath = '',
  [string]$OpenCodeVersion = '',
  [switch]$SkipAgyByom,
  [switch]$SkipShortcuts,
  [switch]$SkipAppCheck,
  [switch]$SkipUserEnv,
  [switch]$NoAutoInstall,
  [switch]$Force
)

$ErrorActionPreference = 'Stop'
$calledFromFile = [bool]$MyInvocation.MyCommand.Path

function Say([string]$m) { Write-Host "[bootstrap] $m" -ForegroundColor Cyan }

$argList = New-Object System.Collections.ArrayList
if ($InstallDir) { [void]$argList.Add('-InstallDir'); [void]$argList.Add($InstallDir) }
if ($SkillReadPath) { [void]$argList.Add('-SkillReadPath'); [void]$argList.Add($SkillReadPath) }
if ($OpenCodeVersion) { [void]$argList.Add('-OpenCodeVersion'); [void]$argList.Add($OpenCodeVersion) }
if ($SkipAgyByom) { [void]$argList.Add('-SkipAgyByom') }
if ($SkipShortcuts) { [void]$argList.Add('-SkipShortcuts') }
if ($SkipAppCheck) { [void]$argList.Add('-SkipAppCheck') }
if ($SkipUserEnv) { [void]$argList.Add('-SkipUserEnv') }
if ($NoAutoInstall) { [void]$argList.Add('-NoAutoInstall') }
if ($Force) { [void]$argList.Add('-Force') }

$tmp = ''
$kitDir = $null
$here = ''
if ($calledFromFile) { $here = Split-Path -Parent $MyInvocation.MyCommand.Path }
if ($here -and (Test-Path -LiteralPath (Join-Path $here 'install.ps1')) -and (Test-Path -LiteralPath (Join-Path $here 'files\bridge.mjs'))) {
  $kitDir = $here
  Say "using local kit: $kitDir"
} else {
  [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
  $tmp = Join-Path $env:TEMP ('oa-bridge-bootstrap-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
  New-Item -ItemType Directory -Force -Path $tmp | Out-Null
  $zip = Join-Path $tmp 'repo.zip'
  Say "downloading $RepoZipUrl"
  $old = $ProgressPreference
  $ProgressPreference = 'SilentlyContinue'
  try {
    Invoke-WebRequest -Uri $RepoZipUrl -OutFile $zip -UseBasicParsing -TimeoutSec 600 -Headers @{ 'User-Agent' = 'oa-bridge-bootstrap' }
  } finally {
    $ProgressPreference = $old
  }
  Expand-Archive -LiteralPath $zip -DestinationPath $tmp -Force
  $hit = @(Get-ChildItem -LiteralPath $tmp -Recurse -Filter 'install.ps1' -File -ErrorAction SilentlyContinue |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.DirectoryName 'files\bridge.mjs') }) | Select-Object -First 1
  if (-not $hit) { throw 'repo zip did not contain install.ps1 next to files\bridge.mjs' }
  $kitDir = $hit.DirectoryName
  Say "kit extracted: $kitDir"
}

try {
  $installScript = Join-Path $kitDir 'install.ps1'
  if (-not $calledFromFile -and $env:OA_BOOTSTRAP_ARGS) {
    foreach ($tok in ($env:OA_BOOTSTRAP_ARGS -split '\s+' | Where-Object { $_ })) { [void]$argList.Add($tok) }
  }
  $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
  $allArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $installScript) + @($argList)
  Say ("running: install.ps1 " + ($argList -join ' '))
  & $psExe @allArgs
  $code = $LASTEXITCODE
  Say "install.ps1 exit=$code"
} finally {
  if ($tmp -and (Test-Path -LiteralPath $tmp)) { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
}

if ($calledFromFile) { exit $code } else { $global:LASTEXITCODE = $code }
