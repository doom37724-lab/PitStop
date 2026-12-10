# PitStop — design

*"Quick pit stop for your PC."* Written 2026-12-10. Status: **approved by owner 2026-12-10. Version 0.1.0 built the same day** (all four features, the icon by the clock, the installer).

**Where version 0.1.0 differs from this design (honest list):**
- Cleanup doesn't do Windows' own temp folder yet (it needs admin). Only your own temp folder, Downloads and the duplicate folders.
- Startup shows Run entries and Startup folders. It doesn't show Microsoft Store apps' startup items, scheduled tasks or services yet.
- Added for safety: cleanup never looks inside program or game folders (any folder with .exe/.dll files) or hidden folders, because games ship duplicate files on purpose.
- Startup can also switch entries back **on** (also recorded and undoable).
- Not tested yet: the Windows admin prompt for all-users startup apps, Windows 10, and a friend's PC (see `docs/friend-test.md`).

## Why
The owner saw the "Zyon Optimizer" TikTok ad and liked the idea: one app that shows what's slowing the PC down and cleans it up. But apps like that are usually snake oil. They hide what they change, they show scary made-up numbers, and their changes can't be undone. PitStop is the honest version, for the owner and their friends.

## Goals
1. **Show what's slow.** Live CPU, memory, disk and graphics card use, with the top programs for each, in plain words ("Chrome is using 3.1 GB of memory").
2. **Game mode.** One button before a game. It suggests heavy background apps to close (launchers, browsers, updaters, overlays). The owner ticks which ones, and the app remembers the picks. **Back to normal** reopens them.
3. **Startup + cleanup.** Lists apps that start with Windows, with what each one is and whether it's needed; the owner picks what to turn off. Finds old temp files, old downloads, leftover installers and duplicate files, with sizes. Anything picked goes to the **Recycle Bin only**. Files inside OneDrive and other cloud folders get flagged.
4. **Undo everything.** Every change goes in a history list. One click puts any single change, or all of them, back the way it was.
5. **Small icon by the clock with warnings** (owner's pick). PitStop keeps running quietly next to the clock and pops up a note when one app hogs the PC, like "Chrome has been using 6 GB of memory for 5 minutes."
6. **Proper installer** that works on friends' PCs, **Windows 10 and 11** (owner's pick).

## Non-goals (not in version 1)
- Uninstalling apps, browser extension review, backups, monthly reports. Maybe later.
- Auto-updates. Friends get a new installer by hand for now.

## Anti-goals (a failure even if it "works")
- Changing anything the owner didn't pick. No hidden "fix everything" button.
- **Running Windows Defender or any antivirus scan.**
- Registry "cleaners", turning off Windows security, Windows Update or Windows services.
- Fake or scary numbers. Every number shown is measured, and if something can't be known (like when an app was last used), the app says so.
- A change that can't be undone. The one honest exception: cleanup files can only be put back while they're still in the Recycle Bin, and the app says that.
- A heavy app. A PC-speed app must not itself slow the PC: aim for under 1% CPU and about 100 MB of memory with the window open, less when it's only the icon by the clock.
- A generic "AI-made" look. It must look hand-made and polished.

## Approaches considered
| Way | Trade-off |
|---|---|
| **C# (.NET 10) + web-style screen in a native window** ✅ *picked by owner* | Talks straight to Windows for performance numbers, startup apps and the Recycle Bin. The screen is HTML/CSS shown through WebView2 (part of Windows), so the sleek look is easy to polish. Light app, one ~1 GB tool install for building. |
| Tauri (Rust + web screen) | Smallest app, but ~6 GB of build tools and slow, CPU-heavy builds. |
| Electron | Easiest to build, but 200+ MB of memory for an app meant to speed the PC up. |

## How it's built (decided)
- **One program, `PitStop.exe`.** A C# window with a WebView2 inside, which shows the HTML/CSS/JS screen. The C# side measures things and makes changes; the screen only shows things and sends the owner's picks back.
- **Self-contained:** friends don't need to install .NET.
- **Installer:** Inno Setup (free, standard). Installs to Program Files, adds a Start menu entry and a "Start PitStop with Windows" tick box (on by default, since it lives by the clock). Uninstalls cleanly. **Unsigned**, so friends see the "Windows protected your PC" warning the first time; a paid signing certificate is a later choice.
- **Admin rights only when needed:** PitStop runs as a normal user and asks Windows for permission only for steps that need it, like turning off an all-users startup app or cleaning Windows' own temp folder.
- **Saved data** (game mode picks, undo history, settings) goes in `%LOCALAPPDATA%\PitStop\` as plain JSON files, readable and backed up together.
- **Startup app explanations** come from a list built into the app ("Steam — game launcher, not needed at startup"). Nothing is sent online. Unknown apps show the maker and file location, plus "PitStop doesn't know this one."

## The screens
Dark background, one accent colour, rounded cards, big round progress rings. Left side menu: **Overview · Game mode · Startup · Cleanup · History · Settings**.

```
┌──────────┬──────────────────────────────────────────────────┐
│ ⛭ PitStop│  Overview                         ● Live         │
│          │                                                  │
│ Overview │   ( CPU 23% )  ( Memory 61% )  ( Disk 4% ) ( GPU 9% )│
│ Game mode│     big rings, smooth, update every second        │
│ Startup  │                                                  │
│ Cleanup  │  ┌ What's using your PC right now ───────────┐  │
│ History  │  │ Chrome is using 3.1 GB of memory (19%)    │  │
│ Settings │  │ Steam is using 8% of your CPU             │  │
│          │  │ OneDrive is writing 12 MB/s to disk       │  │
│          │  │ Discord is using 6% of your graphics card │  │
│          │  └───────────────────────────────────────────┘  │
│          │  [ Memory ▾ ] tabs: top 5 programs per resource  │
└──────────┴──────────────────────────────────────────────────┘
```
- **"Analyzing your PC" ring:** used where there's real work to wait for (the cleanup file scan, the game mode check). It shows real progress, never a fake timer.
- **Logo:** wrench + speed gauge, made as 3–4 Sculta 3D options for the owner to pick. Until then, a plain text wordmark. No art is used without the owner's OK.

## How each part works
- **What's slow:** Windows performance counters, read once a second while the window is open. CPU and memory per program. Disk per program, labelled "reading/writing" (Windows counts all of a program's file traffic, not just disk). Graphics card per program, from Windows' GPU counters, which work on AMD, NVIDIA and Intel. Programs with many processes (Chrome, Discord) are added together under one name.
- **Icon by the clock:** while the window is closed, it checks every 5 seconds (very cheap). It warns when one program stays above a limit for a few minutes (defaults: 70% CPU, 40% memory; changeable in Settings). At most one warning per program every 30 minutes, and warnings can be turned off. Windows already holds pop-ups back during full-screen games.
- **Game mode:** suggests running programs from a built-in list of known heavy background apps, plus anything using a lot right now. The owner ticks, and the ticks are remembered. Programs are closed politely first (like clicking their X) and forced closed only if the owner says so. Their file locations are saved so **Back to normal** can reopen them. Windows' own and security programs are never offered.
- **Startup:** reads the same places Task Manager's Startup tab uses (Run keys, Startup folders, Task Manager's on/off flags). Turning one off works exactly like Task Manager, so it can be switched back on. Scheduled tasks and services are shown but not touched in version 1.
- **Cleanup:** scans user temp, Windows temp (admin), Downloads files older than a chosen age, installers (.exe/.msi) in Downloads, and duplicates (same size + same content hash) in folders the owner chooses. Sizes are shown, and OneDrive/cloud files are flagged. Picked files go to the Recycle Bin through Windows' normal Recycle Bin feature.
- **Undo history:** every change is written to the history *before* it's made, with what's needed to reverse it. Undo one, or "Undo all" (newest first). If something can't be undone any more (Recycle Bin emptied, program uninstalled), the app says so plainly.

## Safety rules built into the code
- A blocklist of things PitStop must never touch: Windows system folders, security software, Windows Update, services.
- No change runs without a click on a confirm button that lists exactly what will happen.
- No permanent delete anywhere in the code. Files only ever go to the Recycle Bin.

## Building and testing
- Built in small steps, with screenshots shown along the way. First step: the window with the live "what's slow" view.
- Tested gently on the owner's PC, one window at a time, watching PitStop's own CPU and memory, with no graphics card stress. Then tested on a clean Windows 10 or 11 (Windows Sandbox or a friend's PC) before sharing.
- Local git only; no GitHub without asking.

## Left to the builder
Exact colours and fonts (to be shown to the owner), code layout, the known-apps list contents, and the duplicate-scan details.
