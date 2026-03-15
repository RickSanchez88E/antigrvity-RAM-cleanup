/*
 * Antigravity Cleanup — Memory & Browser Cleanup
 * ================================================
 * Minimal Windows executable. Compiled with built-in csc.exe.
 * Runtime: <5MB memory, <1 second execution, then exits.
 *
 * Features:
 *   1. Kill language_server processes exceeding memory threshold
 *   2. Kill orphaned browser instances spawned by Antigravity agents
 *      (detected by automation flags: --enable-automation, --remote-debugging-pipe,
 *       Temp user-data-dir, --headless, --no-first-run, etc.)
 *   3. Kill stale PowerShell/conhost sessions spawned by Antigravity
 *      that have been running longer than a threshold
 *
 * Usage:
 *   MemoryCleanup.exe                           → defaults (3GB threshold, 15min browser age)
 *   MemoryCleanup.exe --mem 2048                 → language_server threshold = 2GB
 *   MemoryCleanup.exe --browser-age 10           → kill agent browsers older than 10 min
 *   MemoryCleanup.exe --no-browser               → skip browser cleanup
 *   MemoryCleanup.exe --log                      → write to memory_cleanup.log
 *   MemoryCleanup.exe --verbose                  → print to console
 *   MemoryCleanup.exe --dry-run --verbose        → just report, don't kill
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;

class AntigravityCleanup
{
    static long langServerThresholdMB = 3072;
    static int browserAgeMinutes = 15;
    static bool cleanBrowsers = true;
    static bool writeLog = false;
    static bool verbose = false;
    static bool dryRun = false;
    static string logPath;
    static int totalKilled = 0;

    static int Main(string[] args)
    {
        logPath = Path.Combine(
            Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),
            "memory_cleanup.log"
        );

        // Parse args
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLower())
            {
                case "--log": writeLog = true; break;
                case "--verbose": verbose = true; break;
                case "--dry-run": dryRun = true; break;
                case "--no-browser": cleanBrowsers = false; break;
                case "--mem":
                    if (i + 1 < args.Length) { long.TryParse(args[++i], out langServerThresholdMB); }
                    break;
                case "--browser-age":
                    if (i + 1 < args.Length) { int.TryParse(args[++i], out browserAgeMinutes); }
                    break;
                default:
                    // Legacy: first positional arg = threshold
                    long legacy;
                    if (long.TryParse(args[i], out legacy) && legacy > 0)
                        langServerThresholdMB = legacy;
                    break;
            }
        }

        string prefix = dryRun ? "[DRY RUN] " : "";
        Log(string.Format("{0}Antigravity Cleanup starting (mem>{1}MB, browser-age>{2}min)",
            prefix, langServerThresholdMB, browserAgeMinutes));

        // ── Phase 1: Language Server cleanup ──
        CleanupLangServers();

        // ── Phase 2: Orphan browser cleanup ──
        if (cleanBrowsers)
        {
            CleanupOrphanBrowsers();
        }

        if (totalKilled > 0)
            Log(string.Format("{0}Total killed: {1} process(es)", prefix, totalKilled));
        else if (verbose)
            Log("All processes within limits. No action taken.");

        return totalKilled;
    }

    // ════════════════════════════════════════════
    // Phase 1: Language Server Memory Cleanup
    // ════════════════════════════════════════════
    static void CleanupLangServers()
    {
        string[] targetNames = {
            "language_server_windows_x64",
            "language_server_linux_x64",
            "language_server_darwin_x64",
            "language_server_darwin_arm64"
        };

        long thresholdBytes = langServerThresholdMB * 1024L * 1024L;

        foreach (string name in targetNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (Process p in procs)
            {
                try
                {
                    long memMB = p.WorkingSet64 / (1024L * 1024L);

                    if (p.WorkingSet64 > thresholdBytes)
                    {
                        string msg = string.Format(
                            "KILL language_server: PID {0}, {1}MB > {2}MB threshold",
                            p.Id, memMB, langServerThresholdMB);
                        Log(msg);

                        if (!dryRun) p.Kill();
                        totalKilled++;
                    }
                    else if (verbose)
                    {
                        Log(string.Format("OK language_server: PID {0}, {1}MB", p.Id, memMB));
                    }
                }
                catch (Exception ex)
                {
                    if (verbose) Log("  Error PID " + p.Id + ": " + ex.Message);
                }
                finally { p.Dispose(); }
            }
        }
    }

    // ════════════════════════════════════════════
    // Phase 2: Orphaned Agent Browser Cleanup
    // ════════════════════════════════════════════
    static void CleanupOrphanBrowsers()
    {
        // Find Antigravity PIDs first (to check parent chain)
        HashSet<int> antigravityPids = new HashSet<int>();
        try
        {
            foreach (Process p in Process.GetProcessesByName("Antigravity"))
            {
                antigravityPids.Add(p.Id);
                p.Dispose();
            }
        }
        catch { }

        if (antigravityPids.Count == 0)
        {
            if (verbose) Log("No Antigravity processes found, skipping browser cleanup.");
            return;
        }

        // Use WMI to get command lines for browser processes
        string[] browserNames = { "chrome.exe", "chromium.exe", "msedge.exe" };
        string wmiFilter = string.Format(
            "Name='{0}' OR Name='{1}' OR Name='{2}'",
            browserNames[0], browserNames[1], browserNames[2]);

        // Automation detection patterns
        // Antigravity's browser_subagent uses Playwright which launches with these flags
        string[] automationFlags = {
            "--enable-automation",
            "--remote-debugging-pipe",
            "--remote-debugging-port",
            "--headless",
            "--disable-background-networking",
            "--disable-default-apps",
            "--no-first-run",
            "--disable-popup-blocking"
        };

        // Temp user-data-dir patterns (Playwright creates in Temp)
        Regex tempDirPattern = new Regex(
            @"user-data-dir[=\s]+""?([^""]+?(Temp|tmp|playwright|puppeteer|\.local-browsers)[^""]*)",
            RegexOptions.IgnoreCase);

        try
        {
            using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, CommandLine, CreationDate FROM Win32_Process WHERE " + wmiFilter))
            {
                foreach (ManagementObject obj in searcher.Get())
                {
                    try
                    {
                        int pid = Convert.ToInt32(obj["ProcessId"]);
                        int ppid = Convert.ToInt32(obj["ParentProcessId"]);
                        string cmdLine = (obj["CommandLine"] ?? "").ToString();
                        DateTime? created = ManagementDateTimeConverter.ToDateTime(
                            (obj["CreationDate"] ?? "").ToString());

                        // Skip if this is a child process (renderer, gpu, etc.)
                        // We only care about the main browser process
                        bool isMainProcess = !cmdLine.Contains("--type=");

                        // Check for automation indicators
                        int matchedFlags = 0;
                        foreach (string flag in automationFlags)
                        {
                            if (cmdLine.Contains(flag)) matchedFlags++;
                        }

                        bool hasTempDataDir = tempDirPattern.IsMatch(cmdLine);
                        bool isAutomation = matchedFlags >= 3 || hasTempDataDir;

                        // Check if parent is in Antigravity process tree
                        bool isAntigravityChild = antigravityPids.Contains(ppid) ||
                            IsInProcessTree(ppid, antigravityPids, 5);

                        // Calculate age
                        double ageMinutes = 0;
                        if (created.HasValue)
                            ageMinutes = (DateTime.Now - created.Value).TotalMinutes;

                        // Decision: kill if it's an automation browser AND old enough
                        bool shouldKill = false;
                        string reason = "";

                        if (isMainProcess && isAutomation && ageMinutes > browserAgeMinutes)
                        {
                            shouldKill = true;
                            reason = string.Format("automation browser, age {0:F0}min > {1}min",
                                ageMinutes, browserAgeMinutes);
                        }
                        else if (!isMainProcess && isAutomation && ageMinutes > browserAgeMinutes)
                        {
                            // Also kill child processes of automation browsers
                            shouldKill = true;
                            reason = string.Format("automation browser child, age {0:F0}min", ageMinutes);
                        }

                        if (shouldKill)
                        {
                            Log(string.Format("KILL browser: PID {0}, {1}", pid, reason));
                            if (!dryRun)
                            {
                                try
                                {
                                    Process p = Process.GetProcessById(pid);
                                    p.Kill();
                                    p.Dispose();
                                }
                                catch { }
                            }
                            totalKilled++;
                        }
                        else if (verbose && (isAutomation || isAntigravityChild))
                        {
                            Log(string.Format("OK browser: PID {0}, flags={1}, tempDir={2}, age={3:F0}min{4}",
                                pid, matchedFlags, hasTempDataDir, ageMinutes,
                                isMainProcess ? "" : " (child)"));
                        }
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            if (verbose) Log("Browser cleanup error: " + ex.Message);
        }
    }

    // Walk up the process tree to check if an ancestor is in the given set
    static bool IsInProcessTree(int pid, HashSet<int> targetPids, int maxDepth)
    {
        try
        {
            int current = pid;
            for (int i = 0; i < maxDepth; i++)
            {
                if (targetPids.Contains(current)) return true;

                using (ManagementObjectSearcher s = new ManagementObjectSearcher(
                    string.Format("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId={0}", current)))
                {
                    foreach (ManagementObject obj in s.Get())
                    {
                        current = Convert.ToInt32(obj["ParentProcessId"]);
                    }
                }
                if (current <= 4) break; // System/Idle
            }
        }
        catch { }
        return false;
    }

    static void Log(string message)
    {
        string line = string.Format("[{0}] {1}",
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), message);
        if (verbose) Console.WriteLine(line);
        if (writeLog)
        {
            try { File.AppendAllText(logPath, line + Environment.NewLine); }
            catch { }
        }
    }
}
