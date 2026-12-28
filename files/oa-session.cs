// language: C#, file: oa-session.cs, target: Windows 10/11 (.NET Framework 4.x)
// *Lifecycle host for the local Antigravity/OpenCode stack. Modes: antigravity|opencode (start
//  magpie 3425, agy-byom gateway 24180, OpenCode service + UnlimitedCode rotator 42987, bridge
//  24210, repair ca-bundle.pem, sync HKCU env; tear EVERYTHING down only when BOTH apps are
//  closed), watch (one hidden instance from HKCU Run OaSessionWatch: spawn the host the moment
//  either app appears, whatever launched it), repair (shortcuts), doctor (report). No task.*
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using Microsoft.Win32;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static class OaSession
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool AttachConsole(int dwProcessId);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int nStdHandle);

    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static readonly string LogPath = Path.Combine(Root, "session.log");
    static readonly string UserProfileDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string RoamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static Mutex _holdMutex;

    // Resolve the app binary across every install layout we have seen (user-scope installer,
    // machine-scope installer, Antigravity IDE bundle). Falls back to the canonical user path
    // so a missing app still logs the path it looked for.
    static string FirstExisting(params string[] candidates)
    {
        foreach (string c in candidates) { if (File.Exists(c)) return c; }
        return candidates[0];
    }

    static string FindOnPath(string exeName)
    {
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathVar.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                string cand = Path.Combine(dir.Trim().Trim('"'), exeName);
                if (File.Exists(cand)) return cand;
            }
            catch { }
        }
        return null;
    }

    // ---------- Node 24 resolution (bridge.mjs needs Node >= 24) ----------

    static string _node24Path;
    static bool _node24Probed;

    static string NodeVersion(string exe)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(exe, "-v");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                if (p == null) return null;
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                try { if (!p.HasExited) p.Kill(); } catch { }
                return outp.Trim();
            }
        }
        catch { return null; }
    }

    static bool IsNode24(string exe)
    {
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
        string v = NodeVersion(exe);
        if (string.IsNullOrEmpty(v)) return false;
        Match m = Regex.Match(v, @"^v?(\d+)\.");
        if (!m.Success) return false;
        int maj;
        return int.TryParse(m.Groups[1].Value, out maj) && maj >= 24;
    }

    // The machine may carry an old Node in PATH / Program Files while install.ps1 dropped
    // Node 24 in %LOCALAPPDATA%\Programs\nodejs\<version> and added it to the user PATH.
    // Prefer the user-profile Node 24 first, then Program Files, then anything on PATH.
    static string FindNode24()
    {
        if (_node24Probed) return _node24Path;
        _node24Probed = true;
        List<string> cands = new List<string>();
        try
        {
            string userNodes = Path.Combine(LocalAppData, @"Programs\nodejs");
            if (Directory.Exists(userNodes))
            {
                string[] dirs = Directory.GetDirectories(userNodes);
                Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(dirs);
                foreach (string d in dirs) cands.Add(Path.Combine(d, "node.exe"));
                cands.Add(Path.Combine(userNodes, "node.exe"));
            }
        }
        catch { }
        if (!string.IsNullOrEmpty(ProgramFilesDir)) cands.Add(Path.Combine(ProgramFilesDir, @"nodejs\node.exe"));
        try
        {
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(pf86)) cands.Add(Path.Combine(pf86, @"nodejs\node.exe"));
        }
        catch { }
        string pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathVar.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try { cands.Add(Path.Combine(dir.Trim().Trim('"'), "node.exe")); }
            catch { }
        }
        foreach (string c in cands)
        {
            if (IsNode24(c)) { _node24Path = c; return c; }
        }
        return null;
    }

    static readonly string ProgramFilesDir = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    static readonly string AgyExe = FirstExisting(
        Path.Combine(LocalAppData, @"Programs\antigravity\Antigravity.exe"),
        Path.Combine(LocalAppData, @"Programs\Antigravity\Antigravity.exe"),
        Path.Combine(LocalAppData, @"Antigravity\Antigravity.exe"),
        Path.Combine(ProgramFilesDir, @"Antigravity\Antigravity.exe"),
        Path.Combine(LocalAppData, @"Programs\Antigravity IDE\Antigravity IDE.exe"),
        Path.Combine(ProgramFilesDir, @"Antigravity IDE\Antigravity IDE.exe"));
    static readonly string OcExe = FirstExisting(
        Path.Combine(LocalAppData, @"Programs\ai.opencode.desktop\opencode-desktop.exe"),
        Path.Combine(LocalAppData, @"Programs\ai.opencode.desktop\OpenCode.exe"),
        Path.Combine(LocalAppData, @"Programs\OpenCode\opencode-desktop.exe"),
        Path.Combine(LocalAppData, @"Programs\OpenCode\OpenCode.exe"),
        Path.Combine(LocalAppData, @"OpenCode\opencode-desktop.exe"),
        Path.Combine(LocalAppData, @"OpenCode\OpenCode.exe"),
        Path.Combine(ProgramFilesDir, @"OpenCode\opencode-desktop.exe"),
        Path.Combine(ProgramFilesDir, @"OpenCode\OpenCode.exe"));
    static readonly string OcProc = Path.GetFileNameWithoutExtension(OcExe);
    static readonly string GatewayExe = Path.Combine(LocalAppData, @"agy-byom\bin\agy-byom.exe");
    static readonly string UnlimitedExe = Path.Combine(LocalAppData, @"UnlimitedCode\unlimitedcode.exe");
    static readonly string CaCert = Path.Combine(RoamingAppData, @"agy-byom\certs\ca-bundle.pem");
    static readonly string CaLocalCrt = Path.Combine(RoamingAppData, @"agy-byom\certs\ca.crt");
    static readonly string ThemeDir = Path.Combine(UserProfileDir, "antigravity-custom-theme-mod");
    static readonly string ThemeDaemonJs = Path.Combine(ThemeDir, @"daemon\theme_daemon.js");
    static readonly string MagpieExe = Path.Combine(LocalAppData, @"Programs\magpie\magpie.exe");

    static int Main(string[] args)
    {
        try
        {
            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "antigravity";
            if (mode == "antigravity") return RunAntigravity();
            if (mode == "opencode") return RunOpenCode();
            if (mode == "watch") return RunWatch();
            if (mode == "cleanup") { StopEverything("manual"); return 0; }
            if (mode == "repair") { EnsureShortcuts(true); return 0; }
            if (mode == "doctor") return RunDoctor();
            Log("unknown mode: " + mode);
            return 2;
        }
        catch (Exception ex)
        {
            Log("fatal: " + ex);
            return 1;
        }
    }

    static void Log(string msg)
    {
        try
        {
            File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + msg + "\r\n", Encoding.UTF8);
        }
        catch { }
    }

    static bool AnyProcess(string name)
    {
        try { return Process.GetProcessesByName(name).Length > 0; }
        catch { return false; }
    }

    static bool AnyAntigravity()
    {
        return AnyProcess("Antigravity") || AnyProcess("Antigravity IDE");
    }

    static bool AppRunning(string mode)
    {
        return mode == "antigravity" ? AnyAntigravity() : AnyOpenCode();
    }

    // True while a lifecycle host holds Local\OaSession-<key>. Probe without owning it:
    // acquire for 0 ms and release, or get AbandonedMutexException (host died without
    // releasing) which also means no live host.
    static bool HostActive(string key)
    {
        Mutex m = null;
        try
        {
            m = Mutex.OpenExisting("Local\\OaSession-" + key);
            bool got = false;
            try { got = m.WaitOne(0); }
            catch (AbandonedMutexException) { got = true; }
            if (got)
            {
                try { m.ReleaseMutex(); } catch { }
                return false;
            }
            return true;
        }
        catch { return false; }
        finally { if (m != null) { try { m.Dispose(); } catch { } } }
    }

    // Hidden watcher started at logon from HKCU Run "OaSessionWatch". Keeps no stack of its
    // own; the moment Antigravity or OpenCode appears - launched from its own .lnk, the exe,
    // Explorer, anywhere - it spawns the matching lifecycle host (which takes the host mutex),
    // so 24180/42987/24210 are already up before the first request. Single instance.
    static int RunWatch()
    {
        bool createdNew;
        using (Mutex m = new Mutex(true, "Local\\OaSession-Watch", out createdNew))
        {
            if (!createdNew) { Log("watch: already running; exits"); return 0; }
            string self = Path.Combine(Root, "oa-session.exe");
            Log("watch: started self=" + self);
            while (true)
            {
                try
                {
                    if (AnyAntigravity() && !HostActive("Antigravity"))
                    {
                        Log("watch: Antigravity detected, spawning host");
                        StartHidden(self, "antigravity", Root);
                        Thread.Sleep(1500);
                        continue;
                    }
                    if (AnyOpenCode() && !HostActive("OpenCode"))
                    {
                        Log("watch: OpenCode detected, spawning host");
                        StartHidden(self, "opencode", Root);
                        Thread.Sleep(1500);
                        continue;
                    }
                }
                catch (Exception ex) { Log("watch error: " + ex.Message); }
                Thread.Sleep(900);
            }
        }
    }

    // ---------- CA bundle + HKCU env (agy-byom serve normally writes both) ----------

    static string PemBlock(byte[] der)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("-----BEGIN CERTIFICATE-----\n");
        string b64 = Convert.ToBase64String(der);
        for (int i = 0; i < b64.Length; i += 64)
            sb.Append(b64.Substring(i, Math.Min(64, b64.Length - i))).Append("\n");
        sb.Append("-----END CERTIFICATE-----\n");
        return sb.ToString();
    }

    // agy-byom builds ca-bundle.pem = Windows ROOT store PEM + its local CA PEM on serve.
    // Some machines never got that file ("[warn] CA bundle not created yet"), so wait for
    // agy-byom first, then build the same bundle here (ROOT store + agy-byom\certs\ca.crt).
    // agy-byom overwrites it later with identical content (writeFileIfChanged).
    static bool EnsureCaCert(int waitMs)
    {
        for (int waited = 0; waited <= waitMs; waited += 300)
        {
            try { if (File.Exists(CaCert) && new FileInfo(CaCert).Length > 0) return true; }
            catch { }
            if (waited + 300 > waitMs) break;
            Thread.Sleep(300);
        }
        try
        {
            StringBuilder sb = new StringBuilder();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (StoreLocation loc in new StoreLocation[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
            {
                X509Store store = new X509Store(StoreName.Root, loc);
                try
                {
                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    foreach (X509Certificate2 c in store.Certificates)
                    {
                        try
                        {
                            if (c.NotAfter.ToUniversalTime() <= DateTime.UtcNow) continue;
                            if (!seen.Add(c.Thumbprint)) continue;
                            sb.Append(PemBlock(c.RawData));
                        }
                        catch { }
                    }
                }
                catch { }
                finally { try { store.Close(); } catch { } }
            }
            try
            {
                if (File.Exists(CaLocalCrt))
                {
                    string local = File.ReadAllText(CaLocalCrt).Trim();
                    if (local.Length > 0) sb.Append(local).Append("\n");
                }
            }
            catch { }
            if (sb.Length == 0) { Log("ca-bundle fallback: no certs in Windows ROOT store"); return false; }
            Directory.CreateDirectory(Path.GetDirectoryName(CaCert));
            string tmp = CaCert + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(CaCert)) File.Delete(CaCert);
            File.Move(tmp, CaCert);
            Log("ca-bundle created by fallback (" + sb.Length + " chars) -> " + CaCert);
            return true;
        }
        catch (Exception ex) { Log("ca-bundle fallback failed: " + ex.Message); return false; }
    }

    static string GetUserEnv(string name)
    {
        try { return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User) ?? ""; }
        catch { return ""; }
    }

    static string GetMachineEnv(string name)
    {
        try { return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine) ?? ""; }
        catch { return ""; }
    }

    static void SetUserEnvIfChanged(string name, string value)
    {
        string cur = GetUserEnv(name);
        if (string.Equals(cur, value, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
            Log("env " + name + ": '" + cur + "' -> '" + value + "'");
        }
        catch (Exception ex) { Log("env " + name + " set failed: " + ex.Message); }
    }

    // Mirrors agy-byom planWinEnvInstallWithBundle: fills the URL vars only when empty or
    // still ours, the dummy key only when no real key exists, SSL_CERT_FILE only when the
    // user has not pointed it somewhere else. AGY_CA_CERT set when empty.
    static bool EnsureUserEnv()
    {
        string baseUrl = "http://127.0.0.1:24180";
        string owned = GetUserEnv("AGY_BYOM_USER_ENV");
        string[] urlVars = new string[] { "CLOUD_CODE_URL", "GOOGLE_GEMINI_BASE_URL", "AICODE_ENDPOINT_URL" };
        bool ours = false;
        foreach (string n in urlVars)
        {
            string cur = GetUserEnv(n);
            if (string.Equals(cur, baseUrl, StringComparison.OrdinalIgnoreCase)) { ours = true; continue; }
            if ((cur == "" && GetMachineEnv(n) == "") || (cur != "" && cur == owned))
            {
                SetUserEnvIfChanged(n, baseUrl);
                ours = true;
            }
            else Log("env " + n + " kept (user-set): " + cur);
        }
        bool hasKey = GetUserEnv("GEMINI_API_KEY") != "" || GetMachineEnv("GEMINI_API_KEY") != "" ||
                      GetUserEnv("GOOGLE_API_KEY") != "" || GetMachineEnv("GOOGLE_API_KEY") != "";
        if (!hasKey) SetUserEnvIfChanged("GEMINI_API_KEY", "agy-byom-local");
        if (ours && !string.Equals(owned, baseUrl, StringComparison.OrdinalIgnoreCase))
            SetUserEnvIfChanged("AGY_BYOM_USER_ENV", baseUrl);
        bool haveBundle = false;
        try { haveBundle = File.Exists(CaCert) && new FileInfo(CaCert).Length > 0; } catch { }
        if (haveBundle)
        {
            string curSsl = GetUserEnv("SSL_CERT_FILE");
            string ownedSsl = GetUserEnv("AGY_BYOM_USER_SSL_CERT_FILE");
            if (string.Equals(curSsl, CaCert, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(ownedSsl, CaCert, StringComparison.OrdinalIgnoreCase))
                    SetUserEnvIfChanged("AGY_BYOM_USER_SSL_CERT_FILE", CaCert);
            }
            else if ((curSsl == "" && GetMachineEnv("SSL_CERT_FILE") == "") ||
                     (curSsl != "" && ownedSsl != "" && string.Equals(curSsl, ownedSsl, StringComparison.OrdinalIgnoreCase)))
            {
                SetUserEnvIfChanged("SSL_CERT_FILE", CaCert);
                SetUserEnvIfChanged("AGY_BYOM_USER_SSL_CERT_FILE", CaCert);
            }
            else Log("env SSL_CERT_FILE kept (user-set): " + curSsl);
            if (GetUserEnv("AGY_CA_CERT") == "") SetUserEnvIfChanged("AGY_CA_CERT", CaCert);
        }
        return haveBundle;
    }

    // One lifecycle host per app. A second click on the shortcut sees the named mutex is held
    // and exits immediately instead of spawning a duplicate waiter.
    static bool TrySingleHost(string key)
    {
        bool createdNew;
        _holdMutex = new Mutex(true, "Local\\OaSession-" + key, out createdNew);
        if (createdNew) return true;
        try { return _holdMutex.WaitOne(0, false); }
        catch (AbandonedMutexException) { return true; }
    }

    // ---------- shortcut repair (Antigravity self-recreates its Start Menu .lnk) ----------

    static object WshObject()
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        return Activator.CreateInstance(t);
    }

    static string LnkProp(object sc, string prop)
    {
        try { return Convert.ToString(sc.GetType().InvokeMember(prop, BindingFlags.GetProperty, null, sc, null)) ?? ""; }
        catch { return ""; }
    }

    static void LnkSet(object sc, string prop, string val)
    {
        sc.GetType().InvokeMember(prop, BindingFlags.SetProperty, null, sc, new object[] { val });
    }

    // Raw .lnk probe for names WScript.Shell cannot parse (Vietnamese diacritics): the link is
    // ours when the bytes carry both our exe name and the expected argument.
    static bool LnkBytesMatch(string lnk, string args)
    {
        try
        {
            byte[] b = File.ReadAllBytes(lnk);
            string hay = Encoding.Default.GetString(b) + "\n" + Encoding.Unicode.GetString(b);
            return hay.IndexOf("oa-session.exe", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   hay.IndexOf(args, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch { return false; }
    }

    static bool EnsureShortcut(string lnk, string args, string icon, string desc)
    {
        string self = Path.Combine(Root, "oa-session.exe");
        // Non-ANSI link names (e.g. "Mo OpenCode.lnk" with Vietnamese diacritics) cannot be
        // opened through WScript.Shell. Check our own bytes directly so the 2.5s guard does
        // not toggle ReadOnly / fail Save on that file over and over.
        bool nonAscii = false;
        foreach (char ch in Path.GetFileName(lnk)) { if (ch > 127) { nonAscii = true; break; } }
        if (nonAscii && File.Exists(lnk) && LnkBytesMatch(lnk, args))
        {
            try
            {
                FileAttributes ok = File.GetAttributes(lnk);
                if ((ok & FileAttributes.ReadOnly) == 0) File.SetAttributes(lnk, ok | FileAttributes.ReadOnly);
            }
            catch { }
            return false;
        }
        if (File.Exists(lnk))
        {
            try
            {
                object sh = WshObject();
                object sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });

                // Reading an advertised/odd .lnk can yield empty TargetPath; only save when readable
                // and wrong. If anything here throws, the file is deleted and recreated below.
                string curTarget = LnkProp(sc, "TargetPath");
                string curArgs = LnkProp(sc, "Arguments");
                if (curTarget.Length > 0 &&
                    string.Equals(curTarget, self, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(curArgs, args, StringComparison.Ordinal))
                {
                    FileAttributes cur = File.GetAttributes(lnk);
                    if ((cur & FileAttributes.ReadOnly) == 0)
                        File.SetAttributes(lnk, cur | FileAttributes.ReadOnly);
                    return false;
                }

                FileAttributes attrs = File.GetAttributes(lnk);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(lnk, attrs & ~FileAttributes.ReadOnly);
                LnkSet(sc, "TargetPath", self);
                LnkSet(sc, "Arguments", args);
                LnkSet(sc, "WorkingDirectory", Root);
                LnkSet(sc, "IconLocation", icon);
                LnkSet(sc, "Description", desc);
                sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                File.SetAttributes(lnk, FileAttributes.Archive | FileAttributes.ReadOnly);
                Log("shortcut repaired: " + lnk);
                return true;
            }
            catch (Exception ex)
            {
                if (LnkBytesMatch(lnk, args))
                {
                    try
                    {
                        FileAttributes ok = File.GetAttributes(lnk);
                        if ((ok & FileAttributes.ReadOnly) == 0) File.SetAttributes(lnk, ok | FileAttributes.ReadOnly);
                    }
                    catch { }
                    return false;
                }
                Log("shortcut update failed (" + lnk + "): " + ex.Message + " -> recreating");
                try
                {
                    FileAttributes fa = File.GetAttributes(lnk);
                    if ((fa & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(lnk, fa & ~FileAttributes.ReadOnly);
                    File.Delete(lnk);
                }
                catch (Exception dex) { Log("shortcut delete failed (" + lnk + "): " + dex.Message); }
            }
        }
        try
        {
            object sh = WshObject();
            object sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            LnkSet(sc, "TargetPath", self);
            LnkSet(sc, "Arguments", args);
            LnkSet(sc, "WorkingDirectory", Root);
            LnkSet(sc, "IconLocation", icon);
            LnkSet(sc, "Description", desc);
            sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            File.SetAttributes(lnk, FileAttributes.Archive | FileAttributes.ReadOnly);
            Log("shortcut created: " + lnk);
            return true;
        }
        catch (Exception ex)
        {
            // WScript.Shell refuses to save some non-ANSI names (e.g. "Mo OpenCode" with
            // Vietnamese diacritics): build the .lnk at an ASCII temp path, then move it in.
            try
            {
                string tmp = Path.Combine(Path.GetTempPath(), "oa-lnk-" + Guid.NewGuid().ToString("N") + ".lnk");
                object sh = WshObject();
                object sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { tmp });
                LnkSet(sc, "TargetPath", self);
                LnkSet(sc, "Arguments", args);
                LnkSet(sc, "WorkingDirectory", Root);
                LnkSet(sc, "IconLocation", icon);
                LnkSet(sc, "Description", desc);
                sc.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                if (File.Exists(lnk)) File.Delete(lnk);
                File.Move(tmp, lnk);
                File.SetAttributes(lnk, FileAttributes.Archive | FileAttributes.ReadOnly);
                Log("shortcut created via temp: " + lnk);
                return true;
            }
            catch (Exception ex2)
            {
                Log("shortcut create failed (" + lnk + "): " + ex.Message + " / temp: " + ex2.Message);
                return false;
            }
        }
    }

    static bool IsAppExeTarget(string target, string exeA, string exeB)
    {
        try
        {
            string leaf = Path.GetFileName(target ?? "");
            return string.Equals(leaf, exeA, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(leaf, exeB, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static bool LeafMentions(string leaf, string a, string b)
    {
        string low = (leaf ?? "").ToLowerInvariant();
        return low.IndexOf(a) >= 0 || (b != null && low.IndexOf(b) >= 0);
    }

    // Catch-all: taskbar pins, nested Start Menu folders and extra desktop links that point
    // straight at Antigravity.exe / OpenCode.exe bypass the host and start the app without the
    // stack (24210 refused / unlimitedcode not running). Rewrite every such .lnk in place.
    static void RepairAppLinksIn(string dir, bool recursive)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        string[] files;
        try { files = Directory.GetFiles(dir, "*.lnk", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly); }
        catch (Exception ex) { Log("shortcut scan failed (" + dir + "): " + ex.Message); return; }
        string self = Path.Combine(Root, "oa-session.exe");
        foreach (string lnk in files)
        {
            string leaf = Path.GetFileName(lnk);
            if (!LeafMentions(leaf, "antigravity", "opencode")) continue;
            string target;
            try
            {
                object sh = WshObject();
                object sc = sh.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                target = LnkProp(sc, "TargetPath");
            }
            catch { continue; }
            if (string.IsNullOrEmpty(target)) continue;
            if (string.Equals(target, self, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsAppExeTarget(target, "Antigravity.exe", "Antigravity IDE.exe"))
            {
                EnsureShortcut(lnk, "antigravity", AgyExe + ",0", "Antigravity - stack ON when open, OFF 100% when closed");
            }
            else if (IsAppExeTarget(target, "OpenCode.exe", "opencode-desktop.exe"))
            {
                EnsureShortcut(lnk, "opencode", OcExe + ",0", "OpenCode - stack ON when open, OFF 100% when closed");
            }
        }
    }

    static void EnsureShortcuts(bool verbose)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string localDesktop = Path.Combine(UserProfileDir, "Desktop");
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string agyIcon = AgyExe + ",0";
        string ocIcon = OcExe + ",0";
        string agyDesc = "Antigravity - stack ON when open, OFF 100% when closed";
        string ocDesc = "OpenCode - stack ON when open, OFF 100% when closed";

        // Desktop: both the redirected OneDrive Desktop (DesktopDirectory) and the plain
        // %USERPROFILE%\Desktop. OpenCode's link must be rewritten here too: the old
        // OneDrive Desktop\OpenCode.lnk pointed straight at OpenCode.exe and bypassed the
        // watcher, so closing OpenCode left service + MCP python + UnlimitedCode alive.
        EnsureShortcut(Path.Combine(desktop, "Antigravity.lnk"), "antigravity", agyIcon, agyDesc);
        EnsureShortcut(Path.Combine(desktop, "OpenCode.lnk"), "opencode", ocIcon, ocDesc);
        // OpenCode's updater drops a bare "OpenCode.exe.lnk" pointing straight at the app binary;
        // route that link through the lifecycle host as well so closing OpenCode still cleans up.
        string ocExeLnk = Path.Combine(desktop, "OpenCode.exe.lnk");
        if (File.Exists(ocExeLnk)) EnsureShortcut(ocExeLnk, "opencode", ocIcon, ocDesc);
        if (!string.Equals(desktop, localDesktop, StringComparison.OrdinalIgnoreCase))
        {
            EnsureShortcut(Path.Combine(localDesktop, "Antigravity.lnk"), "antigravity", agyIcon, agyDesc);
            EnsureShortcut(Path.Combine(localDesktop, "OpenCode.lnk"), "opencode", ocIcon, ocDesc);
            string ocExeLnk2 = Path.Combine(localDesktop, "OpenCode.exe.lnk");
            if (File.Exists(ocExeLnk2)) EnsureShortcut(ocExeLnk2, "opencode", ocIcon, ocDesc);
        }
        EnsureShortcut(Path.Combine(programs, "Antigravity.lnk"), "antigravity", agyIcon, agyDesc);
        EnsureShortcut(Path.Combine(programs, "OpenCode.lnk"), "opencode", ocIcon, ocDesc);

        // Start Menu > OpenCode folder: "Mo OpenCode" (first letter M) must also go through the host.
        try
        {
            string ocFolder = Path.Combine(programs, "OpenCode");
            if (Directory.Exists(ocFolder))
            {
                foreach (string f in Directory.GetFiles(ocFolder, "*.lnk"))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (name.Length > 0 && (name[0] == 'M' || name[0] == 'm') &&
                        name.IndexOf("OpenCode", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        EnsureShortcut(f, "opencode", ocIcon, "OpenCode - stack ON when open, OFF 100% when closed");
                    }
                }
                // "Mo OpenCode.lnk" (o with horn+hook above, U+1EDF) is the link Windows Search
                // resolves for the app; keep it present even if a repair run had to recreate it.
                EnsureShortcut(Path.Combine(ocFolder, "M" + (char)0x1EDF + " OpenCode.lnk"),
                    "opencode", ocIcon, "OpenCode - stack ON when open, OFF 100% when closed");
            }
        }
        catch (Exception ex) { Log("shortcut scan failed: " + ex.Message); }

        RepairAppLinksIn(Path.Combine(RoamingAppData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), false);
        RepairAppLinksIn(desktop, false);
        if (!string.Equals(desktop, localDesktop, StringComparison.OrdinalIgnoreCase)) RepairAppLinksIn(localDesktop, false);
        RepairAppLinksIn(programs, true);

        if (verbose) Log("shortcuts verified");
    }

    // While the app is open, keep its shortcuts pointed at oa-session.exe. Antigravity recreates
    // its Start Menu .lnk (direct Antigravity.exe) a few minutes after launch, which is exactly
    // how the next launch skipped the gateway and hit 24180 connection refused.
    static void StartShortcutGuard(string mode)
    {
        Thread t = new Thread(delegate()
        {
            while (true)
            {
                Thread.Sleep(2500);
                if (!AppRunning(mode)) break;
                EnsureShortcuts(false);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    // ---------- network probes ----------

    static bool TcpOpen(int port)
    {
        try
        {
            using (var client = new TcpClient())
            {
                IAsyncResult ar = client.BeginConnect("127.0.0.1", port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(400, false)) return false;
                client.EndConnect(ar);
                return true;
            }
        }
        catch { return false; }
    }

    static string HttpGet(string url, int timeoutMs)
    {
        try
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }
        catch { return null; }
    }

    static string JsonString(string json, string key)
    {
        if (json == null) return null;
        Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
        if (!m.Success) return null;
        return Regex.Unescape(m.Groups[1].Value);
    }

    static int JsonInt(string json, string key)
    {
        if (json == null) return 0;
        Match m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(\\d+)");
        if (!m.Success) return 0;
        int v;
        return int.TryParse(m.Groups[1].Value, out v) ? v : 0;
    }

    static string ReadServiceJson()
    {
        try
        {
            string sf = Path.Combine(UserProfileDir, @".local\state\opencode\service.json");
            if (!File.Exists(sf)) return null;
            return File.ReadAllText(sf);
        }
        catch { return null; }
    }

    static bool ServiceUp()
    {
        try
        {
            string json = ReadServiceJson();
            string url = JsonString(json, "url");
            string pass = JsonString(json, "password");
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(pass)) return false;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url.TrimEnd('/') + "/api/info");
            req.Proxy = null;
            req.Timeout = 1500;
            req.ReadWriteTimeout = 1500;
            req.Headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + pass));
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                return (int)resp.StatusCode == 200;
        }
        catch { return false; }
    }

    static bool BridgeHealthy()
    {
        string body = HttpGet("http://127.0.0.1:24210/health", 1500);
        if (body == null) return false;
        return body.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static string FindOpencodeCli()
    {
        string[] cands = new string[] {
            Path.Combine(LocalAppData, @"Programs\ai.opencode.desktop\opencode-cli.exe"),
            Path.Combine(LocalAppData, @"Programs\ai.opencode.desktop\resources\opencode-cli.exe"),
            Path.Combine(LocalAppData, @"Programs\OpenCode\opencode-cli.exe"),
            Path.Combine(LocalAppData, @"Programs\OpenCode\resources\opencode-cli.exe"),
            Path.Combine(LocalAppData, @"OpenCode\opencode-cli.exe")
        };
        foreach (string cand in cands)
        {
            if (File.Exists(cand)) return cand;
        }
        string best = null;
        DateTime bestTime = DateTime.MinValue;
        try
        {
            string cliBase = Path.Combine(RoamingAppData, @"ai.opencode.desktop\cli");
            if (Directory.Exists(cliBase))
            {
                foreach (string f in Directory.GetFiles(cliBase, "opencode-cli.exe", SearchOption.AllDirectories))
                {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    if (t > bestTime) { best = f; bestTime = t; }
                }
            }
        }
        catch { }
        return best;
    }

    static Process StartHidden(string file, string arguments, string workDir)
    {
        return StartHidden(file, arguments, workDir, null, null);
    }

    static Process StartHidden(string file, string arguments, string workDir, string prependPath, string nodeExe)
    {
        ProcessStartInfo psi = new ProcessStartInfo(file, arguments);
        if (!string.IsNullOrEmpty(workDir) && Directory.Exists(workDir)) psi.WorkingDirectory = workDir;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.WindowStyle = ProcessWindowStyle.Hidden;
        if (!string.IsNullOrEmpty(prependPath))
        {
            string cur = psi.EnvironmentVariables["PATH"] ?? "";
            psi.EnvironmentVariables["PATH"] = prependPath.TrimEnd('\\') + ";" + cur;
        }
        if (!string.IsNullOrEmpty(nodeExe)) psi.EnvironmentVariables["OA_NODE_EXE"] = nodeExe;
        return Process.Start(psi);
    }

    static string TailText(string path, int maxChars)
    {
        try
        {
            if (!File.Exists(path)) return "";
            string s = File.ReadAllText(path);
            if (s.Length > maxChars) s = s.Substring(s.Length - maxChars);
            return s.Replace("\r", " ").Replace("\n", " | ").Trim();
        }
        catch { return ""; }
    }

    static int FindProcPid(string procName)
    {
        foreach (ProcInfo p in AllProcesses())
        {
            if (string.Equals(p.Name, procName, StringComparison.OrdinalIgnoreCase)) return p.Pid;
        }
        return 0;
    }

    // ---------- stack bring-up ----------

    // Magpie hosts the Gemini Web plugin exposed as an OpenAI-compatible gateway on
    // 127.0.0.1:3425 (agy-byom provider "magpie"). Optional: when the binary is not installed
    // the stack still boots on the OpenCode free route, so a missing magpie is only logged.
    // `serve --web=127.0.0.1:3430` is the headless daemon; magpie-bun.exe is its child and
    // exits with it. Never keep it running after the apps close.
    static void EnsureMagpie()
    {
        if (TcpOpen(3425)) { Log("magpie 3425 already listening"); return; }
        if (!File.Exists(MagpieExe)) { Log("magpie binary missing: " + MagpieExe); return; }
        try
        {
            Process p = StartHidden(MagpieExe, "serve --web=127.0.0.1:3430", Path.GetDirectoryName(MagpieExe));
            Log("started magpie pid=" + (p == null ? 0 : p.Id));
        }
        catch (Exception ex) { Log("magpie start failed: " + ex.Message); return; }
        for (int i = 0; i < 60; i++)
        {
            Thread.Sleep(500);
            if (TcpOpen(3425)) { Log("magpie 3425 up"); return; }
        }
        Log("magpie 3425 not listening after 30s");
    }

    static void EnsureGateway()
    {
        if (TcpOpen(24180)) { Log("gateway 24180 already listening"); return; }
        if (!File.Exists(GatewayExe)) { Log("gateway binary missing: " + GatewayExe); return; }
        try
        {
            Process p = StartHidden(GatewayExe, "serve", Path.Combine(RoamingAppData, "agy-byom"));
            Log("started gateway pid=" + (p == null ? 0 : p.Id));
        }
        catch (Exception ex) { Log("gateway start failed: " + ex.Message); return; }
        for (int i = 0; i < 25; i++)
        {
            Thread.Sleep(300);
            if (TcpOpen(24180)) { Log("gateway 24180 up"); return; }
        }
        Log("gateway 24180 not listening after 7.5s");
    }

    static void EnsureOpencodeService()
    {
        if (ServiceUp()) { Log("opencode service already up"); return; }
        string cli = FindOpencodeCli();
        if (cli == null) { Log("opencode-cli.exe not found"); return; }
        try
        {
            Process p = StartHidden(cli, "serve --service", Path.Combine(RoamingAppData, "ai.opencode.desktop"));
            Log("started opencode service pid=" + (p == null ? 0 : p.Id) + " cli=" + cli);
        }
        catch (Exception ex) { Log("opencode service start failed: " + ex.Message); return; }
        for (int i = 0; i < 40; i++)
        {
            Thread.Sleep(500);
            if (ServiceUp()) { Log("opencode service up"); return; }
        }
        Log("opencode service not up after 20s");
    }

    // UnlimitedCode is the IP rotator (egress proxy on 42987). The OpenCode service plugin
    // spawns it as its child; if it is still closed after a grace wait, start it here with the
    // service pid as parent so it exits together with the service.
    static void EnsureRotation()
    {
        if (TcpOpen(42987)) { Log("unlimitedcode 42987 already listening"); return; }
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(300);
            if (TcpOpen(42987)) { Log("unlimitedcode 42987 up (service plugin)"); return; }
        }
        if (!File.Exists(UnlimitedExe)) { Log("unlimitedcode binary missing: " + UnlimitedExe); return; }
        int svcPid = JsonInt(ReadServiceJson(), "pid");
        if (svcPid <= 0) svcPid = FindProcPid("opencode-cli.exe");
        // Last resort: tie the daemon to this host. StopEverything kills unlimitedcode by
        // name when both apps are gone, and the host itself exits with the app.
        if (svcPid <= 0) svcPid = Process.GetCurrentProcess().Id;
        try
        {
            Process p = StartHidden(UnlimitedExe, "daemon --parent-pid " + svcPid, Path.GetDirectoryName(UnlimitedExe));
            Log("started unlimitedcode pid=" + (p == null ? 0 : p.Id) + " parent=" + svcPid);
        }
        catch (Exception ex) { Log("unlimitedcode start failed: " + ex.Message); return; }
        for (int i = 0; i < 30; i++)
        {
            Thread.Sleep(300);
            if (TcpOpen(42987)) { Log("unlimitedcode 42987 up"); return; }
        }
        Log("unlimitedcode 42987 not listening after fallback start");
    }

    static void EnsureBridge()
    {
        if (TcpOpen(24210)) { Log("bridge 24210 already listening"); return; }
        string launcher = Path.Combine(Root, "run-bridge-hidden.cmd");
        if (!File.Exists(launcher)) { Log("bridge launcher missing: " + launcher); return; }
        string node = FindNode24();
        if (node == null)
        {
            Log("bridge node missing: no node.exe >= 24 in %LOCALAPPDATA%\\Programs\\nodejs, Program Files or PATH");
        }
        else
        {
            Log("bridge node: " + node + " (" + NodeVersion(node) + ")");
        }
        try
        {
            string nodeDir = node == null ? null : Path.GetDirectoryName(node);
            Process p = StartHidden("cmd.exe", "/d /c \"\"" + launcher + "\"\"", Root, nodeDir, node);
            Log("started bridge launcher pid=" + (p == null ? 0 : p.Id));
        }
        catch (Exception ex) { Log("bridge start failed: " + ex.Message); return; }
        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(300);
            if (TcpOpen(24210)) break;
        }
        if (!TcpOpen(24210))
        {
            string tail = TailText(Path.Combine(Root, "bridge.err.log"), 400);
            Log("bridge 24210 not listening after 6s" + (tail.Length > 0 ? " · bridge.err.log: " + tail : ""));
            return;
        }
        for (int i = 0; i < 15; i++)
        {
            if (BridgeHealthy()) { Log("bridge 24210 up + healthy"); return; }
            Thread.Sleep(300);
        }
        Log("bridge 24210 up but /health not ok yet");
    }

    // ---------- cleanup ----------

    // Custom theme daemon used to autostart at logon through Startup\AntigravityCustomTheme.lnk
    // and stay in the background forever. Now it lives only while Antigravity is open: started
    // here, killed by StopEverything. (The link was moved to _backup-2026-12-25.)
    static void EnsureThemeDaemon()
    {
        if (!File.Exists(ThemeDaemonJs)) return;
        foreach (ProcInfo p in AllProcesses())
        {
            if (string.Equals(p.Name, "node.exe", StringComparison.OrdinalIgnoreCase) &&
                p.Cmd.IndexOf("theme_daemon.js", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Log("theme daemon already running pid=" + p.Pid);
                return;
            }
        }
        string node = FindNode24();
        if (node == null) node = FindOnPath("node.exe");
        if (node == null) { Log("theme daemon skipped: node.exe missing"); return; }
        try
        {
            Process p = StartHidden(node, "\"" + ThemeDaemonJs + "\"", ThemeDir);
            Log("started theme daemon pid=" + (p == null ? 0 : p.Id));
        }
        catch (Exception ex) { Log("theme daemon start failed: " + ex.Message); }
    }

    static void EnsureStackReady()
    {
        EnsureMagpie();
        EnsureGateway();
        // agy-byom serve writes ca-bundle.pem + HKCU env; if the bundle is missing (the
        // "[warn] CA bundle not created yet" case) wait for it, then build it ourselves and
        // fill the env so an Antigravity opened outside oa-session gets the same values.
        EnsureCaCert(15000);
        EnsureUserEnv();
        EnsureOpencodeService();
        EnsureRotation();
        EnsureBridge();
        EnsureThemeDaemon();
    }

    // OpenCode-only session: OpenCode Desktop spawns its own service + unlimitedcode plugin,
    // but that plugin can fail or start late, leaving 42987 closed ("unlimitedcode not
    // running") and the bridge 24210 down. Wait for the service, then top up both.
    static void EnsureOpenCodeStack()
    {
        for (int i = 0; i < 40; i++)
        {
            if (ServiceUp()) break;
            Thread.Sleep(500);
        }
        if (ServiceUp()) Log("opencode service up (desktop)");
        else Log("opencode service not up after 20s");
        EnsureRotation();
        if (ServiceUp()) EnsureBridge();
        else Log("bridge skipped: opencode service not up");
    }

    // Health guard: while the app stays open, bring back any piece that died (bridge 24210,
    // rotator 42987, gateway 24180, magpie 3425) instead of letting the next request fail with
    // "connectex: No connection could be made ... 127.0.0.1:24210".
    static void StartHealthGuard(string mode)
    {
        Thread t = new Thread(delegate()
        {
            int ticks = 0;
            while (AppRunning(mode))
            {
                Thread.Sleep(4000);
                ticks++;
                if (!AppRunning(mode)) break;
                try
                {
                    if (mode == "antigravity")
                    {
                        if (!TcpOpen(24180)) { Log("health guard: gateway 24180 down, restarting"); EnsureGateway(); }
                        EnsureCaCert(1500);
                        EnsureUserEnv();
                        if (!TcpOpen(42987)) { Log("health guard: unlimitedcode 42987 down, restarting"); EnsureRotation(); }
                        if (!TcpOpen(24210)) { Log("health guard: bridge 24210 down, restarting"); EnsureBridge(); }
                    }
                    else
                    {
                        if (ticks < 2) continue;
                        if (!ServiceUp()) continue;
                        if (!TcpOpen(42987)) { Log("health guard: unlimitedcode 42987 down, restarting"); EnsureRotation(); }
                        if (!TcpOpen(24210)) { Log("health guard: bridge 24210 down, restarting"); EnsureBridge(); }
                    }
                }
                catch (Exception ex) { Log("health guard error: " + ex.Message); }
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    static string ShowEnv(string name)
    {
        string v = GetUserEnv(name);
        return v.Length == 0 ? "(empty)" : v;
    }

    static int RunDoctor()
    {
        try
        {
            IntPtr h = GetStdHandle(-11);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) AttachConsole(-1);
        }
        catch { }
        string node = FindNode24();
        string pathNode = FindOnPath("node.exe");
        string launcher = Path.Combine(Root, "run-bridge-hidden.cmd");
        string bridgeJs = Path.Combine(Root, "bridge.mjs");
        string cli = FindOpencodeCli();
        Console.WriteLine("oa-session doctor");
        Console.WriteLine("  root            : " + Root);
        Console.WriteLine("  node >= 24      : " + (node == null ? "(not found)" : node + "  " + NodeVersion(node)));
        Console.WriteLine("  node in PATH    : " + (pathNode == null ? "(none)" : pathNode + "  " + NodeVersion(pathNode)));
        Console.WriteLine("  antigravity exe : " + AgyExe + (File.Exists(AgyExe) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  opencode exe    : " + OcExe + (File.Exists(OcExe) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  opencode cli    : " + (cli ?? "(not found)"));
        Console.WriteLine("  gateway exe     : " + GatewayExe + (File.Exists(GatewayExe) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  unlimitedcode   : " + UnlimitedExe + (File.Exists(UnlimitedExe) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  bridge launcher : " + launcher + (File.Exists(launcher) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  bridge.mjs      : " + bridgeJs + (File.Exists(bridgeJs) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  opencode service: " + (ServiceUp() ? "up" : "down"));
        Console.WriteLine("  bridge /health  : " + (BridgeHealthy() ? "ok" : "down"));
        Console.WriteLine("  ports           : 24180=" + (TcpOpen(24180) ? "open" : "closed") +
            " 24210=" + (TcpOpen(24210) ? "open" : "closed") +
            " 42987=" + (TcpOpen(42987) ? "open" : "closed") +
            " 42988=" + (TcpOpen(42988) ? "open" : "closed") +
            " 3425=" + (TcpOpen(3425) ? "open" : "closed"));
        string caInfo = "(missing)";
        try { if (File.Exists(CaCert)) caInfo = "[ok " + new FileInfo(CaCert).Length + " bytes]"; } catch { }
        Console.WriteLine("  ca-bundle.pem   : " + CaCert + "  " + caInfo);
        Console.WriteLine("  ca.crt          : " + CaLocalCrt + (File.Exists(CaLocalCrt) ? "  [ok]" : "  [missing]"));
        Console.WriteLine("  HKCU URLs       : CLOUD_CODE_URL=" + ShowEnv("CLOUD_CODE_URL") +
            " GOOGLE_GEMINI_BASE_URL=" + ShowEnv("GOOGLE_GEMINI_BASE_URL") +
            " AICODE_ENDPOINT_URL=" + ShowEnv("AICODE_ENDPOINT_URL") +
            " AGY_BYOM_USER_ENV=" + ShowEnv("AGY_BYOM_USER_ENV"));
        Console.WriteLine("  HKCU key/cert   : GEMINI_API_KEY=" + ShowEnv("GEMINI_API_KEY") +
            " AGY_CA_CERT=" + ShowEnv("AGY_CA_CERT") +
            " SSL_CERT_FILE=" + ShowEnv("SSL_CERT_FILE"));
        string watchVal = "";
        try { watchVal = Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "OaSessionWatch", null)) ?? ""; }
        catch { }
        int watchCount = 0;
        foreach (ProcInfo wp in AllProcesses())
        {
            if (string.Equals(wp.Name, "oa-session.exe", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(wp.Cmd, @"\swatch(\s|$)", RegexOptions.IgnoreCase)) watchCount++;
        }
        Console.WriteLine("  watcher Run     : OaSessionWatch=" + (watchVal.Length > 0 ? watchVal : "(missing)"));
        Console.WriteLine("  watcher process : " + (watchCount > 0 ? watchCount + " running [ok]" : "(none)"));
        string berr = TailText(Path.Combine(Root, "bridge.err.log"), 400);
        Console.WriteLine("  bridge.err.log  : " + (berr.Length == 0 ? "(empty)" : berr));
        string slog = TailText(LogPath, 500);
        Console.WriteLine("  session.log tail: " + (slog.Length == 0 ? "(empty)" : slog));
        Console.Out.Flush();
        return node == null ? 1 : 0;
    }

    class ProcInfo
    {
        public int Pid;
        public string Name;
        public string Cmd;
    }

    static List<ProcInfo> AllProcesses()
    {
        List<ProcInfo> list = new List<ProcInfo>();
        try
        {
            ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, Name, CommandLine FROM Win32_Process");
            foreach (ManagementObject mo in searcher.Get())
            {
                ProcInfo pi = new ProcInfo();
                pi.Pid = Convert.ToInt32(mo["ProcessId"]);
                pi.Name = Convert.ToString(mo["Name"]) ?? "";
                pi.Cmd = Convert.ToString(mo["CommandLine"]) ?? "";
                list.Add(pi);
                mo.Dispose();
            }
        }
        catch (Exception ex) { Log("WMI query failed: " + ex.Message); }
        return list;
    }

    static void KillTree(int pid)
    {
        if (pid <= 0 || pid == Process.GetCurrentProcess().Id) return;
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                if (p != null) p.WaitForExit(8000);
            }
        }
        catch (Exception ex) { Log("taskkill " + pid + " failed: " + ex.Message); }
    }

    // OA_KILL_EXCLUDE / DEX_KILL_EXCLUDE: comma-separated process base names that teardown
    // must never touch (used by tests so a live host session survives, e.g. "oa-session,OpenCode").
    static bool IsKillExcluded(string baseName)
    {
        foreach (string varName in new string[] { "OA_KILL_EXCLUDE", "DEX_KILL_EXCLUDE" })
        {
            string v = Environment.GetEnvironmentVariable(varName) ?? "";
            foreach (string raw in v.Split(','))
            {
                string n = raw.Trim();
                if (n.Length == 0) continue;
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                if (string.Equals(n, baseName, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    static void KillMatching(string label, string procName, string[] cmdNeedles)
    {
        foreach (ProcInfo p in AllProcesses())
        {
            if (p.Pid == Process.GetCurrentProcess().Id) continue;
            if (!string.Equals(p.Name, procName, StringComparison.OrdinalIgnoreCase)) continue;
            string baseName = Path.GetFileNameWithoutExtension(p.Name);
            if (IsKillExcluded(baseName))
            {
                Log("skip (exclude) " + label + ": " + p.Name + " pid=" + p.Pid);
                continue;
            }
            bool hit = false;
            if (cmdNeedles == null || cmdNeedles.Length == 0) hit = true;
            else
            {
                foreach (string needle in cmdNeedles)
                {
                    if (p.Cmd.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
                }
            }
            if (!hit) continue;
            Log("kill " + label + ": " + p.Name + " pid=" + p.Pid);
            KillTree(p.Pid);
        }
    }

    static void StopGatewayAndBridge()
    {
        KillMatching("gateway", "agy-byom.exe", null);
        KillMatching("bridge", "node.exe", new string[] { "oa-bridge\\bridge.mjs", "oa-bridge/bridge.mjs" });
        KillMatching("bridge-cmd", "cmd.exe", new string[] { "run-bridge-hidden.cmd" });
    }

    static void StopOpencodeStack()
    {
        KillMatching("opencode-service", "opencode-cli.exe", null);
        Thread.Sleep(600);
        KillMatching("mcp-desktop-commander", "node.exe", new string[] { "desktop-commander" });
        KillMatching("mcp-rea", "node.exe", new string[] { "rea.mjs" });
        KillMatching("mcp-chrome-devtools", "node.exe", new string[] { "chrome-devtools-mcp" });
        KillMatching("mcp-windows", "python.exe", new string[] { "windows-mcp", "chrome-devtools-mcp", "ai.opencode.desktop", "oa-bridge", "agy-byom" });
        KillMatching("unlimitedcode", "unlimitedcode.exe", null);
    }

    // Both known OpenCode desktop process names (2.6 x64 ships opencode-desktop.exe, 2.2.x
    // OpenCode.exe) plus the resolved binary name, so an install over either layout is seen.
    static bool AnyOpenCode()
    {
        return AnyProcess(OcProc) || AnyProcess("OpenCode") || AnyProcess("opencode-desktop");
    }

    // Teardown: the stack is shared by both apps (Antigravity reaches the free model through
    // the OpenCode service + UnlimitedCode via the bridge), so a host exiting only cleans up
    // when NEITHER app is open. Closing one app while the other is open keeps everything alive.
    static void StopEverything(string reason)
    {
        bool antigravityOpen = AnyAntigravity();
        bool openCodeOpen = AnyOpenCode();
        if (antigravityOpen || openCodeOpen)
        {
            Log("cleanup skipped (" + reason + "): OpenCode=" + openCodeOpen + " Antigravity=" + antigravityOpen + " still open; keeping full stack");
            return;
        }

        StopGatewayAndBridge();
        KillMatching("magpie", "magpie.exe", null);
        KillMatching("magpie-plugin-host", "magpie-bun.exe", null);
        KillMatching("magpie-bun", "bun.exe", new string[] { ".cache\\magpie", ".cache/magpie" });
        KillMatching("theme-daemon", "node.exe", new string[] { "theme_daemon.js", "antigravity-custom-theme-mod" });
        KillMatching("agy-sidecar-cmd", "cmd.exe", new string[] { "agy-node.cmd", "agy-byom" });
        StopOpencodeStack();
        KillMatching("opencode-cmd", "cmd.exe", new string[] { "opencode" });
        KillMatching("stack-pwsh", "pwsh.exe", new string[] { "oa-bridge", "desktop-commander", "windows-mcp", "rea.mjs" });
        KillMatching("stack-powershell", "powershell.exe", new string[] { "oa-bridge", "desktop-commander", "windows-mcp", "rea.mjs" });
        KillMatching("stack-bun", "bun.exe", new string[] { "oa-bridge", "opencode" });
        KillMatching("stack-cmd", "cmd.exe", new string[] { "oa-bridge", "agy-byom" });

        Log("cleanup done (" + reason + ") app OpenCode=" + AnyOpenCode() + " Antigravity=" + AnyAntigravity());
    }

    static bool WaitForAppToAppear(string mode)
    {
        int waited = 0;
        while (waited < 10000)
        {
            if (AppRunning(mode)) return true;
            Thread.Sleep(250);
            waited += 250;
        }
        return false;
    }

    static int RunAntigravity()
    {
        if (!TrySingleHost("Antigravity"))
        {
            Log("another Antigravity session host is already active; launcher exits");
            return 0;
        }
        EnsureShortcuts(false);
        string agyProc = Path.GetFileNameWithoutExtension(AgyExe);

        if (AnyAntigravity())
        {
            // Opened through another path (exe, Start Menu, watcher-spawned): adopt it, bring
            // the stack up right now (fixes 24180 refused), keep shortcuts fixed while it runs.
            Log("Antigravity already running; adopting existing process");
            EnsureStackReady();
            StartShortcutGuard("antigravity");
            StartHealthGuard("antigravity");
            while (AppRunning("antigravity")) Thread.Sleep(500);
            Log("Antigravity exited");
            Thread.Sleep(1200);
            StopEverything("Antigravity closed");
            return 0;
        }

        EnsureStackReady();

        if (!File.Exists(AgyExe))
        {
            Log("Antigravity.exe not found: " + AgyExe);
            StopEverything("Antigravity missing");
            return 1;
        }
        // Same contract as antigravity-custom-theme-mod\launch-antigravity.cmd: must start with
        // --remote-debugging-port=0 (CDP for theme daemon) and the agy-byom env vars below.
        string portFile = Path.Combine(RoamingAppData, @"Antigravity\DevToolsActivePort");
        try { if (File.Exists(portFile)) File.Delete(portFile); } catch { }
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(AgyExe, "--remote-debugging-port=0");
            psi.WorkingDirectory = Path.GetDirectoryName(AgyExe);
            psi.UseShellExecute = false;
            psi.EnvironmentVariables["CLOUD_CODE_URL"] = "http://127.0.0.1:24180";
            psi.EnvironmentVariables["GOOGLE_GEMINI_BASE_URL"] = "http://127.0.0.1:24180";
            psi.EnvironmentVariables["AICODE_ENDPOINT_URL"] = "http://127.0.0.1:24180";
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GEMINI_API_KEY")))
                psi.EnvironmentVariables["GEMINI_API_KEY"] = "agy-byom-local";
            if (File.Exists(CaCert))
            {
                psi.EnvironmentVariables["AGY_CA_CERT"] = CaCert;
                psi.EnvironmentVariables["SSL_CERT_FILE"] = CaCert;
            }
            Process app = Process.Start(psi);
            Log("Antigravity launched pid=" + (app == null ? 0 : app.Id) + " (gateway+bridge+rotation started)");
        }
        catch (Exception ex)
        {
            Log("Antigravity launch failed: " + ex.Message);
            StopEverything("Antigravity launch failed");
            return 1;
        }

        if (!WaitForAppToAppear("antigravity"))
        {
            Log("Antigravity process did not appear");
            StopEverything("Antigravity did not appear");
            return 1;
        }
        StartShortcutGuard("antigravity");
        StartHealthGuard("antigravity");
        while (AppRunning("antigravity")) Thread.Sleep(500);
        Log("Antigravity exited");
        Thread.Sleep(1200);
        StopEverything("Antigravity closed");
        return 0;
    }

    static int RunOpenCode()
    {
        if (!TrySingleHost("OpenCode"))
        {
            Log("another OpenCode session host is already active; launcher exits");
            return 0;
        }
        EnsureShortcuts(false);
        if (AnyOpenCode())
        {
            Log("OpenCode already running; adopting existing process (" + OcProc + ")");
            EnsureOpenCodeStack();
            StartShortcutGuard("opencode");
            StartHealthGuard("opencode");
            while (AppRunning("opencode")) Thread.Sleep(500);
            Log("OpenCode exited");
            Thread.Sleep(1500);
            StopEverything("OpenCode closed");
            return 0;
        }
        EnsureCaCert(0);
        EnsureUserEnv();
        if (!File.Exists(OcExe))
        {
            Log("OpenCode.exe not found: " + OcExe);
            return 1;
        }
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(OcExe, "");
            psi.WorkingDirectory = Path.GetDirectoryName(OcExe);
            psi.UseShellExecute = false;
            Process app = Process.Start(psi);
            Log("OpenCode launched pid=" + (app == null ? 0 : app.Id));
        }
        catch (Exception ex)
        {
            Log("OpenCode launch failed: " + ex.Message);
            return 1;
        }

        if (!WaitForAppToAppear("opencode"))
        {
            Log("OpenCode process did not appear: " + OcProc);
            return 1;
        }
        EnsureOpenCodeStack();
        StartShortcutGuard("opencode");
        StartHealthGuard("opencode");
        while (AppRunning("opencode")) Thread.Sleep(500);
        Log("OpenCode exited");
        Thread.Sleep(1500);
        StopEverything("OpenCode closed");
        return 0;
    }
}
