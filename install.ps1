#requires -Version 5.1
<#
  oa-bridge portable installer (Windows 10/11, PowerShell 5.1+).
  Installs the Antigravity -> agy-byom (24180) -> oa-bridge (24210) -> OpenCode service
  -> UnlimitedCode IP rotator (42987/42988) stack on a fresh machine, plus the oa-session.exe
  lifecycle host (stack ON while Antigravity or OpenCode is open; stays up while EITHER app is
  open, tears down when BOTH are closed) and the hidden watcher OaSessionWatch (HKCU Run ->
  oa-session.exe watch) that brings the stack up however the app was launched.

  Auto-installs the missing prerequisites first (skip with -NoAutoInstall):
    Node.js 24 LTS        nodejs.org zip -> %LOCALAPPDATA%\Programs\nodejs\<ver> + user PATH
    Google Antigravity    pinned installer (winget metadata when available) -> /S
    OpenCode Desktop      pinned 2.2.7 -> %LOCALAPPDATA%\Programs\ai.opencode.desktop, updater frozen

  Does NOT require admin. Everything lands under the current user profile:
    %USERPROFILE%\oa-bridge                              runtime + config.json + session.log
    %USERPROFILE%\.config\opencode\agents\llm-bridge.md  bridge agent (partial tool deny)
    %USERPROFILE%\.config\opencode\plugins\unlimitedcode IP rotator OpenCode plugin
    %LOCALAPPDATA%\UnlimitedCode\unlimitedcode.exe       IP rotator daemon binary (v0.3.6)
    %LOCALAPPDATA%\agy-byom\bin\agy-byom.exe             gateway (installed via npx agy-byom)
    %APPDATA%\agy-byom\config.json                       provider ocfree -> 127.0.0.1:24210/v1
    Desktop + Start Menu shortcuts -> oa-session.exe (ReadOnly)
    HKCU Run OaSessionWatch -> "<InstallDir>\oa-session.exe" watch (hidden, single instance)

  Usage:
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -SkillReadPath C:\path\SKILL.md
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -InstallDir D:\tools\oa-bridge -Force
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -NoAutoInstall
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -OpenCodeVersion 2.2.7
    powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -StopRunningApps
      (stops Antigravity/OpenCode/oa-session/gateway/bridge/rotator/magpie first instead of failing)
#>
[CmdletBinding()]
param(
  [string]$InstallDir = (Join-Path $env:USERPROFILE 'oa-bridge'),
  [string]$SkillReadPath = '',
  [switch]$SkipAgyByom,
  [switch]$SkipShortcuts,
  [switch]$SkipAppCheck,
  [switch]$SkipUserEnv,
  [switch]$NoAutoInstall,
  [switch]$StopRunningApps,
  [string]$OpenCodeVersion = '2.2.7',
  [switch]$Force
)

$ErrorActionPreference = 'Stop'
$KitDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcFiles = Join-Path $KitDir 'files'
$script:BackupDir = ''
$script:Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# ---------------------------------------------------------------- console helpers

function Write-Step([string]$msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
function Write-Ok([string]$msg) { Write-Host "    [ok] $msg" -ForegroundColor Green }
function Write-Info([string]$msg) { Write-Host "    $msg" }
function Write-Warn2([string]$msg) { Write-Host "    [warn] $msg" -ForegroundColor Yellow }

# ---------------------------------------------------------------- low-level helpers

function Test-Port([int]$Port) {
  try {
    $c = New-Object System.Net.Sockets.TcpClient
    $ar = $c.BeginConnect('127.0.0.1', $Port, $null, $null)
    $ok = $ar.AsyncWaitHandle.WaitOne(400, $false)
    if ($ok) { $c.EndConnect($ar) } else { $ok = $false }
    $c.Close()
    return [bool]$ok
  } catch { return $false }
}

function Wait-Port([int]$Port, [int]$TimeoutSec) {
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  while ((Get-Date) -lt $deadline) {
    if (Test-Port $Port) { return $true }
    Start-Sleep -Milliseconds 300
  }
  return $false
}

function Get-Sha256([string]$p) {
  try { return (Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash } catch { return '' }
}

function FirstExisting([string[]]$Candidates) {
  foreach ($c in $Candidates) { if (Test-Path -LiteralPath $c) { return $c } }
  return $null
}

function Get-AgyExe {
  return FirstExisting @(
    (Join-Path $env:LOCALAPPDATA 'Programs\antigravity\Antigravity.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity\Antigravity.exe'),
    (Join-Path $env:LOCALAPPDATA 'Antigravity\Antigravity.exe'),
    (Join-Path $env:ProgramFiles 'Antigravity\Antigravity.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity IDE\Antigravity IDE.exe'),
    (Join-Path $env:ProgramFiles 'Antigravity IDE\Antigravity IDE.exe')
  )
}

function Get-OcExe {
  return FirstExisting @(
    (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\opencode-desktop.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\OpenCode.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\opencode-desktop.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\OpenCode.exe'),
    (Join-Path $env:LOCALAPPDATA 'OpenCode\opencode-desktop.exe'),
    (Join-Path $env:LOCALAPPDATA 'OpenCode\OpenCode.exe'),
    (Join-Path $env:ProgramFiles 'OpenCode\opencode-desktop.exe'),
    (Join-Path $env:ProgramFiles 'OpenCode\OpenCode.exe')
  )
}

function Get-OpencodeCli {
  foreach ($cand in @(
    (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\opencode-cli.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\resources\opencode-cli.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\opencode-cli.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\resources\opencode-cli.exe'),
    (Join-Path $env:LOCALAPPDATA 'OpenCode\opencode-cli.exe'),
    (Join-Path $env:ProgramFiles 'OpenCode\opencode-cli.exe')
  )) {
    if (Test-Path -LiteralPath $cand) { return $cand }
  }
  # Fallback: CLI downloaded by OpenCode Desktop into %APPDATA% (may lag the app version).
  $cliBase = Join-Path $env:APPDATA 'ai.opencode.desktop\cli'
  if (Test-Path -LiteralPath $cliBase) {
    $hit = Get-ChildItem -LiteralPath $cliBase -Recurse -Filter 'opencode-cli.exe' -ErrorAction SilentlyContinue |
      Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($hit) { return $hit.FullName }
  }
  return $null
}

function Backup-Item([string]$path, [string]$label) {
  if (-not (Test-Path -LiteralPath $path)) { return }
  $dstDir = Join-Path $script:BackupDir $label
  if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Force -Path $dstDir | Out-Null }
  $dst = Join-Path $dstDir (Split-Path -Leaf $path)
  if (Test-Path -LiteralPath $path -PathType Container) {
    Copy-Item -LiteralPath $path -Destination $dst -Recurse -Force
  } else {
    Copy-Item -LiteralPath $path -Destination $dst -Force
  }
}

function Install-File([string]$src, [string]$dst, [string]$label) {
  if (-not (Test-Path -LiteralPath $src)) { throw "Kit file missing: $src" }
  $parent = Split-Path -Parent $dst
  if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
  if (Test-Path -LiteralPath $dst) {
    if ((Get-Sha256 $dst) -eq (Get-Sha256 $src)) {
      Write-Ok "unchanged: $dst"
      return
    }
    Backup-Item $dst $label
  }
  Copy-Item -LiteralPath $src -Destination $dst -Force
  Write-Ok "installed: $dst"
}

function Write-JsonFile([string]$path, $obj) {
  $json = $obj | ConvertTo-Json -Depth 30
  [IO.File]::WriteAllText($path, $json + "`r`n", $script:Utf8NoBom)
}

# ---------------------------------------------------------------- agy-byom config merge

function Merge-AgyConfig([string]$cfgPath, [string]$samplePath) {
  $sample = Get-Content -LiteralPath $samplePath -Raw -Encoding UTF8 | ConvertFrom-Json
  $ocfree = $sample.providers | Where-Object { $_.id -eq 'ocfree' } | Select-Object -First 1
  if ($null -eq $ocfree) { throw "Sample config has no ocfree provider: $samplePath" }

  if (-not (Test-Path -LiteralPath $cfgPath)) {
    $dir = Split-Path -Parent $cfgPath
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    [IO.File]::WriteAllText($cfgPath, (Get-Content -LiteralPath $samplePath -Raw -Encoding UTF8), $script:Utf8NoBom)
    return 'created'
  }

  $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
  $changed = $false

  # Local bridge handles IP rotation itself; a stale server.proxyUrl pointing at the
  # UnlimitedCode proxy would force the gateway -> 127.0.0.1:24210 hop through it.
  if (($cfg.PSObject.Properties.Name -contains 'server') -and $null -ne $cfg.server) {
    if (($cfg.server.PSObject.Properties.Name -contains 'proxyUrl') -and [string]$cfg.server.proxyUrl -ne '') {
      $cfg.server.PSObject.Properties.Remove('proxyUrl')
      $changed = $true
    }
  }

  $ocAliases = @($ocfree.models | ForEach-Object { [string]$_.alias })
  $ocAlias = [string]$ocfree.models[0].alias
  $primaryModel = "ocfree/$ocAlias"

  $existing = @()
  if (($cfg.PSObject.Properties.Name -contains 'providers') -and $null -ne $cfg.providers) {
    $existing = @($cfg.providers)
  }
  $list = New-Object System.Collections.ArrayList
  $replaced = $false
  foreach ($p in $existing) {
    if ($p.id -eq 'ocfree') {
      if (-not $replaced) { [void]$list.Add($ocfree); $replaced = $true }
      continue
    }
    # agy-byom rejects duplicate model aliases across providers (even if disabled), so
    # drop any conflicting model from other providers; a provider left with no models is
    # dropped entirely so its alias cannot shadow ocfree.
    $keepModels = @()
    $removed = $false
    foreach ($m in @($p.models)) {
      $al = [string]$m.alias
      if ($al -ne '' -and ($ocAliases -contains $al)) { $removed = $true } else { $keepModels += $m }
    }
    if ($removed) {
      if ($keepModels.Count -gt 0) {
        $p | Add-Member -NotePropertyName models -NotePropertyValue @($keepModels) -Force
        [void]$list.Add($p)
      }
    } else {
      [void]$list.Add($p)
    }
  }
  if (-not $replaced) { [void]$list.Add($ocfree) }
  $newProviders = @($list.ToArray())
  $oldProvJson = ($existing | ConvertTo-Json -Depth 20 -Compress)
  $newProvJson = ($newProviders | ConvertTo-Json -Depth 20 -Compress)
  if ($oldProvJson -ne $newProvJson) {
    $cfg | Add-Member -NotePropertyName providers -NotePropertyValue $newProviders -Force
    $changed = $true
  }

  if (-not ($cfg.PSObject.Properties.Name -contains 'routing') -or $null -eq $cfg.routing) {
    $cfg | Add-Member -NotePropertyName routing -NotePropertyValue $sample.routing -Force
    $changed = $true
  }
  $rt = $cfg.routing
  if (-not ($rt.PSObject.Properties.Name -contains 'fallbackEnabled') -or $rt.fallbackEnabled -ne $false) {
    $rt | Add-Member -NotePropertyName fallbackEnabled -NotePropertyValue $false -Force
    $changed = $true
  }
  $foCount = 0
  if (($rt.PSObject.Properties.Name -contains 'fallbackOrder') -and $null -ne $rt.fallbackOrder) {
    $foCount = @($rt.fallbackOrder).Count
  }
  if ($foCount -gt 0 -or -not ($rt.PSObject.Properties.Name -contains 'fallbackOrder')) {
    $rt | Add-Member -NotePropertyName fallbackOrder -NotePropertyValue @() -Force
    $changed = $true
  }
  foreach ($prop in @('defaultModel', 'backgroundModel', 'multimodalModel')) {
    $cur = ''
    if ($rt.PSObject.Properties.Name -contains $prop) { $cur = [string]$rt.$prop }
    if ($cur -ne $primaryModel) {
      $rt | Add-Member -NotePropertyName $prop -NotePropertyValue $primaryModel -Force
      $changed = $true
    }
  }
  $tierKeys = @('flash', 'flash_lite', 'pro')
  if (-not ($rt.PSObject.Properties.Name -contains 'tierMap') -or $null -eq $rt.tierMap) {
    $tm = [ordered]@{}
    foreach ($k in $tierKeys) { $tm[$k] = $primaryModel }
    $rt | Add-Member -NotePropertyName tierMap -NotePropertyValue ([pscustomobject]$tm) -Force
    $changed = $true
  } else {
    foreach ($k in @($rt.tierMap.PSObject.Properties.Name)) {
      if ([string]$rt.tierMap.$k -ne $primaryModel) {
        $rt.tierMap | Add-Member -NotePropertyName $k -NotePropertyValue $primaryModel -Force
        $changed = $true
      }
    }
    foreach ($k in $tierKeys) {
      if (-not ($rt.tierMap.PSObject.Properties.Name -contains $k)) {
        $rt.tierMap | Add-Member -NotePropertyName $k -NotePropertyValue $primaryModel -Force
        $changed = $true
      }
    }
  }

  if ($changed) {
    $cfg | Add-Member -NotePropertyName updatedAt -NotePropertyValue ((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')) -Force
    Write-JsonFile $cfgPath $cfg
    return 'updated'
  }
  return 'unchanged'
}

# ---------------------------------------------------------------- gateway process helpers

function Stop-AgyGateway {
  $procs = @(Get-CimInstance Win32_Process -Filter "Name='agy-byom.exe'" -ErrorAction SilentlyContinue)
  $killed = 0
  foreach ($p in $procs) {
    if ($p.CommandLine -match '\sserve(\s|$)') {
      try { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue; $killed++ } catch { }
    }
  }
  if ($killed -gt 0) { Start-Sleep -Milliseconds 800 }
  return $killed
}

function Start-AgyGateway([string]$agyBin, [string]$workDir, [int]$TimeoutSec) {
  if (Test-Port 24180) { return $true }
  Start-Process -FilePath $agyBin -ArgumentList 'serve' -WorkingDirectory $workDir -WindowStyle Hidden
  return (Wait-Port 24180 $TimeoutSec)
}

function Ensure-CaBundle([int]$WaitSec) {
  # agy-byom writes %APPDATA%\agy-byom\certs\ca-bundle.pem (Windows ROOT store PEM + its
  # local CA PEM) on serve. When it did not (older build, early exit) the installer used to
  # warn "CA bundle not created yet" and skip the cert env; instead wait briefly, then build
  # the same bundle here so SSL_CERT_FILE/AGY_CA_CERT point at a real file. oa-session.exe
  # repeats the same fallback on every Antigravity start.
  $certDir = Join-Path $env:APPDATA 'agy-byom\certs'
  $bundle = Join-Path $certDir 'ca-bundle.pem'
  $localCrt = Join-Path $certDir 'ca.crt'
  $hasBundle = { (Test-Path -LiteralPath $bundle) -and ((Get-Item -LiteralPath $bundle).Length -gt 0) }
  if (& $hasBundle) { return $bundle }
  $deadline = (Get-Date).AddSeconds($WaitSec)
  while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 400
    if (& $hasBundle) { return $bundle }
  }
  $sb = New-Object System.Text.StringBuilder
  $seen = @{}
  $locs = @([System.Security.Cryptography.X509Certificates.StoreLocation]::CurrentUser, [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
  foreach ($loc in $locs) {
    try {
      $st = New-Object System.Security.Cryptography.X509Certificates.X509Store([System.Security.Cryptography.X509Certificates.StoreName]::Root, $loc)
      $st.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadOnly)
      foreach ($c in $st.Certificates) {
        try {
          if ($c.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) { continue }
          if ($seen.ContainsKey($c.Thumbprint)) { continue }
          $seen[$c.Thumbprint] = $true
          $b64 = [Convert]::ToBase64String($c.RawData)
          [void]$sb.Append("-----BEGIN CERTIFICATE-----`n")
          for ($i = 0; $i -lt $b64.Length; $i += 64) {
            [void]$sb.Append($b64.Substring($i, [Math]::Min(64, $b64.Length - $i))).Append("`n")
          }
          [void]$sb.Append("-----END CERTIFICATE-----`n")
        } catch { }
      }
      $st.Close()
    } catch { }
  }
  if (Test-Path -LiteralPath $localCrt) {
    $localTxt = ([IO.File]::ReadAllText($localCrt)).Trim()
    if ($localTxt) { [void]$sb.Append($localTxt).Append("`n") }
  }
  if ($sb.Length -eq 0) { return '' }
  if (-not (Test-Path -LiteralPath $certDir)) { New-Item -ItemType Directory -Force -Path $certDir | Out-Null }
  $tmp = $bundle + '.tmp'
  [IO.File]::WriteAllText($tmp, $sb.ToString(), $script:Utf8NoBom)
  if (Test-Path -LiteralPath $bundle) { Remove-Item -LiteralPath $bundle -Force -ErrorAction SilentlyContinue }
  Move-Item -LiteralPath $tmp -Destination $bundle -Force
  return $bundle
}

# ---------------------------------------------------------------- auto-install prerequisites

$script:TempRoot = ''

function Get-TempRoot {
  if (-not $script:TempRoot -or -not (Test-Path -LiteralPath $script:TempRoot)) {
    $script:TempRoot = Join-Path $env:TEMP ('oa-bridge-install-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force -Path $script:TempRoot | Out-Null
  }
  return $script:TempRoot
}

function Enable-Tls12 {
  [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
}

function Invoke-Download([string]$Url, [string]$Dest, [string]$What) {
  Enable-Tls12
  if (Test-Path -LiteralPath $Dest) { Remove-Item -LiteralPath $Dest -Force -ErrorAction SilentlyContinue }
  Write-Info "downloading $What"
  Write-Info "  $Url"
  $old = $ProgressPreference
  $ProgressPreference = 'SilentlyContinue'
  try {
    Invoke-WebRequest -Uri $Url -OutFile $Dest -UseBasicParsing -TimeoutSec 2400 -Headers @{ 'User-Agent' = 'oa-bridge-setup' }
  } finally {
    $ProgressPreference = $old
  }
  if (-not (Test-Path -LiteralPath $Dest)) { throw "download failed ($What): $Url" }
}

function Invoke-CheckedDownload([string]$Url, [string]$Dest, [string]$What, [string]$ExpectedSha256) {
  Invoke-Download $Url $Dest $What
  if ($ExpectedSha256) {
    $got = Get-Sha256 $Dest
    if ($got -ne $ExpectedSha256.ToUpperInvariant()) {
      Remove-Item -LiteralPath $Dest -Force -ErrorAction SilentlyContinue
      throw "SHA-256 mismatch for $What : got $got expected $ExpectedSha256"
    }
    Write-Ok "$What SHA-256 verified"
  } else {
    Write-Warn2 "no pinned SHA-256 for $What (hash not verified)"
  }
}

function Add-UserPath([string]$Dir) {
  $cur = [Environment]::GetEnvironmentVariable('Path', 'User')
  if (-not $cur) { $cur = '' }
  $exists = $false
  foreach ($p in ($cur -split ';')) {
    if ($p -and ($p.Trim().TrimEnd('\') -ieq $Dir.TrimEnd('\'))) { $exists = $true; break }
  }
  if (-not $exists) {
    $new = if ($cur.Trim()) { $Dir + ';' + $cur } else { $Dir }
    [Environment]::SetEnvironmentVariable('Path', $new, 'User')
    Write-Ok "added to user PATH: $Dir"
  }
  # Make it visible to the rest of this installer run (npx/agy-byom install happens here).
  $inProc = $false
  foreach ($p in ($env:PATH -split ';')) {
    if ($p -and ($p.Trim().TrimEnd('\') -ieq $Dir.TrimEnd('\'))) { $inProc = $true; break }
  }
  if (-not $inProc) { $env:PATH = $Dir + ';' + $env:PATH }
}

function Get-KillExcludeSet {
  $raw = @($env:OA_KILL_EXCLUDE, $env:DEX_KILL_EXCLUDE) -join ','
  $set = @{}
  foreach ($part in ($raw -split '[,;\s]+')) {
    $t = $part.Trim()
    if ($t) { $set[$t.ToLowerInvariant()] = $true }
  }
  return $set
}

function Get-WatcherProcesses {
  # Hidden watcher registered as HKCU Run OaSessionWatch: oa-session.exe watch. It is a
  # single instance that stays for the whole logon session and spawns the stack host when
  # either app opens, so it is never treated as a running stack session.
  $out = @()
  try {
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='oa-session.exe'" -ErrorAction Stop)) {
      $cmd = [string]$p.CommandLine
      if ($cmd -match '(?i)\swatch(\s|$)') {
        $out += [pscustomobject]@{ Pid = [int]$p.ProcessId; CommandLine = $cmd }
      }
    }
  } catch { }
  return @($out)
}

function Stop-Watcher {
  $killed = 0
  foreach ($w in @(Get-WatcherProcesses)) {
    try { Stop-Process -Id $w.Pid -Force -ErrorAction Stop; $killed++ } catch { }
  }
  if ($killed -gt 0) { Start-Sleep -Milliseconds 600 }
  return $killed
}

function Get-StackProcessList {
  # Every running process owned by the stack: app binaries plus stack-owned helpers
  # matched by command line. Names in OA_KILL_EXCLUDE / DEX_KILL_EXCLUDE are skipped
  # (used so a live host session is never touched during tests).
  $excl = Get-KillExcludeSet
  $selfPid = $PID
  $direct = @('oa-session', 'Antigravity', 'Antigravity IDE', 'OpenCode', 'opencode-desktop', 'opencode-cli', 'unlimitedcode', 'magpie', 'magpie-bun', 'agy-byom')
  $cmdRules = @(
    @{ Name = 'node'; Needles = @('oa-bridge\bridge.mjs', 'oa-bridge/bridge.mjs', 'theme_daemon.js', 'antigravity-custom-theme-mod') },
    @{ Name = 'bun';  Needles = @('.cache\magpie', '.cache/magpie') },
    @{ Name = 'cmd';  Needles = @('run-bridge-hidden.cmd', 'start-bridge.cmd') }
  )
  $out = New-Object System.Collections.ArrayList
  $seen = @{}
  try {
    foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction Stop)) {
      $name = [string]$p.Name
      if (-not $name) { continue }
      $base = [IO.Path]::GetFileNameWithoutExtension($name)
      $procId = [int]$p.ProcessId
      if ($procId -eq $selfPid -or $seen.ContainsKey($procId)) { continue }
      $cmd = [string]$p.CommandLine
      $hit = $false
      foreach ($d in $direct) { if ($base -ieq $d) { $hit = $true; break } }
      if (-not $hit -and $cmd) {
        foreach ($rule in $cmdRules) {
          if ($base -ine $rule.Name) { continue }
          foreach ($n in $rule.Needles) {
            if ($cmd.IndexOf($n, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $hit = $true; break }
          }
          if ($hit) { break }
        }
      }
      if (-not $hit) { continue }
      if ($base -ieq 'oa-session' -and $cmd -match '(?i)\swatch(\s|$)') { continue }
      if ($excl.ContainsKey($base.ToLowerInvariant())) { continue }
      $seen[$procId] = $true
      [void]$out.Add([pscustomobject]@{ Pid = $procId; Name = $base; CommandLine = $cmd })
    }
  } catch {
    $watchPids = @{}
    foreach ($w in @(Get-WatcherProcesses)) { $watchPids[$w.Pid] = $true }
    foreach ($n in $direct) {
      if ($excl.ContainsKey($n.ToLowerInvariant())) { continue }
      foreach ($p in @(Get-Process -Name $n -ErrorAction SilentlyContinue)) {
        if ($p.Id -eq $selfPid -or $seen.ContainsKey($p.Id) -or $watchPids.ContainsKey($p.Id)) { continue }
        $seen[$p.Id] = $true
        [void]$out.Add([pscustomobject]@{ Pid = $p.Id; Name = $p.ProcessName; CommandLine = '' })
      }
    }
  }
  return @($out.ToArray())
}

function Stop-StackProcesses {
  $list = @(Get-StackProcessList)
  $stopped = New-Object System.Collections.ArrayList
  foreach ($item in $list) {
    try {
      $tk = Start-Process -FilePath 'taskkill.exe' -ArgumentList @('/PID', [string]$item.Pid, '/T', '/F') -WindowStyle Hidden -PassThru -Wait -ErrorAction Stop
      if ($tk.ExitCode -eq 0) { [void]$stopped.Add(("{0}({1})" -f $item.Name, $item.Pid)) }
    } catch { }
  }
  if ($stopped.Count -gt 0) {
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline) {
      if (@(Get-StackProcessList).Count -eq 0) { break }
      Start-Sleep -Milliseconds 400
    }
  }
  return @($stopped.ToArray())
}

function Assert-NoStackAppRunning {
  if ($StopRunningApps) {
    $stopped = @(Stop-StackProcesses)
    if ($stopped.Count -gt 0) { Write-Ok ("stopped: " + ($stopped -join ', ')) }
  }
  $excl = @{}
  if ($StopRunningApps) { $excl = Get-KillExcludeSet }
  $running = @()
  foreach ($n in @('Antigravity', 'Antigravity IDE', 'OpenCode', 'opencode-desktop', 'opencode-cli', 'unlimitedcode', 'magpie', 'magpie-bun', 'agy-byom')) {
    if ($excl.ContainsKey($n.ToLowerInvariant())) { continue }
    if (Get-Process -Name $n -ErrorAction SilentlyContinue) { $running += $n }
  }
  # oa-session: only a real host counts; the hidden watcher (HKCU Run OaSessionWatch,
  # `oa-session.exe watch`) is single-instance and lives for the whole logon session.
  if (-not $excl.ContainsKey('oa-session')) {
    $hostRunning = $false
    try {
      foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='oa-session.exe'" -ErrorAction Stop)) {
        if ([string]$p.CommandLine -notmatch '(?i)\swatch(\s|$)') { $hostRunning = $true; break }
      }
    } catch {
      if (Get-Process -Name 'oa-session' -ErrorAction SilentlyContinue) { $hostRunning = $true }
    }
    if ($hostRunning) { $running += 'oa-session' }
  }
  $running = @($running | Select-Object -Unique)
  if ($running.Count -gt 0) {
    if ($StopRunningApps) {
      throw ("could not stop: " + ($running -join ', ') + '. Close them manually and re-run.')
    }
    throw ("Close these apps before running install.ps1: " + ($running -join ', ') + '. Then re-run.')
  }
}

function Find-UserNode24 {
  # Node 24 the installer previously unpacked under %LOCALAPPDATA%\Programs\nodejs\<ver>:
  # reuse it instead of re-downloading when the PATH node is an older system install.
  $root = Join-Path $env:LOCALAPPDATA 'Programs\nodejs'
  if (-not (Test-Path -LiteralPath $root)) { return $null }
  $dirs = @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
  foreach ($d in $dirs) {
    $exe = Join-Path $d.FullName 'node.exe'
    if (Test-Path -LiteralPath $exe) {
      $v = (& $exe -v) 2>$null
      if ($v -match '^v(\d+)\.' -and [int]$Matches[1] -ge 24) { return $exe }
    }
  }
  return $null
}

function Ensure-Node {
  $cur = Get-Command node.exe -ErrorAction SilentlyContinue
  if ($cur) {
    $v = (& $cur.Source -v) 2>$null
    if ($v -match '^v(\d+)\.' -and [int]$Matches[1] -ge 24) {
      Write-Ok "Node $v present ($($cur.Source))"
      return
    }
    $userNode = Find-UserNode24
    if ($userNode) {
      $uv = (& $userNode -v) 2>$null
      Add-UserPath (Split-Path -Parent $userNode)
      Write-Ok "Node $uv present for this user ($userNode); PATH node is $v (< 24) and is skipped by the bridge launcher"
      return
    }
    Write-Warn2 "Node $v is older than 24 - installing Node.js 24 to the user profile"
  } else {
    $userNode = Find-UserNode24
    if ($userNode) {
      $uv = (& $userNode -v) 2>$null
      Add-UserPath (Split-Path -Parent $userNode)
      Write-Ok "Node $uv present ($userNode)"
      return
    }
    Write-Info 'Node.js 24 not found - installing to the user profile'
  }
  Enable-Tls12
  $idx = 'https://nodejs.org/dist/latest-v24.x/'
  $sh = (Invoke-WebRequest -Uri ($idx + 'SHASUMS256.txt') -UseBasicParsing -TimeoutSec 120).Content
  $zip = $null
  $sha = $null
  foreach ($line in ($sh -split "`r?`n")) {
    $m = [regex]::Match($line.Trim(), '^([0-9a-fA-F]{64})\s+(node-v[\d.]+-win-x64\.zip)$')
    if ($m.Success) { $sha = $m.Groups[1].Value.ToUpperInvariant(); $zip = $m.Groups[2].Value; break }
  }
  if (-not $zip) { throw 'could not find the Node.js 24 win-x64 zip in SHASUMS256.txt' }
  $dstZip = Join-Path (Get-TempRoot) $zip
  Invoke-CheckedDownload ($idx + $zip) $dstZip 'Node.js 24' $sha
  $nodeRoot = Join-Path $env:LOCALAPPDATA 'Programs\nodejs'
  if (-not (Test-Path -LiteralPath $nodeRoot)) { New-Item -ItemType Directory -Force -Path $nodeRoot | Out-Null }
  $leaf = [IO.Path]::GetFileNameWithoutExtension($zip)
  $nodeDir = Join-Path $nodeRoot $leaf
  if (-not (Test-Path -LiteralPath (Join-Path $nodeDir 'node.exe'))) {
    Expand-Archive -LiteralPath $dstZip -DestinationPath $nodeRoot -Force
  }
  if (-not (Test-Path -LiteralPath (Join-Path $nodeDir 'node.exe'))) { throw "Node.js extracted but node.exe missing: $nodeDir" }
  Add-UserPath $nodeDir
  $newVer = (& (Join-Path $nodeDir 'node.exe') -v) 2>$null
  Write-Ok "Node $newVer installed: $nodeDir"
  Remove-Item -LiteralPath $dstZip -Force -ErrorAction SilentlyContinue
}

function Get-AntigravityInstaller {
  # Fresh metadata from winget when the client is present; pinned 2.43.1 as the offline fallback.
  $pin = @{
    Version = '2.43.1'
    Url     = 'https://storage.googleapis.com/antigravity-public/antigravity-hub/2.43.1-4643048328658944/windows-x64/Antigravity-x64.exe'
    Sha256  = '51FB9863B2837C00D2D2C636AF2FA8D2EA643C8157FBBB4D0095CB8B27864210'
  }
  $winget = Get-Command winget.exe -ErrorAction SilentlyContinue
  if ($winget) {
    try {
      $out = (& $winget.Source show --id Google.Antigravity --exact --accept-source-agreements 2>$null) -join "`n"
      $mu = [regex]::Match($out, 'Installer Url:\s*(\S+)')
      $ms = [regex]::Match($out, 'Installer SHA256:\s*([0-9a-fA-F]{64})')
      $mv = [regex]::Match($out, 'Version:\s*(\S+)')
      if ($mu.Success -and $ms.Success) {
        $ver = 'latest'
        if ($mv.Success) { $ver = $mv.Groups[1].Value }
        return @{ Version = $ver; Url = $mu.Groups[1].Value; Sha256 = $ms.Groups[1].Value.ToUpperInvariant() }
      }
    } catch { }
  }
  return $pin
}

function Ensure-Antigravity {
  $app = Get-AgyExe
  if ($app) { Write-Ok "Antigravity present: $app"; return }
  $meta = Get-AntigravityInstaller
  Write-Info "Antigravity not found - installing $($meta.Version)"
  $exe = Join-Path (Get-TempRoot) 'Antigravity-x64.exe'
  Invoke-CheckedDownload $meta.Url $exe 'Antigravity installer' $meta.Sha256

  $p = Start-Process -FilePath $exe -ArgumentList '/S' -PassThru -Wait
  Write-Info "Antigravity installer (/S) exit=$($p.ExitCode)"
  $deadline = (Get-Date).AddSeconds(120)
  while ((Get-Date) -lt $deadline -and -not (Get-AgyExe)) { Start-Sleep -Milliseconds 700 }
  if (-not (Get-AgyExe)) {
    Write-Warn2 'Antigravity not found after default install; retrying with /currentuser /S'
    $p = Start-Process -FilePath $exe -ArgumentList '/currentuser /S' -PassThru -Wait
    Write-Info "Antigravity installer (/currentuser /S) exit=$($p.ExitCode)"
    $deadline = (Get-Date).AddSeconds(120)
    while ((Get-Date) -lt $deadline -and -not (Get-AgyExe)) { Start-Sleep -Milliseconds 700 }
  }
  $app = Get-AgyExe
  if (-not $app) { throw 'Antigravity installer finished but Antigravity.exe was not found in any known install path' }
  Write-Ok "Antigravity installed: $app"
  Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue
}

function Get-OpenCodePins {
  return @{
    '2.2.7' = @{
      Url    = 'https://opencode.ai/files/bin/2.2.7/opencode-desktop-win-x64.exe'
      Sha256 = '2EA501F83E627BF2B1BA2AFB5124391AB27C86B9DD5071324EA5CF8B168B7D2A'
    }
  }
}

function Lock-OpenCodeUpdater([string]$AppDir) {
  # The stack is verified on 2.2.7 (CLI layout resources\opencode-cli.exe + `serve --service`).
  # Electron auto-update would silently jump to a newer desktop that changes the CLI layout,
  # so point app-update.yml at a dead loopback feed and keep the original beside it.
  $res = Join-Path $AppDir 'resources'
  if (-not (Test-Path -LiteralPath $res)) { return }
  $yml = Join-Path $res 'app-update.yml'
  $orig = $yml + '.original'
  if ((Test-Path -LiteralPath $yml) -and -not (Test-Path -LiteralPath $orig)) {
    Copy-Item -LiteralPath $yml -Destination $orig -Force
  }
  $frozen = "provider: generic`nurl: http://127.0.0.1:9/opencode-updates-frozen`nchannel: latest`nupdaterCacheDirName: '@opencodedesktop-updater'`n"
  $cur = ''
  if (Test-Path -LiteralPath $yml) { $cur = [IO.File]::ReadAllText($yml) }
  if ($cur -ne $frozen) {
    [IO.File]::WriteAllText($yml, $frozen, $script:Utf8NoBom)
    Write-Ok "OpenCode updater frozen on dead feed: $yml"
  } else {
    Write-Ok "OpenCode updater already frozen: $yml"
  }
}

function Ensure-OpenCode([string]$Version) {
  $app = Get-OcExe
  if ($app) {
    Write-Ok "OpenCode present: $app"
    Lock-OpenCodeUpdater (Split-Path -Parent $app)
    return
  }
  $pins = Get-OpenCodePins
  $pin = $null
  if ($pins.ContainsKey($Version)) { $pin = $pins[$Version] }
  if ($pin) {
    $url = $pin.Url
    $sha = $pin.Sha256
  } else {
    $url = "https://opencode.ai/files/bin/$Version/opencode-desktop-win-x64.exe"
    $sha = ''
  }
  Write-Info "OpenCode Desktop not found - installing $Version"
  $exe = Join-Path (Get-TempRoot) ("opencode-desktop-$Version.exe")
  Invoke-CheckedDownload $url $exe "OpenCode Desktop $Version" $sha
  Write-Info 'running OpenCode installer /S (NSIS, usually 15-40s)'
  $p = Start-Process -FilePath $exe -ArgumentList '/S' -PassThru -Wait
  Write-Info "OpenCode installer exit=$($p.ExitCode)"
  $deadline = (Get-Date).AddSeconds(180)
  while ((Get-Date) -lt $deadline -and -not (Get-OcExe)) { Start-Sleep -Milliseconds 800 }
  $app = Get-OcExe
  if (-not $app) { throw "OpenCode installer exit=$($p.ExitCode) but no OpenCode exe found under %LOCALAPPDATA%\\Programs" }
  Write-Ok "OpenCode installed: $app"
  Lock-OpenCodeUpdater (Split-Path -Parent $app)
  Remove-Item -LiteralPath $exe -Force -ErrorAction SilentlyContinue
}

function Invoke-AutoInstall([string]$OcVersion) {
  Write-Step 'Auto-installing missing prerequisites (Node.js 24, Antigravity, OpenCode Desktop)'
  Ensure-Node
  Ensure-Antigravity
  Ensure-OpenCode $OcVersion
}

function Remove-TempRoot {
  if ($script:TempRoot -and (Test-Path -LiteralPath $script:TempRoot)) {
    Remove-Item -LiteralPath $script:TempRoot -Recurse -Force -ErrorAction SilentlyContinue
  }
}

# ---------------------------------------------------------------- main

function Invoke-Install {
  Write-Host ''
  Write-Host 'oa-bridge portable installer' -ForegroundColor White
  Write-Host "Kit: $KitDir"
  Write-Host ''

  if (-not (Test-Path -LiteralPath (Join-Path $SrcFiles 'bridge.mjs'))) {
    throw "Kit is incomplete: $SrcFiles\bridge.mjs not found. Extract the whole zip first."
  }

  # 1. Install dir must end in oa-bridge: oa-session.exe cleanup matches 'oa-bridge\bridge.mjs'.
  $InstallDir = [IO.Path]::GetFullPath($InstallDir)
  if ((Split-Path -Leaf $InstallDir) -ne 'oa-bridge') {
    $InstallDir = Join-Path $InstallDir 'oa-bridge'
    Write-Warn2 "InstallDir leaf must be 'oa-bridge' (cleanup matches the folder name); using $InstallDir"
  }

  Write-Step 'Preflight checks'
  Assert-NoStackAppRunning
  if ($NoAutoInstall) {
    Write-Info 'prerequisite auto-install skipped (-NoAutoInstall)'
  } else {
    Invoke-AutoInstall $OpenCodeVersion
  }
  Assert-NoStackAppRunning
  Write-Ok 'no stack app is running'

  $nodeCmd = Get-Command node.exe -ErrorAction SilentlyContinue
  if (-not $nodeCmd) { throw 'Node.js 24+ not found in PATH. Install Node.js 24 LTS (https://nodejs.org) and re-run.' }
  $nodeVer = (& $nodeCmd.Source -v) 2>$null
  if ($nodeVer -match '^v(\d+)\.') {
    $major = [int]$Matches[1]
    if ($major -lt 24) { throw "Node $nodeVer is too old: bridge.mjs requires Node.js >= 24." }
    Write-Ok "node $nodeVer ($($nodeCmd.Source))"
  } else {
    Write-Warn2 "Could not parse node version: $nodeVer"
  }

  $agyApp = Get-AgyExe
  $ocApp = Get-OcExe
  if (-not $agyApp) {
    if ($SkipAppCheck) { Write-Warn2 'Antigravity not found (continuing because -SkipAppCheck)' }
    else { throw 'Antigravity not found. Install it first, or re-run with -SkipAppCheck.' }
  } else { Write-Ok "Antigravity: $agyApp" }
  if (-not $ocApp) {
    if ($SkipAppCheck) { Write-Warn2 'OpenCode Desktop not found (continuing because -SkipAppCheck)' }
    else { throw 'OpenCode Desktop not found. Install it first, or re-run with -SkipAppCheck.' }
  } else { Write-Ok "OpenCode: $ocApp" }

  $ocCli = Get-OpencodeCli
  if ($ocCli) { Write-Ok "opencode-cli: $ocCli" }
  else { Write-Warn2 'opencode-cli.exe not found yet. Launch OpenCode Desktop once (it downloads the CLI), then run verify.ps1.' }

  # 2. Runtime directory + backup
  if (-not (Test-Path -LiteralPath $InstallDir)) { New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null }
  $script:BackupDir = Join-Path $InstallDir ('_backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
  New-Item -ItemType Directory -Force -Path $script:BackupDir | Out-Null
  Write-Info "Backup dir: $($script:BackupDir)"

  # 3. Runtime files
  Write-Step "Installing runtime files -> $InstallDir"
  $wkilled = Stop-Watcher
  if ($wkilled -gt 0) { Write-Info "stopped running watcher ($wkilled) before replacing oa-session.exe" }
  foreach ($f in @('bridge.mjs', 'run-bridge-hidden.cmd', 'start-bridge.cmd', 'retry-opencode.cmd', 'oa-session.cs', 'oa-session.exe', 'build-oa-session.cmd')) {
    Install-File (Join-Path $SrcFiles $f) (Join-Path $InstallDir $f) 'runtime'
  }

  # 4. Bridge config.json (skillRead disabled by default on a fresh machine)
  $cfgPath = Join-Path $InstallDir 'config.json'
  $writeCfg = $true
  if ((Test-Path -LiteralPath $cfgPath) -and -not $Force) {
    $writeCfg = $false
    if ($SkillReadPath) {
      if (-not (Test-Path -LiteralPath $SkillReadPath)) { throw "SkillReadPath not found: $SkillReadPath" }
      $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
      $cfg.skillRead | Add-Member -NotePropertyName enabled -NotePropertyValue $true -Force
      $cfg.skillRead | Add-Member -NotePropertyName path -NotePropertyValue ([IO.Path]::GetFullPath($SkillReadPath)) -Force
      Write-JsonFile $cfgPath $cfg
      Write-Ok "config.json kept; skillRead updated -> $SkillReadPath"
    } else {
      Write-Ok "config.json kept (existing); use -Force to regenerate from template"
    }
  }
  if ($writeCfg) {
    if (Test-Path -LiteralPath $cfgPath) { Backup-Item $cfgPath 'bridge-config' }
    $tpl = Get-Content -LiteralPath (Join-Path $SrcFiles 'config.template.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($SkillReadPath) {
      if (-not (Test-Path -LiteralPath $SkillReadPath)) { throw "SkillReadPath not found: $SkillReadPath" }
      $tpl.skillRead | Add-Member -NotePropertyName enabled -NotePropertyValue $true -Force
      $tpl.skillRead | Add-Member -NotePropertyName path -NotePropertyValue ([IO.Path]::GetFullPath($SkillReadPath)) -Force
    }
    Write-JsonFile $cfgPath $tpl
    Write-Ok "wrote $cfgPath (skillRead.enabled=$($tpl.skillRead.enabled))"
  }

  # 5. OpenCode agent (partial deny; NEVER deny-all - empty tool list makes the free gateway return fake 429)
  Write-Step 'Installing OpenCode bridge agent'
  $agentDir = Join-Path $env:USERPROFILE '.config\opencode\agents'
  Install-File (Join-Path $SrcFiles 'llm-bridge.md') (Join-Path $agentDir 'llm-bridge.md') 'opencode-agent'

  # 6. UnlimitedCode binary + OpenCode plugin
  Write-Step 'Installing UnlimitedCode IP rotator (binary + OpenCode plugin)'
  $ucHome = Join-Path $env:LOCALAPPDATA 'UnlimitedCode'
  if (-not (Test-Path -LiteralPath $ucHome)) { New-Item -ItemType Directory -Force -Path $ucHome | Out-Null }
  Install-File (Join-Path $SrcFiles 'unlimitedcode\unlimitedcode.exe') (Join-Path $ucHome 'unlimitedcode.exe') 'unlimitedcode'
  $pluginDir = Join-Path $env:USERPROFILE '.config\opencode\plugins\unlimitedcode'
  if (Test-Path -LiteralPath $pluginDir) {
    $diff = $false
    foreach ($f in @('server.ts', 'tui.tsx', 'gui-experimental.js')) {
      $dst = Join-Path $pluginDir $f
      if (-not (Test-Path -LiteralPath $dst) -or (Get-Sha256 $dst) -ne (Get-Sha256 (Join-Path $SrcFiles "unlimitedcode\plugin\$f"))) { $diff = $true }
    }
    if ($diff) { Backup-Item $pluginDir 'unlimitedcode-plugin' }
  }
  foreach ($f in @('server.ts', 'tui.tsx', 'gui-experimental.js')) {
    Install-File (Join-Path $SrcFiles "unlimitedcode\plugin\$f") (Join-Path $pluginDir $f) 'unlimitedcode-plugin'
  }

  # 7. agy-byom gateway (install if missing)
  $agyBin = Join-Path $env:LOCALAPPDATA 'agy-byom\bin\agy-byom.exe'
  $agyCfgDir = Join-Path $env:APPDATA 'agy-byom'
  $agyCfg = Join-Path $agyCfgDir 'config.json'
  if (-not $SkipAgyByom) {
    Write-Step 'agy-byom gateway'
    if (-not (Test-Path -LiteralPath $agyBin)) {
      $npx = Get-Command npx.cmd -ErrorAction SilentlyContinue
      if (-not $npx) { $npx = Get-Command npx -ErrorAction SilentlyContinue }
      if (-not $npx) { throw 'npx not found. Install Node.js 24 LTS (includes npx) and re-run.' }
      Write-Info 'Running: npx -y agy-byom@latest install --no-restart'
      & $npx.Source -y 'agy-byom@latest' install --no-restart
      if ($LASTEXITCODE -ne 0) { throw "agy-byom install failed (exit $LASTEXITCODE)" }
      if (-not (Test-Path -LiteralPath $agyBin)) { throw "agy-byom.exe still missing after install: $agyBin" }
      Write-Ok "agy-byom installed: $agyBin"
    } else {
      Write-Ok "agy-byom already present: $agyBin"
      & $agyBin install --sync 2>&1 | ForEach-Object { Write-Info "agy-byom: $_" }
    }
  } else {
    Write-Warn2 'agy-byom install skipped (-SkipAgyByom)'
  }

  # 8. Disable autostart entries: stack starts only through oa-session.exe
  Write-Step 'Removing Startup autostart entries'
  $startup = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
  foreach ($entry in @('agy-byom.vbs', 'AntigravityCustomTheme.lnk')) {
    $p = Join-Path $startup $entry
    if (Test-Path -LiteralPath $p) {
      Backup-Item $p 'startup'
      $removed = $false
      for ($try = 0; $try -lt 10; $try++) {
        try {
          Remove-Item -LiteralPath $p -Force -ErrorAction Stop
          $removed = $true
          break
        } catch {
          Start-Sleep -Milliseconds 700
        }
      }
      if ($removed) { Write-Ok "moved to backup and removed: $p" }
      else { Write-Warn2 "could not delete $p yet (file busy) - delete it manually so the stack does not autostart" }
    } else {
      Write-Info "not present: $entry"
    }
  }
  $task = Get-ScheduledTask -TaskName 'OA-Bridge-Stack' -ErrorAction SilentlyContinue
  if ($task) {
    Unregister-ScheduledTask -TaskName 'OA-Bridge-Stack' -Confirm:$false
    Write-Ok 'removed scheduled task OA-Bridge-Stack'
  }

  # 9. Merge provider ocfree into agy-byom config
  if (Test-Path -LiteralPath $agyBin) {
    Write-Step 'Configuring agy-byom provider ocfree -> 127.0.0.1:24210/v1'
    New-Item -ItemType Directory -Force -Path $agyCfgDir | Out-Null
    if (Test-Path -LiteralPath $agyCfg) { Backup-Item $agyCfg 'agy-byom-config' }
    $mergeResult = Merge-AgyConfig $agyCfg (Join-Path $SrcFiles 'agy-byom-ocfree.config.sample.json')
    Write-Ok "agy-byom config: $mergeResult ($agyCfg)"
  }

  # 10. Start gateway, sync Antigravity custom models, then stop gateway (no background process)
  if (Test-Path -LiteralPath $agyBin) {
    Write-Step 'Syncing Antigravity custom models'
    Stop-AgyGateway | Out-Null
    if (Start-AgyGateway $agyBin $agyCfgDir 15) {
      & $agyBin sync-antigravity 2>&1 | ForEach-Object { Write-Info "sync-antigravity: $_" }
      $syncExit = $LASTEXITCODE
      if ($syncExit -eq 0) { Write-Ok 'sync-antigravity ok' } else { Write-Warn2 "sync-antigravity exited $syncExit" }
      # agy-byom serve/desktop-hook writes ca-bundle.pem; wait for it, then build it if missing.
      $bundleNow = Ensure-CaBundle 15
      if ($bundleNow) { Write-Ok "CA bundle ready: $bundleNow ($((Get-Item -LiteralPath $bundleNow).Length) bytes)" }
      else { Write-Warn2 'CA bundle still missing after agy-byom serve; oa-session.exe rebuilds it on Antigravity start' }
    } else {
      Write-Warn2 'gateway did not open 127.0.0.1:24180 within 15s; sync-antigravity skipped'
    }
    $killed = Stop-AgyGateway
    Write-Ok "gateway stopped ($killed process(es)); stack stays off until Antigravity or OpenCode opens"
  }

  # 11. HKCU environment (oa-session.exe mirrors the same values on every Antigravity start)
  if (-not $SkipUserEnv) {
    Write-Step 'Setting user environment variables (HKCU)'
    $envNames = @('CLOUD_CODE_URL', 'GOOGLE_GEMINI_BASE_URL', 'AICODE_ENDPOINT_URL', 'GEMINI_API_KEY', 'AGY_CA_CERT', 'SSL_CERT_FILE', 'AGY_BYOM_USER_ENV', 'AGY_BYOM_USER_SSL_CERT_FILE')
    $oldEnv = @{}
    foreach ($n in $envNames) { $oldEnv[$n] = [Environment]::GetEnvironmentVariable($n, 'User') }
    [IO.File]::WriteAllText((Join-Path $script:BackupDir 'hkcu-env.json'), ($oldEnv | ConvertTo-Json -Depth 4), $script:Utf8NoBom)
    [Environment]::SetEnvironmentVariable('CLOUD_CODE_URL', 'http://127.0.0.1:24180', 'User')
    [Environment]::SetEnvironmentVariable('GOOGLE_GEMINI_BASE_URL', 'http://127.0.0.1:24180', 'User')
    [Environment]::SetEnvironmentVariable('AICODE_ENDPOINT_URL', 'http://127.0.0.1:24180', 'User')
    [Environment]::SetEnvironmentVariable('GEMINI_API_KEY', 'agy-byom-local', 'User')
    [Environment]::SetEnvironmentVariable('AGY_BYOM_USER_ENV', 'http://127.0.0.1:24180', 'User')
    $caCert = Ensure-CaBundle 0
    if ($caCert) {
      [Environment]::SetEnvironmentVariable('AGY_CA_CERT', $caCert, 'User')
      [Environment]::SetEnvironmentVariable('SSL_CERT_FILE', $caCert, 'User')
      [Environment]::SetEnvironmentVariable('AGY_BYOM_USER_SSL_CERT_FILE', $caCert, 'User')
      Write-Ok "env set; CA bundle: $caCert ($((Get-Item -LiteralPath $caCert).Length) bytes)"
    } else {
      Write-Warn2 "CA bundle could not be created: $(Join-Path $env:APPDATA 'agy-byom\certs\ca-bundle.pem') (oa-session.exe retries on every Antigravity start)"
    }
  }

  # 12. Shortcuts -> oa-session.exe
  if (-not $SkipShortcuts) {
    Write-Step 'Repairing shortcuts (Desktop + Start Menu -> oa-session.exe)'
    & (Join-Path $InstallDir 'oa-session.exe') repair
    Write-Ok "oa-session.exe repair exit=$LASTEXITCODE"
  } else {
    Write-Warn2 'shortcuts skipped (-SkipShortcuts). Run: oa-session.exe repair'
  }

  # 13. Hidden watcher: HKCU Run OaSessionWatch -> oa-session.exe watch (single instance).
  # It spawns the stack host within ~1s whenever Antigravity or OpenCode appears, however
  # the app was launched (shortcut, Start Menu, Explorer, the exe), so 24180/42987/24210 are
  # up before the first request instead of failing with connection refused.
  Write-Step 'Registering the hidden stack watcher (HKCU Run OaSessionWatch)'
  $sessionExe = Join-Path $InstallDir 'oa-session.exe'
  if (Test-Path -LiteralPath $sessionExe) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path -LiteralPath $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    $watchCmd = '"' + $sessionExe + '" watch'
    $oldRun = (Get-ItemProperty -LiteralPath $runKey -Name 'OaSessionWatch' -ErrorAction SilentlyContinue).OaSessionWatch
    if ($oldRun) {
      [IO.File]::WriteAllText((Join-Path $script:BackupDir 'hkcu-run-OaSessionWatch.txt'), [string]$oldRun, $script:Utf8NoBom)
    }
    Set-ItemProperty -LiteralPath $runKey -Name 'OaSessionWatch' -Value $watchCmd
    Write-Ok "OaSessionWatch = $watchCmd"
    Stop-Watcher | Out-Null
    Start-Process -FilePath $sessionExe -ArgumentList 'watch' -WorkingDirectory $InstallDir -WindowStyle Hidden
    $wDeadline = (Get-Date).AddSeconds(5)
    $wList = @()
    while ((Get-Date) -lt $wDeadline) {
      $wList = @(Get-WatcherProcesses)
      if ($wList.Count -gt 0) { break }
      Start-Sleep -Milliseconds 300
    }
    if ($wList.Count -gt 0) { Write-Ok "watcher running (pid $($wList[0].Pid)); stack stays off until Antigravity or OpenCode opens" }
    else { Write-Warn2 'watcher did not stay up now; it will start at next logon from HKCU Run' }
  } else {
    Write-Warn2 "oa-session.exe missing at $sessionExe; watcher not registered"
  }

  Write-Host ''
  Write-Host 'Install complete.' -ForegroundColor Green
  Write-Host "  Runtime dir : $InstallDir"
  Write-Host "  Backup dir  : $($script:BackupDir)"
  Write-Host ''
  Write-Host 'Next steps:' -ForegroundColor White
  Write-Host '  1. Open Antigravity (shortcut, Start Menu or the exe). The hidden watcher starts the stack: gateway 24180 + OpenCode service + IP rotator + bridge 24210.'
  Write-Host '  2. Pick model deepseek-v4.1-flash-free in Antigravity.'
  Write-Host '  3. Run verify.ps1 (-Chat for a live round-trip). Closing ONE app keeps the stack up for the other; closing BOTH stops the stack.'
  Write-Host ''
}

if (-not $env:OA_INSTALL_NO_MAIN) {
  try {
    Invoke-Install
  } catch {
    Write-Host ''
    Write-Host ("INSTALL FAILED: " + $_.Exception.Message) -ForegroundColor Red
    exit 1
  } finally {
    Remove-TempRoot
  }
}
