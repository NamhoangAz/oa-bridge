#requires -Version 5.1
<#
  oa-bridge verifier (Windows 10/11, PowerShell 5.1+).
  Static checks always run. Live checks run when the stack is up (bridge 24210 listening);
  otherwise they are reported as SKIP so the script stays useful with apps closed.
  With -Chat it sends one real request through the bridge and one through the agy-byom
  gateway and prints both answers.

  Usage:
    powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1 -Chat
#>
[CmdletBinding()]
param(
  [string]$InstallDir = (Join-Path $env:USERPROFILE 'oa-bridge'),
  [switch]$Chat
)

$ErrorActionPreference = 'Continue'
$script:Pass = 0
$script:Fail = 0
$script:Skip = 0

function Pass([string]$m) { $script:Pass++; Write-Host "  [PASS] $m" -ForegroundColor Green }
function Fail([string]$m) { $script:Fail++; Write-Host "  [FAIL] $m" -ForegroundColor Red }
function Skip([string]$m) { $script:Skip++; Write-Host "  [SKIP] $m" -ForegroundColor DarkGray }
function Warn([string]$m) { Write-Host "  [warn] $m" -ForegroundColor Yellow }
function Section([string]$m) { Write-Host ""; Write-Host "== $m ==" -ForegroundColor Cyan }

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

function Curl-Get([string]$url, [int]$timeoutSec = 10) {
  $out = & curl.exe -s --noproxy '*' --max-time $timeoutSec $url 2>$null
  return ($out -join "`n").Trim()
}

function Curl-PostFile([string]$url, [string]$bodyPath, [int]$timeoutSec = 180) {
  $out = & curl.exe -s --noproxy '*' --max-time $timeoutSec -o - -w "`n%{http_code}" -H 'content-type: application/json' --data-binary "@$bodyPath" $url 2>$null
  $text = ($out -join "`n")
  $idx = $text.LastIndexOf("`n")
  $code = 0
  $body = $text
  if ($idx -ge 0) {
    $code = [int]$text.Substring($idx + 1).Trim()
    $body = $text.Substring(0, $idx)
  }
  return @{ Code = $code; Body = $body }
}

$Utf8 = New-Object System.Text.UTF8Encoding($false)

Write-Host ''
Write-Host 'oa-bridge verifier' -ForegroundColor White
Write-Host "Runtime dir: $InstallDir"

# ------------------------------------------------------------------ static checks

Section 'Static install checks'

$nodeCmd = Get-Command node.exe -ErrorAction SilentlyContinue
if ($nodeCmd) {
  $nodeVer = (& $nodeCmd.Source -v) 2>$null
  if ($nodeVer -match '^v(\d+)\.' -and [int]$Matches[1] -ge 24) { Pass "node $nodeVer >= 24" }
  else { Fail "node version $nodeVer is below 24 (bridge.mjs requires Node >= 24)" }
} else {
  Fail 'node.exe not found in PATH'
}

$agyExe = $null
foreach ($c in @(
  (Join-Path $env:LOCALAPPDATA 'Programs\antigravity\Antigravity.exe'),
  (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity\Antigravity.exe'),
  (Join-Path $env:LOCALAPPDATA 'Antigravity\Antigravity.exe'),
  (Join-Path $env:ProgramFiles 'Antigravity\Antigravity.exe'),
  (Join-Path $env:LOCALAPPDATA 'Programs\Antigravity IDE\Antigravity IDE.exe'),
  (Join-Path $env:ProgramFiles 'Antigravity IDE\Antigravity IDE.exe')
)) { if (Test-Path -LiteralPath $c) { $agyExe = $c; break } }
if ($agyExe) { Pass "Antigravity installed: $agyExe" }
else { Fail 'Antigravity not found in any known install path (run install.ps1 to auto-install)' }

$ocExe = $null
$ocDir = $null
foreach ($c in @(
  (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\opencode-desktop.exe'),
  (Join-Path $env:LOCALAPPDATA 'Programs\ai.opencode.desktop\OpenCode.exe'),
  (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\opencode-desktop.exe'),
  (Join-Path $env:LOCALAPPDATA 'Programs\OpenCode\OpenCode.exe'),
  (Join-Path $env:LOCALAPPDATA 'OpenCode\opencode-desktop.exe'),
  (Join-Path $env:LOCALAPPDATA 'OpenCode\OpenCode.exe'),
  (Join-Path $env:ProgramFiles 'OpenCode\opencode-desktop.exe'),
  (Join-Path $env:ProgramFiles 'OpenCode\OpenCode.exe')
)) { if (Test-Path -LiteralPath $c) { $ocExe = $c; $ocDir = Split-Path -Parent $c; break } }
if ($ocExe) { Pass "OpenCode Desktop installed: $ocExe" }
else { Fail 'OpenCode Desktop not found in any known install path (run install.ps1 to auto-install)' }
if ($ocDir) {
  $yml = Join-Path $ocDir 'resources\app-update.yml'
  if ((Test-Path -LiteralPath $yml) -and ((Get-Content -LiteralPath $yml -Raw -ErrorAction SilentlyContinue) -match 'opencode-updates-frozen')) {
    Pass 'OpenCode updater frozen on dead feed'
  } else {
    Warn "OpenCode updater not frozen (app-update.yml missing or live feed): $yml"
  }
  $cliVer = Join-Path $ocDir 'resources\opencode-cli.version'
  if (Test-Path -LiteralPath $cliVer) { Pass "OpenCode bundled CLI version $((Get-Content -LiteralPath $cliVer -Raw).Trim())" }
}

foreach ($f in @('bridge.mjs', 'run-bridge-hidden.cmd', 'oa-session.exe', 'oa-session.cs', 'config.json')) {
  if (Test-Path -LiteralPath (Join-Path $InstallDir $f)) { Pass "runtime file: $f" }
  else { Fail "missing runtime file: $(Join-Path $InstallDir $f)" }
}

$cfgPath = Join-Path $InstallDir 'config.json'
if (Test-Path -LiteralPath $cfgPath) {
  try {
    $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($cfg.port -eq 24210) { Pass 'bridge config port 24210' } else { Fail "bridge config port is $($cfg.port), expected 24210" }
    if ($cfg.providerID -eq 'opencode' -and $cfg.modelID -eq 'deepseek-v4.1-flash-free') { Pass 'bridge config target opencode/deepseek-v4.1-flash-free' }
    else { Fail "bridge config target is $($cfg.providerID)/$($cfg.modelID)" }
    if ($cfg.agent -eq 'llm-bridge') { Pass 'bridge config agent llm-bridge' } else { Fail "bridge config agent is $($cfg.agent)" }
    if ($cfg.skillRead -and $cfg.skillRead.enabled) {
      if (Test-Path -LiteralPath $cfg.skillRead.path) { Pass "skillRead enabled -> $($cfg.skillRead.path)" }
      else { Fail "skillRead enabled but path missing: $($cfg.skillRead.path)" }
    } else {
      Pass 'skillRead disabled'
    }
    if ($cfg.fallback -and $cfg.fallback.enabled) { Warn 'bridge fallback is enabled (expected disabled)' }
    else { Pass 'bridge fallback disabled' }
  } catch {
    Fail "config.json is not valid JSON: $($_.Exception.Message)"
  }
}

$agentPath = Join-Path $env:USERPROFILE '.config\opencode\agents\llm-bridge.md'
if (Test-Path -LiteralPath $agentPath) {
  $agentText = Get-Content -LiteralPath $agentPath -Raw -Encoding UTF8
  if ($agentText -match '(?m)action:\s*"\*"') {
    Fail 'llm-bridge.md has a wildcard permission (deny-all causes empty tool list -> fake 429 FreeUsageLimitError). Restore the kit copy.'
  } elseif ($agentText -match 'effect:\s*deny') {
    Pass 'llm-bridge.md present with partial tool deny (no wildcard deny)'
  } else {
    Warn 'llm-bridge.md present but no deny rules found'
  }
} else {
  Fail "missing agent: $agentPath"
}

$pluginDir = Join-Path $env:USERPROFILE '.config\opencode\plugins\unlimitedcode'
foreach ($f in @('server.ts', 'tui.tsx', 'gui-experimental.js')) {
  if (Test-Path -LiteralPath (Join-Path $pluginDir $f)) { Pass "unlimitedcode plugin: $f" }
  else { Fail "missing unlimitedcode plugin file: $(Join-Path $pluginDir $f)" }
}

$ucExe = Join-Path $env:LOCALAPPDATA 'UnlimitedCode\unlimitedcode.exe'
if (Test-Path -LiteralPath $ucExe) {
  Pass "UnlimitedCode binary: $ucExe"
  $ucVer = (& $ucExe --version 2>$null | Select-Object -First 1)
  if ($ucVer) { $ucVer = ([string]$ucVer).Trim() }
  if ($ucVer -eq '0.3.6') { Pass "UnlimitedCode version $ucVer" }
  elseif ($ucVer) { Warn "UnlimitedCode version is '$ucVer' (kit ships 0.3.6; re-run install.ps1 to update)" }
  else { Warn 'could not read UnlimitedCode --version' }
} else { Fail "missing UnlimitedCode binary: $ucExe" }

$agyBin = Join-Path $env:LOCALAPPDATA 'agy-byom\bin\agy-byom.exe'
if (Test-Path -LiteralPath $agyBin) { Pass "agy-byom binary: $agyBin" } else { Fail "missing agy-byom binary: $agyBin" }

$agyCfgPath = Join-Path $env:APPDATA 'agy-byom\config.json'
if (Test-Path -LiteralPath $agyCfgPath) {
  try {
    $acfg = Get-Content -LiteralPath $agyCfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $ocfree = @($acfg.providers) | Where-Object { $_.id -eq 'ocfree' } | Select-Object -First 1
    if ($ocfree) {
      if ($ocfree.baseUrl -eq 'http://127.0.0.1:24210/v1') { Pass 'agy-byom provider ocfree -> 127.0.0.1:24210/v1' }
      else { Fail "ocfree baseUrl is $($ocfree.baseUrl)" }
      $model = @($ocfree.models) | Where-Object { $_.id -eq 'deepseek-v4.1-flash-free' } | Select-Object -First 1
      if ($model -and $model.alias -eq 'deepseek-v4.1-flash-free') { Pass 'ocfree model alias deepseek-v4.1-flash-free' }
      elseif ($model) { Warn "ocfree alias is '$($model.alias)' (expected deepseek-v4.1-flash-free)" }
      else { Fail 'ocfree model deepseek-v4.1-flash-free missing' }
    } else {
      Fail 'agy-byom config has no ocfree provider'
    }
    if ($acfg.routing -and $acfg.routing.fallbackEnabled -eq $false) { Pass 'routing.fallbackEnabled = false' }
    else { Fail 'routing.fallbackEnabled is not false (failover could route to another provider)' }
  } catch {
    Fail "agy-byom config.json is not valid JSON: $($_.Exception.Message)"
  }
} else {
  Fail "missing agy-byom config: $agyCfgPath"
}

# CA bundle + HKCU env (agy-byom serve writes both; oa-session.exe rebuilds the bundle and
# re-applies the env on every Antigravity start if agy-byom did not)
$certDir = Join-Path $env:APPDATA 'agy-byom\certs'
$caBundle = Join-Path $certDir 'ca-bundle.pem'
if ((Test-Path -LiteralPath $caBundle) -and ((Get-Item -LiteralPath $caBundle).Length -gt 0)) {
  Pass "CA bundle present: $caBundle ($((Get-Item -LiteralPath $caBundle).Length) bytes)"
} else {
  Fail "CA bundle missing or empty: $caBundle (open Antigravity once, or run: oa-session.exe antigravity)"
}
$caLocal = Join-Path $certDir 'ca.crt'
if (Test-Path -LiteralPath $caLocal) { Pass "agy-byom local CA: $caLocal" }
else { Warn "agy-byom local CA missing: $caLocal (written on first agy-byom serve)" }

$envExpect = [ordered]@{
  'CLOUD_CODE_URL'         = 'http://127.0.0.1:24180'
  'GOOGLE_GEMINI_BASE_URL' = 'http://127.0.0.1:24180'
  'AICODE_ENDPOINT_URL'    = 'http://127.0.0.1:24180'
  'AGY_BYOM_USER_ENV'      = 'http://127.0.0.1:24180'
  'GEMINI_API_KEY'         = 'agy-byom-local'
  'AGY_CA_CERT'            = $caBundle
  'SSL_CERT_FILE'          = $caBundle
}
foreach ($n in $envExpect.Keys) {
  $v = [Environment]::GetEnvironmentVariable($n, 'User')
  if ($v -ieq $envExpect[$n]) { Pass "HKCU $n = $v" }
  else { Fail "HKCU $n = '$v' (expected '$($envExpect[$n])')" }
}

$settingsFound = $false
$settingsSynced = $false
foreach ($s in @("$env:USERPROFILE\.gemini\antigravity\settings.json", "$env:USERPROFILE\.gemini\antigravity-cli\settings.json")) {
  if (Test-Path -LiteralPath $s) {
    $settingsFound = $true
    $st = Get-Content -LiteralPath $s -Raw -Encoding UTF8
    if ($st -match 'models/deepseek-v4\.1-flash-free') { $settingsSynced = $true }
  }
}
if (-not $settingsFound) { Warn 'Antigravity settings.json not found yet (launch Antigravity once, then run sync-antigravity)' }
elseif ($settingsSynced) { Pass 'Antigravity settings contain model deepseek-v4.1-flash-free' }
else { Fail 'Antigravity settings missing model deepseek-v4.1-flash-free (run: agy-byom.exe sync-antigravity)' }

$startup = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Startup'
foreach ($entry in @('agy-byom.vbs', 'AntigravityCustomTheme.lnk')) {
  if (Test-Path -LiteralPath (Join-Path $startup $entry)) { Fail "Startup autostart still present: $entry" }
  else { Pass "no Startup entry: $entry" }
}
$task = Get-ScheduledTask -TaskName 'OA-Bridge-Stack' -ErrorAction SilentlyContinue
if ($task) { Fail 'scheduled task OA-Bridge-Stack exists (should be removed)' } else { Pass 'no scheduled task OA-Bridge-Stack' }

# Watcher: hidden single instance from HKCU Run; starts the stack however the app was opened.
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$watchVal = ''
try { $watchVal = [string](Get-ItemProperty -LiteralPath $runKey -Name 'OaSessionWatch' -ErrorAction Stop).OaSessionWatch } catch { }
if ($watchVal -match 'oa-session\.exe"?\s+watch') { Pass "HKCU Run OaSessionWatch = $watchVal" }
else { Fail "HKCU Run OaSessionWatch missing or wrong: '$watchVal'" }
$watchers = @(Get-CimInstance Win32_Process -Filter "Name='oa-session.exe'" -ErrorAction SilentlyContinue | Where-Object { [string]$_.CommandLine -match '(?i)\swatch(\s|$)' })
if ($watchers.Count -gt 0) { Pass "watcher process running (pid $($watchers[0].ProcessId))" }
else { Warn 'watcher process not running now (starts at logon from HKCU Run OaSessionWatch; install.ps1 starts it at the end)' }

# Shortcut checks (ASCII names via WScript.Shell; non-ASCII via raw byte probe like oa-session.exe)
$ws = New-Object -ComObject WScript.Shell
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$plainDesktop = Join-Path $env:USERPROFILE 'Desktop'
$programs = [Environment]::GetFolderPath('Programs')
$expectedExe = Join-Path $InstallDir 'oa-session.exe'
$lnks = @(
  @{ Path = (Join-Path $desktop 'Antigravity.lnk'); Arg = 'antigravity' },
  @{ Path = (Join-Path $desktop 'OpenCode.lnk'); Arg = 'opencode' },
  @{ Path = (Join-Path $programs 'Antigravity.lnk'); Arg = 'antigravity' },
  @{ Path = (Join-Path $programs 'OpenCode.lnk'); Arg = 'opencode' }
)
if ($desktop -ne $plainDesktop) {
  $lnks += @{ Path = (Join-Path $plainDesktop 'Antigravity.lnk'); Arg = 'antigravity' }
  $lnks += @{ Path = (Join-Path $plainDesktop 'OpenCode.lnk'); Arg = 'opencode' }
}
foreach ($l in $lnks) {
  if (-not (Test-Path -LiteralPath $l.Path)) { Skip "shortcut missing: $($l.Path)" ; continue }
  try {
    $sc = $ws.CreateShortcut($l.Path)
    if ($sc.TargetPath -ieq $expectedExe -and $sc.Arguments -eq $l.Arg) { Pass "shortcut -> oa-session.exe $($l.Arg): $(Split-Path -Leaf $l.Path)" }
    else { Fail "shortcut wrong target: $($l.Path) -> $($sc.TargetPath) $($sc.Arguments)" }
  } catch {
    $raw = [IO.File]::ReadAllBytes($l.Path)
    $hay = [Text.Encoding]::Default.GetString($raw)
    if ($hay.IndexOf('oa-session.exe', [StringComparison]::OrdinalIgnoreCase) -ge 0) { Pass "shortcut bytes -> oa-session.exe: $(Split-Path -Leaf $l.Path)" }
    else { Fail "shortcut unreadable and not pointing at oa-session.exe: $($l.Path)" }
  }
}

$agyIdeLnk = Join-Path $programs 'Antigravity IDE\Antigravity IDE.lnk'
if (Test-Path -LiteralPath $agyIdeLnk) {
  try {
    $scIde = $ws.CreateShortcut($agyIdeLnk)
    if ($scIde.TargetPath -ieq $expectedExe) { Pass 'Antigravity IDE Start Menu shortcut -> oa-session.exe' }
    elseif ($scIde.TargetPath -match '(?i)Antigravity( IDE)?\.exe$') { Warn "Antigravity IDE shortcut points straight at $($scIde.TargetPath) (run: oa-session.exe repair)" }
    else { Skip "Antigravity IDE shortcut points elsewhere: $($scIde.TargetPath)" }
  } catch { Skip 'Antigravity IDE shortcut unreadable' }
}

# ------------------------------------------------------------------ live checks

Section 'Live stack checks'
$live = Test-Port 24210
if (-not $live) {
  Skip 'stack is stopped (bridge 24210 not listening) - open Antigravity via its shortcut to start it'
  if ($Chat) { Fail '-Chat requested but the stack is not running' }
} else {
  Pass 'bridge port 24210 open'

  $health = Curl-Get 'http://127.0.0.1:24210/health' 5
  try {
    $hj = $health | ConvertFrom-Json
    if ($hj.ok -eq $true) { Pass "bridge /health ok (agent=$($hj.agent), model=$($hj.model))" }
    else { Fail "bridge /health not ok: $health" }
    if ($hj.opencodeReachable -eq $true) { Pass 'bridge sees OpenCode service reachable' }
    else { Fail 'bridge cannot reach OpenCode service (open OpenCode once so service.json is fresh, then reopen Antigravity)' }
  } catch {
    Fail "bridge /health did not return JSON: $health"
  }

  if (Test-Port 24180) {
    $hz = Curl-Get 'http://127.0.0.1:24180/healthz' 5
    if ($hz) { Pass 'gateway 24180 listening (/healthz responded)' } else { Warn 'gateway 24180 open but /healthz returned nothing' }
    $st = & $agyBin status --json 2>$null
    try {
      $sj = ($st -join "`n") | ConvertFrom-Json
      if ($sj.ok -eq $true -or (-not $sj.error -and ($sj.endpoint -or $sj.uptimesec))) {
        Pass "agy-byom status ok (endpoint $($sj.endpoint))"
      } else {
        Fail "agy-byom status not ok: $($sj.error)"
      }
    } catch { Warn 'could not parse agy-byom status --json' }
  } else {
    Fail 'gateway 24180 not listening'
  }

  if (Test-Port 42987) { Pass 'UnlimitedCode proxy port 42987 open' } else { Fail 'UnlimitedCode proxy 42987 not listening' }
  if (Test-Port 42988) { Pass 'UnlimitedCode control port 42988 open' } else { Fail 'UnlimitedCode control 42988 not listening' }
  $ucl = & $ucExe status --json 2>$null
  try {
    $uj = ($ucl -join "`n") | ConvertFrom-Json
    if ($uj.listen -eq '127.0.0.1:42987' -and $uj.control -eq '127.0.0.1:42988') {
      Pass "UnlimitedCode status: egress=$($uj.egress.mode), hopEnabled=$($uj.hop_enabled), hops=$($uj.hop.count)"
    } else {
      Fail "UnlimitedCode status unexpected: $($uj | ConvertTo-Json -Depth 4 -Compress)"
    }
  } catch { Warn 'could not parse unlimitedcode status --json' }

  $svcFile = Join-Path $env:USERPROFILE '.local\state\opencode\service.json'
  if (Test-Path -LiteralPath $svcFile) {
    try {
      $svc = Get-Content -LiteralPath $svcFile -Raw -Encoding UTF8 | ConvertFrom-Json
      $pair = 'opencode:' + $svc.password
      $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($pair))
      $code = (& curl.exe -s --noproxy '*' --max-time 5 -o NUL -w '%{http_code}' -H "Authorization: Basic $b64" ($svc.url.TrimEnd('/') + '/api/info') 2>$null) -join ''
      if ($code.Trim() -eq '200') { Pass "OpenCode service /api/info 200 at $($svc.url) (pid $($svc.pid))" }
      else { Fail "OpenCode service /api/info returned $code" }
    } catch { Fail "service.json unreadable: $($_.Exception.Message)" }
  } else {
    Fail "missing service.json: $svcFile"
  }

  if ($Chat) {
    Section 'Live chat round-trip (-Chat)'
    $bodyPath = Join-Path $env:TEMP ('oa-verify-chat-' + [guid]::NewGuid().ToString('N') + '.json')
    [IO.File]::WriteAllText($bodyPath, '{"model":"deepseek-v4.1-flash-free","messages":[{"role":"user","content":"Say only: pong"}],"stream":false}', $Utf8)
    $r1 = Curl-PostFile 'http://127.0.0.1:24210/v1/chat/completions' $bodyPath 240
    if ($r1.Code -eq 200) {
      try {
        $j1 = $r1.Body | ConvertFrom-Json
        $reply = $j1.choices[0].message.content
        if ($reply) { Pass "bridge chat 200: $($reply.Trim())" } else { Fail "bridge chat 200 but empty content: $($r1.Body)" }
      } catch { Fail "bridge chat 200 but unparseable body: $($r1.Body)" }
    } else {
      Fail "bridge chat HTTP $($r1.Code): $($r1.Body)"
    }

    [IO.File]::WriteAllText($bodyPath, '{"contents":[{"role":"user","parts":[{"text":"Say only: pong"}]}]}', $Utf8)
    $r2 = Curl-PostFile 'http://127.0.0.1:24180/v1beta/models/deepseek-v4.1-flash-free:generateContent' $bodyPath 240
    if ($r2.Code -eq 200) {
      try {
        $j2 = $r2.Body | ConvertFrom-Json
        $txt = $j2.candidates[0].content.parts[0].text
        if ($j2.modelVersion -match 'deepseek') { Pass "gateway chat 200 modelVersion=$($j2.modelVersion): $txt" }
        else { Fail "gateway answered with wrong modelVersion=$($j2.modelVersion) (fallback leaked?)" }
      } catch { Fail "gateway 200 but unparseable body: $($r2.Body)" }
    } else {
      Fail "gateway chat HTTP $($r2.Code): $($r2.Body)"
    }
    Remove-Item -LiteralPath $bodyPath -Force -ErrorAction SilentlyContinue
  }
}

Write-Host ''
Write-Host ("Summary: PASS=$($script:Pass) FAIL=$($script:Fail) SKIP=$($script:Skip)") -ForegroundColor White
if ($script:Fail -gt 0) { exit 1 } else { exit 0 }
