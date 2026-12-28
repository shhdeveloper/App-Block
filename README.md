# Kairo — Minimalist App Blocker & Screen Time Tracker

A lightweight, modern Windows desktop application built with **.NET 8 (WPF)** that helps you stay focused without heavy background overhead or third-party runtime bloat.

## Features

- **Daily Allowance & Cooldown Loop**
  - Set a daily usage limit per app (default: **25 min** for `Telegram`).
  - Once exhausted, the app is blocked. To reopen it, you must **wait 5 minutes**, which unlocks a **5-minute bonus session** — repeating in a loop until the next daily reset.
  - Editing any rule's timer reconciles active states immediately (raising a limit above used time unlocks it; lowering it blocks immediately).
- **03:00 AM Iran Time Reset**
  - Tracks each day separately using **`Asia/Tehran` (`UTC+03:30`)** with a configurable reset hour (default **`03:00 AM`**) instead of midnight.
- **Sleep, Hibernate & Idle Exclusion**
  - Automatically pauses tracking and shifts active cooldown timers forward when the laptop enters **Sleep**, **Hibernate**, **Modern Standby** (silent gaps > 5s), or **Session Lock**, so sleep time is never counted.
- **Pre-Block Warning Toast**
  - Sleek minimal floating corner notification (default: shown when **5 min remain**, auto-dismisses after **5 sec**) with a live shrinking progress bar and a one-click preview button.
- **Strict Mode (One-Way Ratchet Lock)**
  - Lock rules and settings for a custom duration (`1h`, `6h`, `1 day`, `3 days`, `7 days`, or custom hours).
  - While active, only **stricter** changes are allowed (adding new apps, lowering daily limits, increasing wait cooldowns, shortening bonus grants, extending Strict Mode). Removing apps, disabling rules, loosening timers, or uninstalling are blocked until the timer expires.
- **System-Wide Screen Time Reports**
  - Ranks every active desktop app with hours/minutes, share percentages, and a 7-day activity chart across `Today`, `Yesterday`, `7 Days`, `30 Days`, and `All Time`.
- **Chrome Sites (Privacy-First Domain Tracking)**
  - Tracks active time per website in **Google Chrome** using Windows UI Automation (no browser extension needed).
  - **Only root domains are stored** (e.g. `youtube.com`, `github.com`); full URLs, paths, and query strings are immediately discarded. Sleep, idle, and locked time are excluded.
- **Unused Apps Scanner**
  - Scans Windows Registry installed programs, filters out runtime/update clutter, highlights apps with zero recorded usage in Kairo, shows estimated disk space, **exact install location**, a one-click **`Folder`** button to open Explorer, and an **`Uninstall`** button.
- **Always-On & Tamper-Resistant**
  - Auto-starts silently in the system tray (`--background`) via both Registry Startup and Windows Scheduled Tasks.
  - Paired with `KairoWatchdog.exe` to automatically restart `Kairo.exe` if terminated.
  - Protected uninstall (`--uninstall` & Windows Apps & Features) enforces a **persistent cooling-off countdown** (default 10 min), confirmation phrase (`REMOVE KAIRO`), and optional salted **PBKDF2 PIN**.
- **Minimalist Dark UI & Smooth Scrolling**
  - Calm, custom-chromed dark interface with damped, smooth mouse-wheel scrolling and low CPU/RAM footprint.

## Project Structure

- `src/Kairo.Core` — Logical clock (`03:00 AM IRST`), rule & loop state machine, Strict Mode ratchet policy, atomic JSON store, security/PBKDF2 helpers, and report builder.
- `src/Kairo.App` — Native .NET 8 WPF dashboard, system tray host, floating warning toast, block/cooldown overlay, Chrome domain tracker, unused apps scanner, and protected uninstall dialog.
- `src/Kairo.Watchdog` — Lightweight background sentinel ensuring `Kairo.exe` stays alive.
- `installer/` — Protected Windows installer (`install.ps1`) and token-gated uninstaller (`uninstall.ps1`).

## Build & Install

### Build from source
```powershell
dotnet build Kairo.slnx -c Release
```

### Publish & Install (Admin)
```powershell
dotnet publish src\Kairo.App\Kairo.App.csproj -c Release -r win-x64 --self-contained false -o publish\win-x64
dotnet publish src\Kairo.Watchdog\Kairo.Watchdog.csproj -c Release -r win-x64 --self-contained false -o publish\win-x64
powershell -ExecutionPolicy Bypass -File .\installer\install.ps1 -PublishDir .\publish\win-x64
```

### Uninstall
Open **Kairo → Settings → Protected Uninstall...** (or remove **Kairo** from Windows Apps & Features) and complete the cooling-off wait timer and confirmation phrase (`REMOVE KAIRO`).
