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

# Version 0.4: job 1, what an uninstaller left behind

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

# Version 0.5: job 2, PC checkup

## What the owner sees
- A **Checkup** screen, under Overview. It runs when the screen is opened or **Check again** is pressed, never by itself, and it changes nothing.
- Seven results, each **Good**, **Worth a look** or **Can't tell**, sorted with "Worth a look" first. No score, no red, no "your PC is at risk". Each one says what PitStop found, why it matters and what the owner can do, with the details folded underneath.
- Where Windows has a settings page for it, a button opens it: display settings (refresh rate), power settings (power saving), backup settings (drive health). Drive space has buttons for PitStop's own Storage and Cleanup screens.
- When Windows doesn't answer, answers with nothing usable, or takes more than 8 seconds, the result is "Can't tell" with the reason. PitStop never shows a made-up number or a 0.

## The seven checks (builder's calls, for the owner to check)
- **Screen refresh rate:** each screen's rate now against the highest rate Windows offers at the resolution in use now (a portrait screen counts as the same resolution turned). Lower counts only when it's at least 2 Hz and 3% lower, so 59.94 and 60, or 143.9 and 144, are the same. A laptop screen turned down while on battery is "Good"; plugged in it's "Worth a look", with a note that some laptops do it on purpose.
- **Memory speed:** from the PC's own firmware table (SMBIOS), which normal programs can read. Running slower than the memory reports it can do: "Worth a look", with a note that some processors and motherboards can't go faster. On a laptop the same answer is "Can't tell", because the maker usually fixes the speed. A speed of exactly half the rated one is "Can't tell" too, because older PCs report the clock, which is the same speed written another way. Running at its standard speed: "Can't tell", because Windows can't see the faster speed printed on the box (except DDR4 above 3200, which is always a faster setting: "Good"). Faster than standard: "Good" (XMP or EXPO is already on). XMP and EXPO are explained as information only; PitStop never changes the BIOS and says the PC works fine without them.
- **Games on a hard disk:** games are apps installed in a Steam library or a folder whose name ends in "Games" (Epic Games, XboxGames, D:\Games). Launchers, their services (Epic Online Services, Social Club), anti-cheat tools, VR and wallpaper tools, Visual C++, DirectX and .NET redistributables, and PitStop aren't games. The list of apps comes from Windows' own list of installed programs only; PitStop doesn't open any folders to check, so no disk is woken. It counts as a hard disk only when Windows says the disk is SATA, SAS, SCSI or ATA and has a seek penalty (spins). USB drives, Storage Spaces, RAID, virtual disks, iSCSI, FireWire, SD cards, a letter spread over two disks, network folders and resting disks are "Can't tell". PitStop doesn't move games; it says how in Steam.
- **Drive space:** "Worth a look" below 10% free (and under 50 GB free, so a big drive with plenty left isn't nagged about), or below 5 GB free on the Windows drive (or on another drive when less than a quarter of it is free, so a small, mostly empty partition isn't called full). Shows the free and total space, and "under 1% free" rather than "0%".
- **Drive health:** only the disk's own "may fail" warning, which Windows passes on without admin rights. Only SSDs are asked (a disk Windows says doesn't spin, or any NVMe disk). Hard disks and disks of unknown kind are never asked, because the question can wake a hard disk that its own firmware put to sleep; they are "Can't tell" with the reason. A resting disk isn't asked either. "Good" says plainly that it doesn't promise the drive is fine. "Worth a look" says to back up first. (Since 0.6, Windows' storage list answers for hard disks too: see below.)
- **Power saving:** Battery saver (Energy saver), the Power saver plan, or the power mode "Best power efficiency". On battery any of these is "Good" (normal). Plugged in or on a desktop it's "Worth a look". A laptop that doesn't say whether it's plugged in, a plan of the PC maker's own, or no answer: "Can't tell".
- **Last restart:** 7 days or more since Windows fully started (time asleep counts too) is "Worth a look". It explains that with Fast Startup on, Shut down isn't a full restart and Restart is.

## How it's built
- `Checkup.cs` judges and `Native\CheckupReader.cs` reads, so every answer can be tested with made-up PCs. The page sends only the name of a check to open its settings; PitStop looks it up in a fixed list of three `ms-settings:` pages and opens nothing else.
- Each reading runs on a short-lived background thread of its own, with an 8-second limit (at normal priority since 0.6: at a lower one, a game using the whole processor kept these small readings waiting past the limit). If Windows still hasn't answered a reading from an earlier run, the next run doesn't ask again (so stuck threads can't pile up) and says so. While disks are read, Windows' "insert a disk" pop-ups are turned off for that thread. Disks are opened with no read or write access, so nothing on them is read or changed. No admin rights, no new packages, nothing installed, nothing sent.
- Names from devices (screens, memory slots, disks) are cut to 64 letters; the page shows them as plain text like every other name.

# Version 0.6: job 3, more drive health and the after-game report

## Drive health from Windows' storage list (builder's calls, for the owner to check)
- Besides the direct "may fail" question (which many NVMe drives don't answer, and hard disks aren't asked), PitStop also reads Windows' own storage list (`MSFT_PhysicalDisk` in `root\Microsoft\Windows\Storage`), which normal programs can read without admin rights. Its health value is 0 healthy, 1 warning, 2 unhealthy, 5 unknown. Healthy reads as "no problem reported", warning as "Worth a look" (with "Windows doesn't say why"), unhealthy as "may be failing". Unknown, or any other value, is "Can't tell".
- **Hard disks are asked too (the owner's choice, 2026-12-13).** Microsoft's page for the storage list doesn't say whether reading it can wake a hard disk that went to sleep by itself, and Windows doesn't always know when one has. The owner chose to ask anyway: a failing drive is worth a moment of spinning up, and it only happens when the Checkup is opened. When Windows knows any disk is resting, the list isn't asked. A hard disk is still never asked directly, only through the list.
- The list is only used for disks built into the PC (NVMe, SATA, SAS and the like). USB drives, storage pools, RAID sets and virtual disks stay "Can't tell", because there the list would speak for something other than the one disk PitStop shows.
- When the disk's own answer and the list disagree, the worse of the two is shown, and the details say which one said what. Two answers in the list for one disk, or none: neither is used.
- Reading the list has its own place in the 8-second limit, and is never asked twice while an earlier read is still stuck. If it's slow, missing or gives an error, the drive health check still uses the disk's own answer, and the details say why the list said nothing.
- It's read through Windows' own scripting interface (WbemScripting) by late binding, so no package was added. The query asks for numbers only (the disk numbers PitStop already has), so nothing Windows reports can change what's asked.

## The after-game report (builder's calls, for the owner to check)
What it is: after a game closes, a small note by the clock says what probably held it back, with the numbers. It's a best guess from readings PitStop already takes, not a measurement of frames.

**What counts as a game.** The window in front covers its whole screen, and its program file is in a games folder (a Steam library, or a folder whose name ends in "games" or is just "game", like `D:\Games`, `Epic Games` or `D:\Game`; the same rule the checkup already uses for games folders). Browsers, video players, call and chat apps, launchers, crash reporters, anti-cheat helpers, installers and updaters are never games, even in a games folder (an exact list of file names, plus a few words like "launcher" in the file name). A game is followed from the first reading it's in front until its process is gone; the same process number used again by a new process is a new game. Alt-tab, a loading screen or another window in front don't end it: the time away just isn't counted, and neither is the first reading after the game comes back to the front (the graphics card and the game's busiest part weren't read for it). A step of more than 15 seconds between readings (sleep, the game in the background, a stuck reading) isn't counted either, and the report says some time wasn't counted. At most 8 games are followed at once.

**No report under 10 minutes** of the game in front.

**What it never does.** It never looks inside a game: no reading its memory, no drawing over it, no hooking its graphics, no opening the game's process beyond what PitStop already reads for every app (its name, file, processor time, memory). It sends nothing online. It's not in History (nothing is changed on the PC).

**The answers, in this order** (the first that fits wins):
1. Can't tell: Windows gave processor numbers for less than half the time played.
2. Graphics memory full: 95% or more full for at least a quarter of the time. The text says some games fill it on purpose, so it matters most if the game stuttered.
3. Memory nearly full: 90% or more in use for at least a quarter of the time.
4. Another app: one other app used 20% or more of the processor or graphics card for at least a quarter of the time. The game itself, Windows' desktop drawing and PitStop are never "another app". The graphics card's separate video parts (recording, streaming, playing video) don't count, because they don't take time from the game. When it's a part of Windows, like the antivirus, the report says to leave it on.
5. One busy core: the game's busiest part used 90% or more of one core for at least 40% of the time, while the processor as a whole wasn't busy that long and the graphics card wasn't maxed out.
6. Processor: the processor as a whole was at 90% or more for at least 40% of the time and the graphics card wasn't maxed out.
7. Graphics card: 95% or more for at least half the time, without its separate video parts. This is said to be normal and usually good. It never tells anyone to buy anything.
8. Can't tell: the processor wasn't maxed out but Windows didn't give the graphics card's numbers for at least half the time.
9. Nothing stood out. If the graphics card was under 60% for at least half the time, it adds that this often means a frame limit or V-Sync.

An average under 5% for the graphics card while a game was in front can't be right, so it counts as "Windows didn't give the numbers", never as a frame limit. (Two real Marvel Rivals reports showed 1%.) When memory was nearly full for a while but too short for rule 3, the report still says for how many minutes.

It never says "the processor was fine" from the total alone: when PitStop couldn't see the game's busiest part, the report says it can't rule out one core. Short one-core spikes are mentioned but not blamed. Every report lists the numbers (averages and how much of the time each part was maxed out), and a "can't tell" line instead of a 0 for anything Windows didn't give.

**The extra readings, and what they cost.**
- Which window is in front, and whether it covers its screen: three quick Windows calls every reading (5 seconds by the clock, 1 second with the window open). Very small.
- The program file of the window in front: asked once per process, only when it covers its screen (the same question PitStop already asks to name apps).
- The graphics card's numbers by the clock: only while a game is in front, the 5-second reading also reads the graphics card counters (normally only read while PitStop's window is open). Expected cost: about the same as PitStop's own window being open, a fraction of a percent of one core every 5 seconds.
- The game's busiest part: the thread times come in the same Windows answer as the process list PitStop already reads every time, so this is a little arithmetic, no extra question to Windows, and only for the game in front.
- Graphics memory: one more counter in the same graphics card reading, plus each card's own memory size, asked once (DirectX's list of cards) and kept until a card's id changes. Graphics built into the processor (1 GB or less of their own, or AMD's, known by name) are left out, because they spill into the PC's memory and would always look full. If Windows gives no list, it's asked again after 10 minutes, not every time.
- After a long pause in the graphics card readings (more than 15 seconds), the next reading is only a new starting point, because Windows would otherwise average it over the whole pause. This also fixes a stale first graphics card number when PitStop's window is opened.
- The game's busiest part is forgotten whenever no game is in front, and a reading more than 15 seconds after the last one starts over; when no part of the game was seen in both readings it's "can't tell", never 0.
- While no game is in front, nothing extra is read except which window is in front.

**The note and the report.** The note by the clock comes only after the game closed, never while a game (or anything full screen) is in front, at most one per game session, and never takes the keyboard or mouse. If several games closed, it says how many more are waiting. Clicking it opens Game mode with that report open. Game mode lists the last reports; each has Open and Delete, and there's Delete all. Delete asks first and can't be undone. Settings has a switch, "After-game report" (on by default); off means nothing is followed, games being followed are forgotten, and no note comes. Old reports stay until deleted.

**Back to normal by itself.** A second switch in Settings (off by default): 2 minutes after the last followed game closed, PitStop does the same as pressing Back to normal, once, and says so by the clock. Opening a game in those 2 minutes cancels it. It does nothing when Game mode wasn't on. With only this switch on, games are followed but no reports are made.

**Where it's kept.** `game-reports.json` next to the settings, only on this PC, at most 10 reports, newest first. A damaged or oversized file reads as empty. Game names are cut to 64 letters, and hidden or control characters are taken out; the page shows every text as plain text.

**Limits that stay.** It can't see frames per second, stutter or frame times, so it says "probably". It can't tell a frame limit from a game that's simply light. A game run from somewhere other than a games folder isn't followed. A game in a window that doesn't cover the screen isn't followed, and neither is a maximized window with a title bar (so a browser on a PC whose taskbar hides itself doesn't count). Readings of the graphics card are Windows' own; on some cards and drivers they're missing, and then the answer is "can't tell" or says it isn't sure.

# Job 4: the "New at startup" note (builder's calls, for the owner to check)
What it is: when a program adds itself to the apps that start with Windows, a note by the clock says so once, like "Example App now starts with Windows". Clicking it opens the Startup screen with that entry marked New. PitStop never switches anything off by itself; the owner decides, as before.

**Where it looks.** The same places the Startup screen reads: the Run lists for your account and for everyone (64-bit and 32-bit), and the two Startup folders. Store apps and scheduled tasks are job 5. A place that can't be read this time (no permission, a locked folder) is left out of that look, and its entries are never called gone because of it.

**What counts as the same entry.** An entry is where it is plus its name there (the Run value's name, or the file name in the Startup folder). Its command, path and version are not part of it. An entry that's off doesn't start, so it's remembered quietly and only told when something switches it on for the first time; after that, off and on again is never new. A name that only differs in a version number, a long number or an {id} is the same entry, because some updaters change those every time. So:
- An update that changes the path or version (`C:\App\1.2\app.exe` becoming `C:\App\1.3\app.exe`) isn't new.
- Switching an entry off or on, by PitStop or by Task Manager, and Undo in History, aren't new: the switch lives in a separate place Windows keeps, and the name and place stay the same.
- Moving between your account's list and everyone's list (or between the two Startup folders) with the same name isn't new either. Some installers do that when they're updated.
- PitStop's own entry never counts.

**Removed and added again.** Quiet if it comes back within 30 days; after 30 days away it's forgotten and counts as new again. Why: installers often remove the entry while they update and put it back, and some tools switch an entry off by removing it and on by adding it back. A note each time would be noise about something the owner already knew. The cost: an app the owner removed that sneaks back within a month isn't told. It still shows on the Startup screen as usual.

**First time and starting over.** The first look (and the first look after the switch in Settings is turned back on) only learns what's there: everything already there is known and nothing is told. A damaged or oversized known list is the same: PitStop starts over quietly rather than telling about every entry at once. A busy list (another PitStop has it open) is left alone and read again a few minutes later; it's never overwritten.

**One note for several.** Everything new since the last look goes in one note ("3 apps now start with Windows" with the first two names). If PitStop was closed, the next look after it starts compares with the kept list, so what was added meanwhile is told then. A new entry that's gone again before the note shows isn't told. Opening the Startup screen counts as seeing what's new there, so a waiting note about those entries is dropped. Entries stay marked New on the Startup screen for 7 days.

**When it looks, and the cost.** 2 minutes after PitStop starts (so it doesn't add to the busy sign-in time), then every 30 minutes, and when the Startup screen is opened. It never looks while a game or anything full-screen is in front. One look reads about 5 registry keys and 2 folders, plus reading and writing one small file: a few milliseconds every 30 minutes, nothing in between. Since job 5 the clock look also reads scheduled tasks and Store apps, but only every 6 hours (the first time 2 minutes after start), because reading Task Scheduler costs more time and memory than the registry. A new task can so be told up to 6 hours late. The look by the clock only notes what's new; it never changes what the Startup screen has listed. A Windows change signal (watching the registry keys) was considered and not used: it would keep five watches open all the time and wake PitStop for every unrelated write to those keys (each switch flip, every app's own update), for a gain of telling a few minutes sooner.

**The notes by the clock, one at a time.** Windows shows one note at a time and a new one replaces the one showing, and a click only says "the note was clicked". So all of PitStop's notes (too-much-use warnings, the weekly check, the after-game report, New at startup) now wait their turn in one queue: one shows, then the next after it closes (plus 2 seconds). Too-much-use warnings go first and don't wait for a game to end, because they're about now; the rest wait while a game or anything full-screen is in front. A click opens the screen of the note that was clicked. Two waiting notes of the same kind become one (each kind already counts what's waiting). If Windows never says the note closed, the next one waits at most about a minute. A click that comes after the note closed opens just the window. A note whose switch was turned off while it waited is dropped, and the first "still running by the clock" tip also waits for the game to end. App and game names in notes are shown as plain text (hidden marks and line breaks taken out).

**Where it's kept.** `startup-known.json` next to the settings, only on this PC: each entry's place, its name there, the name shown, when it was first seen and whether the owner was told. No commands or paths. At most 1,000 entries and 512 KB. Names are plain text, cut to 80 letters, with control and hidden characters taken out.

**Settings.** "New at startup note", on by default. Off means no looks and no New marks. Turning it back on starts over quietly, so what was added while it was off doesn't arrive as one big note.

# Job 5: a fuller startup list (builder's calls, for the owner to check)

**What's added.** Scheduled tasks that run when you sign in or when the PC starts, and Store apps that start when you sign in.
The old Run lists and Startup folders show first; tasks and Store apps follow (the page says "Still reading…").

**Reading tasks.** Task Scheduler is read through its own COM interface, with a time limit of 8 seconds and at most 5000 tasks
and 500 Store apps. If time runs out, what came in is shown, the screen says some may be missing, and tasks are not counted
as read, so the "New at startup" watch never calls a task gone because of a slow read.

**Which tasks are Windows' own** (hidden, with one count line). All four must hold, so a folder name alone is never enough:
1. it is under `\Microsoft\Windows\` in Task Scheduler,
2. its author is empty or Microsoft (including Windows' resource-string authors),
3. every one of its actions (not just the first) runs a program inside `Windows\System32`, `Windows\SysWOW64` or Windows
   Defender's folder, or one of a short list of Windows' own programs by bare name, with no `..` or leftover `%...%` in the path;
   a task with no program at all counts only when it has a Microsoft author and runs a built-in handler,
4. and its arguments don't point anywhere else: any full path in them must be inside those folders, and a network path, `..`,
   or any `%...%` other than %windir% and %SystemRoot% counts as elsewhere.
Programs that run other code (cmd, PowerShell, script hosts, rundll32, regsvr32, msiexec, mshta, wmic, WSL and the like) count as
Windows' own only with nothing but plain switches after them, so `powershell -enc ...` is always shown. Words like "ESET" or
"Intel" in the warnings below are matched as whole words only.
A task in Windows' folder that runs something from a user folder, directly or through cmd.exe or a script host, is shown,
so nothing can hide there. Showing a Windows task by mistake is harmless; hiding someone else's would not be. Windows doesn't tell normal programs about tasks that only admins may see, so the screen says a few could be missing.

**Switching.** Only the task's own Enabled switch is used (the same as "Disable" in Task Scheduler). Tasks are never deleted or
edited. Store apps use the same on/off value that Windows Settings and Task Manager write (`State` under
`HKCU\...\AppModel\SystemAppData\<app>\<task>`). History is written first; undo puts back exactly what was there, including
"no value at all".

**What PitStop won't switch**, shown with the reason instead:
- tasks that run for everyone, as another account, or with highest rights (they need admin rights, and there is no new admin job);
- Store apps held on or off by an organization (policy);
- Store apps the app itself keeps off (Windows only lets the app or the user in Settings turn those on).

**Changed since the list was read.** Each task and Store app gets a fingerprint when it's listed (for a task, its full
definition; for a Store app, its on/off value). If it changed, or is gone, PitStop stops and says "Look again".

**Warnings.** Before switching off something whose name or maker looks like a security, backup/sync or driver-helper program,
the confirm box says plainly what could happen. It is a warning only.

**New at startup.** Tasks and Store apps are two new kinds for the watch. The first time after the update they're all counted as
known, so nobody gets a pile of notes.

**Not checked on Windows by the builder:** the Task Scheduler COM reading and switching, the Store app registry values and
manifests, and the time limit with a real slow Task Scheduler. These were tested only with made-up stand-ins.

# Job 6: "What grew?" in Storage (builder's calls, for the owner to check)

**When.** Only after the owner scans a whole drive (picks a drive, or presses Refresh on it) and the scan runs to the end.
A scan that is stopped early (the owner goes elsewhere) is not saved and not compared. Nothing is scanned in the background.
Opening the drive again from sizes PitStop already has isn't a new scan; it shows the result of the last real one.

**What is kept** (`storage-summary.json` in PitStop's own folder):
- per drive: the drive letter, the drive's serial number (to notice when the letter now belongs to another drive), the time of the scan,
  the total, and whether everything could be measured;
- folders down to 3 levels below the drive (like `C:\Users\Name\Videos`), only those of 50 MB or more (and any that couldn't be read fully, so they aren't called new later), at most 1500 per drive. Files that are only online (like OneDrive's) count as 0
  (the biggest), names of at most 260 characters and no control characters;
- at most 26 drives, and the whole file stays under 1 MB (the oldest drives go first). A file over 2 MB, or a damaged one, is
  ignored and the next scan starts over. A busy file means no comparison this time.
It holds folder names, so it is never put in the test report or the error list. Storage (on the card) and Settings each have a
button to delete it.

**Comparing.**
- Folders that grew by less than 100 MB are left out (and counted). Folders that got smaller aren't counted or listed: the card
  is about what grew.
- A folder that couldn't be measured fully in either scan (locked by Windows) is "can't tell", never growth. If anything
  couldn't be measured, the change of the whole drive is "can't tell" too.
- Another drive with the same letter, or no serial number from Windows: "can't tell", nothing compared.
- A folder that wasn't in the last summary is "new, or under 50 MB last time" (the summary doesn't keep small folders, so PitStop
  can't tell which).
- A new folder about the same size as one that's gone (within 5%, or 50 MB) "looks moved or renamed" and isn't growth. A folder
  that's still there but now under 50 MB isn't "gone", so it can't make another folder look moved; folders
  inside it aren't listed again. A folder moved here from another drive shows as new: PitStop can't see the other drive's side.
- When most (80%) of a folder's growth is in a folder inside it, only the inner one is shown, so the same growth isn't listed
  three times. At most 20 lines.
- The card shows the date of the scan it compares with. It only shows: its only buttons are Open (in File Explorer) and the
  delete-saved-sizes link.

**Delete wins.** If the owner deletes the saved sizes while a drive scan is still running, that scan doesn't save them again.

**Cost.** None while waiting by the clock. After a drive scan: one small file write (well under 1 MB).


# Job 7: "New version available" note (builder's calls, for the owner to check)

**Off until the owner switches it on** in Settings ("New version note"). The switch says: "PitStop asks GitHub for the newest
version number. GitHub sees your internet address, like any website does. Nothing about your PC is sent." Settings files from
0.6.0 load with it off.

**What is asked.** One https question to GitHub's public address for the latest release of PitStop
(`api.github.com/repos/doom37724-lab/PitStop/releases/latest`). It sends only the question, a plain "PitStop" as the program name
(GitHub requires one) and that it wants GitHub's JSON. No name, PC details, PitStop id, version or cookies. Redirects aren't
followed (they count as a strange answer).

**When.** At most once a day, and not in the first 5 minutes after PitStop starts. Never while a game or anything full-screen is in
front (then it tries again 5 minutes later). Every answer counts as that day's question, so offline, blocked, too many questions
(403 or 429), a time-out or a strange answer all mean: say nothing, try again the next day. It never shows an error note.

**What is used from the answer.** Only `tag_name`, and only if it's a plain version number (three numbers with dots, like 0.7.0 or
v0.7.0, at most 6 digits each, nothing else). A draft or pre-release is ignored. Everything else in the answer is ignored and never
shown. The answer is read no further than 256 KB; a bigger one counts as strange. The time limit is 10 seconds in all.

**Comparing.** As numbers, so 0.10.0 is newer than 0.9.0. Only a version newer than the PitStop that is running gets a note. The
same or an older one is never offered as an "update".

**The note.** "PitStop 0.7.0 is out": once per version (the version told is kept in the settings), never during a game or anything
full-screen, and it waits its turn behind the other notes like all of them. A click opens Settings, which shows the newer version
and a button "Open the releases page". That button opens one fixed address, `github.com/doom37724-lab/PitStop/releases`, never an
address from GitHub's answer. **PitStop never downloads or installs anything.** Switching the note off forgets the newer version it
found.

**Cost.** By the clock: a time check every few seconds (nothing else) and one small https question a day, which takes well under a
second of processor time and a few hundred KB of memory while it runs, then is let go.

# "Check now" in Settings (owner asked for it, 2026-12-19)

An **Updates** row in Settings asks the same question as the new version note, but only when the owner presses **Check now**, so it
works with the note switched off. It says "PitStop X is out" with the releases page button, "You have the newest version", or that
GitHub didn't give an answer. With the note off, nothing is saved. With the note on, it counts as that day's question, and a version
shown here isn't told again by the clock. It never downloads or installs anything.
