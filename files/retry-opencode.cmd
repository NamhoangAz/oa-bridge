@echo off
rem Xoa cooldown 429 de bridge thu lai OpenCode ngay (vd sau khi doi IP / bat VPN / phat hotspot).
powershell -NoProfile -Command "try { Invoke-RestMethod -Method Post http://127.0.0.1:24210/cooldown/clear | ConvertTo-Json -Compress } catch { $_.Exception.Message }"
pause
