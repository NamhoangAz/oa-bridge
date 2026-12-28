# oa-bridge — Antigravity chạy DeepSeek V4.1 Flash free của OpenCode, xoay IP bằng UnlimitedCode

Bộ cài Windows tự động dựng lại **toàn bộ** đường đi: cài sẵn Node.js 24, Google Antigravity và OpenCode Desktop 2.2.7 nếu máy còn thiếu, cấu hình gateway + bridge + agent + plugin, rồi gắn vòng đời stack vào shortcut Antigravity/OpenCode.

```
Antigravity (model: deepseek-v4.1-flash-free)
  -> agy-byom gateway          127.0.0.1:24180   (provider ocfree, fallbackEnabled=false)
    -> oa-bridge               127.0.0.1:24210/v1 (bridge.mjs, OpenAI-compatible)
      -> OpenCode local service                    (URL/password đọc từ ~/.local/state/opencode/service.json)
        -> session tạm, agent "llm-bridge"
          -> opencode/deepseek-v4.1-flash-free
            -> HTTPS_PROXY http://r<epoch>@127.0.0.1:42987  (UnlimitedCode daemon)
              -> MASQUE pool (Cloudflare WARP, IPv6 /64, tự rotate khi 429)
```

Kèm theo là `oa-session.exe` — lifecycle host: **mở Antigravity là tự bật đủ stack; đóng app là tắt phần stack của app đó** (mở Antigravity + OpenCode cùng lúc thì đóng một app không cắt app kia). **Không Startup, không scheduled task, không watchdog** — không có gì chạy nền khi hai app đóng.

## DEX Terminal — 1 file `.exe`, bấm 1 phát (v1.1.0)

`DEX-Terminal.exe` (release `v1.1.0`, 3.9 MB, build từ 4 file `DEX-*.cs` bằng `csc.exe` có sẵn của Windows) gộp toàn bộ kit thành **một chương trình console duy nhất** — trong exe nhúng sẵn `payload.zip` gồm `install.ps1`, `verify.ps1`, `uninstall.ps1` và `files\**`; không cần tải zip, không cần cài thêm runtime nào.

```powershell
# tải từ release (hoặc dùng dist\DEX-Terminal.exe trong repo)
gh release download v1.1.0 -R NamhoangAz/oa-bridge -p DEX-Terminal.exe
.\DEX-Terminal.exe
```

- **Lần đầu** (máy chưa cài đủ runtime/agent/plugin/gateway/rotator): tự chạy **pipeline 6 bước** rồi chờ Enter để mở menu:
  1. Dừng tiến trình stack cũ (`oa-session`, Antigravity, OpenCode, `opencode-cli`, `unlimitedcode`, `magpie`, `agy-byom`, `bridge.mjs`, theme daemon)
  2. Tải & cài thứ còn thiếu (Node 24, Antigravity, OpenCode 2.2.7) + cấu hình toàn bộ stack
  3. Chặn khởi động cùng Windows (Startup + scheduled task)
  4. Shortcut `DEX Terminal.lnk` (Desktop + Start Menu) → `%LOCALAPPDATA%\DEX\DEX-Terminal.exe`
  5. Kiểm chứng (`verify.ps1`: PASS/FAIL/SKIP)
  6. Hoàn tất
- **Các lần sau** đã cài đủ: vào thẳng **menu số** (gõ số rồi Enter; nối chuỗi số để chạy liền, ví dụ `14` = cài đặt toàn bộ xong mở Antigravity):
  `[1] Cài đặt toàn bộ` · `[2] Kiểm chứng` · `[3] Dọn tiến trình` · `[4] Mở Antigravity` · `[5] Mở OpenCode` · `[6] Gỡ cài đặt` · `[7] Xem log` · `[8] Làm mới` · `[0] Thoát`
- **Home**: `%LOCALAPPDATA%\DEX` — chứa `DEX-Terminal.exe`, `payload\<version>\` (payload giải nén), `logs\dex-<timestamp>.log`, `install-dir.txt` (runtime đang dùng). Tên thư mục runtime luôn kết thúc bằng `oa-bridge`.
- **Không khởi động cùng Windows**: DEX không tạo Startup entry/task nào; ngược lại nó xoá `agy-byom.vbs`, `AntigravityCustomTheme.lnk`, shortcut `dex`+`terminal`/`oa-bridge` trong Startup và task `OA-Bridge-Stack`. Đóng app là stack tắt sạch; tiến trình con của DEX (`install/verify/uninstall.ps1`) nằm trong job object `KILL_ON_JOB_CLOSE` nên chết theo DEX; app mở bằng `[4]`/`[5]` vẫn do `oa-session.exe` quản lý vòng đời.
- **Gỡ**: menu `[6]` (hỏi `y/N`, sau đó hỏi xoá luôn DEX) hoặc `DEX-Terminal.exe --uninstall` (giữ DEX) / `--purge` (xoá luôn DEX). Vì exe đang chạy nằm trong home, phần xoá home được giao cho tiến trình `cmd` tạo qua WMI (`Win32_Process.Create`, fallback scheduled task `DEX-Terminal-Cleanup`), chạy sau khi DEX thoát ~2s để không bị job object giết và không bị khoá file.

**Cờ dòng lệnh**: `--auto`/`--install`, `--menu`, `--verify`, `--cleanup`/`--kill`, `--kill-dry`, `--uninstall`, `--purge`, `--status`, `--yes`/`-y`, `--install-dir <path>`, `--no-stop`, `--no-menu`, `--no-self-install`, `--no-shortcuts`, `--plain`, `--help`/`-h`, `--version`/`-v`. `--help` in bảng đầy đủ.

**Biến môi trường**: `DEX_HOME` (đổi home), `DEX_KILL_EXCLUDE` / `OA_KILL_EXCLUDE` (tên tiến trình không được dừng — dùng khi test trên máy đang chạy OpenCode/Antigravity), `DEX_NO_SHORTCUTS=1`, `DEX_NO_SELF_INSTALL=1`, `NO_COLOR=1`.

**Build lại**: chạy `build-dex-terminal.cmd` (hoặc `powershell -NoProfile -ExecutionPolicy Bypass -File build-dex-terminal.ps1`) → `dist\DEX-Terminal.exe` + in SHA-256. Chỉ cần Windows + .NET Framework 4.x (csc 4.0.30319).

---

## Cài một lệnh (máy Windows 10/11 64-bit, PowerShell 5.1+)

Mở **PowerShell** (không cần admin), dán:

```powershell
irm https://raw.githubusercontent.com/NamhoangAz/oa-bridge/main/bootstrap.ps1 | iex
```

Lệnh này tải repo zip về `%TEMP%`, chạy `install.ps1`; installer tự tải/cài những gì còn thiếu (Node.js 24 LTS, Antigravity, OpenCode Desktop 2.2.7 + đóng băng updater), rồi cấu hình stack và shortcut. **Đóng Antigravity và OpenCode trước khi chạy.** Truyền tham số khi cần:

```powershell
$env:OA_BOOTSTRAP_ARGS = '-InstallDir D:\tools\oa-bridge -Force'
irm https://raw.githubusercontent.com/NamhoangAz/oa-bridge/main/bootstrap.ps1 | iex
```

Cài từ bản tải về (zip/clone) thì chạy `bootstrap.ps1` hoặc thẳng `install.ps1` — xem mục 4.

> Đây là kit cá nhân, không liên kết với Google hay OpenCode. Nó dựa trên free tier `opencode/deepseek-v4.1-flash-free` và protocol service nội bộ của OpenCode Desktop **2.2.7**; upstream đổi API/quota thì kit có thể ngừng chạy cho tới khi cập nhật. Dùng theo rủi ro của bạn.

---

## 1. Bảng cổng & tiến trình

| Cổng | Tiến trình | Vai trò |
|---|---|---|
| 3425 | `%LOCALAPPDATA%\Programs\magpie\magpie.exe serve --web=127.0.0.1:3430` (tùy chọn) | Gemini Web gateway nếu máy có cài magpie; máy không cài thì bỏ qua, không ảnh hưởng đường chính |
| 24180 | `%LOCALAPPDATA%\agy-byom\bin\agy-byom.exe serve` | Gateway OpenAI-compatible cho Antigravity; `sync-antigravity` ghi danh sách model vào settings của Antigravity |
| 24210 | `node.exe bridge.mjs` | Bridge OpenAI-compatible → tạo session OpenCode tạm với agent `llm-bridge`, trả lời dạng SSE/JSON + emulates tool calls |
| 42987 | `%LOCALAPPDATA%\UnlimitedCode\unlimitedcode.exe daemon` | HTTP proxy egress; OpenCode gửi request qua đây |
| 42988 | (cùng daemon) | Control API: `/event` báo 429 để xoay IP, `/status` |
| biến đổi | OpenCode service (`opencode-cli.exe serve --service`) | Cổng do OpenCode chọn, ghi vào `~/.local/state/opencode/service.json`; bridge đọc file đó |
| — | `Antigravity.exe` | Mở bằng shortcut → `oa-session.exe antigravity` (kèm env `CLOUD_CODE_URL`, `GOOGLE_GEMINI_BASE_URL`, `AICODE_ENDPOINT_URL`, `GEMINI_API_KEY`, `AGY_CA_CERT`, `SSL_CERT_FILE`) |
| — | `opencode-desktop.exe` (OpenCode 2.6+) hoặc `OpenCode.exe` (2.2.x) | Mở bằng shortcut → `oa-session.exe opencode` |

Luồng xoay IP: OpenCode service nạp plugin `~/.config/opencode/plugins/unlimitedcode/server.ts`. Plugin đặt `HTTPS_PROXY/HTTP_PROXY=http://r<epoch>@127.0.0.1:42987` cho tiến trình service và tự spawn daemon `unlimitedcode.exe daemon --parent-pid <pid service>` nếu chưa có. Khi provider `opencode` trả 429 `FreeUsageLimitError` (hoặc `provider.free-limit`), hook `retry` gọi control `POST http://127.0.0.1:42988/event` để đổi slot MASQUE, tăng `epoch` (đổi userinfo proxy để Bun mở tunnel mới), xoá lock `free-limit` trong `%APPDATA%\ai.opencode.desktop\drafts.sqlite`. Tối đa 10 lần thử lại mỗi bước (attempt 2..11).

---

## 2. Yêu cầu máy đích

- Windows 10/11 64-bit, tài khoản người dùng thường (không cần admin). Ổ đĩa còn ~2 GB trống (OpenCode Desktop ~800 MB sau cài + installer tạm trong `%TEMP%`).
- Mạng ra Internet: `nodejs.org`, `opencode.ai`, `github.com` / `raw.githubusercontent.com`, `storage.googleapis.com`, npm registry, Google Storage của Antigravity. **UDP ra cổng 2408 tới Cloudflare** (MASQUE/WARP) để daemon có pool egress xoay IP — mạng chặn UDP 2408 thì daemon vẫn chạy nhưng không xoay được IP.
- **Tự cài khi thiếu** (mặc định, bỏ qua bằng `-NoAutoInstall`):
  - **Node.js 24 LTS** — lấy `SHASUMS256.txt` + bản `node-v*-win-x64.zip` mới nhất từ `nodejs.org/dist/latest-v24.x/`, verify SHA-256, giải nén vào `%LOCALAPPDATA%\Programs\nodejs\<node-v...-win-x64>\`, thêm vào **User PATH**. Nếu máy đã có Node >= 24 thì giữ nguyên.
  - **Google Antigravity** — đọc metadata mới nhất từ `winget show --id Google.Antigravity` (URL + SHA-256), không có winget thì dùng bản ghim **2.43.1** (`storage.googleapis.com/antigravity-public/.../Antigravity-x64.exe`, SHA-256 `51FB9863…4210`); verify SHA-256 rồi chạy `/S` (thử lại `/currentuser /S` nếu không thấy exe). Tìm exe ở mọi đường dẫn trong `Get-AgyExe` (LOCALAPPDATA/ProgramFiles, Antigravity + Antigravity IDE).
  - **OpenCode Desktop** — ghim **2.2.7**: `https://opencode.ai/files/bin/2.2.7/opencode-desktop-win-x64.exe` (267.122.264 bytes, SHA-256 `2EA501F83E627BF2B1BA2AFB5124391AB27C86B9DD5071324EA5CF8B168B7D2A`), chạy `/S` → `%LOCALAPPDATA%\Programs\ai.opencode.desktop\OpenCode.exe` + `resources\opencode-cli.exe`. Sau khi cài (hoặc nếu máy đã có sẵn OpenCode), đóng băng updater: `resources\app-update.yml` trỏ `http://127.0.0.1:9/opencode-updates-frozen`, bản gốc lưu ở `app-update.yml.original`. Đổi bản ghim bằng `-OpenCodeVersion <x.y.z>` (không có SHA pin cho bản lạ → chỉ cảnh báo).
  - **agy-byom** (nếu `%LOCALAPPDATA%\agy-byom\bin\agy-byom.exe` chưa có) — `npx -y agy-byom@latest install --no-restart` (dùng Node 24 vừa cài).
- `.NET Framework 4.x` (có sẵn trên Windows 10/11) — chỉ cần nếu muốn build lại `oa-session.exe` từ `oa-session.cs`.

Trước khi chạy `install.ps1`: **đóng Antigravity và OpenCode** (installer từ chối nếu `Antigravity`, `Antigravity IDE`, `OpenCode`, `opencode-desktop`, `opencode-cli`, `unlimitedcode`, `magpie`, `magpie-bun` hoặc `agy-byom` đang chạy — kiểm tra lại sau khi auto-install vì installer app có thể để lại tiến trình nền). Riêng `DEX-Terminal.exe` / `install.ps1 -StopRunningApps` tự dừng các tiến trình đó trước (trừ tên nằm trong `DEX_KILL_EXCLUDE`).

---

## 3. Nội dung bộ kit

```
oa-bridge\  (repo root)
  bootstrap.ps1                      tải repo zip + gọi install.ps1 (dùng cho cài 1 lệnh irm | iex)
  install.ps1                        cài đặt + auto-install Node/Antigravity/OpenCode (idempotent, tự backup)
  uninstall.ps1                      gỡ stack (tuỳ chọn -RemoveTerminal xoá luôn DEX Terminal)
  verify.ps1                         kiểm chứng tĩnh + live (-Chat)
  DEX-UI.cs / DEX-Core.cs / DEX-Pipeline.cs / DEX-Main.cs   nguồn DEX Terminal (C# 5, partial class Dex)
  build-dex-terminal.ps1 / .cmd      build dist\DEX-Terminal.exe (nhúng payload.zip bằng csc.exe)
  dist\DEX-Terminal.exe              thành phẩm 1 file (3.945.984 bytes ở v1.1.0)
  README.md                          tài liệu này
  LICENSE                            MIT
  MANIFEST.sha256.txt                SHA-256 mọi file trong kit
  files\
    bridge.mjs                       bridge OpenAI-compatible (Node >= 24, không dependency ngoài; có sanitize skill catalog)
    run-bridge-hidden.cmd            launcher ẩn oa-session.exe gọi
    start-bridge.cmd                 chạy bridge thủ công
    retry-opencode.cmd               xoá cooldown bridge (POST /cooldown/clear)
    oa-session.cs                    nguồn C# của lifecycle host (portable + magpie + guard 2 chiều)
    oa-session.exe                   bản build từ oa-session.cs (csc .NET 4.x, 28.160 bytes)
    build-oa-session.cmd             build lại oa-session.exe bằng csc có sẵn của Windows
    llm-bridge.md                    agent OpenCode cho bridge (partial deny — xem 8.3)
    config.template.json             mẫu config bridge (skillRead tắt sẵn)
    agy-byom-ocfree.config.sample.json  mẫu config agy-byom chỉ có provider ocfree
    unlimitedcode\
      unlimitedcode.exe              daemon + CLI v0.3.6 (Go 1.25.14, windows/amd64, 9.397.760 bytes)
      plugin\
        server.ts                    plugin OpenCode: proxy env, spawn daemon, retry/rotate
        tui.tsx                      UI plugin
        gui-experimental.js          phần GUI thử nghiệm của plugin
```

---

## 4. Cài đặt

### Cách 1 — một lệnh từ GitHub (khuyến nghị)

```powershell
irm https://raw.githubusercontent.com/NamhoangAz/oa-bridge/main/bootstrap.ps1 | iex
```

`bootstrap.ps1` tải `https://github.com/NamhoangAz/oa-bridge/archive/refs/heads/main.zip` vào `%TEMP%`, giải nén, rồi chạy `powershell.exe -NoProfile -ExecutionPolicy Bypass -File <kit>\install.ps1`. Tham số truyền qua biến môi trường `$env:OA_BOOTSTRAP_ARGS = '-InstallDir D:\tools\oa-bridge -Force'`.

### Cách 2 — tải zip/clone rồi chạy `bootstrap.ps1` (có tham số)

```powershell
irm https://github.com/NamhoangAz/oa-bridge/archive/refs/heads/main.zip -OutFile oa-bridge.zip
Expand-Archive .\oa-bridge.zip -DestinationPath .
cd .\oa-bridge-main
powershell -NoProfile -ExecutionPolicy Bypass -File .\bootstrap.ps1 -InstallDir D:\tools\oa-bridge
```

### Cách 3 — gọi thẳng `install.ps1`

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```

Mặc định cài vào `%USERPROFILE%\oa-bridge`. Đính kèm release: `gh release download -R NamhoangAz/oa-bridge -p oa-bridge-portable-setup.zip` (hoặc trang Releases trên GitHub).

### Tùy chọn

| Tham số | Ý nghĩa |
|---|---|
| `-InstallDir <path>` | Thư mục runtime. **Phần lá phải đúng tên `oa-bridge`** (vì `oa-session.exe` lọc tiến trình bridge theo chuỗi `oa-bridge\bridge.mjs`); nếu không, installer tự nối thêm `\oa-bridge` |
| `-NoAutoInstall` | Bỏ bước tự cài Node.js 24 / Antigravity / OpenCode Desktop (máy đã có đủ hoặc mạng bị chặn, dùng `-SkipAppCheck` kèm theo nếu thiếu app) |
| `-OpenCodeVersion <x.y.z>` | Bản OpenCode Desktop sẽ cài khi máy chưa có (mặc định `2.2.7`, bản đã kiểm chứng, có SHA-256 pin) |
| `-SkillReadPath <path tới SKILL.md>` | Bật `skillRead` của bridge (đọc skill trước mỗi hội thoại mới). Không truyền = tắt (`enabled=false`) |
| `-SkipAgyByom` | Không cài/không chạy agy-byom (nếu đã cài sẵn và tự cấu hình) |
| `-SkipShortcuts` | Không chạy `oa-session.exe repair` |
| `-SkipAppCheck` | Không bắt lỗi khi thiếu Antigravity/OpenCode |
| `-SkipUserEnv` | Không ghi biến môi trường HKCU |
| `-Force` | Ghi đè `config.json` cũ từ template (mặc định giữ lại config cũ khi cài lại) |
| `-StopRunningApps` | Tự dừng tiến trình stack đang chạy trước khi cài (`oa-session`, Antigravity, OpenCode, `opencode-cli`, `unlimitedcode`, `magpie`, `agy-byom`, `bridge.mjs`, theme daemon) thay vì từ chối; tôn trọng `DEX_KILL_EXCLUDE` / `OA_KILL_EXCLUDE`. DEX Terminal dùng cờ này ở bước 1 pipeline |

Ví dụ:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -InstallDir D:\tools\oa-bridge -SkillReadPath "C:\Users\me\.gemini\config\skills\ponytail\SKILL.md"
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -NoAutoInstall -SkipAppCheck
```

Lần đầu chạy trên máy trắng, installer tải: OpenCode Desktop 2.2.7 (~267 MB) hoặc Antigravity (~196 MB) nếu thiếu, Node zip (~30 MB) nếu thiếu, `agy-byom` qua npm, và toàn bộ diễn ra trong cửa sổ PowerShell duy nhất (các file tải nằm trong `%TEMP%\oa-bridge-install-*`, tự xoá cuối lệnh; installer được lưu bởi `bootstrap.ps1` rồi xoá luôn).

---

## 5. Installer làm gì (theo thứ tự)

1. **Từ chối nếu app đang chạy**: `Antigravity`, `Antigravity IDE`, `OpenCode`, `opencode-desktop`, `opencode-cli`, `unlimitedcode`, `magpie`, `magpie-bun`, `agy-byom` — phải đóng trước để không đụng file đang khoá.
2. **Auto-install điều kiện thiếu** (bỏ qua bằng `-NoAutoInstall`) — mỗi bước tự bỏ qua nếu đã có:
   - `Ensure-Node`: nếu không có `node.exe` >= 24 → tải `SHASUMS256.txt` + `node-v24.x-win-x64.zip` từ `nodejs.org/dist/latest-v24.x/`, verify SHA-256, giải nén `%LOCALAPPDATA%\Programs\nodejs\<node-v...-win-x64>\`, thêm vào User PATH (và PATH tiến trình hiện tại để `npx` chạy ngay).
   - `Ensure-Antigravity`: nếu chưa có `Antigravity.exe` → metadata từ `winget show --id Google.Antigravity` hoặc bản ghim 2.43.1, tải + verify SHA-256, chạy `/S` (fallback `/currentuser /S`), chờ exe xuất hiện.
   - `Ensure-OpenCode`: nếu chưa có OpenCode Desktop → tải bản ghim `2.2.7` (verify SHA-256), chạy `/S`, chờ `OpenCode.exe`; sau đó (kể cả khi máy đã có sẵn OpenCode) đóng băng updater: `resources\app-update.yml` → feed chết `http://127.0.0.1:9/opencode-updates-frozen`, backup bản gốc `app-update.yml.original`.
   - Kiểm tra lại app đang chạy lần nữa (installer có thể để lại tiến trình nền).
3. **Preflight**: `node.exe` >= 24, tìm Antigravity (`Get-AgyExe`) / OpenCode (`Get-OcExe` — `opencode-desktop.exe` hoặc `OpenCode.exe`), tìm `opencode-cli.exe` (chỉ cảnh báo nếu chưa có).
4. Tạo `%USERPROFILE%\oa-bridge\_backup-<yyyyMMdd-HHmmss>\` — mọi file bị thay đều được copy vào đây trước (kèm `hkcu-env.json` lưu giá trị biến môi trường cũ).
5. Copy runtime: `bridge.mjs`, `run-bridge-hidden.cmd`, `start-bridge.cmd`, `retry-opencode.cmd`, `oa-session.cs`, `oa-session.exe`, `build-oa-session.cmd` vào `%USERPROFILE%\oa-bridge` (file giống hệt thì bỏ qua — idempotent).
6. Sinh `%USERPROFILE%\oa-bridge\config.json` từ template; nếu `config.json` đã có thì giữ nguyên (cập nhật `skillRead` nếu có `-SkillReadPath`). Mặc định `skillRead.enabled=false`.
7. Copy agent `llm-bridge.md` vào `%USERPROFILE%\.config\opencode\agents\llm-bridge.md`.
8. Copy `unlimitedcode.exe` vào `%LOCALAPPDATA%\UnlimitedCode\unlimitedcode.exe` (không copy `control.token`, `masque\`, `logs\` — daemon tự sinh trên máy mới), copy 3 file plugin vào `%USERPROFILE%\.config\opencode\plugins\unlimitedcode\`.
9. **agy-byom**: nếu chưa có binary → chạy `npx -y agy-byom@latest install --no-restart` (tải binary về `%LOCALAPPDATA%\agy-byom\bin\agy-byom.exe`, tạo config vault, tạo certs, ghi Startup `agy-byom.vbs`, bật gateway). Nếu binary đã có → chạy `agy-byom.exe install --sync` để đồng bộ plugin/settings.
10. **Tắt autostart**: nếu có `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\agy-byom.vbs` hoặc `AntigravityCustomTheme.lnk` → move vào backup rồi xoá. Xoá scheduled task `OA-Bridge-Stack` nếu tồn tại. (Stack chỉ được bật bởi `oa-session.exe` khi mở app.)
11. **Merge config agy-byom** `%APPDATA%\agy-byom\config.json`:
    - Chưa có file → chép từ `files\agy-byom-ocfree.config.sample.json`.
    - Đã có → thay/thêm provider `ocfree` (baseUrl `http://127.0.0.1:24210/v1`, `auth: none`, model `deepseek-v4.1-flash-free` alias đúng `deepseek-v4.1-flash-free`, `reasoning: true`, thinking `anthropic-adaptive` efforts `low/high/max` default `high`, `preserveReasoning: true`); **xoá model trùng alias `deepseek-v4.1-flash-free` khỏi provider khác** (agy-byom từ chối config nếu 2 provider cùng alias — provider nào hết model thì bị bỏ); giữ nguyên các provider khác (ví dụ `deepseek`); đặt `routing.defaultModel`, `backgroundModel`, `multimodalModel`, `tierMap.*` về `ocfree/deepseek-v4.1-flash-free`; đặt `routing.fallbackEnabled=false`, `routing.fallbackOrder=[]`; xoá `server.proxyUrl` cũ (nếu có) để gateway gọi thẳng bridge nội bộ; ghi `updatedAt`.
12. Dừng gateway cũ (nếu có) → bật `agy-byom.exe serve` → chờ 24180 → chạy `agy-byom.exe sync-antigravity` (ghi `customModelsConfig.customModels` vào `~/.gemini/antigravity/settings.json` và `~/.gemini/antigravity-cli/settings.json`) → **dừng gateway** để không còn tiến trình nền.
13. Ghi biến môi trường HKCU (nếu không `-SkipUserEnv`): `CLOUD_CODE_URL`, `GOOGLE_GEMINI_BASE_URL`, `AICODE_ENDPOINT_URL`, `AGY_BYOM_USER_ENV` = `http://127.0.0.1:24180`; `GEMINI_API_KEY=agy-byom-local`; `AGY_CA_CERT`, `SSL_CERT_FILE` = `%APPDATA%\agy-byom\certs\ca-bundle.pem` (nếu cert đã có). `oa-session.exe` cũng tự set các biến này trực tiếp cho tiến trình Antigravity nên HKCU chỉ là lớp phụ.
14. Chạy `oa-session.exe repair` để trỏ mọi shortcut (Desktop thường + OneDrive Desktop, Start Menu `Antigravity.lnk`, `OpenCode.lnk`, `OpenCode\Mở OpenCode.lnk`) vào `oa-session.exe` và đặt ReadOnly.

Kết thúc: không có tiến trình nào của stack chạy nền. Mở Antigravity bằng shortcut để bật.

---

## 6. Kiểm chứng

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1
# gửi thật 1 request qua bridge + 1 request qua gateway (cần stack đang chạy):
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1 -Chat
```

- **Kiểm tra tĩnh** (luôn chạy): node >= 24; **Antigravity đã cài**; **OpenCode Desktop đã cài** + **updater đã đóng băng** (`opencode-updates-frozen`) + bản CLI bundled (`resources\opencode-cli.version`); đủ file runtime; `config.json` đúng port/model/agent/fallback tắt; `llm-bridge.md` có partial deny và **không** có wildcard `action: "*"`; đủ file plugin; có binary UnlimitedCode + agy-byom; config agy-byom có `ocfree` đúng baseUrl/alias và `fallbackEnabled=false`; settings Antigravity có `models/deepseek-v4.1-flash-free`; không còn `agy-byom.vbs`/`AntigravityCustomTheme.lnk` trong Startup; không còn task `OA-Bridge-Stack`; shortcut trỏ `oa-session.exe` đúng đối số.
- **Kiểm tra live** (chỉ khi cổng 24210 mở): `/health` của bridge (`ok:true`, `opencodeReachable:true`), gateway 24180 + `/healthz` + `agy-byom status --json`, cổng 42987/42988 + `unlimitedcode status --json`, OpenCode service `/api/info` 200 bằng Basic auth `opencode:<password>` đọc từ `service.json`.
- `-Chat`: một request `POST /v1/chat/completions` tới bridge (`"Say only: pong"`) và một request `POST /v1beta/models/deepseek-v4.1-flash-free:generateContent` tới gateway; kiểm tra HTTP 200 và `modelVersion` chứa `deepseek` (nếu ra model khác nghĩa là fallback lọt).

Test tay nhanh:

```powershell
# bridge health + chat
curl.exe -s --noproxy '*' http://127.0.0.1:24210/health
curl.exe -s --noproxy '*' -H "content-type: application/json" --data-binary '{\"model\":\"deepseek-v4.1-flash-free\",\"messages\":[{\"role\":\"user\",\"content\":\"Say only: pong\"}],\"stream\":false}' http://127.0.0.1:24210/v1/chat/completions

# gateway (đường Antigravity)
curl.exe -s --noproxy '*' -H "content-type: application/json" --data-binary '{\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"Say only: pong\"}]}]}' http://127.0.0.1:24180/v1beta/models/deepseek-v4.1-flash-free:generateContent

# trạng thái daemon xoay IP / gateway
& "$env:LOCALAPPDATA\UnlimitedCode\unlimitedcode.exe" status --json
& "$env:LOCALAPPDATA\agy-byom\bin\agy-byom.exe" status --json
```

Kỳ vọng: bridge 200 trong vài giây; gateway trả `modelVersion: ocfree/deepseek-v4.1-flash-free`; `unlimitedcode status` có `egress.mode=masque`, `hop.enabled=true`; không có `429 FreeUsageLimitError`, không có `openai/auto`/gemma.

---

## 7. Vòng đời tiến trình — `oa-session.exe`

Nguồn: `oa-session.cs` — hợp nhất bản máy gốc (magpie 3425 tùy chọn, `OpenCode.exe.lnk` routing, guard OpenCode-đang-mở) với bản portable (**dò nhiều đường dẫn cài Antigravity/OpenCode**, hỗ trợ cả `opencode-desktop.exe` lẫn `OpenCode.exe` cũ, tìm `node.exe` trên PATH cho theme daemon, tên tiến trình OpenCode theo file exe tìm được, `FindOpencodeCli` nhiều candidate + `%APPDATA%\ai.opencode.desktop\cli\**`). Build lại: chạy `files\build-oa-session.cmd` (dùng `csc.exe` của .NET Framework 4.x có sẵn trong Windows).

Các chế độ: `oa-session.exe antigravity` | `opencode` | `cleanup` | `repair`.

### Mở Antigravity (`antigravity`)

1. `EnsureShortcuts(false)` — sửa mọi shortcut về `oa-session.exe` (ReadOnly).
2. Nếu Antigravity đang chạy sẵn (mở bằng đường khác): nhận nuôi, gọi `EnsureStackReady()` bật bù stack, rồi vẫn dọn khi app đóng.
3. `EnsureStackReady()` theo thứ tự:
   1. **Magpie** (tùy chọn) `%LOCALAPPDATA%\Programs\magpie\magpie.exe serve --web=127.0.0.1:3430` → chờ 3425 (tối đa 30s). Máy không cài magpie thì chỉ ghi log `magpie binary missing` rồi đi tiếp — stack vẫn lên bằng đường OpenCode free.
   2. Gateway `agy-byom.exe serve` → chờ 24180 (tối đa 7,5s).
   3. OpenCode service `opencode-cli.exe serve --service` → chờ `/api/info` 200 (tối đa 20s). `opencode-cli.exe` được tìm trong `%APPDATA%\ai.opencode.desktop\cli\**\opencode-cli.exe` (bản mới nhất), `%LOCALAPPDATA%\Programs\ai.opencode.desktop\opencode-cli.exe` (OpenCode 2.6+), `...\resources\opencode-cli.exe` (2.2.x), hoặc `Programs\OpenCode\...`.
   4. UnlimitedCode 42987: chờ plugin của service tự spawn (6s); nếu chưa lên thì tự spawn `unlimitedcode.exe daemon --parent-pid <pid service>`.
   5. Bridge: chạy `run-bridge-hidden.cmd` → chờ 24210 và `/health` có `"ok":true`.
   6. Theme daemon `%USERPROFILE%\antigravity-custom-theme-mod\daemon\theme_daemon.js` (nếu tồn tại — tùy chọn, máy mới không có thì bỏ qua).
4. Mở `Antigravity.exe --remote-debugging-port=0` với working dir riêng và env:
   `CLOUD_CODE_URL=http://127.0.0.1:24180`, `GOOGLE_GEMINI_BASE_URL=http://127.0.0.1:24180`, `AICODE_ENDPOINT_URL=http://127.0.0.1:24180`, `GEMINI_API_KEY=agy-byom-local` (nếu chưa set), `AGY_CA_CERT` + `SSL_CERT_FILE=%APPDATA%\agy-byom\certs\ca-bundle.pem` (nếu cert tồn tại).
5. Thread guard 2,5s: mỗi lần Antigravity tự tạo lại shortcut trỏ thẳng exe → sửa lại về `oa-session.exe`.
6. Khi Antigravity thoát → chờ 1,2s → `StopEverything()`.

### Mở OpenCode (`opencode`)

Sửa shortcut, mở/nhận nuôi `opencode-desktop.exe` (hoặc `OpenCode.exe` bản cũ — tên tiến trình lấy từ file exe tìm được), chỉ chờ tới khi app đóng rồi `StopEverything()`. (OpenCode Desktop tự spawn service + UnlimitedCode.)

### Đóng app → tắt phần stack của app đó (`StopEverything`)

Guard 2 chiều: `AnyAntigravity()` và `AnyOpenCode()` (dò `OpenCode`, `opencode-desktop` hoặc tên exe tìm được). **Một app đóng không cắt phiên app kia đang mở**; khi cả hai đóng thì không còn tiến trình nào của stack.

| Nhóm | Khi nào | Tiến trình / dấu hiệu (kill cả cây con) |
|---|---|---|
| gateway | Antigravity đóng | `agy-byom.exe` (mọi tiến trình) |
| bridge | Antigravity đóng | `node.exe` chứa `oa-bridge\bridge.mjs`; `cmd.exe` chạy `run-bridge-hidden.cmd` |
| magpie | Antigravity đóng | `magpie.exe`, `magpie-bun.exe`; `bun.exe` chứa `.cache\magpie` |
| theme | Antigravity đóng | `node.exe` chứa `theme_daemon.js`, `antigravity-custom-theme-mod` |
| agy-sidecar | Antigravity đóng | `cmd.exe` chứa `agy-node.cmd`, `agy-byom` |
| OpenCode service | **cả hai** app đóng | `opencode-cli.exe` |
| MCP | **cả hai** app đóng | `node.exe` chứa `desktop-commander`, `rea.mjs`, `chrome-devtools-mcp`; `python.exe` chứa `windows-mcp`, `chrome-devtools-mcp`, `ai.opencode.desktop`, `oa-bridge`, `agy-byom` |
| xoay IP | **cả hai** app đóng | `unlimitedcode.exe` |
| shell của stack | **cả hai** app đóng | `cmd.exe` chứa `opencode`, `oa-bridge`, `agy-byom`; `pwsh.exe`/`powershell.exe` chứa `oa-bridge`, `desktop-commander`, `windows-mcp`, `rea.mjs`; `bun.exe` chứa `oa-bridge`, `opencode` |

Lý do: Antigravity gọi free model qua bridge → OpenCode service → UnlimitedCode, nên khi OpenCode app đóng nhưng Antigravity còn mở thì service/MCP/UnlimitedCode phải sống tiếp (`log: OpenCode or Antigravity still open; keeping opencode service + mcp + unlimitedcode`). Ngược lại đóng Antigravity khi OpenCode mở thì gateway/bridge/magpie chết, OpenCode tự lo service của nó. Mục nào bị bỏ qua được ghi log (`Antigravity still open; keeping gateway + bridge + magpie`).

Mutex `Local\OaSession-Antigravity` / `Local\OaSession-OpenCode` chống mở trùng host. Không có Startup entry, không scheduled task, không watchdog.

### Repair

`oa-session.exe repair` = `EnsureShortcuts(true)`. Chạy khi app vừa cài lại và ghi đè shortcut. Ghi log vào `%USERPROFILE%\oa-bridge\session.log` (chỉ ghi lúc start/stop/sửa shortcut, không polling).

> Lưu ý: `files\oa-session.exe` trong kit (28.160 bytes, build từ `files\oa-session.cs` bằng `csc.exe` 4.0.30319) đã được chạy thử ở chế độ mode lạ (exit 2, ghi `session.log`) trên máy build; chưa chạy `antigravity/opencode/repair` từ bản kit này để tránh đụng shortcut/stack đang hoạt động của máy gốc — trên máy đích `install.ps1` sẽ chạy `repair` thật, và lần mở app đầu tiên sẽ chạy thật `EnsureStackReady()` + guard 2 chiều.

---

## 8. Chi tiết cấu hình

### 8.1 `%USERPROFILE%\oa-bridge\config.json`

Bridge đọc config lúc khởi động (`bridge.mjs` gộp `config.json` trong cùng thư mục lên bộ mặc định).

```json
{
  "host": "127.0.0.1",
  "port": 24210,
  "providerID": "opencode",
  "modelID": "deepseek-v4.1-flash-free",
  "alias": "deepseek-v4.1-flash-free",
  "agent": "llm-bridge",
  "pollMs": 300,
  "maxWaitMs": 900000,
  "deleteSessions": true,
  "skillRead": {
    "enabled": false,
    "tool": "read_file",
    "path": ""
  },
  "fallback": {
    "enabled": false,
    "baseUrl": "",
    "apiKey": "",
    "model": ""
  }
}
```

- `providerID`/`modelID`: gọi qua OpenCode service với model `opencode/deepseek-v4.1-flash-free` (DeepSeek V4.1 Flash 1214 Free). Bridge chấp nhận request với model `alias`, `modelID`, hoặc `opencode/deepseek-v4.1-flash-free`.
- `agent`: agent OpenCode `llm-bridge` (xem 8.3). Bridge tạo session tạm, post toàn bộ hội thoại (gộp từ messages/tools của Antigravity vào prompt), polling session, rồi phát lại SSE/JSON + tool-call JSON.
- `fallback.enabled=false`: **bắt buộc** — nếu bật, khi 429 bridge sẽ chuyển sang `openai/auto` (FreeLLMAPI/gemma) thay vì để plugin UnlimitedCode xoay IP.
- `skillRead`: cơ chế chèn cứng 1 tool call `read_file` ở lượt đầu của hội thoại mới (khi chưa có message assistant/tool) để Antigravity đọc skill trước khi trả lời. Mặc định trong kit: tắt. Bật bằng `-SkillReadPath <đường dẫn SKILL.md thật trên máy đích>`.
- `reasoning`/thinking: bridge đọc `reasoning_effort`, `reasoning.effort`, `reasoning_effort_level` từ body gateway gửi sang, map `minimal|low → low`, `medium|high → high`, `xhigh|max|ultra → max`, truyền thành `variant` khi tạo session OpenCode (log có `variant=low|high|max`).
- Log: `%USERPROFILE%\oa-bridge\bridge.log` (request/response) và `bridge.err.log` (stderr của node).

### 8.2 `%APPDATA%\agy-byom\config.json`

Installer merge provider `ocfree` và tắt fallback; các provider khác (nếu máy đích tự thêm, ví dụ DEX `127.0.0.1:31415/v1`) được giữ nguyên.

Điểm quan trọng của block `ocfree`:

```json
{
  "id": "ocfree",
  "name": "OpenCode Free (DeepSeek V4.1 1214)",
  "enabled": true,
  "api": "openai-compatible",
  "baseUrl": "http://127.0.0.1:24210/v1",
  "auth": "none",
  "apiKey": "",
  "source": "local",
  "models": [
    {
      "id": "deepseek-v4.1-flash-free",
      "alias": "deepseek-v4.1-flash-free",
      "name": "deepseek-v4.1-flash-free",
      "enabled": true,
      "inputs": ["text", "image", "video"],
      "reasoning": true,
      "thinking": { "mode": "anthropic-adaptive", "efforts": ["low", "high", "max"], "defaultLevel": "high" },
      "contextWindow": 128000,
      "maxTokens": 32000,
      "defaultMaxOut": 16384,
      "supportsTools": true,
      "preserveReasoning": true
    }
  ]
}
```

- `routing.fallbackEnabled=false`, `routing.fallbackOrder=[]` — không failover sang provider khác khi ocfree lỗi.
- `id` của model là thứ Antigravity dùng trong URL (`gemini-api://http://127.0.0.1:24180/models/deepseek-v4.1-flash-free`), `alias` là tên router nhận. Bản gốc trên máy tham chiếu có typo `alias: deepseek-v4.1-lash-free` (thiếu chữ `f`) nhưng vẫn chạy vì Antigravity gọi theo `id`; kit đặt đúng `deepseek-v4.1-flash-free`.
- `thinking`: picker Antigravity hiện menu "Mức độ tư duy" `Thấp` (low) / `Cao` (high) / `Tối đa` (max), mặc định `high`.
- `sync-antigravity` sinh `customModelsConfig.customModels` trong `~/.gemini/antigravity/settings.json` và `~/.gemini/antigravity-cli/settings.json` dạng:
  `{"label":"deepseek-v4.1-flash-free","modelName":"gemini-api://http://127.0.0.1:24180/models/deepseek-v4.1-flash-free"}`.
- Sau khi sửa config phải restart `agy-byom serve` (đóng/mở Antigravity hoặc chạy tay) rồi `agy-byom.exe sync-antigravity`.

### 8.3 `~/.config/opencode/agents/llm-bridge.md` — KHÔNG được deny-all

Đây là bài học đã kiểm chứng nhiều lần trên máy gốc (24/12/2026): nếu agent backend có deny-all (`action:"*"` + `effect:deny`) hoặc `tools:"*":false`, OpenCode gửi request **rỗng danh sách tool**; gateway free của OpenCode trả `429 FreeUsageLimitError` trông y hệt "hết quota IP", khiến plugin UnlimitedCode xoay 10 hop vô ích.

Bảng đo thực tế (cùng model, cùng thời điểm):

| agent | cấu hình tool | kết quả |
|---|---|---|
| `v` (mặc định) | có tool | 200, 7,3s |
| `probe-open` | neutral, có tool | 200, 6,1s |
| `probe-partial-deny` | deny bash/edit/write/webfetch | 200, 5,7s |
| `llm-bridge` cũ | deny-all | 429, 37,6s, hop +10 |
| `probe-deny` | deny-all | 429, 133s, hop +9 |
| `probe-tools-false` | `tools: "*": false` | 429, 48,2s |
| `probe-deny-allow-glob` | deny-all rồi allow glob | 429, 69,6s (wildcard deny thắng) |

Bản đúng trong kit: deny từng tool nguy hiểm `bash`, `edit`, `write`, `patch`, `apply_patch`, `webfetch`, `task`, `skill`, `todowrite`, `question`; giữ tool đọc-only (`read`, `glob`, `grep`) để danh sách tool không rỗng. Prompt của agent nói rõ: nội dung giữa `===== CALLING APPLICATION SYSTEM PROMPT =====` có thẩm quyền (kể cả `<user_rules>`), phải phát tool call dạng `{"tool_calls":[...]}` khi cần; bỏ qua instruction của harness OpenCode ngoài marker.

`verify.ps1` sẽ FAIL nếu phát hiện `action: "*"` trong agent này.

### 8.4 UnlimitedCode — plugin + binary

- Binary `%LOCALAPPDATA%\UnlimitedCode\unlimitedcode.exe` (v0.3.6, Go 1.25.14, module `unlimitedcode`, windows/amd64, 9.397.760 bytes). Không tìm thấy repo phát hành công khai tương ứng bằng tìm kiếm web, nên **kit ship kèm binary** (và chỉ binary + plugin, không kèm token/state).
- Plugin `~/.config/opencode/plugins/unlimitedcode/{server.ts,tui.tsx,gui-experimental.js}` được OpenCode tự nạp khi service khởi động.
- Trạng thái/state của daemon nằm ở `%LOCALAPPDATA%\UnlimitedCode\`:
  - `control.token` (daemon tự sinh) — dùng để gọi control API.
  - `masque\slot-0.json`, `slot-1.json`, `burnt.json`, `rotations.json` — trạng thái pool WARP (máy mới tự đăng ký lại).
  - `logs\unlimitedcode.log`.
  - `config.json` (không bắt buộc — zero-config defaults).
- CLI: `unlimitedcode` (menu), `install`, `update`, `uninstall`, `status [--json]`, `rotate [--json]`, `reset`, `report`, `doctor`, `daemon --parent-pid <pid>`, `version`.

### 8.5 Biến môi trường HKCU (lớp phụ)

`CLOUD_CODE_URL`, `GOOGLE_GEMINI_BASE_URL`, `AICODE_ENDPOINT_URL`, `AGY_BYOM_USER_ENV` = `http://127.0.0.1:24180`; `GEMINI_API_KEY=agy-byom-local`; `AGY_CA_CERT`, `SSL_CERT_FILE` = `%APPDATA%\agy-byom\certs\ca-bundle.pem`.

`oa-session.exe` cũng set trực tiếp các biến này (trừ `AGY_BYOM_USER_ENV`) cho tiến trình Antigravity khi mở, nên kể cả không có HKCU thì đường đi chính vẫn đúng. Không muốn ghi HKCU thì thêm `-SkipUserEnv`.

---

## 9. UnlimitedCode & quota — chi tiết

- **Daemon**: `unlimitedcode.exe daemon --parent-pid <pid OpenCode service>` — tự thoát khi service cha chết. `oa-session.exe` cũng kill `unlimitedcode.exe` khi đóng app.
- **Egress mặc định**: `masque` (Cloudflare WARP qua HTTP/3 trên UDP 2408), `masque-pool(2)` (2 slot IPv6 /64, ví dụ colo HKG), hop bật, rotate bật. Pool nằm trong `%LOCALAPPDATA%\UnlimitedCode\masque`.
- **Proxy**: `127.0.0.1:42987`, userinfo `r<epoch>` — epoch tăng sau mỗi lần rotate để Bun/OpenCode bỏ tunnel cũ, mở tunnel mới.
- **Control**: `127.0.0.1:42988` (có `control.token`).
- **Plugin `server.ts`**:
  - Đặt `HTTPS_PROXY`/`HTTP_PROXY`/`ALL_PROXY` = `http://r<epoch>@127.0.0.1:42987`, `NO_PROXY` gồm loopback.
  - Spawn daemon nếu cổng 42987 chưa mở, detached.
  - Hook `retry`: khi lỗi `provider.free-limit` hoặc 429 `FreeUsageLimitError` trên provider `opencode`, gọi control `/event` để rotate, tối đa `MAX_ATTEMPTS=11` (attempt 2..11 — đúng số ModelRetry của OpenCode), timeout rotate 55s, xoá lock `free-limit` trong `%APPDATA%\ai.opencode.desktop\drafts.sqlite` (dùng `bun:sqlite`), đổi epoch sau mỗi lần rotate, gắn alias session mới.
  - Transport error: retry attempt <= 4, rotate từ attempt >= 3.
  - Có thể tắt/xem trạng thái qua TUI plugin (`tui.tsx`) hoặc lệnh `unlimitedcode status`.
- **Quota free của OpenCode**: bucket theo **IP/ngày**, reset **00:00 UTC = 07:00 giờ Việt Nam**. `retryAfterMs` gateway trả (60–75 phút) là giá trị ngẫu nhiên, **không phải** giờ reset. Prefix đã "đốt" hết hạn lúc 00:01 UTC (07:01 VN). Vì vậy khi `429 FreeUsageLimitError` kéo dài:
  1. Kiểm tra agent `llm-bridge.md` không deny-all (mục 8.3) trước — 429 giả rất giống 429 thật.
  2. Xem `unlimitedcode status --json`: `hop.count`, `hop.failures`, `hop.limited`; xem log `%LOCALAPPDATA%\UnlimitedCode\logs\unlimitedcode.log` có `hop start ... attempt=2..11` và `reason=provider.free-limit`.
  3. Nếu đúng hết quota theo IP: chờ 07:00 VN, hoặc đổi mạng (VPN/hotspot/4G) để có IP mới, hoặc `unlimitedcode rotate`.
- **Chẩn đoán**: `unlimitedcode doctor` (kiểm home, daemon/control/listen, egress masque pool, opencode-cli, plugin), `unlimitedcode report` (log gần nhất đã lọc).
- **Liên quan `agy-byom`**: `guardrails` mặc định 120 req/phút, 12 đồng thời, breaker 5 lỗi / nghỉ 30s, retry 1. Không nên tăng khi dùng free tier.
- **Cập nhật**: `unlimitedcode update` gọi `https://api.github.com` (do binary tự xử lý); kit đang ghim bản 0.3.6 đã kiểm chứng. `agy-byom` cập nhật bằng `agy-byom.exe update` hoặc `npx -y agy-byom@latest install --no-restart`, kiểm tra `agy-byom.exe check-update --json`.

---

## 10. Xử lý sự cố

| Triệu chứng | Nguyên nhân thường gặp | Cách sửa |
|---|---|---|
| Antigravity báo `Post http://127.0.0.1:24180/... connection refused` | Stack chưa bật: Antigravity được mở bằng shortcut trỏ thẳng exe (bị app ghi đè) hoặc gateway không lên | Mở Antigravity bằng shortcut Desktop; chạy `oa-session.exe repair`; xem `%USERPROFILE%\oa-bridge\session.log` |
| Model không hiện trong picker Antigravity | Chưa `sync-antigravity` sau khi merge config, hoặc Antigravity chưa reload catalog | Chạy `agy-byom.exe serve` (hoặc mở Antigravity), `agy-byom.exe sync-antigravity`, đóng/mở lại Antigravity |
| 429 `FreeUsageLimitError` liên tục, hop count tăng vọt | `llm-bridge.md` bị deny-all → tool rỗng → 429 giả; hoặc thật sự hết quota IP | Khôi phục `llm-bridge.md` từ kit; `verify.ps1`; xem mục 9 |
| Bridge `/health` có `opencodeReachable:false` | `service.json` cũ/không đúng, OpenCode service chưa chạy | Mở OpenCode Desktop một lần rồi đóng; mở lại Antigravity |
| `bridge 24210 not listening` trong `session.log` | Thiếu Node, thiếu `run-bridge-hidden.cmd`, hoặc port 24210 bị chiếm | `verify.ps1`; xem `bridge.err.log`; `netstat -ano | findstr 24210` |
| `agy-byom install` (npx) lỗi | Mạng chặn npm registry hoặc chưa có `npx` | Cài Node 24 LTS; chạy tay `npx -y agy-byom@latest install --no-restart` xem log |
| Sau khi đóng app vẫn còn `node.exe`/`opencode-cli.exe` | App được mở không qua `oa-session.exe` (ví dụ shortcut bị ghi đè) | `oa-session.exe cleanup`; `oa-session.exe repair` |
| `verify.ps1` báo `ocfree alias is '...lash-free'` | Config cũ có typo alias | Vẫn chạy được (Antigravity gọi theo `id`); muốn sạch thì chạy lại `install.ps1 -Force` hoặc sửa tay alias rồi restart gateway |
| `gateway 24180 not listening` khi `verify.ps1` | Antigravity chưa mở nên stack đang tắt (bình thường) | Mở Antigravity bằng shortcut rồi chạy `verify.ps1 -Chat` |

---

## 11. Gỡ / khôi phục

- **Khôi phục file cũ**: mọi file bị thay nằm trong `%USERPROFILE%\oa-bridge\_backup-<timestamp>\` theo nhãn (`runtime`, `bridge-config`, `opencode-agent`, `unlimitedcode`, `unlimitedcode-plugin`, `agy-byom-config`, `startup`, `hkcu-env.json`). Copy ngược về đúng vị trí.
- **Gỡ stack**: đóng Antigravity/OpenCode → `%USERPROFILE%\oa-bridge\oa-session.exe cleanup` (hoặc chạy tay). Muốn bỏ hẳn: xoá shortcut `Antigravity.lnk`/`OpenCode.lnk` ở Desktop + Start Menu (bỏ ReadOnly trước khi xoá), xoá `%USERPROFILE%\oa-bridge`, `%LOCALAPPDATA%\UnlimitedCode`, `%LOCALAPPDATA%\agy-byom`, `%APPDATA%\agy-byom`, `%USERPROFILE%\.config\opencode\agents\llm-bridge.md`, `%USERPROFILE%\.config\opencode\plugins\unlimitedcode`. (`unlimitedcode uninstall` cũng gỡ plugin + proxy env của nó.)
- **Gỡ bằng `uninstall.ps1` / DEX Terminal** (tự làm toàn bộ các bước trên, chỉ xoá biến HKCU khi vẫn đúng giá trị `install.ps1` đã ghi, giữ Node/Antigravity/OpenCode):
  - `uninstall.ps1` (trong zip release hoặc payload đã giải nén): `-DryRun` xem trước, `-RemoveTerminal` xoá thêm shortcut + home DEX. Chạy trực tiếp từ payload: `%LOCALAPPDATA%\DEX\payload\<version>\uninstall.ps1` hoặc trong kit `.\uninstall.ps1`.
  - `DEX-Terminal.exe --uninstall` (giữ DEX) / `--purge` (xoá luôn DEX — home được xoá sau khi exe thoát qua tiến trình WMI tách khỏi job). Có `--yes` để không hỏi xác nhận.
- Biến HKCU: khôi phục từ `hkcu-env.json` nếu cần.
- **Gỡ những thứ auto-install đã cài** (nếu muốn trả máy về như trước khi chạy kit):
  - **OpenCode Desktop**: `%LOCALAPPDATA%\Programs\ai.opencode.desktop\Uninstall OpenCode.exe` (hoặc Settings → Apps → OpenCode), sau đó xoá `%APPDATA%\ai.opencode.desktop` và `%LOCALAPPDATA%\ai.opencode.desktop-updater`. Muốn bỏ đóng băng updater mà giữ app: đổi `resources\app-update.yml.original` về `app-update.yml`.
  - **Node.js 24** (chỉ bản kit cài): xoá `%LOCALAPPDATA%\Programs\nodejs` và gỡ đường dẫn đó khỏi User PATH (`reg query HKCU\Environment /v Path`).
  - **Antigravity** (chỉ khi kit là bên cài): Settings → Apps → Antigravity, hoặc chạy lại installer gốc của Antigravity với cờ gỡ cài.
  - **agy-byom**: `%LOCALAPPDATA%\agy-byom\bin\agy-byom.exe uninstall` (hoặc xoá `%LOCALAPPDATA%\agy-byom` + `%APPDATA%\agy-byom`), xoá `%LOCALAPPDATA%\agy-byom\bin` khỏi User PATH nếu installer thêm.

---

## 12. Đã kiểm chứng gì & giới hạn

**Kiểm chứng trên máy gốc (nguồn của kit):**
- Đường đi thật end-to-end: node `v`/`probe-*`/`llm-bridge` đo bảng 429 (mục 8.3); bridge `POST /v1/chat/completions` 200 (~5s, `usage.prompt_tokens≈29022`, cost 0); gateway `POST /v1beta/models/deepseek-v4.1-flash-free:generateContent` 200, `modelVersion: ocfree/deepseek-v4.1-flash-free`; một request bridge khác đi qua daemon UnlimitedCode (`proxy.total` tăng, `connect authority=opencode.ai:443 upstream=masque[n]`).
- Mức tư duy: gateway nhận `effort=low|high|max` → bridge tạo session đúng `variant` → OpenCode trả 200; request thật từ Antigravity (effort max, stream, có tool) 200 trong ~4.5s.
- `unlimitedcode status --json` / `doctor`: daemon 0.3.6, egress masque pool(2), hop bật, proxy 42987, control 42988, plugin OK; `agy-byom` v1.5.13 cài từ npm, `check-update` trỏ GitHub release; `sync-antigravity` ghi đúng `customModelsConfig`.
- Vòng đời `oa-session.exe` (trên máy gốc, bản build cùng nguồn `oa-session.cs`): mở Antigravity kéo đủ gateway/service/rotation/bridge; đóng app kill sạch; shortcut ReadOnly + guard 2,5s; không Startup/task.

**Kiểm chứng với bộ kit này (chạy thật trên máy build):**
- `files\oa-session.cs` (bản hợp nhất portable + magpie + guard 2 chiều) compile lại bằng `csc.exe` 4.0.30319 exit 0 → `files\oa-session.exe` 28.160 bytes; chạy thử mode lạ → exit 2 + ghi `session.log`; chuỗi `EnsureMagpie`, `magpie.exe`, `OpenCode.exe.lnk`, `AnyOpenCode`, `Antigravity still open; keeping gateway` có trong binary.
- `files\bridge.mjs` = bản main đã chạy thật (30.391 bytes, có sanitize skill catalog); `node --check` exit 0.
- `install.ps1`, `verify.ps1`, `bootstrap.ps1`: parse AST sạch trên cả `powershell.exe` 5.1 và `pwsh` 7 (5087 / 2381 / 657 token).
- Hàm auto-install (dot-source `install.ps1` bằng `OA_INSTALL_NO_MAIN=1`, chạy dưới PS 5.1):
  - `Get-AgyExe` / `Get-OcExe` / `Get-OpencodeCli` resolve đúng đường dẫn máy local (Antigravity `%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe`; OpenCode `%LOCALAPPDATA%\Programs\ai.opencode.desktop\OpenCode.exe` + `resources\opencode-cli.exe`).
  - `Get-OpenCodePins` → URL 2.2.7 + SHA-256 `2EA501F8…B7D2A` (khớp byte với installer đã tải về máy: 267.122.264 bytes); `Get-AntigravityInstaller` → bản ghim 2.43.1 + SHA-256 `51FB9863…64210` (winget không có trên máy này nên rơi về pin).
  - `Lock-OpenCodeUpdater` trên thư mục tạm: lần 1 tạo `.original` + `app-update.yml` trỏ `http://127.0.0.1:9/opencode-updates-frozen`; lần 2 → `already frozen` (idempotent).
  - `Invoke-Download` tải thật `nodejs.org/dist/latest-v24.x/SHASUMS256.txt` OK; `Invoke-CheckedDownload` với hash sai → throw `SHA-256 mismatch` và xoá file tải.
  - `Assert-NoStackAppRunning` trên máy đang mở stack → throw đúng tên tiến trình (`OpenCode, opencode-cli, unlimitedcode`).
- `Merge-AgyConfig`: test 5 ca (file chưa có → `created`; config có provider khác + ocfree typo alias + fallback bật + fallbackOrder → thay đúng, giữ provider khác, tắt fallback, `fallbackOrder []`; chạy lại → `updated` do normalize format rồi lần 3 → `unchanged`; config tối giản chỉ `schemaVersion` → thêm đủ; chạy dưới PS 5.1 → đúng).
- `verify.ps1` chạy trên máy gốc (trỏ `-InstallDir` về `oa-bridge` gốc): 29 PASS, 0 FAIL, 1 SKIP (stack đang tắt) — trước khi thêm các check Antigravity/OpenCode/updater; các check mới đã được kiểm tra cú pháp + logic path trên chính máy này.
- SHA-256 các file trong kit ghi trong `MANIFEST.sha256.txt` (khớp byte với nguồn).

**Kiểm chứng v1.1.0 — DEX Terminal, uninstall, `-StopRunningApps` (chạy thật trên máy local):**
- Build `build-dex-terminal.ps1` (csc 4.0.30319 `/codepage:65001 /optimize+`, nhúng `payload.zip` 17 entry) không warning → `dist\DEX-Terminal.exe` 3.945.984 bytes, SHA-256 `2D668A65E25AA12D5023F9132D8B6260D25D0E6DC01B7A6DAE7B8116707EAD7A`. Giải nén payload ra `%LOCALAPPDATA%\DEX\payload\1.1.0` đúng 17 file (kích thước khớp nguồn), gồm `uninstall.ps1` 12.137 bytes.
- **Real run lần đầu** (home thật `%LOCALAPPDATA%\DEX`, bật self-install + shortcut): `DEX-Terminal.exe --auto --no-menu --install-dir C:\Users\anhnh\oa-stack\oa-bridge` với `DEX_KILL_EXCLUDE=oa-session,OpenCode,opencode-cli,opencode-desktop,unlimitedcode,Antigravity,Antigravity IDE` (bảo vệ host OpenCode đang chạy phiên này) → exit 0 sau 9.7s, 6/6 stage OK, verify `PASS=34 FAIL=0 SKIP=1`, `clixml=0`; tạo `DEX-Terminal.exe` trong home, `payload\1.1.0`, `install-dir.txt` = runtime, `logs\dex-20261228-213148.log`; shortcut `DEX Terminal.lnk` ở Desktop (OneDrive) + Programs trỏ `%LOCALAPPDATA%\DEX\DEX-Terminal.exe`; Startup chỉ còn `desktop.ini`; không có task `OA-Bridge-Stack`/DEX nào.
- **Các lần sau**: `DEX-Terminal.exe` không tham số (stdin pipe `0`) → `CheckInstalled.All=true` → vào thẳng menu số → `0` thoát exit 0; `--status` hiện đủ ● runtime/agent/plugin/gateway/rotator/shortcut; `--verify` exit 0 (`Summary: PASS=34 FAIL=0 SKIP=1`); `--version` = `DEX Terminal v1.1.0`; `--uninstall` confirm `n` → huỷ, exit 0; `--kill-dry` liệt kê đúng tiến trình khớp + danh sách exclude.
- **Kill**: `--cleanup` dừng thật 4 dummy (`magpie.exe`, `agy-byom.exe`, `magpie-bun.exe`, `node ... oa-bridge\bridge.mjs`), host OpenCode/oa-session còn nguyên; pipeline stage 1 bỏ qua đúng tiến trình trong `DEX_KILL_EXCLUDE`.
- **uninstall.ps1**: AST PS 5.1 sạch (1.866 token, 0 lỗi), ASCII thuần; `-DryRun` liệt kê đúng runtime, agent, plugin, UnlimitedCode, agy-byom, shortcut (kể cả `Mở OpenCode.lnk`), Startup, task, 7 biến HKCU, `[dry] would remove DEX home dir`. Nhánh `-RemoveTerminal` (bản v1.1.0) giao việc xoá home cho `Win32_Process.Create` (fallback schtasks `DEX-Terminal-Cleanup`) sau khi DEX thoát; đã test riêng cơ chế này trong harness job object `KILL_ON_JOB_CLOSE` (child PowerShell tạo tiến trình WMI rồi thoát, đóng job → thư mục dummy bị xoá sau ~2.5s) — xác nhận tiến trình WMI sống ngoài job.
- `install.ps1 -StopRunningApps`: AST sạch (5.872 token), đã chạy thật đường `install.ps1` qua DEX pipeline với exclude → không từ chối dù host OpenCode đang chạy.
- Menu số: test pipe `8\n0\n` (làm mới rồi thoát), `7\n\n0\n` (xem log + Enter gate), `0`; nhánh `?`/`help` in trợ giúp menu.

**Chưa kiểm chứng được (giới hạn):**
- **Chưa chạy `install.ps1` end-to-end trên một máy Windows sạch** (máy trắng không có Node/Antigravity/OpenCode): môi trường hiện tại chỉ có máy local này, đã cài sẵn cả ba và đang chạy stack nên `Assert-NoStackAppRunning` chặn. Vì vậy các bước thật sự tải + cài (chạy `opencode-desktop-2.2.7.exe /S`, `Antigravity-x64.exe /S`, giải nén Node 24 + sửa User PATH, `npx agy-byom install` lần đầu, `bootstrap.ps1` qua `irm | iex` từ GitHub) mới được kiểm qua **từng phần rời** (URL trả đúng Content-Length, bản OpenCode 2.2.7 đã cài thật trên máy này đúng 2.2.7, SHA-256 các installer khớp pin, hàm download/verify/lock/merge chạy thật) — **chưa phải một lần cài liền mạch từ số 0**. Lần chạy đầu trên máy đích có thể cần sửa một chi tiết môi trường (cờ silent của installer Antigravity/OpenCode, thời gian chờ, antivirus chặn tải).
- `StopEverything` guard 2 chiều (đóng 1 app giữ stack của app kia) đã verify ở mức code + build, chưa có phiên live nào đóng/mở xen kẽ Antigravity ↔ OpenCode trên máy đích.
- `oa-session.exe` bản kit chưa chạy các mode `antigravity`/`opencode`/`repair` trên máy build (tránh đụng shortcut/stack thật); máy đích sẽ chạy thật ở bước `repair` của `install.ps1` và lần mở app đầu tiên.
- **`--uninstall` / `--purge` chạy thật (non-dry) chưa thực hiện trên máy local**: máy này đang là host của phiên OpenCode (oa-session → OpenCode → opencode-cli → unlimitedcode) nên gỡ thật sẽ cắt phiên đang chạy; mới kiểm qua `uninstall.ps1 -DryRun`, xác nhận `n` (huỷ), và harness job object cho cơ chế xoá home sau khi thoát. Lần chạy purge thật đầu tiên nên thực hiện khi host đã đóng hoặc trên máy đích.
- **Chưa test `DEX-Terminal.exe` trên máy trắng hoàn toàn** (không có Node/Antigravity/OpenCode): pipeline 6 bước đã chạy thật trên máy đã cài sẵn stack (idempotent, 9.7s); các bước tải/cài installer lớn vẫn là kiểm chứng từng phần như mục trên.
- **Chưa test mở app [4]/[5] bằng DEX**: trên máy host không mở Antigravity/OpenCode mới để tránh đụng phiên hiện tại; `OpenApp` chỉ chạy `oa-session.exe antigravity|opencode` (cùng lệnh với shortcut đã kiểm chứng).
- Nếu cần V chạy trực tiếp trên máy đích: mở phiên UltraViewer/remote tới máy đó và đưa đường vào; V sẽ chạy `bootstrap.ps1` → `verify.ps1 -Chat` và xử lý các lỗi môi trường tại chỗ.
