# Antigravity RAM Cleanup

Lightweight Windows tool that automatically cleans up memory leaks and orphan browser processes from **Google Antigravity IDE**.

**20 KB executable. ~32MB GUI / ~3MB CLI. Zero dependencies.**

> Based on the Antigravity memory leak discussion at [Google Support Forum](https://support.google.com/gemini/thread/390071243)

---

## Problem

Antigravity IDE has known memory leak issues:

| Issue | Details |
|-------|---------|
| `language_server_windows_x64.exe` | Continuously grows in memory, can reach 4-8GB+ |
| Agent-spawned browsers | Browsers opened by agents don't close when task completes |
| System impact | RAM hits 99%, system freezes or crashes |

## Solution

A single **20 KB** compiled executable that:

1. **Kills `language_server` processes** that exceed a configurable memory threshold
2. **Kills orphaned agent browsers** (detected by automation flags) older than a configurable age
3. **Runs as a Windows Scheduled Task** for automatic background cleanup
4. **Dual-mode**: GUI (double-click) or CLI (Task Scheduler, scripts)

---

## Quick Start

### Option 1: GUI (Recommended)

**Double-click `AntigravityCleanup.exe`**

- Drag sliders to configure thresholds
- Click **▶ Run Cleanup Now** to clean immediately
- Click **📅 Install Scheduled Task** for automatic background cleanup
- Close the window — the scheduled task runs silently in the background

### Option 2: CLI

```cmd
AntigravityCleanup.exe --mem 3072 --browser-age 15 --log
```

---

## Architecture

```
┌──────────────────────────────────────────────────────┐
│                AntigravityCleanup.exe (20 KB)         │
│                                                      │
│   Double-click (no args)  │  CLI args (Task Sched.)  │
│   ┌──────────────────┐    │  ┌────────────────────┐  │
│   │   WinForms GUI   │    │  │  Headless CLI mode  │  │
│   │   Dark theme     │    │  │  No window          │  │
│   │   Sliders + Btns │    │  │  <5MB RAM, <1 sec   │  │
│   │   ~32MB RAM      │    │  │  Exit immediately   │  │
│   └──────────────────┘    │  └────────────────────┘  │
│              │            │           │               │
│              └────────┬───────────────┘               │
│                       ▼                               │
│              ┌─────────────────┐                      │
│              │ CleanupEngine   │                      │
│              │                 │                      │
│              │ 1. Scan lang    │                      │
│              │    _server PIDs │                      │
│              │ 2. Check memory │                      │
│              │ 3. Kill if >    │                      │
│              │    threshold    │                      │
│              │ 4. Scan browser │                      │
│              │    processes    │                      │
│              │ 5. Check auto-  │                      │
│              │    mation flags │                      │
│              │ 6. Kill if old  │                      │
│              └─────────────────┘                      │
└──────────────────────────────────────────────────────┘

Source files:
├── CleanupGUI.cs          ← GUI + Engine (single file, compiles to exe)
├── MemoryCleanup.cs       ← Standalone CLI-only version (minimal)
└── build.bat              ← Compile with Windows built-in csc.exe
```

---

## Project Structure

```
Memory Cleanup/
├── AntigravityCleanup.exe   ← Ready-to-use compiled executable (20 KB)
├── CleanupGUI.cs            ← Full source: GUI + cleanup engine
├── MemoryCleanup.cs         ← Standalone CLI source (minimal, no GUI)
├── build.bat                ← One-click build script
├── .gitignore
└── README.md
```

| File | Purpose |
|------|---------|
| `AntigravityCleanup.exe` | The main tool. Double-click for GUI, or use CLI args |
| `CleanupGUI.cs` | Complete source code — WinForms GUI + cleanup engine |
| `MemoryCleanup.cs` | Minimal CLI-only version (legacy, for reference) |
| `build.bat` | Compiles `CleanupGUI.cs` → `AntigravityCleanup.exe` using built-in `csc.exe` |

---

## GUI Mode

Double-click `AntigravityCleanup.exe` to open:

### Controls

| Control | Description | Default |
|---------|-------------|---------|
| **Memory Threshold** slider | Kill `language_server` if its RAM exceeds this value | 3072 MB |
| **Browser Age** slider | Kill agent-spawned browsers older than this | 15 min |
| **Task Interval** slider | How often the scheduled task runs | 30 min |

### Buttons

| Button | Action |
|--------|--------|
| **▶ Run Cleanup Now** | Immediately scan and kill over-threshold processes |
| **👁 Dry Run (Preview)** | Scan and report without killing anything |
| **📅 Install Scheduled Task** | Create a Windows Task Scheduler entry for automatic cleanup |
| **🗑 Remove Task** | Delete the scheduled task |
| **Open Log File** | Open `memory_cleanup.log` in Notepad |

### Notes

- The GUI uses **~32MB RAM** while open
- You can **close the GUI** after installing the scheduled task — the task runs independently
- The scheduled task uses **CLI mode** (no GUI, ~3MB, exits in <1 second)
- Requires **Administrator** privileges to install/remove scheduled tasks

---

## CLI Mode

When called with arguments, the exe runs headless (no window, no GUI).

### Syntax

```
AntigravityCleanup.exe [options]
```

### Options

| Flag | Description | Default |
|------|-------------|---------|
| `--mem <MB>` | Memory threshold for language_server (MB) | 3072 |
| `--browser-age <min>` | Kill agent browsers older than N minutes | 15 |
| `--log` | Append kills to `memory_cleanup.log` | off |
| `--verbose` | Print all status to stdout | off |
| `--dry-run` | Scan and report only, don't kill | off |
| `--no-browser` | Skip browser cleanup | off |

### Examples

```cmd
:: Kill language_server > 2GB, browsers > 10min, write log
AntigravityCleanup.exe --mem 2048 --browser-age 10 --log

:: Preview what would be killed (safe)
AntigravityCleanup.exe --mem 2048 --verbose --dry-run

:: Only clean language_server, skip browsers
AntigravityCleanup.exe --mem 3072 --no-browser --log

:: Quick cleanup with defaults
AntigravityCleanup.exe --log
```

### Task Scheduler Integration

The GUI's **📅 Install Scheduled Task** button creates a task that calls:

```
AntigravityCleanup.exe --mem <threshold> --browser-age <age> --log
```

You can also create it manually:

```cmd
schtasks /Create /TN AntigravityMemoryCleanup /SC MINUTE /MO 30 ^
    /TR "\"D:\path\to\AntigravityCleanup.exe\" --mem 3072 --browser-age 15 --log" ^
    /RL HIGHEST /F
```

To remove:
```cmd
schtasks /Delete /TN AntigravityMemoryCleanup /F
```

---

## How It Works

### Language Server Cleanup

1. Enumerates all `language_server_windows_x64.exe` processes
2. Checks each process's working set memory (RAM)
3. If memory > threshold → kills the process
4. Antigravity automatically restarts a fresh `language_server` (~1-3 seconds)
5. **This does NOT affect agent tasks** (agents run on Google Cloud, not locally)

### Browser Cleanup

Antigravity agents use Playwright to launch Chrome instances. These are detected by:

1. **Automation flags**: `--enable-automation`, `--remote-debugging-pipe`, `--headless`, `--no-first-run`, `--disable-background-networking`
2. **Temp user-data-dir**: Paths containing `Temp`, `playwright`, `puppeteer`
3. If ≥3 automation flags are present OR a temp data dir is found → it's an agent browser
4. If the browser has been running longer than the age threshold → kill it

**Your personal Chrome windows are never affected** (they don't have automation flags).

---

## Building from Source

### Prerequisites

- Windows 10/11 (any edition)
- No Visual Studio needed — uses the built-in .NET Framework compiler

### Build

**Option A: Double-click `build.bat`**

**Option B: Command line**
```cmd
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
    /optimize+ /target:winexe ^
    /reference:System.Windows.Forms.dll ^
    /reference:System.Drawing.dll ^
    /reference:System.Management.dll ^
    /out:AntigravityCleanup.exe ^
    CleanupGUI.cs
```

### Build the CLI-only version (optional)
```cmd
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe ^
    /optimize+ /target:exe ^
    /reference:System.Management.dll ^
    /out:MemoryCleanup.exe ^
    MemoryCleanup.cs
```

---

## Memory Footprint

| Mode | RAM Usage | Duration |
|------|-----------|----------|
| GUI open | ~32 MB | While window is open |
| Scheduled task (CLI) | ~3-5 MB | <1 second, then exits |
| Not running | 0 MB | — |

For comparison: PowerShell uses ~60MB, Node.js uses ~40MB. This tool is lighter than both.

---

## FAQ

**Q: Will killing `language_server` break my current work?**
A: No. Language server only provides code intelligence (autocomplete, diagnostics). Killing it causes a 1-3 second interruption, then Antigravity auto-restarts a new one. Your files and agent tasks are unaffected.

**Q: Will it kill my personal Chrome?**
A: No. Only browsers with automation flags (launched by Antigravity agents) are targeted. Your normal browser windows are safe.

**Q: Do I need to keep the GUI open?**
A: No. Install the scheduled task, then close the GUI. The task runs silently in the background.

**Q: Does this need admin rights?**
A: Only for installing/removing the scheduled task. The cleanup itself works without admin.

---

## License

MIT
