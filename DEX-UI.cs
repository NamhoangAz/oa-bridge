// language: C#, file: DEX-UI.cs, target: Windows 10/11 (.NET Framework 4.x, C# 5)
// *ANSI truecolor needs ENABLE_VIRTUAL_TERMINAL_PROCESSING (0x0004); when stdout is
//  redirected or NO_COLOR is set the whole UI falls back to plain text so logs parse.*
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

static partial class Dex
{
    // ---- design tokens (ui-ux-pro-max: Dark Mode OLED CLI) ----
    const int BG_R = 15, BG_G = 23, BG_B = 42;          // #0F172A base
    const int CARD_R = 27, CARD_G = 35, CARD_B = 54;    // #1B2336 card
    const int FG_R = 248, FG_G = 250, FG_B = 252;       // #F8FAFC foreground
    const int MUTED_R = 148, MUTED_G = 163, MUTED_B = 184; // #94A3B8 muted
    const int ACCENT_R = 34, ACCENT_G = 197, ACCENT_B = 94; // #22C55E CTA/ok
    const int DANGER_R = 239, DANGER_G = 68, DANGER_B = 68; // #EF4444 error
    const int BORDER_R = 71, BORDER_G = 85, BORDER_B = 105; // #475569 border
    const int WARN_R = 245, WARN_G = 158, WARN_B = 11;      // #F59E0B warn

    static bool _vt;
    static bool _color;
    static bool _unicode = true;
    static StreamWriter _log;
    static readonly object ConsoleGate = new object();
    static readonly StringBuilder _lineBuf = new StringBuilder(256);
    const string ESC = "\u001b[";

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetConsoleTitle(string lpConsoleTitle);

    static void InitUi(bool plain, bool noTitle)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); }
        catch { _unicode = false; }
        _color = false;
        _vt = false;
        bool noColor = Environment.GetEnvironmentVariable("NO_COLOR") != null;
        if (!plain && !noColor && !Console.IsOutputRedirected)
        {
            try
            {
                IntPtr h = GetStdHandle(-11);
                uint mode;
                if (GetConsoleMode(h, out mode) && SetConsoleMode(h, mode | 0x0004))
                {
                    _vt = true;
                    _color = true;
                }
            }
            catch { }
        }
        if (!noTitle)
        {
            try { SetConsoleTitle("DEX Terminal"); } catch { }
        }
        if (_vt) SetBase();
    }

    static void OpenLog(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                _log = new StreamWriter(path, true, new UTF8Encoding(false));
                _log.AutoFlush = true;
            }
        }
        catch { _log = null; }
    }

    static void CloseLog()
    {
        try { if (_log != null) _log.Dispose(); } catch { }
        _log = null;
    }

    static string BaseSgr()
    {
        return ESC + "0m" + ESC + "48;2;" + BG_R + ";" + BG_G + ";" + BG_B + "m" + ESC + "38;2;" + FG_R + ";" + FG_G + ";" + FG_B + "m";
    }

    static void SetBase()
    {
        if (_vt) { lock (ConsoleGate) { Console.Write(BaseSgr()); } }
    }

    static int W
    {
        get
        {
            int w = 100;
            try { if (!Console.IsOutputRedirected) w = Console.WindowWidth; } catch { w = 100; }
            if (w < 76) w = 76;
            if (w > 104) w = 104;
            return w;
        }
    }

    static void ClearScreen()
    {
        if (_vt && !Console.IsInputRedirected)
        {
            lock (ConsoleGate)
            {
                Console.Write(BaseSgr() + ESC + "2J" + ESC + "H");
            }
        }
        else if (!Console.IsOutputRedirected)
        {
            try { Console.Clear(); } catch { }
        }
    }

    static string Paint(int r, int g, int b, bool bold)
    {
        return ESC + (bold ? "1;" : "0;") + "38;2;" + r + ";" + g + ";" + b + "m";
    }

    static void Seg(string text, int r, int g, int b, bool bold)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (ConsoleGate)
        {
            _lineBuf.Append(text);
            if (_color) Console.Write(Paint(r, g, b, bold) + text + ESC + "0m" + ESC + "48;2;" + BG_R + ";" + BG_G + ";" + BG_B + "m" + ESC + "38;2;" + FG_R + ";" + FG_G + ";" + FG_B + "m");
            else Console.Write(text);
        }
    }

    static void SegFg(string t, bool bold) { Seg(t, FG_R, FG_G, FG_B, bold); }
    static void SegMuted(string t) { Seg(t, MUTED_R, MUTED_G, MUTED_B, false); }
    static void SegAccent(string t, bool bold) { Seg(t, ACCENT_R, ACCENT_G, ACCENT_B, bold); }
    static void SegDanger(string t, bool bold) { Seg(t, DANGER_R, DANGER_G, DANGER_B, bold); }
    static void SegWarn(string t, bool bold) { Seg(t, WARN_R, WARN_G, WARN_B, bold); }
    static void SegBorder(string t) { Seg(t, BORDER_R, BORDER_G, BORDER_B, false); }

    static void EndLine()
    {
        lock (ConsoleGate)
        {
            if (_vt) Console.Write(ESC + "K");
            Console.WriteLine();
            if (_log != null) { try { _log.WriteLine(_lineBuf.ToString()); } catch { } }
            _lineBuf.Length = 0;
        }
    }

    static void LineFg(string t) { SegFg(t, false); EndLine(); }
    static void LineMuted(string t) { SegMuted(t); EndLine(); }
    static void LineAccent(string t) { SegAccent(t, true); EndLine(); }
    static void LineDanger(string t) { SegDanger(t, true); EndLine(); }
    static void LineWarn(string t) { SegWarn(t, false); EndLine(); }
    static void LineBlank() { EndLine(); }

    // pill: colored background badge " OK " / plain [OK]; same display width in both modes
    static void Pill(string text, int bgR, int bgG, int bgB, int fgR, int fgG, int fgB, bool bold)
    {
        lock (ConsoleGate)
        {
            _lineBuf.Append('[').Append(text).Append(']');
            if (_color)
            {
                string s = ESC + "0m" + (bold ? "1;" : "0;") + "48;2;" + bgR + ";" + bgG + ";" + bgB + "m" + ESC + "38;2;" + fgR + ";" + fgG + ";" + fgB + "m " + text + " " + ESC + "0m" + ESC + "48;2;" + BG_R + ";" + BG_G + ";" + BG_B + "m" + ESC + "38;2;" + FG_R + ";" + FG_G + ";" + FG_B + "m";
                Console.Write(s);
            }
            else Console.Write("[" + text + "]");
        }
    }

    // ---- segmented lines ----
    const int K_FG = 0, K_MUTED = 1, K_ACCENT = 2, K_DANGER = 3, K_WARN = 4, K_BORDER = 5;
    const int K_ACCENT_B = 10, K_FG_B = 11;
    const int K_PILL_OK = 6, K_PILL_BAD = 7, K_PILL_MUTE = 8, K_PILL_WARN = 9, K_PILL_INFO = 12;

    class Part
    {
        public string Text;
        public int Kind;
        public Part(string t, int k) { Text = t; Kind = k; }
    }

    static bool IsPill(int k) { return (k >= 6 && k <= 9) || k == 12; }
    static int PartLen(Part p) { return p.Text.Length + (IsPill(p.Kind) ? 2 : 0); }
    static Part F(string t) { return new Part(t, K_FG); }
    static Part Mu(string t) { return new Part(t, K_MUTED); }
    static Part Ac(string t) { return new Part(t, K_ACCENT); }
    static Part Dg(string t) { return new Part(t, K_DANGER); }
    static Part Wn(string t) { return new Part(t, K_WARN); }
    static Part Bdr(string t) { return new Part(t, K_BORDER); }
    static Part AcB(string t) { return new Part(t, K_ACCENT_B); }
    static Part FgB(string t) { return new Part(t, K_FG_B); }
    static Part Ok(string t) { return new Part(t, K_PILL_OK); }
    static Part Bad(string t) { return new Part(t, K_PILL_BAD); }
    static Part Mute(string t) { return new Part(t, K_PILL_MUTE); }
    static Part WarnP(string t) { return new Part(t, K_PILL_WARN); }
    static Part Info(string t) { return new Part(t, K_PILL_INFO); }

    static void RenderPart(Part p)
    {
        switch (p.Kind)
        {
            case K_FG: SegFg(p.Text, false); break;
            case K_MUTED: SegMuted(p.Text); break;
            case K_ACCENT: SegAccent(p.Text, false); break;
            case K_DANGER: SegDanger(p.Text, false); break;
            case K_WARN: SegWarn(p.Text, false); break;
            case K_BORDER: SegBorder(p.Text); break;
            case K_ACCENT_B: SegAccent(p.Text, true); break;
            case K_FG_B: SegFg(p.Text, true); break;
            case K_PILL_OK: Pill(p.Text, ACCENT_R, ACCENT_G, ACCENT_B, BG_R, BG_G, BG_B, true); break;
            case K_PILL_BAD: Pill(p.Text, DANGER_R, DANGER_G, DANGER_B, FG_R, FG_G, FG_B, true); break;
            case K_PILL_MUTE: Pill(p.Text, CARD_R, CARD_G, CARD_B, MUTED_R, MUTED_G, MUTED_B, false); break;
            case K_PILL_WARN: Pill(p.Text, WARN_R, WARN_G, WARN_B, BG_R, BG_G, BG_B, true); break;
            case K_PILL_INFO: Pill(p.Text, BORDER_R, BORDER_G, BORDER_B, FG_R, FG_G, FG_B, false); break;
        }
    }

    // ---- box drawing ----
    static string Ch(string uni, string ascii) { return _unicode ? uni : ascii; }
    static string BoxH { get { return Ch("─", "-"); } }
    static string BoxV { get { return Ch("│", "|"); } }

    static void BoxTop(string title)
    {
        int w = W;
        int used = 3 + (title.Length > 0 ? title.Length + 1 : 0);
        int n = w - used - 1; if (n < 0) n = 0;
        Seg(Ch("┌", "+") + BoxH + " ", BORDER_R, BORDER_G, BORDER_B, false);
        if (title.Length > 0)
        {
            Seg(title.ToUpperInvariant() + " ", MUTED_R, MUTED_G, MUTED_B, false);
        }
        Seg(Repeat(BoxH, n) + Ch("┐", "+"), BORDER_R, BORDER_G, BORDER_B, false);
        EndLine();
    }

    static string Repeat(string s, int n)
    {
        if (n <= 0) return "";
        StringBuilder b = new StringBuilder(s.Length * n);
        for (int i = 0; i < n; i++) b.Append(s);
        return b.ToString();
    }

    static void BoxBottom()
    {
        int w = W;
        Seg(Ch("└", "+") + Repeat(BoxH, Math.Max(0, w - 2)) + Ch("┘", "+"), BORDER_R, BORDER_G, BORDER_B, false);
        EndLine();
    }

    static void BoxSep()
    {
        int w = W;
        Seg(Ch("├", "+") + Repeat(BoxH, Math.Max(0, w - 2)) + Ch("┤", "+"), BORDER_R, BORDER_G, BORDER_B, false);
        EndLine();
    }

    static void BoxParts(params Part[] parts)
    {
        int budget = W - 4;
        Seg(BoxV + " ", BORDER_R, BORDER_G, BORDER_B, false);
        if (budget < 0) budget = 0;
        foreach (Part p in parts)
        {
            if (budget <= 0) break;
            int extra = IsPill(p.Kind) ? 2 : 0;
            int avail = budget - extra;
            if (avail <= 0) break;
            string t = p.Text;
            if (t == null) t = "";
            if (t.Length > avail) t = t.Substring(0, avail);
            RenderPart(new Part(t, p.Kind));
            budget -= (t.Length + extra);
        }
        if (budget > 0) Seg(new string(' ', budget), FG_R, FG_G, FG_B, false);
        Seg(" " + BoxV, BORDER_R, BORDER_G, BORDER_B, false);
        EndLine();
    }

    static void BoxText(string text)
    {
        BoxParts(F(text ?? ""));
    }

    static string Clip(string s, int max)
    {
        if (s == null) return "";
        if (s.Length <= max) return s;
        if (max <= 2) return s.Substring(0, max);
        return s.Substring(0, max - 2) + "..";
    }

    // ---- brand banner ----
    static readonly string[] BannerArt = new string[]
    {
        "██████╗ ███████╗██╗  ██╗",
        "██╔══██╗██╔════╝╚██╗██╔╝",
        "██║  ██║█████╗   ╚███╔╝ ",
        "██║  ██║██╔══╝   ██╔██╗ ",
        "██████╔╝███████╗██╔╝ ██╗",
        "╚═════╝ ╚══════╝╚═╝  ╚═╝"
    };

    static void Banner()
    {
        LineBlank();
        if (!_unicode)
        {
            Seg("  DEX ", ACCENT_R, ACCENT_G, ACCENT_B, true);
            Seg("TERMINAL  v" + Version, FG_R, FG_G, FG_B, true);
            SegMuted("  - dieu khien bang so, cac buoc lien ket");
            EndLine();
            LineMuted("  stack song khi app mo, tat sach khi dong ca hai app, watcher an chay cung Windows");
            LineBlank();
            return;
        }
        string[] tags = new string[]
        {
            "DEX TERMINAL  v" + Version,
            "điều khiển bằng số · các bước liên kết",
            "stack sống khi app mở · tắt sạch khi đóng cả hai app",
            "watcher ẩn chạy cùng Windows · tự bật stack khi app xuất hiện",
            "",
            ""
        };
        for (int i = 0; i < BannerArt.Length; i++)
        {
            Seg(BannerArt[i], ACCENT_R, ACCENT_G, ACCENT_B, true);
            if (tags[i].Length > 0)
            {
                Seg("   ", BG_R, BG_G, BG_B, false);
                if (i == 0)
                {
                    Seg("DEX TERMINAL", FG_R, FG_G, FG_B, true);
                    Seg("  v" + Version, ACCENT_R, ACCENT_G, ACCENT_B, true);
                }
                else SegMuted(tags[i]);
            }
            EndLine();
        }
        LineBlank();
    }

    // ---- streamed child-output line (no newline capture; handles logging too) ----
    static void ChildLine(string raw)
    {
        if (raw == null) return;
        raw = raw.TrimEnd('\r');
        lock (ConsoleGate)
        {
            SegBorder("  " + BoxV + " ");
            if (raw.StartsWith("==>"))
            {
                SegAccent(raw, true);
            }
            else if (raw.IndexOf("[FAIL]") >= 0 || raw.StartsWith("INSTALL FAILED"))
            {
                SegDanger(raw, true);
            }
            else if (raw.IndexOf("[warn]") >= 0)
            {
                SegWarn(raw, false);
            }
            else if (raw.IndexOf("[ok]") >= 0)
            {
                int idx = raw.IndexOf("[ok]");
                SegFg(raw.Substring(0, idx), false);
                SegAccent("[ok]", true);
                SegFg(raw.Substring(idx + 4), false);
            }
            else if (raw.TrimStart().StartsWith("[PASS]"))
            {
                SegAccent(raw, false);
            }
            else if (raw.TrimStart().StartsWith("[FAIL]"))
            {
                SegDanger(raw, true);
            }
            else if (raw.TrimStart().StartsWith("[SKIP]"))
            {
                SegMuted(raw);
            }
            else if (raw.StartsWith("Summary:"))
            {
                SegFg(raw, true);
            }
            else if (raw.StartsWith("=="))
            {
                SegAccent(raw, true);
            }
            else
            {
                SegFg(raw, false);
            }
            EndLine();
        }
    }

    static void Heartbeat(string label, double seconds)
    {
        lock (ConsoleGate)
        {
            SegBorder("  " + BoxV + " ");
            SegMuted("  ... " + label + " - vẫn đang chạy (" + ((int)seconds) + "s)");
            EndLine();
        }
    }
}
