#requires -Version 5.1
<#
  oa-bridge uninstaller (Windows 10/11, PowerShell 5.1+). Standalone: reads no kit files.
  Removes the stack installed by install.ps1 / DEX-Terminal.exe:
    - stack processes (oa-session, Antigravity, OpenCode, opencode-cli, UnlimitedCode, magpie, agy-byom, bridge)
    - runtime dir (default %USERPROFILE%\oa-bridge or -InstallDir)
    - OpenCode bridge agent + UnlimitedCode plugin
    - %LOCALAPPDATA%\UnlimitedCode, %LOCALAPPDATA%\agy-byom, %APPDATA%\agy-byom
    - shortcuts that point at oa-session.exe (Desktop, Start Menu), Startup autostart entries
    - scheduled task OA-Bridge-Stack
    - HKCU env vars only when they still hold the values install.ps1 wrote
  Keeps prerequisite apps (Node.js, Antigravity, OpenCode) and DEX Terminal itself unless -RemoveTerminal.

  Usage:
    powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1 -DryRun
    powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1 -RemoveTerminal
#>
[CmdletBinding()]
param(
  [string]$InstallDir = (Join-Path $env:USERPROFILE 'oa-bridge'),
  [string]$DexHome = (Join-Path $env:LOCALAPPDATA 'DEX'),
  [switch]$DryRun,
  [switch]$RemoveTerminal
)

$ErrorActionPreference = 'Continue'
$script:Removed = 0
$script:Failed = 0

function Write-Step2([string]$msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
function Write-Ok2([string]$msg) { Write-Host "    [ok] $msg" -ForegroundColor Green }
function Write-Info2([string]$msg) { Write-Host "    $msg" }
function Write-Warn3([string]$msg) { Write-Host "    [warn] $msg" -ForegroundColor Yellow }
function Write-Dry([string]$msg) { Write-Host "    [dry] $msg" -ForegroundColor DarkGray }

function Get-KillExcludeSet2 {
  $raw = @($env:OA_KILL_EXCLUDE, $env:DEX_KILL_EXCLUDE) -join ','
  $set = @{}
  foreach ($part in ($raw -split '[,;\s]+')) {
    $t = $part.Trim()
    if ($t) { $set[$t.ToLowerInvariant()] = $true }
  }
  return $set
}

function Get-StackProcessList2 {
  $excl = Get-KillExcludeSet2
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
      if ($excl.ContainsKey($base.ToLowerInvariant())) { continue }
      $seen[$procId] = $true
      [void]$out.Add([pscustomobject]@{ Pid = $procId; Name = $base })
    }
  } catch { }
  return @($out.ToArray())
}

function Stop-StackProcesses2 {
  $list = @(Get-StackProcessList2)
  if ($list.Count -eq 0) { Write-Info2 'no stack process is running'; return }
  foreach ($item in $list) {
    if ($DryRun) { Write-Dry ("would stop {0} (pid {1})" -f $item.Name, $item.Pid); continue }
    try {
      $null = Start-Process -FilePath 'taskkill.exe' -ArgumentList @('/PID', [string]$item.Pid, '/T', '/F') -WindowStyle Hidden -PassThru -Wait -ErrorAction Stop
      Write-Ok2 ("stopped {0} (pid {1})" -f $item.Name, $item.Pid)
    } catch { Write-Warn3 ("could not stop {0} (pid {1})" -f $item.Name, $item.Pid) }
  }
  if (-not $DryRun) {
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline -and @(Get-StackProcessList2).Count -gt 0) { Start-Sleep -Milliseconds 400 }
  }
}

function Remove-Target([string]$path, [string]$label) {
  if (-not (Test-Path -LiteralPath $path)) { Write-Info2 ("not present: " + $label); return }
  if ($DryRun) { Write-Dry ("would remove {0}: {1}" -f $label, $path); return }
  try {
    Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
    $script:Removed++
    Write-Ok2 ("removed {0}: {1}" -f $label, $path)
  } catch {
    $script:Failed++
    Write-Warn3 ("could not remove {0}: {1} ({2})" -f $label, $path, $_.Exception.Message)
  }
}

function Get-LnkTarget([string]$lnk) {
  try {
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($lnk)
    return [string]$sc.TargetPath
  } catch { return '' }
}

function Test-LnkPointsTo([string]$lnk, [string]$exeName) {
  $target = Get-LnkTarget $lnk
  if ($target -and ($target.IndexOf($exeName, [StringComparison]::OrdinalIgnoreCase) -ge 0)) { return $true }
  # Non-ANSI link names (Vietnamese diacritics) fail through WScript.Shell: probe the raw bytes.
  try {
    $b = [IO.File]::ReadAllBytes($lnk)
    $hay = [Text.Encoding]::Default.GetString($b) + "`n" + [Text.Encoding]::Unicode.GetString($b)
    return ($hay.IndexOf($exeName, [StringComparison]::OrdinalIgnoreCase) -ge 0)
  } catch { return $false }
}

function Remove-StackShortcuts([string]$dir, [string]$exeName, [string]$label) {
  if (-not (Test-Path -LiteralPath $dir)) { return }
  foreach ($f in @(Get-ChildItem -LiteralPath $dir -Filter '*.lnk' -File -ErrorAction SilentlyContinue)) {
    if (Test-LnkPointsTo $f.FullName $exeName) {
      Remove-Target $f.FullName ($label + ' shortcut ' + $f.Name)
    }
  }
}

$targetDir = [IO.Path]::GetFullPath($InstallDir)
if ((Split-Path -Leaf $targetDir) -ne 'oa-bridge') {
  $nested = Join-Path $targetDir 'oa-bridge'
  if (Test-Path -LiteralPath $nested) { $targetDir = $nested }
}
$userProfile = $env:USERPROFILE
$localAppData = $env:LOCALAPPDATA
$roamingAppData = $env:APPDATA
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$plainDesktop = Join-Path $userProfile 'Desktop'
$programs = [Environment]::GetFolderPath('Programs')
$startup = Join-Path $roamingAppData 'Microsoft\Windows\Start Menu\Programs\Startup'

Write-Host ''
Write-Host 'oa-bridge uninstaller' -ForegroundColor White
Write-Host ("Runtime dir: " + $targetDir)
if ($DryRun) { Write-Host 'Mode: DRY RUN (nothing is changed)' -ForegroundColor Yellow }
Write-Host ''

# 1. processes
Write-Step2 'Stopping stack processes'
Stop-StackProcesses2

# 2. runtime + files installed by the kit
Write-Step2 'Removing installed files'
Remove-Target $targetDir 'stack runtime'
Remove-Target (Join-Path $userProfile '.config\opencode\agents\llm-bridge.md') 'OpenCode bridge agent llm-bridge.md'
Remove-Target (Join-Path $userProfile '.config\opencode\plugins\unlimitedcode') 'UnlimitedCode OpenCode plugin'
Remove-Target (Join-Path $localAppData 'UnlimitedCode') 'UnlimitedCode binary dir'
Remove-Target (Join-Path $localAppData 'agy-byom') 'agy-byom binary dir'
Remove-Target (Join-Path $roamingAppData 'agy-byom') 'agy-byom config + certs'

# 3. shortcuts that route through oa-session.exe
Write-Step2 'Removing oa-session shortcuts'
Remove-StackShortcuts $desktop 'oa-session.exe' 'Desktop'
if ($desktop -ine $plainDesktop) { Remove-StackShortcuts $plainDesktop 'oa-session.exe' 'Desktop (plain)' }
Remove-StackShortcuts $programs 'oa-session.exe' 'Start Menu'
$ocMenuDir = Join-Path $programs 'OpenCode'
if (Test-Path -LiteralPath $ocMenuDir) { Remove-StackShortcuts $ocMenuDir 'oa-session.exe' 'Start Menu OpenCode' }

# 4. autostart entries (stack must never start with Windows)
Write-Step2 'Removing autostart entries'
foreach ($entry in @('agy-byom.vbs', 'AntigravityCustomTheme.lnk')) {
  Remove-Target (Join-Path $startup $entry) ('Startup ' + $entry)
}
try {
  $task = Get-ScheduledTask -TaskName 'OA-Bridge-Stack' -ErrorAction SilentlyContinue
  if ($task) {
    if ($DryRun) { Write-Dry 'would unregister scheduled task OA-Bridge-Stack' }
    else {
      Unregister-ScheduledTask -TaskName 'OA-Bridge-Stack' -Confirm:$false
      Write-Ok2 'unregistered scheduled task OA-Bridge-Stack'
    }
  } else { Write-Info2 'no scheduled task OA-Bridge-Stack' }
} catch { Write-Warn3 ('scheduled task check failed: ' + $_.Exception.Message) }
# hidden watcher registered by install.ps1 (HKCU Run OaSessionWatch -> oa-session.exe watch)
try {
  $rk = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
  $wv = ''
  try { $wv = [string](Get-ItemProperty -LiteralPath $rk -Name 'OaSessionWatch' -ErrorAction Stop).OaSessionWatch } catch { }
  if ($wv) {
    if ($wv -match '(?i)oa-session\.exe"?\s+watch') {
      if ($DryRun) { Write-Dry ("would remove HKCU Run OaSessionWatch = " + $wv) }
      else {
        Remove-ItemProperty -LiteralPath $rk -Name 'OaSessionWatch' -Force -ErrorAction SilentlyContinue
        Write-Ok2 ("removed HKCU Run OaSessionWatch (" + $wv + ")")
      }
    } else { Write-Info2 ("kept HKCU Run OaSessionWatch (not ours): " + $wv) }
  } else { Write-Info2 'no HKCU Run OaSessionWatch' }
} catch { Write-Warn3 ('HKCU Run OaSessionWatch check failed: ' + $_.Exception.Message) }

# 5. HKCU env vars written by install.ps1 (only when still holding our values)
Write-Step2 'Cleaning HKCU environment variables'
$expected = @{
  'CLOUD_CODE_URL'        = 'http://127.0.0.1:24180'
  'GOOGLE_GEMINI_BASE_URL'= 'http://127.0.0.1:24180'
  'AICODE_ENDPOINT_URL'   = 'http://127.0.0.1:24180'
  'GEMINI_API_KEY'        = 'agy-byom-local'
  'AGY_BYOM_USER_ENV'     = 'http://127.0.0.1:24180'
}
$caBundle = Join-Path $roamingAppData 'agy-byom\certs\ca-bundle.pem'
$expected['AGY_CA_CERT'] = $caBundle
$expected['SSL_CERT_FILE'] = $caBundle
$expected['AGY_BYOM_USER_SSL_CERT_FILE'] = $caBundle
foreach ($name in @($expected.Keys | Sort-Object)) {
  $cur = [Environment]::GetEnvironmentVariable($name, 'User')
  if ($null -eq $cur -or $cur -eq '') { Write-Info2 ("not set: " + $name); continue }
  if ($cur -ine $expected[$name]) { Write-Warn3 ("kept {0}: custom value {1}" -f $name, $cur); continue }
  if ($DryRun) { Write-Dry ("would remove HKCU env " + $name); continue }
  [Environment]::SetEnvironmentVariable($name, $null, 'User')
  Write-Ok2 ("removed HKCU env " + $name)
}

# 6. DEX Terminal itself (optional)
if ($RemoveTerminal) {
  Write-Step2 'Removing DEX Terminal'
  foreach ($entry in @('DEX Terminal.lnk')) {
    Remove-Target (Join-Path $desktop $entry) 'Desktop DEX Terminal shortcut'
    Remove-Target (Join-Path $programs $entry) 'Start Menu DEX Terminal shortcut'
    Remove-Target (Join-Path $startup $entry) 'Startup DEX Terminal shortcut'
  }
  if ($DryRun) {
    Write-Dry ("would remove DEX home dir: " + $DexHome)
  } else {
    $homeFull = [IO.Path]::GetFullPath($DexHome)
    if (-not (Test-Path -LiteralPath $homeFull)) {
      Write-Info2 'not present: DEX home dir'
    } else {
      # DEX-Terminal.exe runs from DEX home and locks itself: remove the folder right after
      # exit. The spawned cmd must outlive DEX closing its kill-on-close job object, so it is
      # created by WmiPrvSE (Win32_Process.Create), never Start-Process (stays in the job).
      $clean = 'cmd.exe /c ping -n 3 127.0.0.1 >nul & rmdir /s /q "' + $homeFull + '"'
      $scheduled = $false
      try {
        $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $clean } -ErrorAction Stop
        if ($r -and [int]$r.ReturnValue -eq 0) { $scheduled = $true }
      } catch { }
      if (-not $scheduled) {
        try {
          $tn = 'DEX-Terminal-Cleanup'
          $taskCmd = $clean + ' & schtasks.exe /Delete /TN DEX-Terminal-Cleanup /F >nul 2>&1'
          $null = & schtasks.exe /Create /TN $tn /TR $taskCmd /SC ONCE /ST 23:59 /F 2>&1
          if ($LASTEXITCODE -eq 0) {
            $null = & schtasks.exe /Run /TN $tn 2>&1
            if ($LASTEXITCODE -eq 0) { $scheduled = $true }
          }
        } catch { }
      }
      if ($scheduled) {
        $script:Removed++
        Write-Ok2 ("scheduled removal of DEX home dir after exit: " + $homeFull)
      } else {
        $script:Failed++
        Write-Warn3 ("could not schedule DEX home removal; delete it manually: " + $homeFull)
      }
    }
  }
}

Write-Host ''
if ($DryRun) {
  Write-Host 'Dry run complete. Nothing was changed.' -ForegroundColor Yellow
} else {
  Write-Host ("Uninstall complete. removed=" + $script:Removed + " failed=" + $script:Failed) -ForegroundColor White
  Write-Host 'Kept: Node.js, Antigravity, OpenCode Desktop, and DEX Terminal (unless -RemoveTerminal).' -ForegroundColor DarkGray
}
if ($script:Failed -gt 0) { exit 1 } else { exit 0 }
