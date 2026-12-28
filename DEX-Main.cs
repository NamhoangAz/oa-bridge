// language: C#, file: DEX-Main.cs, target: Windows 10/11 (.NET Framework 4.x, C# 5)
// *Main = parse args -> {help, version, kill-dry, cleanup, status, verify,
//  uninstall/purge, auto, menu, default install+menu}. One console exe, payload embedded.*
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

static partial class Dex
{
    static bool IsYes(string s)
    {
        if (s == null) return false;
        string t = s.Trim().ToLowerInvariant();
        return t == "y" || t == "yes";
    }

    static Options CloneOptions(Options o)
    {
        Options c = new Options();
        c.Help = o.Help; c.ShowVersion = o.ShowVersion; c.Status = o.Status; c.KillDry = o.KillDry;
        c.Auto = o.Auto; c.Menu = o.Menu; c.Verify = o.Verify; c.Cleanup = o.Cleanup;
        c.Uninstall = o.Uninstall; c.Purge = o.Purge; c.Yes = o.Yes;
        c.NoStop = o.NoStop; c.NoMenu = o.NoMenu; c.NoSelfInstall = o.NoSelfInstall;
        c.NoShortcuts = o.NoShortcuts; c.Plain = o.Plain; c.InstallDir = o.InstallDir;
        c.OpenMode = o.OpenMode; c.Doctor = o.Doctor;
        return c;
    }

    static void WaitEnter(string label)
    {
        if (label == null) label = "Nhấn Enter để quay lại menu...";
        Seg("  ", FG_R, FG_G, FG_B, false);
        SegMuted(label);
        try { Console.ReadLine(); } catch { }
        EndLine();
    }

    static void RunMenu(Options o)
    {
        while (true)
        {
            ClearScreen();
            Banner();
            DrawDashboard(o);
            LineBlank();
            DrawMenu();
            LineBlank();
            Seg("  dex ", ACCENT_R, ACCENT_G, ACCENT_B, true);
            Seg("› ", FG_R, FG_G, FG_B, false);
            string line;
            try { line = Console.ReadLine(); } catch { line = null; }
            if (line == null) { LineBlank(); return; }
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line == "?" || line == "h" || line == "help" || line == "menu")
            {
                PrintMenuHelp();
                WaitEnter(null);
                continue;
            }
            ClearScreen();

            bool bad = false, verbose = false, quit = false, quick = false;
            foreach (char raw in line)
            {
                char ch = raw;
                if (ch == ' ' || ch == ',' || ch == '-' || ch == ';' || ch == '+') continue;
                if (ch < '0' || ch > '9') { bad = true; break; }
                switch (ch)
                {
                    case '0':
                        quit = true;
                        break;
                    case '1':
                        RunPipeline(o);
                        verbose = true;
                        break;
                    case '2':
                        RunVerifyOnly(o);
                        verbose = true;
                        break;
                    case '3':
                        RunCleanupOnly(o);
                        verbose = true;
                        break;
                    case '4':
                        OpenApp("antigravity", o);
                        quick = true;
                        break;
                    case '5':
                        OpenApp("opencode", o);
                        quick = true;
                        break;
                    case '6':
                    {
                        Seg("  Gỡ cài đặt stack khỏi máy này? ", FG_R, FG_G, FG_B, true);
                        SegMuted("[y/N] ");
                        Console.Out.Flush();
                        string a1;
                        try { a1 = Console.ReadLine(); } catch { a1 = null; }
                        LineBlank();
                        if (a1 == null) { quit = true; break; }
                        if (!IsYes(a1))
                        {
                            LineMuted("  Đã huỷ gỡ cài đặt.");
                            verbose = true;
                            break;
                        }
                        Options uo = CloneOptions(o);
                        uo.Uninstall = true; uo.Purge = false; uo.Yes = true;
                        bool uok = RunUninstall(uo);
                        if (uok)
                        {
                            Seg("  Xoá luôn DEX Terminal khỏi máy? ", FG_R, FG_G, FG_B, true);
                            SegMuted("[y/N] ");
                            Console.Out.Flush();
                            string a2;
                            try { a2 = Console.ReadLine(); } catch { a2 = null; }
                            LineBlank();
                            if (a2 != null && IsYes(a2))
                            {
                                Options po = CloneOptions(o);
                                po.Uninstall = true; po.Purge = true; po.Yes = true;
                                CloseLog();
                                RunUninstall(po);
                                quit = true;
                                break;
                            }
                        }
                        verbose = true;
                        break;
                    }
                    case '7':
                        ShowLatestLog();
                        verbose = true;
                        break;
                    case '8':
                        quick = true;
                        break;
                    case '9':
                        OpenApp("antigravity", o);
                        OpenApp("opencode", o);
                        WaitStackHealthy("both");
                        verbose = true;
                        break;
                    default:
                        bad = true;
                        break;
                }
                if (bad || quit) break;
            }
            if (quit)
            {
                LineMuted("  Đã thoát DEX Terminal — stack không chạy nền.");
                return;
            }
            if (bad)
            {
                LineWarn("  Lựa chọn không hợp lệ — chỉ dùng các số 0-9 (vd: 14 = cài xong mở Antigravity).");
                verbose = true;
            }
            if (verbose) WaitEnter(null);
            else if (quick) System.Threading.Thread.Sleep(500);
        }
    }

    static void PrintMenuHelp()
    {
        Banner();
        LineFg("  Menu số — gõ số rồi Enter. Nối nhiều số liền nhau để chạy liên tiếp:");
        LineBlank();
        SegAccent("    14", true); LineMuted("   cài đặt toàn bộ, xong mở Antigravity");
        SegAccent("    15", true); LineMuted("   cài đặt toàn bộ, xong mở OpenCode");
        SegAccent("    9", true);  LineMuted("    mở cả Antigravity + OpenCode, chờ stack đủ cổng");
        SegAccent("    2", true);  LineMuted("    kiểm chứng stack");
        SegAccent("    3", true);  LineMuted("    dọn tiến trình stack đang chạy");
        SegAccent("    6", true);  LineMuted("    gỡ cài đặt (hỏi xác nhận; có thể xoá luôn DEX Terminal)");
        SegAccent("    7", true);  LineMuted("    xem log lần chạy gần nhất");
        SegAccent("    0", true);  LineMuted("    thoát");
        LineBlank();
        LineMuted("  Các bước có output (1,2,3,6,7) sẽ chờ Enter trước khi vẽ lại menu.");
        LineBlank();
    }

    static void PrintHelp()
    {
        Console.WriteLine("DEX Terminal v" + Version + " — một file .exe điều khiển toàn bộ stack Antigravity/OpenCode (oa-bridge).");
        Console.WriteLine();
        Console.WriteLine("CÁCH DÙNG");
        Console.WriteLine("  DEX-Terminal.exe                 cài nếu còn thiếu, rồi mở menu số (mặc định)");
        Console.WriteLine("  DEX-Terminal.exe --auto          luôn chạy pipeline 6 bước rồi mở menu");
        Console.WriteLine("  DEX-Terminal.exe --menu          chỉ mở menu số");
        Console.WriteLine("  DEX-Terminal.exe --start         auto: mở Antigravity, oa-session bật đủ stack");
        Console.WriteLine("  DEX-Terminal.exe --open both     auto: mở cả Antigravity + OpenCode, chờ đủ cổng stack");
        Console.WriteLine();
        Console.WriteLine("PIPELINE 6 BƯỚC");
        Console.WriteLine("  1. Dừng tiến trình stack cũ (oa-session, Antigravity, OpenCode, opencode-cli, unlimitedcode,");
        Console.WriteLine("     magpie, agy-byom, bridge.mjs, theme daemon)");
        Console.WriteLine("  2. Tải & cài thứ thiếu (Node 24, Antigravity, OpenCode 2.2.7) + cấu hình stack");
        Console.WriteLine("  3. Chặn khởi động cùng Windows (Startup + scheduled task)");
        Console.WriteLine("  4. Shortcut DEX Terminal (Desktop + Start Menu)");
        Console.WriteLine("  5. Kiểm chứng (verify.ps1: PASS/FAIL/SKIP)");
        Console.WriteLine("  6. Hoàn tất");
        Console.WriteLine();
        Console.WriteLine("MENU SỐ (gõ số, nối chuỗi để chạy liền: 14 = cài xong mở Antigravity)");
        Console.WriteLine("  [1] Cài đặt toàn bộ   [2] Kiểm chứng   [3] Dọn tiến trình");
        Console.WriteLine("  [4] Mở Antigravity    [5] Mở OpenCode  [6] Gỡ cài đặt");
        Console.WriteLine("  [7] Xem log           [8] Làm mới      [9] Mở cả hai app   [0] Thoát");
        Console.WriteLine();
        Console.WriteLine("TÙY CHỌN");
        Console.WriteLine("  --auto, --install         luôn chạy pipeline 6 bước");
        Console.WriteLine("  --menu                    chỉ mở menu số");
        Console.WriteLine("  --open <app>              antigravity | opencode | both — mở app, chờ stack đủ cổng");
        Console.WriteLine("                            (24180 gateway · 24210 bridge · 42987 unlimitedcode)");
        Console.WriteLine("  --start                   alias của --open antigravity");
        Console.WriteLine("  --doctor                  chẩn đoán stack (node 24, cổng, service, bridge, log) rồi thoát");
        Console.WriteLine("  --verify                  chạy verify.ps1 rồi thoát (0 = đạt)");
        Console.WriteLine("  --cleanup, --kill         chỉ dừng các tiến trình stack");
        Console.WriteLine("  --uninstall               gỡ stack (giữ DEX Terminal)");
        Console.WriteLine("  --purge                   gỡ stack + xoá luôn DEX Terminal");
        Console.WriteLine("  --status                  in bảng trạng thái rồi thoát");
        Console.WriteLine("  --kill-dry                liệt kê tiến trình sẽ dừng, không dừng gì");
        Console.WriteLine("  --install-dir <path>      thư mục runtime (luôn kết thúc bằng oa-bridge)");
        Console.WriteLine("  --yes, -y                 không hỏi xác nhận (gỡ cài đặt)");
        Console.WriteLine("  --no-stop                 bỏ qua bước dừng tiến trình cũ");
        Console.WriteLine("  --no-menu                 không mở menu sau khi chạy pipeline");
        Console.WriteLine("  --no-self-install         không copy exe vào <home>\\DEX-Terminal.exe");
        Console.WriteLine("  --no-shortcuts            không tạo shortcut Desktop/Start Menu");
        Console.WriteLine("  --plain                   tắt màu, output thuần text");
        Console.WriteLine("  --help, -h                in trợ giúp này");
        Console.WriteLine("  --version, -v             in phiên bản");
        Console.WriteLine();
        Console.WriteLine("BIẾN MÔI TRƯỜNG");
        Console.WriteLine("  DEX_HOME                  thư mục home của DEX (mặc định %LOCALAPPDATA%\\DEX)");
        Console.WriteLine("  DEX_KILL_EXCLUDE / OA_KILL_EXCLUDE   tên process không được dừng (cách nhau bởi , ; khoảng trắng)");
        Console.WriteLine("  DEX_NO_SHORTCUTS=1        không tạo shortcut");
        Console.WriteLine("  DEX_NO_SELF_INSTALL=1     không copy exe vào home");
        Console.WriteLine("  NO_COLOR=1                tắt màu");
        Console.WriteLine();
        Console.WriteLine("VÍ DỤ");
        Console.WriteLine("  DEX-Terminal.exe --auto --no-menu --install-dir C:\\Users\\me\\oa-bridge");
        Console.WriteLine("  DEX-Terminal.exe --status");
        Console.WriteLine("  DEX-Terminal.exe --purge --yes");
        Console.WriteLine();
        Console.WriteLine("GHI CHÚ");
        Console.WriteLine("  - Stack chỉ chạy khi Antigravity/OpenCode mở; đóng app là tắt sạch. Không khởi động cùng Windows.");
        Console.WriteLine("  - Home: %LOCALAPPDATA%\\DEX (payload giải nén ở payload\\<version>, log ở logs\\).");
    }

    static int Main(string[] args)
    {
        string argErr;
        Options o = ParseArgs(args, out argErr);
        if (o == null)
        {
            InitUi(true, true);
            Console.Error.WriteLine("DEX Terminal: " + argErr);
            Console.Error.WriteLine();
            PrintHelp();
            return 2;
        }
        if (o.Help)
        {
            InitUi(true, true);
            PrintHelp();
            return 0;
        }
        if (o.ShowVersion)
        {
            Console.WriteLine("DEX Terminal v" + Version);
            return 0;
        }

        _currentLogPath = Path.Combine(LogsDir, "dex-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        InitUi(o.Plain, o.Status || o.KillDry);
        NormalizeProxyEnv();

        if (o.KillDry)
        {
            List<string> excl;
            List<ProcItem> found = FindStackProcesses(out excl);
            Console.WriteLine("DEX kill dry run - nothing is killed");
            Console.WriteLine("would stop (" + found.Count + "): " + (found.Count == 0 ? "(none)" : JoinProcNames(found)));
            foreach (ProcItem it in found)
                Console.WriteLine("  pid=" + it.Pid + "  " + it.Label + "  (" + it.Name + ")");
            if (excl.Count > 0) Console.WriteLine("excluded by env: " + string.Join(", ", excl.ToArray()));
            return 0;
        }

        if (o.Cleanup)
        {
            try { Directory.CreateDirectory(LogsDir); } catch { }
            OpenLog(_currentLogPath);
            bool ok = RunCleanupOnly(o);
            CloseLog();
            return ok ? 0 : 1;
        }

        if (o.Status)
        {
            try { Directory.CreateDirectory(LogsDir); } catch { }
            OpenLog(_currentLogPath);
            Banner();
            DrawDashboard(o);
            LineBlank();
            InstalledChecks ic = CheckInstalled(o);
            SegFg("  Home     ", true); SegMuted(HomeDir); EndLine();
            SegFg("  Runtime  ", true); SegMuted(ic.InstallDir ?? "(chưa cài)"); EndLine();
            SegFg("  Payload  ", true); SegMuted(PayloadDir + (Directory.Exists(PayloadDir) ? "" : "  (chưa giải nén)")); EndLine();
            SegFg("  Log      ", true); SegMuted(_currentLogPath); EndLine();
            LineBlank();
            CloseLog();
            return 0;
        }

        try { EnsureHome(o); }
        catch (Exception ex)
        {
            InitUi(true, false);
            Console.Error.WriteLine("DEX Terminal: " + ex.Message);
            return 1;
        }
        try { Directory.CreateDirectory(LogsDir); } catch { }
        OpenLog(_currentLogPath);
        LogOnly("DEX Terminal v" + Version + " | args: " + string.Join(" ", args));
        LogOnly("Home=" + HomeDir + " | payload=" + PayloadDir);

        if (o.Verify)
        {
            bool ok = RunVerifyOnly(o);
            CloseLog();
            return ok ? 0 : 1;
        }

        if (o.Uninstall)
        {
            if (!o.Yes)
            {
                Banner();
                LineWarn(o.Purge ? "  Gỡ cài đặt stack + DEX Terminal (purge) — không hoàn tác." : "  Gỡ cài đặt stack (giữ DEX Terminal) — không hoàn tác.");
                LineMuted("  Xoá: runtime, agent llm-bridge.md, plugin unlimitedcode, %LOCALAPPDATA%\\UnlimitedCode, agy-byom,");
                LineMuted("        shortcut oa-session, autostart, HKCU env. Giữ: Node, Antigravity, OpenCode.");
                Seg("  Xác nhận? ", FG_R, FG_G, FG_B, true);
                SegMuted("[y/N] ");
                Console.Out.Flush();
                string ans;
                try { ans = Console.ReadLine(); } catch { ans = null; }
                LineBlank();
                if (!IsYes(ans))
                {
                    LineMuted("  Đã huỷ.");
                    CloseLog();
                    return 0;
                }
            }
            if (o.Purge) CloseLog();
            bool ok = RunUninstall(o);
            if (!o.Purge) CloseLog();
            return ok ? 0 : 1;
        }

        if (o.Doctor)
        {
            bool dok = RunDoctorOnly(o);
            CloseLog();
            return dok ? 0 : 1;
        }

        if (!string.IsNullOrEmpty(o.OpenMode))
        {
            bool openOk = RunOpenMode(o);
            CloseLog();
            return openOk ? 0 : 1;
        }

        if (o.Auto)
        {
            bool ok = RunPipeline(o);
            if (ok && !o.NoMenu) RunMenu(o);
            CloseLog();
            return ok ? 0 : 1;
        }

        if (o.Menu)
        {
            RunMenu(o);
            CloseLog();
            return 0;
        }

        // no-arg default: install when anything is missing, then the number menu.
        InstalledChecks c = CheckInstalled(o);
        if (c.All)
        {
            RunMenu(o);
            CloseLog();
            return 0;
        }
        bool pok = RunPipeline(o);
        if (!pok || o.NoMenu)
        {
            CloseLog();
            return pok ? 0 : 1;
        }
        WaitEnter("Nhấn Enter để mở menu...");
        RunMenu(o);
        CloseLog();
        return 0;
    }
}
