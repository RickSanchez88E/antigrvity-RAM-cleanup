/*
 * Antigravity Cleanup GUI — Lightweight WinForms
 * ================================================
 * Single-file C# GUI. Compiled with built-in csc.exe.
 * Runtime: ~12MB RAM. No Visual Studio needed.
 * 
 * Double-click to open. All settings via GUI.
 * Compile: csc /target:winexe /reference:System.Windows.Forms.dll,System.Drawing.dll,System.Management.dll CleanupGUI.cs
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// ═══════════════════════════════════════════
// CLEANUP ENGINE (same logic as MemoryCleanup.exe)
// ═══════════════════════════════════════════
static class CleanupEngine
{
    public static List<string> Run(long thresholdMB, int browserAgeMin, bool dryRun)
    {
        var log = new List<string>();
        string prefix = dryRun ? "[DRY] " : "";

        // Phase 1: Language servers
        string[] names = { "language_server_windows_x64", "language_server_linux_x64",
                           "language_server_darwin_x64", "language_server_darwin_arm64" };
        long threshBytes = thresholdMB * 1024L * 1024L;

        foreach (string name in names)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch { continue; }
            foreach (Process p in procs)
            {
                try
                {
                    long mb = p.WorkingSet64 / (1024L * 1024L);
                    if (p.WorkingSet64 > threshBytes)
                    {
                        log.Add(prefix + "KILL: " + name + " PID " + p.Id + " (" + mb + "MB > " + thresholdMB + "MB)");
                        if (!dryRun) p.Kill();
                    }
                    else
                    {
                        log.Add("OK: " + name + " PID " + p.Id + " (" + mb + "MB)");
                    }
                }
                catch (Exception ex) { log.Add("ERR PID " + p.Id + ": " + ex.Message); }
                finally { p.Dispose(); }
            }
        }

        // Phase 2: Orphan browsers
        var antPids = new HashSet<int>();
        try
        {
            foreach (Process p in Process.GetProcessesByName("Antigravity"))
            { antPids.Add(p.Id); p.Dispose(); }
        }
        catch { }

        if (antPids.Count == 0)
        {
            log.Add("No Antigravity running, skip browser check.");
            return log;
        }

        string[] autoFlags = { "--enable-automation", "--remote-debugging-pipe",
            "--headless", "--disable-background-networking", "--no-first-run",
            "--disable-default-apps", "--disable-popup-blocking" };
        var tempDir = new Regex(@"user-data-dir[=\s]+""?([^""]+?(Temp|tmp|playwright|puppeteer)[^""]*)",
            RegexOptions.IgnoreCase);

        try
        {
            string wf = "Name='chrome.exe' OR Name='chromium.exe' OR Name='msedge.exe'";
            using (var s = new ManagementObjectSearcher(
                "SELECT ProcessId,CommandLine,CreationDate FROM Win32_Process WHERE " + wf))
            {
                foreach (ManagementObject obj in s.Get())
                {
                    try
                    {
                        int pid = Convert.ToInt32(obj["ProcessId"]);
                        string cmd = (obj["CommandLine"] ?? "").ToString();
                        DateTime? created = null;
                        try { created = ManagementDateTimeConverter.ToDateTime((obj["CreationDate"] ?? "").ToString()); } catch { }

                        int flags = 0;
                        foreach (string f in autoFlags) if (cmd.Contains(f)) flags++;
                        bool isAuto = flags >= 3 || tempDir.IsMatch(cmd);
                        double age = created.HasValue ? (DateTime.Now - created.Value).TotalMinutes : 0;

                        if (isAuto && age > browserAgeMin)
                        {
                            log.Add(prefix + "KILL browser: PID " + pid + " (age " + (int)age + "min)");
                            if (!dryRun) { try { Process.GetProcessById(pid).Kill(); } catch { } }
                        }
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { log.Add("Browser check err: " + ex.Message); }

        return log;
    }

    public static string GetTaskStatus()
    {
        try
        {
            var p = new Process();
            p.StartInfo.FileName = "schtasks.exe";
            p.StartInfo.Arguments = "/Query /TN AntigravityMemoryCleanup /FO LIST";
            p.StartInfo.UseShellExecute = false;
            p.StartInfo.RedirectStandardOutput = true;
            p.StartInfo.RedirectStandardError = true;
            p.StartInfo.CreateNoWindow = true;
            p.Start();
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            if (p.ExitCode == 0 && output.Length > 0) return output;
            return null;
        }
        catch { return null; }
    }

    public static bool InstallTask(string exePath, long thresholdMB, int browserAgeMin, int intervalMin, out string error)
    {
        error = "";
        try
        {
            // Delete existing
            var del = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = "/Delete /TN AntigravityMemoryCleanup /F",
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true
            });
            del.WaitForExit(5000);

            // Create new
            string args = string.Format("--mem {0} --browser-age {1} --log", thresholdMB, browserAgeMin);
            string schtaskArgs = string.Format(
                "/Create /TN AntigravityMemoryCleanup /SC MINUTE /MO {0} /TR \"\\\"{1}\\\" {2}\" /RL HIGHEST /F",
                intervalMin, exePath, args);

            var create = new Process();
            create.StartInfo.FileName = "schtasks.exe";
            create.StartInfo.Arguments = schtaskArgs;
            create.StartInfo.UseShellExecute = false;
            create.StartInfo.RedirectStandardOutput = true;
            create.StartInfo.RedirectStandardError = true;
            create.StartInfo.CreateNoWindow = true;
            create.Start();
            string stderr = create.StandardError.ReadToEnd();
            create.WaitForExit(10000);

            if (create.ExitCode != 0) { error = stderr; return false; }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static bool UninstallTask(out string error)
    {
        error = "";
        try
        {
            var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = "/Delete /TN AntigravityMemoryCleanup /F",
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardError = true
            });
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            if (p.ExitCode != 0) { error = stderr; return false; }
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }
}

// ═══════════════════════════════════════════
// GUI
// ═══════════════════════════════════════════
class MainForm : Form
{
    // Colors
    static readonly Color BG       = Color.FromArgb(30, 30, 30);
    static readonly Color PANEL_BG = Color.FromArgb(40, 40, 40);
    static readonly Color CARD_BG  = Color.FromArgb(50, 50, 50);
    static readonly Color ACCENT   = Color.FromArgb(76, 175, 80);  // green
    static readonly Color WARN     = Color.FromArgb(255, 152, 0);  // orange
    static readonly Color DANGER   = Color.FromArgb(244, 67, 54);  // red
    static readonly Color TXT      = Color.FromArgb(224, 224, 224);
    static readonly Color TXT_DIM  = Color.FromArgb(140, 140, 140);
    static readonly Color CYAN_A   = Color.FromArgb(0, 188, 212);

    TrackBar sliderMem, sliderBrowser, sliderInterval;
    Label lblMem, lblBrowser, lblInterval;
    TextBox txtLog;
    Label lblStatus;
    Button btnRun, btnDry, btnInstall, btnUninstall, btnOpenLog;

    string logPath;

    public MainForm()
    {
        logPath = Path.Combine(
            Path.GetDirectoryName(Application.ExecutablePath),
            "memory_cleanup.log");

        Text = "Antigravity Cleanup";
        Size = new Size(480, 620);
        MinimumSize = new Size(420, 560);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = BG;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = SystemIcons.Shield;

        BuildUI();
        RefreshStatus();
    }

    void BuildUI()
    {
        int y = 12;
        int pad = 16;
        int w = ClientSize.Width - pad * 2;

        // ── Title ──
        var title = MakeLabel("⚡ Antigravity Cleanup", 14f, FontStyle.Bold, CYAN_A);
        title.Location = new Point(pad, y);
        title.AutoSize = true;
        Controls.Add(title);

        var sub = MakeLabel("Memory & Browser Cleanup", 8.5f, FontStyle.Regular, TXT_DIM);
        sub.Location = new Point(pad, y + 26);
        sub.AutoSize = true;
        Controls.Add(sub);
        y += 52;

        // ── Memory Threshold ──
        y = AddSliderRow("Language Server Kill Threshold", "MB",
            512, 8192, 3072, 256, pad, y, w, out sliderMem, out lblMem);

        // ── Browser Age ──
        y = AddSliderRow("Kill Agent Browsers Older Than", "min",
            5, 120, 15, 5, pad, y, w, out sliderBrowser, out lblBrowser);

        // ── Task Interval ──
        y = AddSliderRow("Scheduled Task Interval", "min",
            5, 120, 30, 5, pad, y, w, out sliderInterval, out lblInterval);

        // ── Action Buttons ──
        int btnW = (w - 8) / 2;
        int btnH = 36;

        btnRun = MakeButton("▶  Run Cleanup Now", ACCENT, pad, y, btnW, btnH);
        btnRun.Click += (s, e) => RunCleanup(false);

        btnDry = MakeButton("👁  Dry Run (Preview)", CARD_BG, pad + btnW + 8, y, btnW, btnH);
        btnDry.FlatAppearance.BorderColor = TXT_DIM;
        btnDry.FlatAppearance.BorderSize = 1;
        btnDry.Click += (s, e) => RunCleanup(true);
        y += btnH + 8;

        btnInstall = MakeButton("📅  Install Scheduled Task", CYAN_A, pad, y, btnW, btnH);
        btnInstall.Click += (s, e) => InstallTask();

        btnUninstall = MakeButton("🗑  Remove Task", Color.FromArgb(70, 70, 70), pad + btnW + 8, y, btnW, btnH);
        btnUninstall.FlatAppearance.BorderColor = DANGER;
        btnUninstall.FlatAppearance.BorderSize = 1;
        btnUninstall.Click += (s, e) => UninstallTask();
        y += btnH + 12;

        // ── Status ──
        lblStatus = MakeLabel("", 8.5f, FontStyle.Regular, TXT_DIM);
        lblStatus.Location = new Point(pad, y);
        lblStatus.Size = new Size(w, 18);
        Controls.Add(lblStatus);
        y += 22;

        // ── Log Output ──
        var logLabel = MakeLabel("Output", 8.5f, FontStyle.Bold, TXT_DIM);
        logLabel.Location = new Point(pad, y);
        logLabel.AutoSize = true;
        Controls.Add(logLabel);

        btnOpenLog = new Button();
        btnOpenLog.Text = "Open Log File";
        btnOpenLog.FlatStyle = FlatStyle.Flat;
        btnOpenLog.FlatAppearance.BorderSize = 0;
        btnOpenLog.BackColor = BG;
        btnOpenLog.ForeColor = CYAN_A;
        btnOpenLog.Font = new Font("Segoe UI", 8f, FontStyle.Underline);
        btnOpenLog.Size = new Size(100, 20);
        btnOpenLog.Location = new Point(w - 84, y);
        btnOpenLog.Cursor = Cursors.Hand;
        btnOpenLog.Click += (s, e) => {
            if (File.Exists(logPath))
                Process.Start("notepad.exe", logPath);
            else
                MessageBox.Show("No log file yet.\nRun cleanup with 'Install Task' first.", "Info");
        };
        Controls.Add(btnOpenLog);
        y += 22;

        txtLog = new TextBox();
        txtLog.Multiline = true;
        txtLog.ReadOnly = true;
        txtLog.ScrollBars = ScrollBars.Vertical;
        txtLog.WordWrap = true;
        txtLog.Location = new Point(pad, y);
        txtLog.Size = new Size(w, ClientSize.Height - y - 14);
        txtLog.BackColor = Color.FromArgb(25, 25, 25);
        txtLog.ForeColor = TXT;
        txtLog.BorderStyle = BorderStyle.None;
        txtLog.Font = new Font("Consolas", 8.5f);
        Controls.Add(txtLog);
    }

    int AddSliderRow(string label, string unit, int min, int max, int val, int step,
                     int x, int y, int w, out TrackBar slider, out Label valLabel)
    {
        var lbl = MakeLabel(label, 9f, FontStyle.Regular, TXT);
        lbl.Location = new Point(x, y);
        lbl.AutoSize = true;
        Controls.Add(lbl);

        valLabel = MakeLabel(val + " " + unit, 9f, FontStyle.Bold, ACCENT);
        valLabel.Location = new Point(x + w - 90, y);
        valLabel.Size = new Size(90, 18);
        valLabel.TextAlign = ContentAlignment.TopRight;
        Controls.Add(valLabel);
        y += 20;

        slider = new TrackBar();
        slider.Minimum = min;
        slider.Maximum = max;
        slider.Value = val;
        slider.SmallChange = step;
        slider.LargeChange = step * 4;
        slider.TickFrequency = step * 4;
        slider.Location = new Point(x - 2, y);
        slider.Size = new Size(w + 4, 35);
        slider.BackColor = BG;
        string u = unit; // capture for closure
        Label vl = valLabel;
        slider.ValueChanged += (s, e) => {
            int v = ((TrackBar)s).Value;
            v = (v / step) * step; // snap to step
            ((TrackBar)s).Value = v;
            vl.Text = v + " " + u;
        };
        Controls.Add(slider);

        return y + 40;
    }

    Label MakeLabel(string text, float size, FontStyle style, Color color)
    {
        return new Label
        {
            Text = text,
            Font = new Font("Segoe UI", size, style),
            ForeColor = color,
            BackColor = Color.Transparent
        };
    }

    Button MakeButton(string text, Color bg, int x, int y, int w, int h)
    {
        var btn = new Button();
        btn.Text = text;
        btn.Location = new Point(x, y);
        btn.Size = new Size(w, h);
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 0;
        btn.BackColor = bg;
        btn.ForeColor = bg.GetBrightness() > 0.5 ? Color.Black : TXT;
        btn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
        btn.Cursor = Cursors.Hand;
        Controls.Add(btn);
        return btn;
    }

    void AppendLog(string text)
    {
        if (InvokeRequired) { Invoke(new Action<string>(AppendLog), text); return; }
        txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + "\r\n");
    }

    void SetStatus(string text, Color color)
    {
        if (InvokeRequired) { Invoke(new Action<string, Color>(SetStatus), text, color); return; }
        lblStatus.Text = text;
        lblStatus.ForeColor = color;
    }

    void SetButtons(bool enabled)
    {
        if (InvokeRequired) { Invoke(new Action<bool>(SetButtons), enabled); return; }
        btnRun.Enabled = enabled;
        btnDry.Enabled = enabled;
        btnInstall.Enabled = enabled;
        btnUninstall.Enabled = enabled;
    }

    void RunCleanup(bool dryRun)
    {
        int memMB = sliderMem.Value;
        int browserAge = sliderBrowser.Value;
        string mode = dryRun ? "DRY RUN" : "LIVE";

        txtLog.Clear();
        AppendLog("=== " + mode + " === Mem>" + memMB + "MB, Browser>" + browserAge + "min");
        SetStatus("Running...", WARN);
        SetButtons(false);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var results = CleanupEngine.Run(memMB, browserAge, dryRun);
                foreach (string line in results)
                    AppendLog(line);

                int kills = 0;
                foreach (string r in results) if (r.Contains("KILL")) kills++;

                if (kills > 0)
                    SetStatus(mode + ": " + kills + " process(es) killed.", DANGER);
                else
                    SetStatus(mode + ": All processes OK. No action needed.", ACCENT);
            }
            catch (Exception ex)
            {
                AppendLog("ERROR: " + ex.Message);
                SetStatus("Error: " + ex.Message, DANGER);
            }
            finally { SetButtons(true); }
        });
    }

    void InstallTask()
    {
        int memMB = sliderMem.Value;
        int browserAge = sliderBrowser.Value;
        int interval = sliderInterval.Value;

        string exePath = Application.ExecutablePath;
        txtLog.Clear();
        AppendLog("Installing scheduled task...");
        AppendLog("  Exe: " + exePath);
        AppendLog("  Interval: " + interval + " min");
        AppendLog("  Mem threshold: " + memMB + " MB");
        AppendLog("  Browser age: " + browserAge + " min");

        string error;
        bool ok = CleanupEngine.InstallTask(exePath, memMB, browserAge, interval, out error);

        if (ok)
        {
            AppendLog("Task installed successfully!");
            SetStatus("Scheduled task installed. Runs every " + interval + " min.", ACCENT);
            RefreshStatus();
        }
        else
        {
            AppendLog("FAILED: " + error);
            AppendLog("Try running as Administrator (right-click → Run as admin)");
            SetStatus("Install failed. Try running as Administrator.", DANGER);
        }
    }

    void UninstallTask()
    {
        var result = MessageBox.Show(
            "Remove the scheduled cleanup task?",
            "Confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (result != DialogResult.Yes) return;

        string error;
        bool ok = CleanupEngine.UninstallTask(out error);
        if (ok)
        {
            AppendLog("Task removed.");
            SetStatus("Scheduled task removed.", TXT_DIM);
        }
        else
        {
            AppendLog("Remove failed: " + error);
            SetStatus("Remove failed: " + error, DANGER);
        }
    }

    void RefreshStatus()
    {
        string info = CleanupEngine.GetTaskStatus();
        if (info != null)
        {
            // Extract next run time
            var match = Regex.Match(info, @"Next Run Time:\s*(.+)");
            string next = match.Success ? match.Groups[1].Value.Trim() : "unknown";
            SetStatus("Task active. Next run: " + next, ACCENT);
        }
        else
        {
            SetStatus("No scheduled task installed.", TXT_DIM);
        }
    }
}

// ═══════════════════════════════════════════
// ENTRY POINT
// ═══════════════════════════════════════════
class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // If run with command-line args, act as CLI (for Task Scheduler)
        if (args.Length > 0)
        {
            RunCLI(args);
            return;
        }

        // Otherwise, show GUI
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }

    static void RunCLI(string[] args)
    {
        long mem = 3072; int browserAge = 15; bool log = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLower())
            {
                case "--mem": if (i+1<args.Length) long.TryParse(args[++i], out mem); break;
                case "--browser-age": if (i+1<args.Length) int.TryParse(args[++i], out browserAge); break;
                case "--log": log = true; break;
            }
        }

        var results = CleanupEngine.Run(mem, browserAge, false);

        if (log)
        {
            string logPath = Path.Combine(
                Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),
                "memory_cleanup.log");
            foreach (string r in results)
                if (r.Contains("KILL"))
                    try { File.AppendAllText(logPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + r + Environment.NewLine); } catch { }
        }
    }
}
