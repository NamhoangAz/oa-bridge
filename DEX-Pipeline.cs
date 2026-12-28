// language: C#, file: DEX-Pipeline.cs, target: Windows 10/11 (.NET Framework 4.x, C# 5)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static partial class Dex
{
    class InstalledChecks
    {
        public string InstallDir;
        public bool Runtime, Agent, Plugin, Gateway, Rotator, Shortcuts;
        public bool All { get { return Runtime && Agent && Plugin && Gateway && Rotator; } }
    }

    static InstalledChecks CheckInstalled(Options o)
    {
        InstalledChecks c = new InstalledChecks();
        c.InstallDir = ResolveInstallDir(o);
        if (c.InstallDir != null)
        {
            c.Runtime = File.Exists(Path.Combine(c.InstallDir, "bridge.mjs")) &&
                        File.Exists(Path.Combine(c.InstallDir, "oa-session.exe")) &&
                        File.Exists(Path.Combine(c.InstallDir, "config.json"));
        }
        c.Agent = File.Exists(Path.Combine(UserProfileDir, @".config\opencode\agents\llm-bridge.md"));
        c.Plugin = File.Exists(Path.Combine(UserProfileDir, @".config\opencode\plugins\unlimitedcode\server.ts"));
        c.Gateway = File.Exists(Path.Combine(LocalAppDataDir, @"agy-byom\bin\agy-byom.exe"));
        c.Rotator = File.Exists(Path.Combine(LocalAppDataDir, @"UnlimitedCode\unlimitedcode.exe"));
        c.Shortcuts = File.Exists(Path.Combine(DesktopDir, "Antigravity.lnk")) && File.Exists(Path.Combine(DesktopDir, "OpenCode.lnk"));
        return c;
    }

    static Part Dot(bool on, string label, string trail)
    {
        if (on) return Ac("● " + label + trail);
        return Mu("○ " + label + trail);
    }

    static void DrawDashboard(Options o)
    {
        InstalledChecks c = CheckInstalled(o);
        bool agy = AgyRunning();
        bool oc = OcRunning();
        bool anyStack = StackProcessAlive() || PortOpen(24210);
        BoxTop("TRẠNG THÁI");
        BoxParts(FgB("STACK      "), anyStack ? Ok("ĐANG CHẠY") : Mute("TẮT"),
            Mu(anyStack ? "  stack đang phục vụ app đang mở" : "  không có tiến trình nền"));
        BoxParts(FgB("ỨNG DỤNG   "), Mu("Antigravity "), agy ? Ac("● chạy") : Mu("○ tắt"),
            Mu("     OpenCode "), oc ? Ac("● chạy") : Mu("○ tắt"));
        BoxParts(FgB("CỔNG       "),
            Mu("24180 "), PortOpen(24180) ? Ac("●") : Mu("○"), Mu("    "),
            Mu("24210 "), PortOpen(24210) ? Ac("●") : Mu("○"), Mu("    "),
            Mu("42987 "), PortOpen(42987) ? Ac("●") : Mu("○"), Mu("    "),
            Mu("42988 "), PortOpen(42988) ? Ac("●") : Mu("○"), Mu("    "),
            Mu("3425 "), PortOpen(3425) ? Ac("●") : Mu("○"));
        BoxParts(FgB("CÀI ĐẶT    "),
            Dot(c.Runtime, "runtime ", "  "), Dot(c.Agent, "agent ", "  "), Dot(c.Plugin, "plugin ", "  "),
            Dot(c.Gateway, "gateway ", "  "), Dot(c.Rotator, "rotator ", "  "), Dot(c.Shortcuts, "shortcut", ""));
        BoxBottom();
    }

    static void MenuRow(string n, string label, string hint)
    {
        BoxParts(AcB("  [" + n + "]  "), FgB(label.PadRight(18)), Mu("  " + hint));
    }

    static void DrawMenu()
    {
        BoxTop("ĐIỀU KHIỂN");
        MenuRow("1", "Cài đặt toàn bộ", "dừng tiến trình cũ → tải thứ thiếu → cấu hình");
        MenuRow("2", "Kiểm chứng", "chạy verify.ps1 · PASS/FAIL toàn bộ stack");
        MenuRow("3", "Dọn tiến trình", "tắt mọi tiến trình stack đang chạy");
        MenuRow("4", "Mở Antigravity", "stack tự lên theo app · tắt sạch khi đóng app");
        MenuRow("5", "Mở OpenCode", "stack tự lên theo app · tắt sạch khi đóng app");
        MenuRow("6", "Gỡ cài đặt", "xoá runtime, agent, plugin, shortcut, env");
        MenuRow("7", "Xem log", "log lần chạy gần nhất");
        MenuRow("8", "Làm mới", "vẽ lại trạng thái");
        MenuRow("9", "Mở cả hai app", "Antigravity + OpenCode · chờ stack đủ cổng");
        MenuRow("0", "Thoát", "thoát DEX Terminal · stack tắt, không chạy nền");
        BoxSep();
        BoxParts(Mu("  Nhập số, nối chuỗi để chạy liền: "), AcB("14"), Mu(" = cài xong mở Antigravity · "), AcB("0"), Mu(" = thoát"));
        BoxBottom();
    }

    static void StageStart(int n, string name)
    {
        SegAccent("▶ [" + n + "/6] ", true);
        SegFg(name, true);
        EndLine();
    }

    static void StageEnd(int n, string name, int state, string note, double sec)
    {
        Seg("   ", FG_R, FG_G, FG_B, false);
        if (state == 0) Pill(" OK ", ACCENT_R, ACCENT_G, ACCENT_B, BG_R, BG_G, BG_B, true);
        else if (state == 1) Pill("FAIL", DANGER_R, DANGER_G, DANGER_B, FG_R, FG_G, FG_B, true);
        else Pill("SKIP", CARD_R, CARD_G, CARD_B, MUTED_R, MUTED_G, MUTED_B, false);
        Seg("  ", FG_R, FG_G, FG_B, false);
        Seg(name, FG_R, FG_G, FG_B, false);
        if (!string.IsNullOrEmpty(note))
        {
            SegMuted("  ·  " + note);
        }
        if (sec >= 0.05) SegMuted("  ·  " + sec.ToString("0.0") + "s");
        EndLine();
    }

    class StageRec
    {
        public int N;
        public string Name;
        public int State; // 0 ok, 1 fail, 2 skipped
        public string Note;
    }

    static string JoinProcNames(List<ProcItem> items)
    {
        List<string> names = new List<string>();
        foreach (ProcItem it in items) names.Add(it.Label + "(" + it.Pid + ")");
        return string.Join(", ", names.ToArray());
    }

    static string InstallDirArg(Options o)
    {
        string dir = ResolveInstallDir(o);
        if (string.IsNullOrEmpty(dir)) return "";
        return "-InstallDir " + PsQuote(dir);
    }

    // ---- autostart cleanup (never let anything start with Windows) ----
    static List<string> CleanAutostart(out bool ok)
    {
        List<string> removed = new List<string>();
        ok = true;
        string[] fixedNames = new string[] { "agy-byom.vbs", "AntigravityCustomTheme.lnk", "DEX Terminal.lnk" };
        List<string> candidates = new List<string>();
        foreach (string n in fixedNames) candidates.Add(Path.Combine(StartupDir, n));
        try
        {
            if (Directory.Exists(StartupDir))
            {
                foreach (string f in Directory.GetFiles(StartupDir))
                {
                    string leaf = Path.GetFileName(f);
                    string low = leaf.ToLowerInvariant();
                    if ((low.IndexOf("dex") >= 0 && low.IndexOf("terminal") >= 0) || low.IndexOf("oa-bridge") >= 0)
                    {
                        bool has = false;
                        foreach (string x in candidates) if (string.Equals(x, f, StringComparison.OrdinalIgnoreCase)) has = true;
                        if (!has) candidates.Add(f);
                    }
                }
            }
        }
        catch { }
        foreach (string p in candidates)
        {
            if (!File.Exists(p)) continue;
            try
            {
                File.SetAttributes(p, FileAttributes.Normal);
                File.Delete(p);
                if (!File.Exists(p)) removed.Add(Path.GetFileName(p));
            }
            catch { }
        }
        bool taskExists = TaskExists("OA-Bridge-Stack");
        if (taskExists)
        {
            RunQuiet("schtasks.exe", "/Delete /TN OA-Bridge-Stack /F");
            if (!TaskExists("OA-Bridge-Stack")) removed.Add("task OA-Bridge-Stack");
        }
        foreach (string p in candidates) if (File.Exists(p)) ok = false;
        if (TaskExists("OA-Bridge-Stack")) ok = false;
        return removed;
    }

    static bool TaskExists(string name)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + name + "\"");
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                if (p == null) return false;
                p.WaitForExit(5000);
                return p.ExitCode == 0;
            }
        }
        catch { return false; }
    }

    static void RunQuiet(string exe, string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                if (p != null)
                {
                    try { p.StandardOutput.ReadToEnd(); } catch { }
                    try { p.StandardError.ReadToEnd(); } catch { }
                    p.WaitForExit(6000);
                }
            }
        }
        catch { }
    }

    static string FindLineValue(List<string> lines, string prefix)
    {
        foreach (string l in lines)
        {
            if (l == null) continue;
            string t = l.Trim();
            if (!t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string v = t.Substring(prefix.Length).Trim();
            while (v.StartsWith(":")) v = v.Substring(1).Trim();
            return v;
        }
        return null;
    }

    static bool RunPipeline(Options o)
    {
        Banner();
        SegFg("  DEX tự chạy hết: ", true);
        SegMuted("dừng tiến trình cũ → tải & cài thứ thiếu → cấu hình → chặn auto-start → shortcut → kiểm chứng");
        EndLine();
        LineBlank();
        Stopwatch total = Stopwatch.StartNew();
        List<StageRec> recs = new List<StageRec>();
        bool fatal = false;
        bool allOk = true;
        string installDir = ResolveInstallDir(o);

        // ---- 1. stop old stack processes ----
        StageStart(1, "Dừng tiến trình cũ");
        Stopwatch sw = Stopwatch.StartNew();
        bool ok1 = true; string note1 = "";
        if (o.NoStop)
        {
            note1 = "bỏ qua (--no-stop)";
        }
        else
        {
            List<string> excl; List<ProcItem> remain;
            List<ProcItem> killed = StopStackProcesses(out excl, out remain);
            if (killed.Count == 0) note1 = "không có tiến trình stack nào đang chạy";
            else note1 = "đã dừng " + killed.Count + ": " + JoinProcNames(killed);
            if (excl.Count > 0) note1 += " · bỏ qua (exclude): " + string.Join(", ", excl.ToArray());
            if (remain.Count > 0) { ok1 = false; note1 += " · còn sót: " + JoinProcNames(remain); }
        }
        sw.Stop();
        StageEnd(1, "Dừng tiến trình cũ", ok1 ? 0 : 1, note1, sw.Elapsed.TotalSeconds);
        StageRec r1 = new StageRec(); r1.N = 1; r1.Name = "Dừng tiến trình cũ"; r1.State = ok1 ? 0 : 1; r1.Note = note1; recs.Add(r1);
        if (!ok1) { fatal = true; allOk = false; }

        // ---- 2. install + configure ----
        bool ok2 = false; string note2 = "";
        if (fatal)
        {
            StageStart(2, "Cài & cấu hình stack");
            StageEnd(2, "Cài & cấu hình stack", 2, "bỏ qua vì bước 1 lỗi", -1);
            StageRec r2 = new StageRec(); r2.N = 2; r2.Name = "Cài & cấu hình stack"; r2.State = 2; r2.Note = "bỏ qua"; recs.Add(r2);
        }
        else
        {
            StageStart(2, "Cài & cấu hình stack (install.ps1 — tự tải Node / Antigravity / OpenCode nếu thiếu)");
            sw = Stopwatch.StartNew();
            string psArgs = "";
            if (!o.NoStop) psArgs += "-StopRunningApps";
            if (!string.IsNullOrEmpty(installDir)) psArgs += " -InstallDir " + PsQuote(installDir);
            RunResult rr = RunPowerShell(Path.Combine(PayloadDir, "install.ps1"), psArgs, "cài đặt & cấu hình stack");
            sw.Stop();
            string dirFromLog = FindLineValue(rr.Lines, "Runtime dir");
            if (!string.IsNullOrEmpty(dirFromLog) && Directory.Exists(dirFromLog))
            {
                installDir = dirFromLog;
                RecordInstallDir(installDir);
            }
            ok2 = rr.ExitCode == 0 && rr.Text.IndexOf("Install complete.", StringComparison.OrdinalIgnoreCase) >= 0;
            if (ok2) note2 = "xong" + (string.IsNullOrEmpty(installDir) ? "" : " · runtime: " + installDir);
            else
            {
                note2 = "exit " + rr.ExitCode + " — xem log, sửa rồi chạy lại [1]";
                fatal = true; allOk = false;
            }
            StageEnd(2, "Cài & cấu hình stack", ok2 ? 0 : 1, note2, sw.Elapsed.TotalSeconds);
            StageRec r2 = new StageRec(); r2.N = 2; r2.Name = "Cài & cấu hình stack"; r2.State = ok2 ? 0 : 1; r2.Note = note2; recs.Add(r2);
        }

        // ---- 3. no autostart ----
        if (fatal)
        {
            StageStart(3, "Chặn khởi động cùng Windows");
            StageEnd(3, "Chặn khởi động cùng Windows", 2, "bỏ qua", -1);
            StageRec r3 = new StageRec(); r3.N = 3; r3.Name = "Chặn auto-start"; r3.State = 2; r3.Note = "bỏ qua"; recs.Add(r3);
        }
        else
        {
            StageStart(3, "Chặn khởi động cùng Windows (Startup + scheduled task)");
            sw = Stopwatch.StartNew();
            bool ok3;
            List<string> removed = CleanAutostart(out ok3);
            sw.Stop();
            string note3 = removed.Count == 0 ? "không có mục autostart nào" : "đã xoá: " + string.Join(", ", removed.ToArray());
            if (!ok3) { note3 += " · vẫn còn mục không xoá được"; allOk = false; }
            StageEnd(3, "Chặn khởi động cùng Windows", ok3 ? 0 : 1, note3, sw.Elapsed.TotalSeconds);
            StageRec r3 = new StageRec(); r3.N = 3; r3.Name = "Chặn auto-start"; r3.State = ok3 ? 0 : 1; r3.Note = note3; recs.Add(r3);
        }

        // ---- 4. shortcuts ----
        if (fatal)
        {
            StageStart(4, "Shortcut DEX Terminal");
            StageEnd(4, "Shortcut DEX Terminal", 2, "bỏ qua", -1);
            StageRec r4 = new StageRec(); r4.N = 4; r4.Name = "Shortcut DEX Terminal"; r4.State = 2; r4.Note = "bỏ qua"; recs.Add(r4);
        }
        else
        {
            StageStart(4, "Shortcut DEX Terminal (Desktop + Start Menu)");
            sw = Stopwatch.StartNew();
            bool shortcutsOff = o.NoShortcuts || Environment.GetEnvironmentVariable("DEX_NO_SHORTCUTS") != null;
            bool ok4 = true; string note4;
            if (shortcutsOff)
            {
                note4 = "bỏ qua (tắt shortcut)";
            }
            else
            {
                EnsureDexShortcuts(o);
                bool dexLnk = File.Exists(Path.Combine(DesktopDir, "DEX Terminal.lnk"));
                bool startLnk = File.Exists(Path.Combine(ProgramsDir, "DEX Terminal.lnk"));
                ok4 = dexLnk && startLnk;
                note4 = ok4 ? "DEX Terminal.lnk -> " + SelfExe : "không tạo được shortcut";
                if (!ok4) allOk = false;
            }
            sw.Stop();
            StageEnd(4, "Shortcut DEX Terminal", ok4 ? 0 : 1, note4, sw.Elapsed.TotalSeconds);
            StageRec r4 = new StageRec(); r4.N = 4; r4.Name = "Shortcut DEX Terminal"; r4.State = ok4 ? 0 : 1; r4.Note = note4; recs.Add(r4);
        }

        // ---- 5. verify ----
        if (fatal)
        {
            StageStart(5, "Kiểm chứng stack");
            StageEnd(5, "Kiểm chứng stack", 2, "bỏ qua", -1);
            StageRec r5 = new StageRec(); r5.N = 5; r5.Name = "Kiểm chứng stack"; r5.State = 2; r5.Note = "bỏ qua"; recs.Add(r5);
        }
        else
        {
            StageStart(5, "Kiểm chứng stack (verify.ps1)");
            sw = Stopwatch.StartNew();
            string vargs = string.IsNullOrEmpty(installDir) ? "" : "-InstallDir " + PsQuote(installDir);
            RunResult vr = RunPowerShell(Path.Combine(PayloadDir, "verify.ps1"), vargs, "kiểm chứng stack");
            sw.Stop();
            int pass = -1, fail = -1, skip = -1;
            Match m = Regex.Match(vr.Text, @"Summary:\s*PASS=(\d+)\s+FAIL=(\d+)\s+SKIP=(\d+)");
            if (m.Success)
            {
                pass = int.Parse(m.Groups[1].Value);
                fail = int.Parse(m.Groups[2].Value);
                skip = int.Parse(m.Groups[3].Value);
            }
            bool ok5 = vr.ExitCode == 0 && m.Success && fail == 0;
            string note5 = m.Success ? ("PASS=" + pass + " FAIL=" + fail + " SKIP=" + skip) : ("verify exit " + vr.ExitCode);
            if (!ok5) allOk = false;
            StageEnd(5, "Kiểm chứng stack", ok5 ? 0 : 1, note5, sw.Elapsed.TotalSeconds);
            StageRec r5 = new StageRec(); r5.N = 5; r5.Name = "Kiểm chứng stack"; r5.State = ok5 ? 0 : 1; r5.Note = note5; recs.Add(r5);
        }

        // ---- 6. done ----
        StageStart(6, "Hoàn tất");
        StageEnd(6, "Hoàn tất", allOk ? 0 : 2, allOk ? "sẵn sàng — stack đang tắt, mở app để bật" : "chưa trọn vẹn, xem log", -1);
        StageRec r6 = new StageRec(); r6.N = 6; r6.Name = "Hoàn tất"; r6.State = allOk ? 0 : 2; r6.Note = allOk ? "sẵn sàng" : "xem log"; recs.Add(r6);

        total.Stop();
        LineBlank();
        if (allOk) LineAccent("  ✔ DEX Terminal đã sẵn sàng trên máy này. Tổng thời gian: " + total.Elapsed.TotalSeconds.ToString("0.0") + "s");
        else LineDanger("  ✖ Pipeline chưa trọn vẹn — xem bảng dưới + log rồi chạy lại [1].");
        LineBlank();
        BoxTop("KẾT QUẢ PIPELINE");
        foreach (StageRec r in recs)
        {
            Part state = r.State == 0 ? (Part)Ok(" OK ") : (r.State == 1 ? (Part)Bad("FAIL") : (Part)Mute("SKIP"));
            BoxParts(FgB("[" + r.N + "/6] "), FgB(r.Name.PadRight(30)), state, Mu("  " + (r.Note ?? "")));
        }
        BoxBottom();
        LineBlank();
        if (allOk)
        {
            Seg("  Mở app ngay: ", FG_R, FG_G, FG_B, false);
            SegAccent("4", true); SegMuted(" Antigravity  ·  "); SegAccent("5", true); SegMuted(" OpenCode  ·  hoặc nhập ");
            SegAccent("14", true); SegMuted(" để cài xong mở Antigravity.");
            EndLine();
        }
        LineMuted("  Log: " + CurrentLogPath);
        LineBlank();
        return allOk;
    }

    static bool RunVerifyOnly(Options o)
    {
        Banner();
        LineFg("  Kiểm chứng stack (verify.ps1)");
        LineBlank();
        string dir = ResolveInstallDir(o);
        if (string.IsNullOrEmpty(dir))
        {
            LineDanger("  Chưa có runtime — chạy [1] Cài đặt toàn bộ trước.");
            LineBlank();
            return false;
        }
        RunResult vr = RunPowerShell(Path.Combine(PayloadDir, "verify.ps1"), "-InstallDir " + PsQuote(dir), "kiểm chứng stack");
        Match m = Regex.Match(vr.Text, @"Summary:\s*PASS=(\d+)\s+FAIL=(\d+)\s+SKIP=(\d+)");
        LineBlank();
        bool ok = false;
        if (m.Success)
        {
            int fail = int.Parse(m.Groups[2].Value);
            ok = fail == 0 && vr.ExitCode == 0;
            if (ok) LineAccent("  ✔ Verify đạt: " + m.Value.Trim());
            else LineDanger("  ✖ Verify lỗi: " + m.Value.Trim());
        }
        else LineWarn("  verify.ps1 exit " + vr.ExitCode + " (không đọc được dòng Summary)");
        LineBlank();
        return ok;
    }

    static bool RunCleanupOnly(Options o)
    {
        Banner();
        LineFg("  Dọn tiến trình stack");
        LineBlank();
        List<string> excl; List<ProcItem> remain;
        List<ProcItem> killed = StopStackProcesses(out excl, out remain);
        if (killed.Count == 0) LineMuted("  Không có tiến trình stack nào đang chạy.");
        foreach (ProcItem it in killed)
        {
            SegAccent("  ● ", true); SegFg(it.Label + " (" + it.Name + ")", false); SegMuted("  pid " + it.Pid); EndLine();
        }
        if (excl.Count > 0) LineMuted("  Bỏ qua (exclude): " + string.Join(", ", excl.ToArray()));
        if (remain.Count > 0) LineDanger("  Còn sót: " + JoinProcNames(remain));
        else if (killed.Count > 0) LineAccent("  ✔ Đã tắt sạch " + killed.Count + " tiến trình.");
        LineBlank();
        return remain.Count == 0;
    }

    static void LinePortStatus(int port, string label, bool up)
    {
        Seg("  ", FG_R, FG_G, FG_B, false);
        if (up) Seg("OK  ", ACCENT_R, ACCENT_G, ACCENT_B, true);
        else Seg("FAIL", DANGER_R, DANGER_G, DANGER_B, true);
        SegFg("  " + port.ToString().PadRight(6), true);
        SegMuted(label + (up ? " đang lắng nghe" : " chưa mở"));
        EndLine();
    }

    // Waits until every port the opened app needs is listening, then prints a line per port.
    // Catches a dead bridge (24210) or a missing unlimitedcode rotator (42987) right after launch.
    static void WaitStackHealthy(string mode)
    {
        bool wantsAgy = mode != "opencode";
        int[] ports = wantsAgy ? new int[] { 24180, 24210, 42987 } : new int[] { 42987, 24210 };
        string[] labels = wantsAgy
            ? new string[] { "gateway agy-byom", "bridge ocfree (DeepSeek free)", "unlimitedcode (xoay IP)" }
            : new string[] { "unlimitedcode (xoay IP)", "bridge ocfree (DeepSeek free)" };
        LineBlank();
        SegFg("  Chờ stack sẵn sàng (tối đa 45s)...", true);
        EndLine();
        int waited = 0;
        while (waited < 45000)
        {
            bool all = true;
            for (int i = 0; i < ports.Length; i++)
            {
                if (!PortOpen(ports[i])) { all = false; break; }
            }
            if (all) break;
            Thread.Sleep(400);
            waited += 400;
        }
        bool ok = true;
        for (int i = 0; i < ports.Length; i++)
        {
            bool up = PortOpen(ports[i]);
            LinePortStatus(ports[i], labels[i], up);
            if (!up) ok = false;
        }
        if (ok)
        {
            LineAccent("  ✔ Stack đã sẵn sàng — app dùng được model free ngay.");
            LineMuted("  Health guard sẽ tự bật lại bridge/unlimitedcode nếu chúng chết khi app còn mở.");
        }
        else
        {
            LineWarn("  Stack chưa đủ cổng — app vẫn mở. Xem %USERPROFILE%\\oa-bridge\\session.log");
            LineWarn("  hoặc chạy: DEX-Terminal.exe --doctor");
        }
        LineBlank();
    }

    static bool RunOpenMode(Options o)
    {
        string mode = o.OpenMode;
        Banner();
        SegFg("  DEX auto: mở ", true);
        SegAccent(mode == "both" ? "Antigravity + OpenCode" : (mode == "opencode" ? "OpenCode" : "Antigravity"), true);
        SegMuted(" + bật đủ stack (gateway 24180 · bridge 24210 · unlimitedcode 42987)");
        EndLine();
        LineBlank();

        InstalledChecks c = CheckInstalled(o);
        if (!c.All)
        {
            LineMuted("  Còn thiếu thành phần — chạy pipeline cài đặt trước...");
            LineBlank();
            bool pok = RunPipeline(o);
            if (!pok)
            {
                LineDanger("  Pipeline chưa xong — không mở app.");
                LineBlank();
                return false;
            }
            LineBlank();
        }

        bool ok = true;
        if (mode != "opencode") ok = OpenApp("antigravity", o) && ok;
        if (mode != "antigravity") ok = OpenApp("opencode", o) && ok;
        if (ok) WaitStackHealthy(mode);
        return ok;
    }

    static bool RunDoctorOnly(Options o)
    {
        Banner();
        LineFg("  Chẩn đoán stack (oa-session doctor)");
        LineBlank();
        string dir = ResolveInstallDir(o);
        if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "oa-session.exe")))
        {
            LineDanger("  Chưa có runtime oa-session.exe — chạy [1] Cài đặt toàn bộ trước.");
            LineBlank();
            return false;
        }
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(dir, "oa-session.exe"), "doctor");
            psi.UseShellExecute = false;
            psi.WorkingDirectory = dir;
            using (Process p = Process.Start(psi))
            {
                if (p == null) return false;
                p.WaitForExit();
                LineBlank();
                if (p.ExitCode == 0) LineAccent("  ✔ Có Node >= 24 — bridge có thể chạy.");
                else LineDanger("  ✖ Không tìm thấy Node >= 24 — chạy [1] Cài đặt toàn bộ để cài Node 24.");
                LineBlank();
                return p.ExitCode == 0;
            }
        }
        catch (Exception ex)
        {
            LineDanger("  Không chạy được doctor: " + ex.Message);
            LineBlank();
            return false;
        }
    }

    static bool OpenApp(string mode, Options o)
    {
        string dir = ResolveInstallDir(o);
        if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "oa-session.exe")))
        {
            LineDanger("  Chưa cài đặt — chọn [1] để cài toàn bộ trước khi mở app.");
            return false;
        }
        string label = mode == "antigravity" ? "Antigravity" : "OpenCode";
        bool already = mode == "antigravity" ? AgyRunning() : OcRunning();
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(dir, "oa-session.exe"), mode);
            psi.UseShellExecute = false;
            psi.WorkingDirectory = dir;
            psi.CreateNoWindow = true;
            Process.Start(psi);
            if (already) LineMuted("  " + label + " đang chạy sẵn — oa-session đã vào để giữ stack.");
            else LineAccent("  ▶ Đã mở " + label + " — stack tự bật theo app và tự tắt sạch khi đóng app.");
            return true;
        }
        catch (Exception ex)
        {
            LineDanger("  Không mở được " + label + ": " + ex.Message);
            return false;
        }
    }

    static bool RunUninstall(Options o)
    {
        Banner();
        LineFg(o.Purge ? "  Gỡ cài đặt stack + DEX Terminal" : "  Gỡ cài đặt stack");
        LineBlank();
        string dir = ResolveInstallDir(o);
        string args = "-DexHome " + PsQuote(HomeDir);
        if (!string.IsNullOrEmpty(dir)) args += " -InstallDir " + PsQuote(dir);
        if (o.Purge) args += " -RemoveTerminal";
        RunResult r = RunPowerShell(Path.Combine(PayloadDir, "uninstall.ps1"), args, "gỡ cài đặt", Path.GetTempPath());
        bool ok = r.ExitCode == 0;
        try { if (ok && !o.Purge && File.Exists(RecordFile)) File.Delete(RecordFile); } catch { }
        LineBlank();
        if (ok)
        {
            LineAccent("  ✔ Gỡ cài đặt xong." + (o.Purge ? " DEX Terminal sẽ tự xoá nốt sau khi thoát." : " DEX Terminal vẫn giữ lại trên máy."));
        }
        else LineDanger("  ✖ Gỡ cài đặt chưa trọn vẹn (exit " + r.ExitCode + ") — xem log.");
        LineBlank();
        return ok;
    }

    static string CurrentLogPath { get { return _currentLogPath ?? ""; } }
    static string _currentLogPath;

    static void ShowLatestLog()
    {
        string path = CurrentLogPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            try
            {
                if (Directory.Exists(LogsDir))
                {
                    string[] files = Directory.GetFiles(LogsDir, "dex-*.log");
                    DateTime best = DateTime.MinValue;
                    foreach (string f in files)
                    {
                        DateTime t = File.GetLastWriteTime(f);
                        if (t > best) { best = t; path = f; }
                    }
                }
            }
            catch { }
        }
        Banner();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            LineMuted("  Chưa có log nào.");
            return;
        }
        LineBlank();
        SegFg("  Log: ", true); SegFg(path, false); EndLine();
        LineBlank();
        List<string> lines = new List<string>();
        try
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
            {
                string l;
                while ((l = sr.ReadLine()) != null) lines.Add(l);
            }
        }
        catch (Exception ex) { LineDanger("  Không đọc được log: " + ex.Message); return; }
        int start = lines.Count > 140 ? lines.Count - 140 : 0;
        for (int i = start; i < lines.Count; i++) ChildLine(lines[i]);
        if (start > 0) LineMuted("  ... (" + start + " dòng trước đó trong file)");
        LineBlank();
    }
}
