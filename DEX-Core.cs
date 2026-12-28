// language: C#, file: DEX-Core.cs, target: Windows 10/11 (.NET Framework 4.x, C# 5)
// *Process matching reads Win32_Process via System.Management; taskkill /T /F is used so
//  children (opencode-cli, MCP hosts, cmd wrappers) die with the matched parent.*
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

static partial class Dex
{
    const string Version = "1.3.0";
    const string ExeName = "DEX-Terminal.exe";

    class Options
    {
        public bool Help, ShowVersion, Status, Auto, Menu, Verify, Uninstall, Purge, Yes;
        public bool NoStop, NoMenu, NoSelfInstall, NoShortcuts, Plain, Doctor;
        public string OpenMode;
        public string InstallDir;
        public bool HasInstallDir { get { return !string.IsNullOrEmpty(InstallDir); } }
    }

    static string NormalizeOpenMode(string raw)
    {
        string m = (raw ?? "").Trim().ToLowerInvariant();
        if (m == "antigravity" || m == "agy") return "antigravity";
        if (m == "opencode" || m == "oc") return "opencode";
        if (m == "both" || m == "all") return "both";
        return null;
    }

    static Options ParseArgs(string[] args, out string error)
    {
        error = null;
        Options o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string low = a.ToLowerInvariant();
            if (low == "--help" || low == "-h" || low == "/?") o.Help = true;
            else if (low == "--version" || low == "-v") o.ShowVersion = true;
            else if (low == "--status") o.Status = true;
            else if (low == "--auto" || low == "--install") o.Auto = true;
            else if (low == "--menu") o.Menu = true;
            else if (low == "--verify") o.Verify = true;
            else if (low == "--uninstall") o.Uninstall = true;
            else if (low == "--purge") { o.Uninstall = true; o.Purge = true; }
            else if (low == "--yes" || low == "-y") o.Yes = true;
            else if (low == "--no-stop") o.NoStop = true;
            else if (low == "--no-menu") o.NoMenu = true;
            else if (low == "--no-self-install") o.NoSelfInstall = true;
            else if (low == "--no-shortcuts") o.NoShortcuts = true;
            else if (low == "--plain") o.Plain = true;
            else if (low == "--doctor") o.Doctor = true;
            else if (low == "--start") o.OpenMode = "antigravity";
            else if (low == "--open")
            {
                if (i + 1 >= args.Length) { error = "--open can thieu app: antigravity|opencode|both"; return null; }
                string m = NormalizeOpenMode(args[++i]);
                if (m == null) { error = "--open chi nhan: antigravity|opencode|both"; return null; }
                o.OpenMode = m;
            }
            else if (low.StartsWith("--open="))
            {
                string m = NormalizeOpenMode(a.Substring("--open=".Length));
                if (m == null) { error = "--open chi nhan: antigravity|opencode|both"; return null; }
                o.OpenMode = m;
            }
            else if (low == "--install-dir")
            {
                if (i + 1 >= args.Length) { error = "--install-dir can thieu duong dan"; return null; }
                o.InstallDir = args[++i];
            }
            else if (low.StartsWith("--install-dir=")) o.InstallDir = a.Substring("--install-dir=".Length);
            else { error = "tham so khong ho tro: " + a; return null; }
        }
        return o;
    }

    static string UserProfileDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }
    static string LocalAppDataDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
    static string RoamingAppDataDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } }
    static string DesktopDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } }
    static string ProgramsDir { get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); } }
    static string StartupDir { get { return Path.Combine(RoamingAppDataDir, @"Microsoft\Windows\Start Menu\Programs\Startup"); } }
    static string ExePath() { return Assembly.GetExecutingAssembly().Location; }

    static string HomeDir
    {
        get
        {
            string h = Environment.GetEnvironmentVariable("DEX_HOME");
            if (!string.IsNullOrEmpty(h)) return Path.GetFullPath(h);
            return Path.Combine(LocalAppDataDir, "DEX");
        }
    }
    static string PayloadDir { get { return Path.Combine(HomeDir, "payload", Version); } }
    static string LogsDir { get { return Path.Combine(HomeDir, "logs"); } }
    static string RecordFile { get { return Path.Combine(HomeDir, "install-dir.txt"); } }
    static string SelfExe { get { return Path.Combine(HomeDir, ExeName); } }

    static string NormalizeInstallDir(string dir)
    {
        if (string.IsNullOrEmpty(dir)) return null;
        string full = Path.GetFullPath(dir);
        string leaf = Path.GetFileName(full.TrimEnd('\\'));
        if (!string.Equals(leaf, "oa-bridge", StringComparison.OrdinalIgnoreCase))
            full = Path.Combine(full, "oa-bridge");
        return full;
    }

    static string ResolveInstallDir(Options o)
    {
        if (o != null && o.HasInstallDir) return NormalizeInstallDir(o.InstallDir);
        try
        {
            if (File.Exists(RecordFile))
            {
                string rec = File.ReadAllText(RecordFile).Trim();
                if (rec.Length > 0) return rec;
            }
        }
        catch { }
        string def = Path.Combine(UserProfileDir, "oa-bridge");
        if (Directory.Exists(def)) return def;
        return null;
    }

    static void RecordInstallDir(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(HomeDir);
            File.WriteAllText(RecordFile, dir, new UTF8Encoding(false));
        }
        catch { }
    }

    // ---- proxy normalisation: a dead local UnlimitedCode rotator must not trap downloads ----
    static void NormalizeProxyEnv()
    {
        string[] names = new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" };
        foreach (string n in names)
        {
            string v = Environment.GetEnvironmentVariable(n);
            if (string.IsNullOrEmpty(v)) continue;
            if (v.IndexOf("127.0.0.1:42987", StringComparison.OrdinalIgnoreCase) >= 0 ||
                v.IndexOf("localhost:42987", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Environment.SetEnvironmentVariable(n, null);
            }
        }
    }

    // ---- self install + payload extraction ----
    static void EnsureHome(Options o)
    {
        Directory.CreateDirectory(HomeDir);
        bool skipSelf = o != null && o.NoSelfInstall;
        string envSkip = Environment.GetEnvironmentVariable("DEX_NO_SELF_INSTALL");
        if (!skipSelf && string.IsNullOrEmpty(envSkip))
        {
            try
            {
                string cur = Path.GetFullPath(ExePath());
                string self = Path.GetFullPath(SelfExe);
                if (!string.Equals(cur, self, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(cur, self, true);
                }
            }
            catch (Exception ex) { LogOnly("self-copy skipped: " + ex.Message); }
        }
        EnsurePayload();
    }

    static void EnsurePayload()
    {
        string dir = PayloadDir;
        if (File.Exists(Path.Combine(dir, "install.ps1")) && File.Exists(Path.Combine(dir, "verify.ps1")) && File.Exists(Path.Combine(dir, "uninstall.ps1"))) return;
        Directory.CreateDirectory(dir);
        Stream s = null;
        try { s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"); }
        catch { s = null; }
        if (s == null)
        {
            string disk = Path.Combine(Path.GetDirectoryName(ExePath()), "payload.zip");
            if (File.Exists(disk)) s = File.OpenRead(disk);
        }
        if (s == null) throw new Exception("payload.zip resource khong co trong exe");
        using (s)
        using (ZipArchive zip = new ZipArchive(s, ZipArchiveMode.Read))
        {
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                string rel = (e.FullName ?? "").Replace('/', Path.DirectorySeparatorChar);
                if (rel.Length == 0) continue;
                string dst = Path.GetFullPath(Path.Combine(dir, rel));
                if (!dst.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) continue;
                if (rel.EndsWith(Path.DirectorySeparatorChar.ToString()))
                {
                    Directory.CreateDirectory(dst);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                using (Stream src = e.Open())
                using (FileStream fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] buf = new byte[81920];
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0) fs.Write(buf, 0, n);
                }
            }
        }
    }

    static void LogOnly(string msg)
    {
        try
        {
            if (_log != null) _log.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg);
        }
        catch { }
    }

    // ---- shortcuts (WScript.Shell via reflection, ASCII names only) ----
    static bool CreateShortcut(string lnk, string target, string args, string workDir, string desc)
    {
        try
        {
            if (File.Exists(lnk))
            {
                FileAttributes fa = File.GetAttributes(lnk);
                if ((fa & FileAttributes.ReadOnly) != 0) File.SetAttributes(lnk, fa & ~FileAttributes.ReadOnly);
            }
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            sc.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            sc.GetType().InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args ?? "" });
            sc.GetType().InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir ?? "" });
            sc.GetType().InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
            sc.GetType().InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc ?? "" });
            sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            return true;
        }
        catch (Exception ex) { LogOnly("shortcut failed (" + lnk + "): " + ex.Message); return false; }
    }

    static bool EnsureDexShortcuts(Options o)
    {
        if (o != null && o.NoShortcuts) return false;
        if (Environment.GetEnvironmentVariable("DEX_NO_SHORTCUTS") != null) return false;
        string target = File.Exists(SelfExe) ? SelfExe : ExePath();
        string work = Path.GetDirectoryName(target);
        bool a = CreateShortcut(Path.Combine(DesktopDir, "DEX Terminal.lnk"), target, "", work, "DEX Terminal - dieu khien stack bang so");
        bool b = CreateShortcut(Path.Combine(ProgramsDir, "DEX Terminal.lnk"), target, "", work, "DEX Terminal - dieu khien stack bang so");
        return a && b;
    }

    static bool DexShortcutExists()
    {
        return File.Exists(Path.Combine(DesktopDir, "DEX Terminal.lnk"));
    }

    // ---- process discovery ----
    class ProcItem
    {
        public int Pid;
        public string Name;
        public string Cmd;
        public string Label;
    }

    static readonly string[] StackNames = new string[]
    {
        "oa-session", "Antigravity", "Antigravity IDE", "OpenCode", "opencode-desktop",
        "opencode-cli", "unlimitedcode", "magpie", "magpie-bun", "agy-byom"
    };

    static Dictionary<string, bool> KillExcludeSet()
    {
        Dictionary<string, bool> set = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string raw = (Environment.GetEnvironmentVariable("DEX_KILL_EXCLUDE") ?? "") + "," + (Environment.GetEnvironmentVariable("OA_KILL_EXCLUDE") ?? "");
        foreach (string p in raw.Split(new char[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string t = p.Trim();
            if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
            if (t.Length > 0) set[t] = true;
        }
        return set;
    }

    static bool CmdHasAny(string cmd, string[] needles)
    {
        if (string.IsNullOrEmpty(cmd)) return false;
        foreach (string n in needles)
            if (cmd.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    static bool IsStackName(string baseName)
    {
        foreach (string n in StackNames)
            if (string.Equals(n, baseName, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static string StackCmdLabel(string baseName, string cmd)
    {
        if (string.Equals(baseName, "node", StringComparison.OrdinalIgnoreCase))
        {
            if (CmdHasAny(cmd, new string[] { "oa-bridge\\bridge.mjs", "oa-bridge/bridge.mjs" })) return "bridge";
            if (CmdHasAny(cmd, new string[] { "theme_daemon.js", "antigravity-custom-theme-mod" })) return "theme daemon";
        }
        if (string.Equals(baseName, "bun", StringComparison.OrdinalIgnoreCase) && CmdHasAny(cmd, new string[] { ".cache\\magpie", ".cache/magpie" })) return "magpie cache";
        if (string.Equals(baseName, "cmd", StringComparison.OrdinalIgnoreCase) && CmdHasAny(cmd, new string[] { "run-bridge-hidden.cmd", "start-bridge.cmd" })) return "bridge cmd";
        return null;
    }

    static List<ProcItem> FindStackProcesses(out List<string> excludedSeen)
    {
        excludedSeen = new List<string>();
        List<ProcItem> list = new List<ProcItem>();
        Dictionary<string, bool> excl = KillExcludeSet();
        int selfPid = Process.GetCurrentProcess().Id;
        HashSet<int> seen = new HashSet<int>();
        try
        {
            ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT ProcessId, Name, CommandLine FROM Win32_Process");
            foreach (ManagementObject mo in searcher.Get())
            {
                try
                {
                    int pid = Convert.ToInt32(mo["ProcessId"]);
                    string name = Convert.ToString(mo["Name"]) ?? "";
                    string cmd = Convert.ToString(mo["CommandLine"]) ?? "";
                    string baseName = Path.GetFileNameWithoutExtension(name);
                    if (baseName.Length == 0 || pid == selfPid || seen.Contains(pid)) continue;
                    // Hidden watcher (HKCU Run OaSessionWatch -> "oa-session.exe" watch): lives
                    // for the whole logon session, never a stack process to stop or report.
                    if (string.Equals(baseName, "oa-session", StringComparison.OrdinalIgnoreCase) &&
                        IsWatcherCmd(cmd)) continue;
                    string label = null;
                    if (IsStackName(baseName)) label = baseName;
                    else label = StackCmdLabel(baseName, cmd);
                    if (label == null) continue;
                    if (excl.ContainsKey(baseName))
                    {
                        excludedSeen.Add(baseName + "(" + pid + ")");
                        continue;
                    }
                    seen.Add(pid);
                    ProcItem it = new ProcItem();
                    it.Pid = pid; it.Name = baseName; it.Cmd = cmd; it.Label = label;
                    list.Add(it);
                }
                finally { mo.Dispose(); }
            }
        }
        catch (Exception ex)
        {
            LogOnly("WMI query failed: " + ex.Message);
            foreach (string n in StackNames)
            {
                if (excl.ContainsKey(n)) { excludedSeen.Add(n); continue; }
                try
                {
                    foreach (Process p in Process.GetProcessesByName(n))
                    {
                        if (p.Id == selfPid || seen.Contains(p.Id)) continue;
                        seen.Add(p.Id);
                        ProcItem it = new ProcItem();
                        it.Pid = p.Id; it.Name = n; it.Cmd = ""; it.Label = n;
                        list.Add(it);
                    }
                }
                catch { }
            }
        }
        return list;
    }

    static void KillPidTree(int pid)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                if (p != null)
                {
                    try { p.StandardOutput.ReadToEnd(); } catch { }
                    try { p.StandardError.ReadToEnd(); } catch { }
                    p.WaitForExit(5000);
                }
            }
        }
        catch { }
        try
        {
            Process p = Process.GetProcessById(pid);
            if (!p.HasExited) p.Kill();
        }
        catch { }
    }

    static List<ProcItem> StopStackProcesses(out List<string> excludedSeen, out List<ProcItem> remaining)
    {
        List<ProcItem> targets = FindStackProcesses(out excludedSeen);
        List<ProcItem> killed = new List<ProcItem>();
        foreach (ProcItem it in targets)
        {
            KillPidTree(it.Pid);
            killed.Add(it);
        }
        if (killed.Count > 0)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                List<string> dummyExcl;
                remaining = FindStackProcesses(out dummyExcl);
                if (remaining.Count == 0) break;
                Thread.Sleep(350);
            }
        }
        List<string> dummyExcl2;
        remaining = FindStackProcesses(out dummyExcl2);
        return killed;
    }

    // ---- ports + app status ----
    static bool PortOpen(int port)
    {
        TcpClient c = new TcpClient();
        try
        {
            IAsyncResult ar = c.BeginConnect("127.0.0.1", port, null, null);
            bool ok = ar.AsyncWaitHandle.WaitOne(180, false);
            if (ok) { c.EndConnect(ar); return true; }
            return false;
        }
        catch { return false; }
        finally { try { c.Close(); } catch { } }
    }

    static bool AnyProc(string name)
    {
        try { return Process.GetProcessesByName(name).Length > 0; }
        catch { return false; }
    }

    static bool AgyRunning() { return AnyProc("Antigravity") || AnyProc("Antigravity IDE"); }
    static bool OcRunning() { return AnyProc("OpenCode") || AnyProc("opencode-desktop"); }

    static bool IsWatcherCmd(string cmd)
    {
        return !string.IsNullOrEmpty(cmd) && Regex.IsMatch(cmd, @"\swatch(\s|$)", RegexOptions.IgnoreCase);
    }

    // HKCU Run OaSessionWatch (set by install.ps1): the hidden watcher that spawns the stack
    // host whenever Antigravity or OpenCode appears, however the app was launched.
    static bool WatcherRegistered()
    {
        try
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "OaSessionWatch", null);
            string s = Convert.ToString(v) ?? "";
            return s.IndexOf("oa-session", StringComparison.OrdinalIgnoreCase) >= 0 && IsWatcherCmd(s);
        }
        catch { return false; }
    }

    // Stack is UP when a stack port is listening or a lifecycle host (non-watch oa-session.exe)
    // is running. App windows alone do not count, and the hidden watcher is not a host: it
    // stays for the whole logon session regardless of whether any app is open.
    static bool StackProcessAlive()
    {
        if (PortOpen(24210) || PortOpen(24180) || PortOpen(42987)) return true;
        try
        {
            ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT ProcessId, Name, CommandLine FROM Win32_Process WHERE Name='oa-session.exe'");
            foreach (ManagementObject mo in searcher.Get())
            {
                try
                {
                    string cmd = Convert.ToString(mo["CommandLine"]) ?? "";
                    if (!IsWatcherCmd(cmd)) return true;
                }
                finally { mo.Dispose(); }
            }
            return false;
        }
        catch
        {
            return AnyProc("opencode-cli") || AnyProc("agy-byom") || AnyProc("unlimitedcode") || AnyProc("magpie");
        }
    }

    // ---- job object: helper children die with DEX (never used for the app lifecycle host) ----
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpInfo, uint cbInfo);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);
    static IntPtr _job = IntPtr.Zero;

    static void AttachToJob(Process p)
    {
        try
        {
            if (_job == IntPtr.Zero)
            {
                IntPtr j = CreateJobObject(IntPtr.Zero, null);
                if (j == IntPtr.Zero) return;
                JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                uint len = (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                if (!SetInformationJobObject(j, 9, ref info, len)) { CloseHandle(j); return; }
                _job = j;
            }
            if (p != null) AssignProcessToJobObject(_job, p.Handle);
        }
        catch { }
    }

    // ---- PowerShell child runner (streams output, UTF-8, heartbeat) ----
    class RunResult
    {
        public int ExitCode;
        public List<string> Lines = new List<string>();
        public string Text { get { return string.Join("\n", Lines.ToArray()); } }
    }

    static string PsQuote(string s)
    {
        return "'" + (s ?? "").Replace("'", "''") + "'";
    }

    static string PowerShellExe()
    {
        string root = Environment.GetEnvironmentVariable("SystemRoot");
        if (string.IsNullOrEmpty(root)) root = @"C:\Windows";
        string p = Path.Combine(root, @"System32\WindowsPowerShell\v1.0\powershell.exe");
        return File.Exists(p) ? p : "powershell.exe";
    }

    static RunResult RunPowerShell(string scriptPath, string scriptArgs, string heartbeatLabel, string workDir = null)
    {
        RunResult res = new RunResult();
        string cmd = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; $OutputEncoding=[Text.Encoding]::UTF8; & " + PsQuote(scriptPath) + (string.IsNullOrEmpty(scriptArgs) ? "" : " " + scriptArgs) + "; exit $LASTEXITCODE";
        string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(cmd));
        ProcessStartInfo psi = new ProcessStartInfo(PowerShellExe(), "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + b64);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        psi.WorkingDirectory = (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir)) ? workDir : (Directory.Exists(PayloadDir) ? PayloadDir : HomeDir);
        CleanPsiProxy(psi);
        object listGate = new object();
        DataReceivedEventHandler onOut = delegate(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            lock (listGate) { res.Lines.Add(e.Data); }
            ChildLine(e.Data);
        };
        // PowerShell 5.1 serializes non-success streams (info/warning/error/progress)
        // to stderr as one CLIXML line when stdio is redirected: drop that blob, keep native text.
        DataReceivedEventHandler onErr = delegate(object sender, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            string s = e.Data;
            if (s.StartsWith("#< CLIXML") || s.StartsWith("<Objs ", StringComparison.Ordinal)) return;
            lock (listGate) { res.Lines.Add(s); }
            ChildLine(s);
        };
        Process p = new Process();
        p.StartInfo = psi;
        try
        {
            p.OutputDataReceived += onOut;
            p.ErrorDataReceived += onErr;
            p.Start();
            AttachToJob(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            DateTime lastChange = DateTime.UtcNow;
            int lastCount = 0;
            while (!p.WaitForExit(400))
            {
                int count;
                lock (listGate) { count = res.Lines.Count; }
                if (count != lastCount) { lastCount = count; lastChange = DateTime.UtcNow; }
                else if (lastChange != DateTime.MinValue && (DateTime.UtcNow - lastChange).TotalSeconds >= 12)
                {
                    Heartbeat(heartbeatLabel, (DateTime.UtcNow - lastChange).TotalSeconds + 12.0 > 0 ? (DateTime.UtcNow - lastChange).TotalSeconds : 12);
                    lastChange = DateTime.UtcNow;
                }
            }
            p.WaitForExit();
            res.ExitCode = p.ExitCode;
        }
        catch (Exception ex)
        {
            res.ExitCode = -1;
            res.Lines.Add("runner error: " + ex.Message);
            ChildLine("runner error: " + ex.Message);
        }
        finally
        {
            try { p.Dispose(); } catch { }
        }
        return res;
    }

    static void CleanPsiProxy(ProcessStartInfo psi)
    {
        string[] names = new string[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" };
        foreach (string n in names)
        {
            try
            {
                if (!psi.EnvironmentVariables.ContainsKey(n)) continue;
                string v = psi.EnvironmentVariables[n] ?? "";
                if (v.IndexOf("127.0.0.1:42987", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    v.IndexOf("localhost:42987", StringComparison.OrdinalIgnoreCase) >= 0)
                    psi.EnvironmentVariables.Remove(n);
            }
            catch { }
        }
    }
}
