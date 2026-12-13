# PitStop — design

*"Quick pit stop for your PC."* Written 2026-12-10. Status: **approved by owner 2026-12-10. Version 0.1.0 built the same day** (all four features, the icon by the clock, the installer).

**Where version 0.1.0 differs from this design (honest list):**
- Cleanup doesn't do Windows' own temp folder yet (it needs admin). Only your own temp folder, Downloads and the duplicate folders.
- Startup shows Run entries and Startup folders. It doesn't show Microsoft Store apps' startup items, scheduled tasks or services yet.
- Added for safety: cleanup never looks inside program or game folders (any folder with .exe/.dll files) or hidden folders, because games ship duplicate files on purpose.
- Startup can also switch entries back **on** (also recorded and undoable).
- "Start PitStop with Windows" is **not** ticked in the installer. Adding itself to startup is the owner's choice.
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
- Uninstalling apps (added in 0.2 and 0.3), browser extension review, backups, monthly reports. Maybe later.
- Auto-updates. Friends get a new installer by hand for now.

## Anti-goals (a failure even if it "works")
- Changing anything the owner didn't pick. No hidden "fix everything" button.
- **Running Windows Defender or any antivirus scan.**
- Registry "cleaners", turning off Windows security, Windows Update or Windows services.
- Fake or scary numbers. Every number shown is measured, and if something can't be known (like when an app was last used), the app says so.
- A change that can't be undone. The one honest exception: cleanup files can only be put back while they're still in the Recycle Bin, and the app says that. *(Since 0.2 there are two more: Windows leftovers and removed apps, see below.)*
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
- **Installer:** Inno Setup (free, standard). Installs to Program Files, adds a Start menu entry and a "Start PitStop with Windows" tick box (off by default). Uninstalling asks whether to keep the undo history and settings; keeping is the default. **Unsigned**, so friends see the "Windows protected your PC" warning the first time; a paid signing certificate is a later choice.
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
- No permanent delete of the owner's files anywhere in the code. They only ever go to the Recycle Bin. *(Since 0.2, Windows' own cleaner removes the Windows leftovers the owner ticks, and an app's own uninstaller removes that app.)*

## Building and testing
- Built in small steps, with screenshots shown along the way. First step: the window with the live "what's slow" view.
- Tested gently on the owner's PC, one window at a time, watching PitStop's own CPU and memory, with no graphics card stress. Then tested on a clean Windows 10 or 11 (Windows Sandbox or a friend's PC) before sharing.
- Public on GitHub since 0.2 (owner's decision).

## Left to the builder
Exact colours and fonts (to be shown to the owner), code layout, the known-apps list contents, and the duplicate-scan details.

---

# Version 0.2: bigger cleanup (owner's decisions, 2026-12-10)

## What the owner asked for
"Clean up old system files like old Windows files, double installs, make it check all files automatically, overall bigger and cleaner." Plus put PitStop on GitHub.

## Owner's decisions
- **Windows leftovers: allowed, with a big warning.** These can't go to the Recycle Bin, so PitStop uses **Windows' own built-in cleanup** (the same one as Disk Cleanup) for them only. Each one is listed separately, marked **"Can't be undone"** in red, never pre-ticked, and needs admin rights. Windows.old also says plainly that afterwards you can't go back to the previous Windows version. These are the **only** permanent deletions in PitStop; your own files stay Recycle Bin only. Each one is still written into History (marked "can't be undone").
- **Apps installed twice: shown, plus Remove = the app's own uninstaller** (same as Settings → Apps). PitStop can't undo an uninstall, and it says so before you confirm.
- **Automatic checking: all three.** (1) Look across **every drive**, not just Downloads. (2) **Start scanning by itself** when Cleanup opens. (3) A **weekly check** in the background by the clock, with a note if there's a lot to clean. Nothing is ever removed automatically; you still tick and confirm.
- **GitHub: public**, with the owner's email replaced by GitHub's private "noreply" address. The installer goes on a Releases page for friends.

## How it works (builder's calls, for the owner to check)
- **Windows leftovers** (measured and cleaned through the admin helper, which only accepts this fixed list): previous Windows installation (Windows.old), Windows Update leftovers, Windows' temp folder, Delivery Optimization files (update sharing), error reports and crash dumps, old upgrade logs, and the thumbnail cache. Windows' own cleaner removes the ones you pick. The admin helper keeps refusing anything not on the list.
- **Apps installed twice:** read from the same list Settings → Apps uses. Entries are grouped by name (ignoring version numbers and "x64/x86"). Runtimes that are *meant* to be side by side (Visual C++, .NET, DirectX) are shown with "Leave these: other apps need each version" and are never offered for removal. The page also lists **all installed apps** by size, with install dates (and says when Windows doesn't know the size or date).
- **Every drive:** finds **big files** (500 MB or more, not changed for 6+ months) and **duplicates** (10 MB or more) on all fixed drives. It always skips: Windows, Program Files, ProgramData, AppData, the Recycle Bin, program/game folders (.exe/.dll), **project folders** (containing .git, project.godot, package.json or a .sln, so game and code projects are never touched), hidden/system folders, and online-only cloud files. It runs at low priority with a real progress ring, and remembers the last results.
- **Weekly check:** runs only when the PC is idle (CPU under 30%, no full-screen game), at low priority, own files only (no admin prompt in the background). It shows a note by the clock if 2 GB or more could be freed. The day of the last check is kept in settings.
- **Bigger and cleaner screens:** Cleanup becomes one page with a big "You could free up X GB" summary and four sections: **Your files** (Recycle Bin, undoable) · **Windows leftovers** (permanent, admin) · **Apps installed twice** · **All installed apps**. The Overview gets a **drive space card** (free/used bar for each drive) and a "Free up X GB" button once a scan has run.

---

# Version 0.3.2: safer and more honest

## Removing apps, cleanup and admin rights
- **History says what really happened.** An uninstall starts as "Uninstall X". It becomes "Removed X" only once the app is gone from Windows' own list. Until then it says "Uninstaller opened" or "Not finished". PitStop looks again each time History opens.
- **Uninstall commands are read strictly.** Anything unclear (a script, a web address, two possible programs) is refused, and PitStop says why. An uninstaller that any program could have swapped is never started as admin by PitStop.
- **Cleanup checks where a file really is** just before moving it, and again before putting it back. A folder that was swapped for a shortcut is left alone. One file with two names is not a duplicate.
- **Files PitStop can't be sure about are left alone:** a folder another program could still swap, a name Windows would shorten (like `tax.txt.`), or a history entry that doesn't match the Recycle Bin.
- **Folder names come from Windows itself,** not from settings any program can change. That includes the folders Windows' own cleaner empties.
- **Before asking for admin rights,** PitStop checks that nothing has changed how Windows starts programs for this account. It never reopens apps with its own admin rights.
- **The admin step shares no files** with normal programs. See `admin-rights.md` for what is still open.
- **Test report** (Settings): shown first, copied only when the owner presses Copy, never sent.

## Installer and downloads
- **Uninstalling PitStop keeps the undo history and settings** unless the owner says No. A silent uninstall always keeps them. Only the screen's cache (the `WebView2` folder) is always removed.
- Versions up to 0.3.1 told the uninstaller to delete everything, and an update adds to that old list instead of replacing it. So the uninstaller moves the history to a folder next door (`PitStop.kept-<date>`) while it works, then puts it back. If it gets cut off halfway, the next install puts it back. If the history can't be moved, the uninstall stops.
- Each installer comes with a checksum file. The build stops when a package has a known security problem.

# Version 0.4 (in progress): job 1, what an uninstaller left behind

## What the owner sees
- After PitStop sees that an app is really gone, it offers to **look for what it left behind**. History has the same button on each "Removed" entry. Looking changes nothing.
- The list shows each leftover with its size and why PitStop thinks it's the app's: the folder it was installed in, its folders in AppData (Roaming, Local, LocalLow) and ProgramData, shortcuts in the Start menu and on the desktop that now lead nowhere, and startup entries whose program is gone. **Nothing is ticked.**
- Ticked folders and shortcuts go to the **Recycle Bin**, as one undoable History entry. Startup entries are only **switched off**, with the same switch the Startup screen uses. Settings in Windows' registry are left alone.
- Folders that may hold game saves or the owner's own files are marked, and so are names PitStop is "Not sure" about. The confirm box repeats those warnings.
- Leftovers that need admin rights (Program Files, ProgramData, the Start menu and desktop for everyone) are shown but can't be ticked; the owner can remove them in File Explorer.

## How it decides (builder's calls, for the owner to check)
- **Just before the uninstaller runs,** PitStop notes the app's name, maker, install folder, and the shortcuts and startup entries that lead into that folder. Without that note (an uninstall from before 0.4) it won't look.
- **Names must match exactly** once spaces and dots are ignored ("Orbit Paint" = "OrbitPaint" = "orbit-paint"). A name shorter than 4 letters, or a common word ("Updater", "Cache", "Launcher"…), never matches. A name of 4 or 5 letters is "Not sure".
- **Never offered:** a maker's own folder (only the app's folder inside it), a folder many apps share (AppData itself, Program Files, Common Files, ProgramData, Windows, user folders, the desktop, a drive), another person's folder, a folder another installed app is in or uses for a startup entry, a folder named after another installed app or after the maker of another installed app, and anything with a folder link (junction or symbolic link) in it.
- **Not sure:** another installed app has a similar name (a newer version, a beta); the install folder's name isn't the app's whole name ("Tools", "Application", the maker's name); a folder found only by part of the app's name ("Toolkit" for "Seagate Toolkit", unless it's inside the maker's folder); a shortcut or startup entry PitStop didn't see working before the uninstall.
- **Can't tell = left alone:** a folder PitStop can't look all the way into (no access, or more than 200,000 files), a folder reached through a link, a name ending in a dot or space.
- **The Recycle Bin must be able to take it:** PitStop reads (never changes) the Recycle Bin's size limit for the drive. A folder bigger than that, or on a drive whose bin is off, is shown but can't be ticked, because Windows would otherwise offer to delete it for good. If the limit can't be read, PitStop uses the smallest Windows default, 5% of the drive.
- **Marks:** folders in AppData\LocalLow, and AppData folders of an app installed in a Steam library or a Games folder, are marked "may hold saves"; other AppData folders are marked "settings".
- **Startup entries for everyone on the PC** need admin rights to switch off, so they're shown but left for the Startup screen.
- **A pick goes stale:** if how sure PitStop is about something, or its mark, changed since the owner looked, it isn't moved; PitStop says to look again.
- **It won't look at all** if the app, or an app with the same name, is installed again.
- **Right before moving,** it looks again from the start and only moves what it still offers. Each folder is moved on its own: the folder it's in is held open, the folder itself must not be a link, and it's walked once more for links. If the folder changed while PitStop was looking (it was swapped or became a link), it's left. Putting a folder back works like a file: it goes back whole, next to a new one with the same name if the app was installed again ("(restored)", then "(restored 2)" and so on).
